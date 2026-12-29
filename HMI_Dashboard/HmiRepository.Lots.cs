using Microsoft.Data.SqlClient;
using System.Data;

namespace HMI_Dashboard;

public sealed record LotInfo(string LotNo, string WorkOrderNo, string? MachineId,
    int PlannedQuantity, int GoodQuantity, int DefectQuantity)
{
    public int Completed => GoodQuantity + DefectQuantity;
    public RouteCursor? Route { get; init; }
}

public sealed record LotTraceDetails(DataTable Reasons, DataTable Events, DataTable Production, DataTable Tracks);

public sealed partial class HmiRepository
{
    public DataTable QueryLots(string search) => RunResult<DataTable>(() =>
    {
        const string sql = @"SELECT l.LotNo,l.WorkOrderNo,COALESCE(p.ProductName,w.Product) AS Product,
            COALESCE(m.MachineName,l.MachineId,N'—') AS MachineName,l.StartedAt,l.EndedAt,
            l.GoodQuantity,l.DefectQuantity,CASE WHEN l.GoodQuantity+l.DefectQuantity=0 THEN NULL
                ELSE CAST(l.GoodQuantity AS float)/(l.GoodQuantity+l.DefectQuantity) END AS Yield,l.Status,l.CurrentSeq
            FROM dbo.Lot l JOIN dbo.WorkOrder w ON w.WorkOrderNo=l.WorkOrderNo
            LEFT JOIN dbo.Product p ON p.ProductCode=w.ProductCode
            LEFT JOIN dbo.Machine m ON m.MachineId=l.MachineId
            WHERE @search=N'' OR CHARINDEX(@search,l.LotNo)>0 OR CHARINDEX(@search,l.WorkOrderNo)>0
            ORDER BY l.StartedAt DESC,l.LotNo DESC";
        using var connection = DatabaseService.OpenConnection();
        using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@search", SqlDbType.NVarChar, 100).Value = search;
        return ReadTable(command);
    });

