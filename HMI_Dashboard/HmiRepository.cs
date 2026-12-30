using Microsoft.Data.SqlClient;
using System.Data;

namespace HMI_Dashboard;

/// <summary>All application reads and writes against the HMI/MES SQL database.</summary>
public sealed partial class HmiRepository
{
    public double? LoadLatestTemperatureLimit() => RunResult<double?>(() =>
    {
        using var connection = DatabaseService.OpenConnection();
        using var command = new SqlCommand("SELECT TOP (1) TempLimit FROM dbo.Recipe ORDER BY SavedAt DESC", connection);
        var value = command.ExecuteScalar();
        return value is null || value == DBNull.Value ? null : Convert.ToDouble(value);
    });

    public void SaveRecipe(string machineName, double temperatureLimit, double pressureLimit) => RunCommand(() =>
    {
        using var connection = DatabaseService.OpenConnection();
        using var command = new SqlCommand("INSERT dbo.Recipe(MachineName,TempLimit,PressureLimit) VALUES(@machine,@temperature,@pressure)", connection);
        command.Parameters.Add("@machine", SqlDbType.NVarChar, 50).Value = machineName;
        command.Parameters.Add("@temperature", SqlDbType.Float).Value = temperatureLimit;
        command.Parameters.Add("@pressure", SqlDbType.Float).Value = pressureLimit;
        command.ExecuteNonQuery();
    });

    public void AddEvent(string eventType, double value, string machineName, string? workOrderNo, string? lotNo = null) => RunCommand(() =>
    {
        using var connection = DatabaseService.OpenConnection();
        using var command = new SqlCommand("INSERT dbo.EventLog(EventType,Value,MachineName,WorkOrderNo,LotNo) VALUES(@type,@value,@machine,@workOrder,@lot)", connection);
        command.Parameters.Add("@type", SqlDbType.NVarChar, 30).Value = eventType;
        command.Parameters.Add("@value", SqlDbType.Float).Value = value;
        command.Parameters.Add("@machine", SqlDbType.NVarChar, 50).Value = machineName;
        command.Parameters.Add("@workOrder", SqlDbType.NVarChar, 30).Value = (object?)workOrderNo ?? DBNull.Value;
        command.Parameters.Add("@lot", SqlDbType.NVarChar, 30).Value = (object?)lotNo ?? DBNull.Value;
        command.ExecuteNonQuery();
    });

