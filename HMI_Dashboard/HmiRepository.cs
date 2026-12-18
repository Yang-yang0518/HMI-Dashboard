using Microsoft.Data.SqlClient;
using System.Data;

namespace HMI_Dashboard;

/// <summary>All application reads and writes against the HMI/MES SQL database.</summary>
public sealed class HmiRepository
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

    public void AddEvent(string eventType, double value, string machineName, string? workOrderNo) => RunCommand(() =>
    {
        using var connection = DatabaseService.OpenConnection();
        using var command = new SqlCommand("INSERT dbo.EventLog(EventType,Value,MachineName,WorkOrderNo) VALUES(@type,@value,@machine,@workOrder)", connection);
        command.Parameters.Add("@type", SqlDbType.NVarChar, 30).Value = eventType;
        command.Parameters.Add("@value", SqlDbType.Float).Value = value;
        command.Parameters.Add("@machine", SqlDbType.NVarChar, 50).Value = machineName;
        command.Parameters.Add("@workOrder", SqlDbType.NVarChar, 30).Value = (object?)workOrderNo ?? DBNull.Value;
        command.ExecuteNonQuery();
    });

    public IReadOnlyList<WorkOrderRow> LoadWorkOrders() => RunResult<IReadOnlyList<WorkOrderRow>>(() =>
    {
        const string sql = @"SELECT w.WorkOrderNo,w.Product,w.TargetQuantity,w.Status,w.MachineId,w.StartedAt,w.EndedAt,
            COALESCE(SUM(p.GoodQuantity),0) AS GoodQty,COALESCE(SUM(p.DefectQuantity),0) AS DefectQty
            FROM dbo.WorkOrder AS w LEFT JOIN dbo.ProductionRecord AS p ON p.WorkOrderNo=w.WorkOrderNo
            GROUP BY w.WorkOrderNo,w.Product,w.TargetQuantity,w.Status,w.MachineId,w.StartedAt,w.EndedAt,w.CreatedAt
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
                TargetQuantity = reader.GetInt32(reader.GetOrdinal("TargetQuantity")),
                Status = reader.GetString(reader.GetOrdinal("Status")),
                MachineId = reader.IsDBNull(reader.GetOrdinal("MachineId")) ? null : reader.GetString(reader.GetOrdinal("MachineId")),
                StartedAt = reader.IsDBNull(reader.GetOrdinal("StartedAt")) ? null : reader.GetDateTime(reader.GetOrdinal("StartedAt")),
                EndedAt = reader.IsDBNull(reader.GetOrdinal("EndedAt")) ? null : reader.GetDateTime(reader.GetOrdinal("EndedAt")),
                GoodQuantity = good,
                DefectQuantity = defects,
                Completed = good + defects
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

    public void CreateWorkOrder(string workOrderNo, string product, int targetQuantity) => RunCommand(() =>
    {
        using var connection = DatabaseService.OpenConnection();
        using var command = new SqlCommand("INSERT dbo.WorkOrder(WorkOrderNo,Product,TargetQuantity) VALUES(@number,@product,@target)", connection);
        command.Parameters.Add("@number", SqlDbType.NVarChar, 30).Value = workOrderNo;
        command.Parameters.Add("@product", SqlDbType.NVarChar, 100).Value = product;
        command.Parameters.Add("@target", SqlDbType.Int).Value = targetQuantity;
        command.ExecuteNonQuery();
    });

    public bool TryStartWorkOrder(string workOrderNo, string machineId) => RunResult<bool>(() =>
    {
        using var connection = DatabaseService.OpenConnection();
        using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
        if (IsMachineAssigned(connection, transaction, workOrderNo, machineId)) { transaction.Rollback(); return false; }
        using var command = new SqlCommand("UPDATE dbo.WorkOrder SET Status=@running,MachineId=@machine,StartedAt=COALESCE(StartedAt,SYSDATETIME()),EndedAt=NULL WHERE WorkOrderNo=@number AND Status IN (@waiting,@ended)", connection, transaction);
        command.Parameters.Add("@number", SqlDbType.NVarChar, 30).Value = workOrderNo;
        command.Parameters.Add("@machine", SqlDbType.NVarChar, 20).Value = machineId;
        command.Parameters.Add("@running", SqlDbType.NVarChar, 20).Value = "生產中";
        command.Parameters.Add("@waiting", SqlDbType.NVarChar, 20).Value = "待開始";
        command.Parameters.Add("@ended", SqlDbType.NVarChar, 20).Value = "已結束";
        var updated = command.ExecuteNonQuery() == 1;
        transaction.Commit();
        return updated;
    });

    public bool TryRecoverRunningWorkOrder(string workOrderNo, string machineId) => RunResult<bool>(() =>
    {
        using var connection = DatabaseService.OpenConnection();
        using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
        if (IsMachineAssigned(connection, transaction, workOrderNo, machineId)) { transaction.Rollback(); return false; }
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
            (SELECT COALESCE(SUM(GoodQuantity),0) FROM dbo.ProductionRecord WHERE RecordedAt>=@day AND RecordedAt<@tomorrow),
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
        using (var command = new SqlCommand("SELECT DISTINCT MachineName FROM dbo.EventLog WHERE MachineName IS NOT NULL ORDER BY MachineName", connection))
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
        using (var command = new SqlCommand("SELECT DISTINCT MachineName FROM dbo.ProductionRecord ORDER BY MachineName", connection))
        using (var reader = command.ExecuteReader())
            while (reader.Read()) machines.Add(reader.GetString(0));

        var workOrders = new List<string>();
        using (var command = new SqlCommand("SELECT WorkOrderNo FROM dbo.WorkOrder ORDER BY WorkOrderNo DESC", connection))
        using (var reader = command.ExecuteReader())
            while (reader.Read()) workOrders.Add(reader.GetString(0));
        return new HistoryFilterOptions(machines, workOrders);
    });

    public DataTable QueryProductionHistory(DateTime start, DateTime endExclusive, string? machine, string? workOrder) => RunResult<DataTable>(() =>
    {
        const string sql = @"SELECT p.Id,p.WorkOrderNo,w.Product,p.MachineName,p.GoodQuantity,p.DefectQuantity,p.RecordedAt
            FROM dbo.ProductionRecord AS p
            INNER JOIN dbo.WorkOrder AS w ON w.WorkOrderNo=p.WorkOrderNo
            WHERE p.RecordedAt>=@start AND p.RecordedAt<@end
              AND (@machine IS NULL OR p.MachineName=@machine)
              AND (@workOrder IS NULL OR p.WorkOrderNo=@workOrder)
            ORDER BY p.RecordedAt DESC,p.Id DESC";
        using var connection = DatabaseService.OpenConnection();
        using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@start", SqlDbType.DateTime2).Value = start;
        command.Parameters.Add("@end", SqlDbType.DateTime2).Value = endExclusive;
        command.Parameters.Add("@machine", SqlDbType.NVarChar, 50).Value = (object?)machine ?? DBNull.Value;
        command.Parameters.Add("@workOrder", SqlDbType.NVarChar, 30).Value = (object?)workOrder ?? DBNull.Value;
        var table = new DataTable();
        using var adapter = new SqlDataAdapter(command);
        adapter.Fill(table);
        return table;
    });

    public DataTable QueryHistory(DateTime start, DateTime endExclusive, string? machine, string? workOrder) => RunResult<DataTable>(() =>
    {
        const string sql = @"SELECT Id,EventType,Value,OccurredAt,MachineName,WorkOrderNo
            FROM dbo.EventLog
            WHERE OccurredAt>=@start AND OccurredAt<@end
              AND (@machine IS NULL OR MachineName=@machine)
              AND (@workOrder IS NULL OR WorkOrderNo=@workOrder)
            ORDER BY OccurredAt DESC";
        using var connection = DatabaseService.OpenConnection();
        using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@start", SqlDbType.DateTime2).Value = start;
        command.Parameters.Add("@end", SqlDbType.DateTime2).Value = endExclusive;
        command.Parameters.Add("@machine", SqlDbType.NVarChar, 50).Value = (object?)machine ?? DBNull.Value;
        command.Parameters.Add("@workOrder", SqlDbType.NVarChar, 30).Value = (object?)workOrder ?? DBNull.Value;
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