    public LotTraceDetails LoadLotTrace(string lotNo) => RunResult<LotTraceDetails>(() =>
    {
        using var connection = DatabaseService.OpenConnection();
        DataTable Query(string sql)
        {
            using var command = new SqlCommand(sql, connection);
            command.Parameters.Add("@lot", SqlDbType.NVarChar, 30).Value = lotNo;
            return ReadTable(command);
        }
        var reasons = Query(@"SELECT d.ReasonCode,r.ReasonName,SUM(d.Quantity) AS Quantity,
            CAST(SUM(d.Quantity) AS float)/NULLIF(SUM(SUM(d.Quantity)) OVER(),0) AS Share
            FROM dbo.DefectRecord d JOIN dbo.DefectReason r ON r.ReasonCode=d.ReasonCode
            WHERE d.LotNo=@lot GROUP BY d.ReasonCode,r.ReasonName ORDER BY Quantity DESC");
        var events = Query(@"SELECT e.Id,e.EventType,e.Value,e.OccurredAt,COALESCE(m.MachineName,e.MachineName) AS MachineName
            FROM dbo.EventLog e LEFT JOIN dbo.Lot el ON el.LotNo=e.LotNo
            LEFT JOIN dbo.Machine m ON m.MachineName=e.MachineName OR m.MachineId=e.MachineName
            WHERE e.LotNo=@lot OR (e.LotNo IS NULL AND EXISTS (
                SELECT 1 FROM dbo.Lot l WHERE l.LotNo=@lot AND LEFT(l.LotNo,11)=N'LOT-LEGACY-'
                AND e.WorkOrderNo=l.WorkOrderNo AND e.OccurredAt>=l.StartedAt
                AND (l.EndedAt IS NULL OR e.OccurredAt<=l.EndedAt)))
            ORDER BY e.OccurredAt DESC");
        var production = Query(@"SELECT p.Id,p.WorkOrderNo,COALESCE(m.MachineName,p.MachineName) AS MachineName,
            p.GoodQuantity,p.DefectQuantity,p.RecordedAt FROM dbo.ProductionRecord p
            LEFT JOIN dbo.Lot l ON l.LotNo=p.LotNo
            LEFT JOIN dbo.Machine m ON m.MachineName=p.MachineName OR m.MachineId=p.MachineName
            WHERE p.LotNo=@lot ORDER BY p.RecordedAt DESC,p.Id DESC");
        var tracks = Query(@"SELECT t.Seq,s.StationName,m.MachineName,t.TrackInAt,t.TrackOutAt,t.InQty,t.GoodQty,t.DefectQty
            FROM dbo.TrackRecord t JOIN dbo.Station s ON s.StationCode=t.StationCode
            JOIN dbo.Machine m ON m.MachineId=t.MachineId WHERE t.LotNo=@lot ORDER BY t.Seq,t.Id");
        tracks.Columns.Add("Duration", typeof(string));
        foreach (DataRow row in tracks.Rows)
        {
            var elapsed = (row.IsNull("TrackOutAt") ? DateTime.Now : (DateTime)row["TrackOutAt"]) - (DateTime)row["TrackInAt"];
            row["Duration"] = OeeTime.Format(elapsed.TotalSeconds);
        }
        return new LotTraceDetails(reasons, events, production, tracks);
    });

    private static DataTable ReadTable(SqlCommand command)
    {
        var table = new DataTable();
        using var adapter = new SqlDataAdapter(command);
        adapter.Fill(table);
        return table;
    }

    private static T LotTransaction<T>(Func<SqlConnection, SqlTransaction, T> action)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var connection = DatabaseService.OpenConnection();
                using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
                var result = action(connection, transaction);
                transaction.Commit();
                return result;
            }
            catch (SqlException ex) when (attempt < 4 && ex.Number is 1205 or 2601 or 2627) { }
        }
    }

    private static LotInfo InsertLot(SqlConnection connection, SqlTransaction transaction,
        string order, string? machine, int planned)
    {
        var now = DateTime.Now;
        var prefix = $"LOT-{now:yyMMdd}-";
        using var sequence = new SqlCommand(@"SELECT COALESCE(MAX(TRY_CONVERT(int,SUBSTRING(LotNo,@offset,20))),0)
            FROM dbo.Lot WITH (UPDLOCK,HOLDLOCK) WHERE LotNo LIKE @prefix", connection, transaction);
        sequence.Parameters.Add("@offset", SqlDbType.Int).Value = prefix.Length + 1;
        sequence.Parameters.Add("@prefix", SqlDbType.NVarChar, 30).Value = prefix + "%";
        var number = checked(Convert.ToInt32(sequence.ExecuteScalar()) + 1);
        var lotNo = prefix + number.ToString("D3");
        using var insert = new SqlCommand(@"INSERT dbo.Lot(LotNo,WorkOrderNo,MachineId,PlannedQuantity,Status,StartedAt)
            VALUES(@lot,@order,@machine,@planned,@status,@now)", connection, transaction);
        insert.Parameters.Add("@lot", SqlDbType.NVarChar, 30).Value = lotNo;
        insert.Parameters.Add("@order", SqlDbType.NVarChar, 30).Value = order;
        insert.Parameters.Add("@machine", SqlDbType.NVarChar, 20).Value = (object?)machine ?? DBNull.Value;
        insert.Parameters.Add("@planned", SqlDbType.Int).Value = planned;
        insert.Parameters.Add("@status", SqlDbType.NVarChar, 20).Value = "進行中";
        insert.Parameters.Add("@now", SqlDbType.DateTime2).Value = now;
        insert.ExecuteNonQuery();
        return new LotInfo(lotNo, order, machine, planned, 0, 0);
    }

    public LotInfo? RecoverLot(string order, string machine, int remaining, int lotSize) => RunResult<LotInfo?>(() =>
        LotTransaction<LotInfo?>((connection, transaction) =>
    {
        using var command = new SqlCommand(@"SELECT LotNo,MachineId,PlannedQuantity,GoodQuantity,DefectQuantity
            FROM dbo.Lot WITH (UPDLOCK,HOLDLOCK) WHERE WorkOrderNo=@order AND Status=@status", connection, transaction);
        command.Parameters.Add("@order", SqlDbType.NVarChar, 30).Value = order;
        command.Parameters.Add("@status", SqlDbType.NVarChar, 20).Value = "進行中";
        LotInfo? existing = null;
        using (var reader = command.ExecuteReader())
        {
            if (reader.Read()) existing = new LotInfo(reader.GetString(0), order,
                reader.IsDBNull(1) ? machine : reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetInt32(4));
        }
        if (existing is not null)
        {
            using var assign = new SqlCommand("UPDATE dbo.Lot SET MachineId=@machine WHERE LotNo=@lot", connection, transaction);
            assign.Parameters.Add("@machine", SqlDbType.NVarChar, 20).Value = machine;
            assign.Parameters.Add("@lot", SqlDbType.NVarChar, 30).Value = existing.LotNo;
            assign.ExecuteNonQuery();
            return existing with { MachineId = machine };
        }
        return remaining > 0 ? InsertLot(connection, transaction, order, machine, Math.Min(lotSize, remaining)) : null;
    }));

    public LotInfo? SaveLotProgress(LotInfo lot, string machineName, int good,
        IReadOnlyDictionary<string, int> reasons, string? lotStatus = null, string? orderStatus = null,
        int? nextPlanned = null) => RunResult<LotInfo?>(() => LotTransaction<LotInfo?>((connection, transaction) =>
    {
        var defects = reasons.Values.Sum();
        using (var update = new SqlCommand(@"UPDATE dbo.Lot SET GoodQuantity=GoodQuantity+@good,
            DefectQuantity=DefectQuantity+@defect, Status=COALESCE(@status,Status),
            EndedAt=CASE WHEN @status IS NULL THEN EndedAt ELSE SYSDATETIME() END
            WHERE LotNo=@lot AND Status=@running", connection, transaction))
        {
            update.Parameters.Add("@lot", SqlDbType.NVarChar, 30).Value = lot.LotNo;
            update.Parameters.Add("@good", SqlDbType.Int).Value = good;
            update.Parameters.Add("@defect", SqlDbType.Int).Value = defects;
            update.Parameters.Add("@status", SqlDbType.NVarChar, 20).Value = (object?)lotStatus ?? DBNull.Value;
            update.Parameters.Add("@running", SqlDbType.NVarChar, 20).Value = "進行中";
            if (update.ExecuteNonQuery() != 1) throw new InvalidOperationException("批號狀態已變更，請重新載入。");
        }
        if (good + defects > 0)
        {
            using var production = new SqlCommand(@"INSERT dbo.ProductionRecord(WorkOrderNo,MachineName,GoodQuantity,DefectQuantity,LotNo)
                VALUES(@order,@machine,@good,@defect,@lot)", connection, transaction);
            production.Parameters.Add("@order", SqlDbType.NVarChar, 30).Value = lot.WorkOrderNo;
            production.Parameters.Add("@machine", SqlDbType.NVarChar, 50).Value = machineName;
            production.Parameters.Add("@good", SqlDbType.Int).Value = good;
            production.Parameters.Add("@defect", SqlDbType.Int).Value = defects;
            production.Parameters.Add("@lot", SqlDbType.NVarChar, 30).Value = lot.LotNo;
            production.ExecuteNonQuery();
            foreach (var reason in reasons)
            {
                using var defect = new SqlCommand(@"UPDATE dbo.DefectRecord SET Quantity=Quantity+@quantity
                    WHERE LotNo=@lot AND ReasonCode=@reason;
                    IF @@ROWCOUNT=0
                        INSERT dbo.DefectRecord(LotNo,WorkOrderNo,MachineName,ReasonCode,Quantity)
                        VALUES(@lot,@order,@machine,@reason,@quantity)", connection, transaction);
                defect.Parameters.Add("@lot", SqlDbType.NVarChar, 30).Value = lot.LotNo;
                defect.Parameters.Add("@order", SqlDbType.NVarChar, 30).Value = lot.WorkOrderNo;
                defect.Parameters.Add("@machine", SqlDbType.NVarChar, 50).Value = machineName;
                defect.Parameters.Add("@reason", SqlDbType.NVarChar, 20).Value = reason.Key;
                defect.Parameters.Add("@quantity", SqlDbType.Int).Value = reason.Value;
                defect.ExecuteNonQuery();
            }
        }
        if (orderStatus is not null)
        {
            using var order = new SqlCommand(@"UPDATE dbo.WorkOrder SET Status=@status,EndedAt=SYSDATETIME()
                WHERE WorkOrderNo=@order AND Status=@running
                AND (@status=@ended OR COALESCE((SELECT SUM(GoodQuantity+DefectQuantity)
                    FROM dbo.ProductionRecord WHERE WorkOrderNo=@order),0)>=TargetQuantity)", connection, transaction);
            order.Parameters.Add("@order", SqlDbType.NVarChar, 30).Value = lot.WorkOrderNo;
            order.Parameters.Add("@status", SqlDbType.NVarChar, 20).Value = orderStatus;
            order.Parameters.Add("@running", SqlDbType.NVarChar, 20).Value = "生產中";
            order.Parameters.Add("@ended", SqlDbType.NVarChar, 20).Value = "已結束";
            if (order.ExecuteNonQuery() != 1) throw new InvalidOperationException("工單狀態或產量不符合結案條件。");
        }
        return nextPlanned.HasValue ? InsertLot(connection, transaction, lot.WorkOrderNo, lot.MachineId!, nextPlanned.Value) : null;
    }));
}