    public IReadOnlyList<WorkOrderRow> LoadWorkOrders() => RunResult<IReadOnlyList<WorkOrderRow>>(() =>
    {
        const string sql = @"SELECT w.WorkOrderNo,w.ProductCode,COALESCE(mp.ProductName,w.Product) AS Product,w.TargetQuantity,w.Status,w.MachineId,w.StartedAt,w.EndedAt,m.MachineName,
            COALESCE(p.GoodQty,0)+COALESCE(l.GoodQty,0) AS GoodQty,COALESCE(p.DefectQty,0)+COALESCE(l.DefectQty,0) AS DefectQty,
            l.RoutedCount,l.CompletedPlanned,st.Stations
            FROM dbo.WorkOrder AS w
            OUTER APPLY (SELECT SUM(GoodQuantity) GoodQty,SUM(DefectQuantity) DefectQty FROM dbo.ProductionRecord
                WHERE WorkOrderNo=w.WorkOrderNo AND StationCode IS NULL) p
            OUTER APPLY (SELECT SUM(GoodQuantity) GoodQty,SUM(DefectQuantity) DefectQty,COUNT(*) RoutedCount,
                COALESCE(SUM(CASE WHEN Status=N'已完成' THEN PlannedQuantity ELSE 0 END),0) CompletedPlanned FROM dbo.Lot
                WHERE WorkOrderNo=w.WorkOrderNo AND CurrentSeq IS NOT NULL) l
            LEFT JOIN dbo.Product AS mp ON mp.ProductCode=w.ProductCode
            LEFT JOIN dbo.Machine AS m ON m.MachineId=w.MachineId
            OUTER APPLY (SELECT STRING_AGG(x.StationName,N'、') AS Stations FROM
                (SELECT DISTINCT s.StationName FROM dbo.Lot a JOIN dbo.Station s ON s.StationCode=a.CurrentStationCode
                 WHERE a.WorkOrderNo=w.WorkOrderNo AND a.Status=N'進行中') x) st
            ORDER BY w.CreatedAt DESC";
        using var connection = DatabaseService.OpenConnection();
        using var command = new SqlCommand(sql, connection);
        using var reader = command.ExecuteReader();
        var rows = new List<WorkOrderRow>();
        while (reader.Read())
        {
            var good = Convert.ToInt32(reader["GoodQty"]);
            var defects = Convert.ToInt32(reader["DefectQty"]);
            rows.Add(new WorkOrderRow
            {
                WorkOrderNo = reader.GetString(reader.GetOrdinal("WorkOrderNo")),
                Product = reader.GetString(reader.GetOrdinal("Product")),
                ProductCode = reader.IsDBNull(reader.GetOrdinal("ProductCode")) ? null : reader.GetString(reader.GetOrdinal("ProductCode")),
                TargetQuantity = reader.GetInt32(reader.GetOrdinal("TargetQuantity")),
                Status = reader.GetString(reader.GetOrdinal("Status")),
                MachineId = reader.IsDBNull(reader.GetOrdinal("MachineId")) ? null : reader.GetString(reader.GetOrdinal("MachineId")),
                MachineName = reader.IsDBNull(reader.GetOrdinal("MachineName")) ? null : reader.GetString(reader.GetOrdinal("MachineName")),
                StartedAt = reader.IsDBNull(reader.GetOrdinal("StartedAt")) ? null : reader.GetDateTime(reader.GetOrdinal("StartedAt")),
                EndedAt = reader.IsDBNull(reader.GetOrdinal("EndedAt")) ? null : reader.GetDateTime(reader.GetOrdinal("EndedAt")),
                GoodQuantity = good,
                DefectQuantity = defects,
                Completed = good + defects,
                CompletedLotPlannedQuantity = reader.GetInt32(reader.GetOrdinal("CompletedPlanned")),
                CurrentStation = reader["Stations"] as string ?? "",
                RouteProgressQuantity = reader.GetInt32(reader.GetOrdinal("RoutedCount")) > 0
                    ? Math.Min(reader.GetInt32(reader.GetOrdinal("TargetQuantity")), reader.GetInt32(reader.GetOrdinal("CompletedPlanned")) + defects) : null
            });
        }
        return rows;
    });

    /// <summary>Repairs legacy rows that were marked complete before their target was reached.</summary>
    public int RepairIncompleteCompletedWorkOrders() => RunResult<int>(() =>
    {
        const string sql = @"UPDATE w
            SET Status=@waiting, EndedAt=NULL, MachineId=NULL
            FROM dbo.WorkOrder AS w
            WHERE w.Status=@completed
              AND COALESCE((SELECT SUM(p.GoodQuantity + p.DefectQuantity)
                            FROM dbo.ProductionRecord AS p
                            WHERE p.WorkOrderNo=w.WorkOrderNo),0) < w.TargetQuantity;";
        using var connection = DatabaseService.OpenConnection();
        using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@waiting", SqlDbType.NVarChar, 20).Value = "待開始";
        command.Parameters.Add("@completed", SqlDbType.NVarChar, 20).Value = "已完成";
        return command.ExecuteNonQuery();
    });

    public void CreateWorkOrder(string workOrderNo, string productCode, int targetQuantity) => RunCommand(() =>
    {
        using var connection = DatabaseService.OpenConnection();
        using var command = new SqlCommand(@"INSERT dbo.WorkOrder(WorkOrderNo,ProductCode,Product,TargetQuantity)
            SELECT @number,ProductCode,ProductName,@target FROM dbo.Product WHERE ProductCode=@product AND IsActive=1", connection);
        command.Parameters.Add("@number", SqlDbType.NVarChar, 30).Value = workOrderNo;
        command.Parameters.Add("@product", SqlDbType.NVarChar, 20).Value = productCode;
        command.Parameters.Add("@target", SqlDbType.Int).Value = targetQuantity;
        if (command.ExecuteNonQuery() != 1) throw new DatabaseOperationException("產品已停用或不存在，請重新選擇。", new InvalidOperationException());
    });

    public IReadOnlyList<MasterDataRow> LoadMasterData(MasterDataKind kind, bool activeOnly = false) => RunResult<IReadOnlyList<MasterDataRow>>(() =>
    {
        var sql = kind switch
        {
            MasterDataKind.Product => "SELECT ProductCode,ProductName,IsActive,CAST(NULL AS nvarchar(50)),0 FROM dbo.Product WHERE (@activeOnly=0 OR IsActive=1) ORDER BY ProductCode",
            MasterDataKind.Machine => "SELECT MachineId,MachineName,IsActive,LineName,SortOrder,StationCode FROM dbo.Machine WHERE (@activeOnly=0 OR IsActive=1) ORDER BY SortOrder,MachineId",
            MasterDataKind.Station => "SELECT StationCode,StationName,IsActive,CAST(NULL AS nvarchar(50)),SortOrder FROM dbo.Station WHERE (@activeOnly=0 OR IsActive=1) ORDER BY SortOrder,StationCode",
            MasterDataKind.DefectReason => "SELECT ReasonCode,ReasonName,IsActive,CAST(NULL AS nvarchar(50)),0 FROM dbo.DefectReason WHERE (@activeOnly=0 OR IsActive=1) ORDER BY ReasonCode",
            MasterDataKind.DowntimeReason => "SELECT ReasonCode,ReasonName,IsActive,Category,0 FROM dbo.DowntimeReason WHERE (@activeOnly=0 OR IsActive=1) ORDER BY ReasonCode",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        using var connection = DatabaseService.OpenConnection();
        using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@activeOnly", SqlDbType.Bit).Value = activeOnly;
        using var reader = command.ExecuteReader();
        var rows = new List<MasterDataRow>();
        while (reader.Read()) rows.Add(new MasterDataRow(reader.GetString(0), reader.GetString(1), reader.GetBoolean(2),
            kind == MasterDataKind.Machine && !reader.IsDBNull(3) ? reader.GetString(3) : null, reader.GetInt32(4),
            kind == MasterDataKind.DowntimeReason ? reader.GetString(3) : null,
            kind == MasterDataKind.Machine && !reader.IsDBNull(5) ? reader.GetString(5) : null));
        return rows;
    });

    public void SaveMasterData(MasterDataKind kind, MasterDataRow row, bool isNew) => RunCommand(() =>
    {
        var sql = (kind, isNew) switch
        {
            (MasterDataKind.Product, true) => "INSERT dbo.Product(ProductCode,ProductName) VALUES(@code,@name)",
            (MasterDataKind.Product, false) => "UPDATE dbo.Product SET ProductName=@name WHERE ProductCode=@code",
            (MasterDataKind.Machine, true) => "INSERT dbo.Machine(MachineId,MachineName,LineName,SortOrder,StationCode) VALUES(@code,@name,@line,@sort,@station)",
            (MasterDataKind.Machine, false) => @"UPDATE m SET MachineName=@name,LineName=@line,SortOrder=@sort,StationCode=@station FROM dbo.Machine m
                WHERE MachineId=@code AND (ISNULL(StationCode,N'')=ISNULL(@station,N'') OR
                (NOT EXISTS(SELECT 1 FROM dbo.TrackRecord t WHERE t.MachineId=m.MachineId AND t.TrackOutAt IS NULL)
                AND NOT EXISTS(SELECT 1 FROM dbo.WorkOrder w WHERE w.MachineId=m.MachineId AND w.Status=N'生產中')))",
            (MasterDataKind.Station, true) => "INSERT dbo.Station(StationCode,StationName,SortOrder) VALUES(@code,@name,@sort)",
            (MasterDataKind.Station, false) => "UPDATE dbo.Station SET StationName=@name,SortOrder=@sort WHERE StationCode=@code",
            (MasterDataKind.DefectReason, true) => "INSERT dbo.DefectReason(ReasonCode,ReasonName) VALUES(@code,@name)",
            (MasterDataKind.DefectReason, false) => "UPDATE dbo.DefectReason SET ReasonName=@name WHERE ReasonCode=@code",
            (MasterDataKind.DowntimeReason, true) => "INSERT dbo.DowntimeReason(ReasonCode,ReasonName,Category) VALUES(@code,@name,@category)",
            (MasterDataKind.DowntimeReason, false) => "UPDATE dbo.DowntimeReason SET ReasonName=@name,Category=@category WHERE ReasonCode=@code",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        using var connection = DatabaseService.OpenConnection();
        using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@code", SqlDbType.NVarChar, 20).Value = row.Code;
        command.Parameters.Add("@name", SqlDbType.NVarChar, kind == MasterDataKind.Product ? 100 : 50).Value = row.Name;
        command.Parameters.Add("@line", SqlDbType.NVarChar, 50).Value = (object?)row.LineName ?? DBNull.Value;
        command.Parameters.Add("@sort", SqlDbType.Int).Value = row.SortOrder;
        command.Parameters.Add("@category", SqlDbType.NVarChar, 20).Value = (object?)row.Category ?? DBNull.Value;
        command.Parameters.Add("@station", SqlDbType.NVarChar, 20).Value = (object?)row.StationCode ?? DBNull.Value;
        if (command.ExecuteNonQuery() != 1) throw new DatabaseOperationException("機台正在生產，無法變更站點，或資料已變更。", new InvalidOperationException());
    });

    public bool SetMasterDataActive(MasterDataKind kind, string code, bool active) => RunResult<bool>(() =>
    {
        var sql = kind switch
        {
            MasterDataKind.Product => "UPDATE dbo.Product SET IsActive=@active WHERE ProductCode=@code",
            MasterDataKind.DefectReason => @"UPDATE dbo.DefectReason SET IsActive=@active WHERE ReasonCode=@code
                AND (@active=1 OR EXISTS(SELECT 1 FROM dbo.DefectReason WITH (UPDLOCK,HOLDLOCK) WHERE IsActive=1 AND ReasonCode<>@code))",
            MasterDataKind.DowntimeReason => "UPDATE dbo.DowntimeReason SET IsActive=@active WHERE ReasonCode=@code",
            MasterDataKind.Station => @"UPDATE dbo.Station SET IsActive=@active WHERE StationCode=@code AND
                (@active=1 OR (NOT EXISTS(SELECT 1 FROM dbo.TrackRecord t WHERE t.StationCode=@code AND t.TrackOutAt IS NULL)
                AND NOT EXISTS(SELECT 1 FROM dbo.RouteStep r JOIN dbo.WorkOrder w ON w.ProductCode=r.ProductCode
                    WHERE r.StationCode=@code AND w.Status=N'生產中'))) ",
            MasterDataKind.Machine => @"UPDATE m SET IsActive=@active FROM dbo.Machine m WHERE m.MachineId=@code
                AND (@active=1 OR (NOT EXISTS (SELECT 1 FROM dbo.WorkOrder w WHERE w.MachineId=m.MachineId AND w.Status=@running)
                AND NOT EXISTS (SELECT 1 FROM dbo.TrackRecord t WHERE t.MachineId=m.MachineId AND t.TrackOutAt IS NULL)
                AND NOT EXISTS (SELECT 1 FROM dbo.DowntimeRecord d WHERE d.MachineId=m.MachineId AND d.EndedAt IS NULL)))",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        using var connection = DatabaseService.OpenConnection();
        using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@code", SqlDbType.NVarChar, 20).Value = code;
        command.Parameters.Add("@active", SqlDbType.Bit).Value = active;
        command.Parameters.Add("@running", SqlDbType.NVarChar, 20).Value = "生產中";
        return command.ExecuteNonQuery() == 1;
    });

    public LotInfo? TryStartWorkOrder(string workOrderNo, string machineId, int plannedQuantity) => RunResult<LotInfo?>(() =>
        LotTransaction((connection, transaction) =>
    {
        using (var machine = new SqlCommand("SELECT IsActive FROM dbo.Machine WITH (UPDLOCK,HOLDLOCK) WHERE MachineId=@machine", connection, transaction))
        {
            machine.Parameters.Add("@machine", SqlDbType.NVarChar, 20).Value = machineId;
            if (machine.ExecuteScalar() is not true) return null;
        }
        if (IsMachineAssigned(connection, transaction, workOrderNo, machineId)) return null;
        if (HasOpenDowntime(connection, transaction, machineId)) return null;
        if (HasOpenTrack(connection, transaction, machineId)) return null;
        if (NextRouteStep(connection, transaction, workOrderNo, 0) is not null) return null;
        using var command = new SqlCommand("UPDATE dbo.WorkOrder SET Status=@running,MachineId=@machine,StartedAt=COALESCE(StartedAt,SYSDATETIME()),EndedAt=NULL WHERE WorkOrderNo=@number AND Status=@waiting", connection, transaction);
        command.Parameters.Add("@number", SqlDbType.NVarChar, 30).Value = workOrderNo;
        command.Parameters.Add("@machine", SqlDbType.NVarChar, 20).Value = machineId;
        command.Parameters.Add("@running", SqlDbType.NVarChar, 20).Value = "生產中";
        command.Parameters.Add("@waiting", SqlDbType.NVarChar, 20).Value = "待開始";
        var updated = command.ExecuteNonQuery() == 1;
        if (!updated) return null;
        return InsertLot(connection, transaction, workOrderNo, machineId, plannedQuantity);
    }));

    public bool TryRecoverRunningWorkOrder(string workOrderNo, string machineId) => RunResult<bool>(() =>
    {
        using var connection = DatabaseService.OpenConnection();
        using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
        if (IsMachineAssigned(connection, transaction, workOrderNo, machineId) || HasOpenTrack(connection, transaction, machineId))
        { transaction.Rollback(); return false; }
        using var command = new SqlCommand("UPDATE dbo.WorkOrder SET MachineId=@machine WHERE WorkOrderNo=@number AND Status=@running", connection, transaction);
        command.Parameters.Add("@number", SqlDbType.NVarChar, 30).Value = workOrderNo;
        command.Parameters.Add("@machine", SqlDbType.NVarChar, 20).Value = machineId;
        command.Parameters.Add("@running", SqlDbType.NVarChar, 20).Value = "生產中";
        var updated = command.ExecuteNonQuery() == 1;
        transaction.Commit();
        return updated;
    });

    public bool FinishWorkOrder(string workOrderNo, string finalStatus) => RunResult<bool>(() =>
    {
        if (finalStatus is not ("已完成" or "已結束")) throw new ArgumentOutOfRangeException(nameof(finalStatus));
        using var connection = DatabaseService.OpenConnection();
        const string sql = @"UPDATE w SET Status=@status,EndedAt=SYSDATETIME()
            FROM dbo.WorkOrder AS w
            WHERE w.WorkOrderNo=@number AND w.Status=@running
              AND (@status=@ended OR COALESCE((SELECT SUM(p.GoodQuantity + p.DefectQuantity)
                    FROM dbo.ProductionRecord AS p WHERE p.WorkOrderNo=w.WorkOrderNo),0) >= w.TargetQuantity);";
        using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@number", SqlDbType.NVarChar, 30).Value = workOrderNo;
        command.Parameters.Add("@status", SqlDbType.NVarChar, 20).Value = finalStatus;
        command.Parameters.Add("@running", SqlDbType.NVarChar, 20).Value = "生產中";
        command.Parameters.Add("@ended", SqlDbType.NVarChar, 20).Value = "已結束";
        return command.ExecuteNonQuery() == 1;
    });

    private static bool IsMachineAssigned(SqlConnection connection, SqlTransaction transaction, string workOrderNo, string machineId)
    {
        using var command = new SqlCommand("SELECT COUNT(*) FROM dbo.WorkOrder WITH (UPDLOCK,HOLDLOCK) WHERE MachineId=@machine AND Status=@running AND WorkOrderNo<>@number", connection, transaction);
        command.Parameters.Add("@machine", SqlDbType.NVarChar, 20).Value = machineId;
        command.Parameters.Add("@running", SqlDbType.NVarChar, 20).Value = "生產中";
        command.Parameters.Add("@number", SqlDbType.NVarChar, 30).Value = workOrderNo;
        return Convert.ToInt32(command.ExecuteScalar()) > 0;
    }

    public void RecordProduction(string workOrderNo, string machineName, int goodQuantity, int defectQuantity) => RunCommand(() =>
    {
        using var connection = DatabaseService.OpenConnection();
        using var command = new SqlCommand("INSERT dbo.ProductionRecord(WorkOrderNo,MachineName,GoodQuantity,DefectQuantity) VALUES(@workOrder,@machine,@good,@defect)", connection);
        command.Parameters.Add("@workOrder", SqlDbType.NVarChar, 30).Value = workOrderNo;
        command.Parameters.Add("@machine", SqlDbType.NVarChar, 50).Value = machineName;
        command.Parameters.Add("@good", SqlDbType.Int).Value = goodQuantity;
        command.Parameters.Add("@defect", SqlDbType.Int).Value = defectQuantity;
        command.ExecuteNonQuery();
    });

    public DailyProductionStats LoadDailyStats(DateTime day) => RunResult<DailyProductionStats>(() =>
    {
        const string sql = @"SELECT
            (SELECT COALESCE(SUM(p.GoodQuantity),0) FROM dbo.ProductionRecord p
             WHERE p.RecordedAt>=@day AND p.RecordedAt<@tomorrow AND p.StationCode IS NULL)
            + (SELECT COALESCE(SUM(l.GoodQuantity),0) FROM dbo.Lot l WHERE l.CurrentSeq IS NOT NULL
                AND l.Status=N'已完成' AND l.EndedAt>=@day AND l.EndedAt<@tomorrow),
            (SELECT COALESCE(SUM(DefectQuantity),0) FROM dbo.ProductionRecord WHERE RecordedAt>=@day AND RecordedAt<@tomorrow),
            (SELECT COUNT(*) FROM dbo.EventLog WHERE EventType=@alarmType AND OccurredAt>=@day AND OccurredAt<@tomorrow)";
        using var connection = DatabaseService.OpenConnection();
        using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@day", SqlDbType.DateTime2).Value = day.Date;
        command.Parameters.Add("@tomorrow", SqlDbType.DateTime2).Value = day.Date.AddDays(1);
        command.Parameters.Add("@alarmType", SqlDbType.NVarChar, 30).Value = "ALARM";
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new DailyProductionStats(Convert.ToInt32(reader[0]), Convert.ToInt32(reader[1]), Convert.ToInt32(reader[2]))
            : new DailyProductionStats(0, 0, 0);
    });

    public HistoryFilterOptions LoadHistoryFilterOptions() => RunResult<HistoryFilterOptions>(() =>
    {
        using var connection = DatabaseService.OpenConnection();
        var machines = new List<string>();
        using (var command = new SqlCommand(@"SELECT DISTINCT COALESCE(m.MachineName,e.MachineName) AS MachineName
            FROM dbo.EventLog e LEFT JOIN dbo.Lot l ON l.LotNo=e.LotNo
            LEFT JOIN dbo.Machine m ON m.MachineName=e.MachineName OR m.MachineId=e.MachineName
            WHERE COALESCE(m.MachineName,e.MachineName) IS NOT NULL ORDER BY MachineName", connection))
        using (var reader = command.ExecuteReader())
            while (reader.Read()) machines.Add(reader.GetString(0));

        var workOrders = new List<string>();
        using (var command = new SqlCommand("SELECT DISTINCT WorkOrderNo FROM dbo.EventLog WHERE WorkOrderNo IS NOT NULL ORDER BY WorkOrderNo", connection))
        using (var reader = command.ExecuteReader())
            while (reader.Read()) workOrders.Add(reader.GetString(0));
        return new HistoryFilterOptions(machines, workOrders);
    });

    public HistoryFilterOptions LoadProductionFilterOptions() => RunResult<HistoryFilterOptions>(() =>
    {
        using var connection = DatabaseService.OpenConnection();
        var machines = new List<string>();
        using (var command = new SqlCommand(@"SELECT DISTINCT COALESCE(m.MachineName,p.MachineName) AS MachineName
            FROM dbo.ProductionRecord p LEFT JOIN dbo.Lot l ON l.LotNo=p.LotNo
            LEFT JOIN dbo.Machine m ON m.MachineName=p.MachineName OR m.MachineId=p.MachineName ORDER BY MachineName", connection))
        using (var reader = command.ExecuteReader())
            while (reader.Read()) machines.Add(reader.GetString(0));

        var workOrders = new List<string>();
        using (var command = new SqlCommand("SELECT WorkOrderNo FROM dbo.WorkOrder ORDER BY WorkOrderNo DESC", connection))
        using (var reader = command.ExecuteReader())
            while (reader.Read()) workOrders.Add(reader.GetString(0));
        return new HistoryFilterOptions(machines, workOrders);
    });

    public DataTable QueryProductionHistory(DateTime start, DateTime endExclusive, string? machine, string? workOrder, string? lot = null) => RunResult<DataTable>(() =>
    {
        const string sql = @"SELECT p.Id,p.WorkOrderNo,COALESCE(mp.ProductName,w.Product) AS Product,COALESCE(m.MachineName,p.MachineName) AS MachineName,p.GoodQuantity,p.DefectQuantity,p.RecordedAt,COALESCE(p.LotNo,N'—') AS LotNo
            FROM dbo.ProductionRecord AS p
            INNER JOIN dbo.WorkOrder AS w ON w.WorkOrderNo=p.WorkOrderNo
            LEFT JOIN dbo.Product AS mp ON mp.ProductCode=w.ProductCode
            LEFT JOIN dbo.Lot l ON l.LotNo=p.LotNo
            LEFT JOIN dbo.Machine m ON m.MachineName=p.MachineName OR m.MachineId=p.MachineName
            WHERE p.RecordedAt>=@start AND p.RecordedAt<@end
              AND (@machine IS NULL OR COALESCE(m.MachineName,p.MachineName)=@machine)
              AND (@workOrder IS NULL OR p.WorkOrderNo=@workOrder)
              AND (@lot IS NULL OR CHARINDEX(@lot,p.LotNo)>0)
            ORDER BY p.RecordedAt DESC,p.Id DESC";
        using var connection = DatabaseService.OpenConnection();
        using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@start", SqlDbType.DateTime2).Value = start;
        command.Parameters.Add("@end", SqlDbType.DateTime2).Value = endExclusive;
        command.Parameters.Add("@machine", SqlDbType.NVarChar, 50).Value = (object?)machine ?? DBNull.Value;
        command.Parameters.Add("@workOrder", SqlDbType.NVarChar, 30).Value = (object?)workOrder ?? DBNull.Value;
        command.Parameters.Add("@lot", SqlDbType.NVarChar, 30).Value = (object?)lot ?? DBNull.Value;
        var table = new DataTable();
        using var adapter = new SqlDataAdapter(command);
        adapter.Fill(table);
        return table;
    });

    public DataTable QueryHistory(DateTime start, DateTime endExclusive, string? machine, string? workOrder, string? lot = null) => RunResult<DataTable>(() =>
    {
        const string sql = @"SELECT e.Id,e.EventType,e.Value,e.OccurredAt,COALESCE(m.MachineName,e.MachineName) AS MachineName,
            e.WorkOrderNo,COALESCE(e.LotNo,N'—') AS LotNo
            FROM dbo.EventLog e LEFT JOIN dbo.Lot l ON l.LotNo=e.LotNo
            LEFT JOIN dbo.Machine m ON m.MachineName=e.MachineName OR m.MachineId=e.MachineName
            WHERE e.OccurredAt>=@start AND e.OccurredAt<@end
              AND (@machine IS NULL OR COALESCE(m.MachineName,e.MachineName)=@machine)
              AND (@workOrder IS NULL OR e.WorkOrderNo=@workOrder)
              AND (@lot IS NULL OR CHARINDEX(@lot,e.LotNo)>0)
            ORDER BY e.OccurredAt DESC";
        using var connection = DatabaseService.OpenConnection();
        using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@start", SqlDbType.DateTime2).Value = start;
        command.Parameters.Add("@end", SqlDbType.DateTime2).Value = endExclusive;
        command.Parameters.Add("@machine", SqlDbType.NVarChar, 50).Value = (object?)machine ?? DBNull.Value;
        command.Parameters.Add("@workOrder", SqlDbType.NVarChar, 30).Value = (object?)workOrder ?? DBNull.Value;
        command.Parameters.Add("@lot", SqlDbType.NVarChar, 30).Value = (object?)lot ?? DBNull.Value;
        var table = new DataTable();
        using var adapter = new SqlDataAdapter(command);
        adapter.Fill(table);
        return table;
    });

    private static T RunResult<T>(Func<T> operation)
    {
        try { return operation(); }
        catch (Exception ex) { throw DatabaseErrors.Wrap(ex); }
    }

    private static void RunCommand(Action operation)
    {
        try { operation(); }
        catch (Exception ex) { throw DatabaseErrors.Wrap(ex); }
    }
}

public sealed record DailyProductionStats(int GoodQuantity, int DefectQuantity, int AlarmCount);
public sealed record HistoryFilterOptions(IReadOnlyList<string> Machines, IReadOnlyList<string> WorkOrders);
