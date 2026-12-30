using Microsoft.Data.SqlClient;
using System.Data;

namespace HMI_Dashboard;

public sealed record RouteStepInfo(int Seq, string StationCode);
public sealed record RoutingConfig(IReadOnlyDictionary<string, IReadOnlyList<RouteStepInfo>> Routes,
    IReadOnlyDictionary<string, string> MachineStations)
{
    public IReadOnlyDictionary<string, string> StationNames { get; init; } = new Dictionary<string, string>();
}
public sealed record RouteCursor(string LotNo, string WorkOrderNo, int Seq, string StationCode,
    string? MachineId, long? TrackId, int InQty, int GoodQty, int DefectQty)
{
    public int PlannedQty { get; init; }
    public int PriorGoodQty { get; init; }
    public DateTime QueuedAt { get; init; }
    public int Remaining => InQty - GoodQty - DefectQty;
}

public sealed partial class HmiRepository
{
    public RoutingConfig LoadRoutingConfig() => RunResult<RoutingConfig>(() =>
    {
        using var connection = DatabaseService.OpenConnection();
        var routes = new Dictionary<string, List<RouteStepInfo>>();
        using (var command = new SqlCommand("SELECT ProductCode,Seq,StationCode FROM dbo.RouteStep ORDER BY ProductCode,Seq", connection))
        using (var reader = command.ExecuteReader())
            while (reader.Read())
            {
                var code = reader.GetString(0);
                if (!routes.TryGetValue(code, out var steps)) routes[code] = steps = new();
                steps.Add(new(reader.GetInt32(1), reader.GetString(2)));
            }
        var machines = new Dictionary<string, string>();
        using (var command = new SqlCommand("SELECT MachineId,StationCode FROM dbo.Machine WHERE StationCode IS NOT NULL", connection))
        using (var reader = command.ExecuteReader())
            while (reader.Read()) machines[reader.GetString(0)] = reader.GetString(1);
        var stations = new Dictionary<string, string>();
        using (var command = new SqlCommand("SELECT StationCode,StationName FROM dbo.Station", connection))
        using (var reader = command.ExecuteReader())
            while (reader.Read()) stations[reader.GetString(0)] = reader.GetString(1);
        return new(routes.ToDictionary(p => p.Key, p => (IReadOnlyList<RouteStepInfo>)p.Value), machines) { StationNames = stations };
    });

    public bool SaveProductRoute(string product, IReadOnlyList<string> stations) => RunResult<bool>(() =>
        LotTransaction((connection, transaction) =>
    {
        using (var check = new SqlCommand(@"SELECT COUNT(*) FROM dbo.WorkOrder WITH (UPDLOCK,HOLDLOCK)
            WHERE ProductCode=@product AND Status=N'生產中'", connection, transaction))
        {
            check.Parameters.Add("@product", SqlDbType.NVarChar, 20).Value = product;
            if (Convert.ToInt32(check.ExecuteScalar()) > 0)
                throw new DatabaseOperationException("此產品有生產中的工單，無法修改製程路線。", new InvalidOperationException());
        }
        foreach (var station in stations.Distinct())
        {
            using var check = new SqlCommand("SELECT COUNT(*) FROM dbo.Station WITH (UPDLOCK,HOLDLOCK) WHERE StationCode=@station AND IsActive=1", connection, transaction);
            check.Parameters.Add("@station", SqlDbType.NVarChar, 20).Value = station;
            if (Convert.ToInt32(check.ExecuteScalar()) != 1)
                throw new DatabaseOperationException("路線包含不存在或已停用的站點。", new InvalidOperationException());
        }
        using (var clear = new SqlCommand("DELETE FROM dbo.RouteStep WHERE ProductCode=@product", connection, transaction))
        {
            clear.Parameters.Add("@product", SqlDbType.NVarChar, 20).Value = product;
            clear.ExecuteNonQuery();
        }
        for (var i = 0; i < stations.Count; i++)
        {
            using var insert = new SqlCommand("INSERT dbo.RouteStep(ProductCode,Seq,StationCode) VALUES(@product,@seq,@station)", connection, transaction);
            insert.Parameters.Add("@product", SqlDbType.NVarChar, 20).Value = product;
            insert.Parameters.Add("@seq", SqlDbType.Int).Value = i + 1;
            insert.Parameters.Add("@station", SqlDbType.NVarChar, 20).Value = stations[i];
            insert.ExecuteNonQuery();
        }
        return true;
    }));

    public bool HasRunningProductOrder(string product) => RunResult<bool>(() =>
    {
        using var connection = DatabaseService.OpenConnection();
        using var cmd = new SqlCommand("SELECT COUNT(*) FROM dbo.WorkOrder WHERE ProductCode=@product AND Status=N'生產中'", connection);
        cmd.Parameters.Add("@product", SqlDbType.NVarChar, 20).Value = product;
        return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
    });

    private static RouteStepInfo? NextRouteStep(SqlConnection connection, SqlTransaction transaction, string order, int after)
    {
        using var cmd = new SqlCommand(@"SELECT TOP(1) r.Seq,r.StationCode FROM dbo.RouteStep r
            JOIN dbo.WorkOrder w ON w.ProductCode=r.ProductCode WHERE w.WorkOrderNo=@order AND r.Seq>@after ORDER BY r.Seq", connection, transaction);
        cmd.Parameters.Add("@order", SqlDbType.NVarChar, 30).Value = order;
        cmd.Parameters.Add("@after", SqlDbType.Int).Value = after;
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? new(reader.GetInt32(0), reader.GetString(1)) : null;
    }

    private static bool MachineAtStation(SqlConnection connection, SqlTransaction transaction, string machine, string station)
    {
        using var cmd = new SqlCommand(@"SELECT COUNT(*) FROM dbo.Machine m WITH (UPDLOCK,HOLDLOCK)
            JOIN dbo.Station s ON s.StationCode=m.StationCode
            WHERE m.MachineId=@machine AND m.StationCode=@station AND m.IsActive=1 AND s.IsActive=1", connection, transaction);
        cmd.Parameters.Add("@machine", SqlDbType.NVarChar, 20).Value = machine;
        cmd.Parameters.Add("@station", SqlDbType.NVarChar, 20).Value = station;
        return Convert.ToInt32(cmd.ExecuteScalar()) == 1;
    }

    private static RouteCursor TrackIn(SqlConnection connection, SqlTransaction transaction, string lot,
        string order, RouteStepInfo step, string machine, int quantity)
    {
        using var cmd = new SqlCommand(@"INSERT dbo.TrackRecord(LotNo,WorkOrderNo,Seq,StationCode,MachineId,TrackInAt,InQty)
            OUTPUT INSERTED.Id VALUES(@lot,@order,@seq,@station,@machine,SYSDATETIME(),@qty)", connection, transaction);
        cmd.Parameters.Add("@lot", SqlDbType.NVarChar, 30).Value = lot;
        cmd.Parameters.Add("@order", SqlDbType.NVarChar, 30).Value = order;
        cmd.Parameters.Add("@seq", SqlDbType.Int).Value = step.Seq;
        cmd.Parameters.Add("@station", SqlDbType.NVarChar, 20).Value = step.StationCode;
        cmd.Parameters.Add("@machine", SqlDbType.NVarChar, 20).Value = machine;
        cmd.Parameters.Add("@qty", SqlDbType.Int).Value = quantity;
        var id = Convert.ToInt64(cmd.ExecuteScalar());
        using var update = new SqlCommand(@"UPDATE dbo.Lot SET CurrentSeq=@seq,CurrentStationCode=@station,
            StationState=N'加工中',MachineId=@machine WHERE LotNo=@lot", connection, transaction);
        update.Parameters.Add("@seq", SqlDbType.Int).Value = step.Seq;
        update.Parameters.Add("@station", SqlDbType.NVarChar, 20).Value = step.StationCode;
        update.Parameters.Add("@machine", SqlDbType.NVarChar, 20).Value = machine;
        update.Parameters.Add("@lot", SqlDbType.NVarChar, 30).Value = lot;
        update.ExecuteNonQuery();
        return new(lot, order, step.Seq, step.StationCode, machine, id, quantity, 0, 0);
    }

    public bool HasRoute(WorkOrderRow order) => order.ProductCode is not null
        && LoadRoutingConfig().Routes.ContainsKey(order.ProductCode);

    public IReadOnlyList<RouteCursor> StartRoutedOrder(string order, int lotSize) => RunResult<IReadOnlyList<RouteCursor>>(() =>
        LotTransaction<IReadOnlyList<RouteCursor>>((connection, transaction) =>
    {
        var first = NextRouteStep(connection, transaction, order, 0)
            ?? throw new InvalidOperationException("此產品沒有製程路線。");
        using (var missing = new SqlCommand(@"SELECT TOP(1) s.StationName FROM dbo.RouteStep r
            JOIN dbo.WorkOrder w ON w.ProductCode=r.ProductCode JOIN dbo.Station s ON s.StationCode=r.StationCode
            WHERE w.WorkOrderNo=@order AND (s.IsActive=0 OR NOT EXISTS
              (SELECT 1 FROM dbo.Machine m WITH (UPDLOCK,HOLDLOCK) WHERE m.StationCode=s.StationCode AND m.IsActive=1))
            ORDER BY r.Seq", connection, transaction))
        {
            missing.Parameters.Add("@order", SqlDbType.NVarChar, 30).Value = order;
            if (missing.ExecuteScalar() is string station)
                throw new DatabaseOperationException($"站點 {station} 沒有可用機台", new InvalidOperationException("站點無啟用機台。"));
        }
        using var start = new SqlCommand(@"UPDATE dbo.WorkOrder SET Status=N'生產中',MachineId=NULL,
            StartedAt=SYSDATETIME(),EndedAt=NULL OUTPUT INSERTED.TargetQuantity
            WHERE WorkOrderNo=@order AND Status=N'待開始'", connection, transaction);
        start.Parameters.Add("@order", SqlDbType.NVarChar, 30).Value = order;
        if (start.ExecuteScalar() is not int target) throw new InvalidOperationException("工單狀態已變更。");
        return CreateWaitingLots(connection, transaction, order, first, target, lotSize);
    }));

    private static List<RouteCursor> CreateWaitingLots(SqlConnection connection, SqlTransaction transaction,
        string order, RouteStepInfo first, int quantity, int lotSize)
    {
        if (lotSize <= 0) throw new ArgumentOutOfRangeException(nameof(lotSize));
        var result = new List<RouteCursor>();
        while (quantity > 0)
        {
            var qty = Math.Min(quantity, lotSize);
            var lot = InsertLot(connection, transaction, order, null, qty);
            using var update = new SqlCommand(@"UPDATE dbo.Lot SET CurrentSeq=@seq,CurrentStationCode=@station,
                StationState=N'待進站' WHERE LotNo=@lot", connection, transaction);
            update.Parameters.Add("@seq", SqlDbType.Int).Value = first.Seq;
            update.Parameters.Add("@station", SqlDbType.NVarChar, 20).Value = first.StationCode;
            update.Parameters.Add("@lot", SqlDbType.NVarChar, 30).Value = lot.LotNo;
            update.ExecuteNonQuery();
            result.Add(new(lot.LotNo, order, first.Seq, first.StationCode, null, null, qty, 0, 0)
                { PlannedQty = qty, QueuedAt = DateTime.Now });
            quantity -= qty;
        }
        return result;
    }

    public IReadOnlyList<RouteCursor> LoadRouteCursors() => RunResult<IReadOnlyList<RouteCursor>>(() =>
    {
        using var connection = DatabaseService.OpenConnection();
        using var cmd = new SqlCommand(@"SELECT l.LotNo,l.WorkOrderNo,l.CurrentSeq,l.CurrentStationCode,t.MachineId,t.Id,
            COALESCE(t.InQty,CASE WHEN prevSeq.Seq IS NULL THEN l.PlannedQuantity ELSE prev.GoodQty END
                -COALESCE(done.Processed,0)),COALESCE(t.GoodQty,0),COALESCE(t.DefectQty,0),l.PlannedQuantity,
            COALESCE(lastTrack.TrackOutAt,l.StartedAt),COALESCE(prior.GoodQty,0)
            FROM dbo.Lot l JOIN dbo.WorkOrder w ON w.WorkOrderNo=l.WorkOrderNo
            LEFT JOIN dbo.TrackRecord t ON t.LotNo=l.LotNo AND t.TrackOutAt IS NULL
            OUTER APPLY (SELECT TOP(1) Seq FROM dbo.TrackRecord WHERE LotNo=l.LotNo AND Seq<l.CurrentSeq ORDER BY Seq DESC) prevSeq
            OUTER APPLY (SELECT SUM(GoodQty) AS GoodQty FROM dbo.TrackRecord
                WHERE LotNo=l.LotNo AND Seq=prevSeq.Seq) prev
            OUTER APPLY (SELECT SUM(GoodQty+DefectQty) AS Processed FROM dbo.TrackRecord
                WHERE LotNo=l.LotNo AND Seq=l.CurrentSeq AND TrackOutAt IS NOT NULL) done
            OUTER APPLY (SELECT TOP(1) TrackOutAt FROM dbo.TrackRecord WHERE LotNo=l.LotNo
                AND TrackOutAt IS NOT NULL ORDER BY Id DESC) lastTrack
            OUTER APPLY (SELECT SUM(GoodQty) AS GoodQty FROM dbo.TrackRecord
                WHERE LotNo=l.LotNo AND Seq=l.CurrentSeq AND TrackOutAt IS NOT NULL) prior
            WHERE w.Status=N'生產中' AND l.Status=N'進行中' AND l.CurrentSeq IS NOT NULL
            ORDER BY COALESCE(lastTrack.TrackOutAt,l.StartedAt),l.LotNo", connection);
        using var reader = cmd.ExecuteReader();
        var rows = new List<RouteCursor>();
        while (reader.Read()) rows.Add(new(reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetInt64(5),
            reader.GetInt32(6), reader.GetInt32(7), reader.GetInt32(8))
            { PlannedQty = reader.GetInt32(9), QueuedAt = reader.GetDateTime(10), PriorGoodQty = reader.GetInt32(11) });
        return rows;
    });

    public RouteCursor? TryTrackIn(RouteCursor cursor, string machine) => RunResult<RouteCursor?>(() =>
        LotTransaction<RouteCursor?>((connection, transaction) =>
    {
        using (var check = new SqlCommand(@"SELECT COUNT(*) FROM dbo.Lot l WITH (UPDLOCK,HOLDLOCK)
            JOIN dbo.WorkOrder w ON w.WorkOrderNo=l.WorkOrderNo
            WHERE l.LotNo=@lot AND l.IsHold=0 AND l.Status=N'進行中' AND w.Status=N'生產中'
              AND l.StationState=N'待進站' AND l.CurrentSeq=@seq AND l.CurrentStationCode=@station", connection, transaction))
        {
            check.Parameters.Add("@lot", SqlDbType.NVarChar, 30).Value = cursor.LotNo;
            check.Parameters.Add("@seq", SqlDbType.Int).Value = cursor.Seq;
            check.Parameters.Add("@station", SqlDbType.NVarChar, 20).Value = cursor.StationCode;
            if (Convert.ToInt32(check.ExecuteScalar()) != 1) return null;
        }
        using (var fifo = new SqlCommand(@"SELECT TOP(1) l.LotNo FROM dbo.Lot l WITH (UPDLOCK,HOLDLOCK)
            JOIN dbo.WorkOrder w ON w.WorkOrderNo=l.WorkOrderNo
            OUTER APPLY (SELECT TOP(1) TrackOutAt FROM dbo.TrackRecord WHERE LotNo=l.LotNo
                AND TrackOutAt IS NOT NULL ORDER BY Id DESC) lastTrack
            WHERE l.CurrentStationCode=@station AND l.StationState=N'待進站' AND l.IsHold=0
              AND l.Status=N'進行中' AND w.Status=N'生產中'
            ORDER BY COALESCE(lastTrack.TrackOutAt,l.StartedAt),l.LotNo", connection, transaction))
        {
            fifo.Parameters.Add("@station", SqlDbType.NVarChar, 20).Value = cursor.StationCode;
            if (!string.Equals(fifo.ExecuteScalar() as string, cursor.LotNo, StringComparison.Ordinal)) return null;
        }
        if (!MachineAtStation(connection, transaction, machine, cursor.StationCode) ||
            IsMachineAssigned(connection, transaction, cursor.WorkOrderNo, machine) ||
            HasOpenDowntime(connection, transaction, machine) || HasOpenTrack(connection, transaction, machine)) return null;
        var next = TrackIn(connection, transaction, cursor.LotNo, cursor.WorkOrderNo,
            new(cursor.Seq, cursor.StationCode), machine, cursor.InQty);
        return next with { PlannedQty = cursor.PlannedQty, QueuedAt = cursor.QueuedAt, PriorGoodQty = cursor.PriorGoodQty };
    }));

    public HashSet<string> LoadDispatchableLots() => RunResult<HashSet<string>>(() =>
    {
        using var connection = DatabaseService.OpenConnection();
        using var cmd = new SqlCommand(@"SELECT l.LotNo FROM dbo.Lot l JOIN dbo.WorkOrder w ON w.WorkOrderNo=l.WorkOrderNo
            WHERE l.Status=N'進行中' AND l.StationState=N'待進站' AND l.IsHold=0 AND w.Status=N'生產中'", connection);
        using var reader = cmd.ExecuteReader();
        var lots = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read()) lots.Add(reader.GetString(0));
        return lots;
    });

    private static bool HasOpenTrack(SqlConnection connection, SqlTransaction transaction, string machine)
    {
        using var cmd = new SqlCommand("SELECT COUNT(*) FROM dbo.TrackRecord WITH (UPDLOCK,HOLDLOCK) WHERE MachineId=@machine AND TrackOutAt IS NULL", connection, transaction);
        cmd.Parameters.Add("@machine", SqlDbType.NVarChar, 20).Value = machine;
        return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
    }

    public RouteCursor? SaveRouteProgress(RouteCursor cursor, string machineName, int good,
        IReadOnlyDictionary<string, int> reasons, bool finishStep) => RunResult<RouteCursor?>(() =>
        LotTransaction<RouteCursor?>((connection, transaction) =>
    {
        var defects = reasons.Values.Sum();
        var next = NextRouteStep(connection, transaction, cursor.WorkOrderNo, cursor.Seq);
        using (var track = new SqlCommand(@"UPDATE dbo.TrackRecord SET GoodQty=GoodQty+@good,DefectQty=DefectQty+@defect,
            TrackOutAt=CASE WHEN @finish=1 THEN SYSDATETIME() ELSE NULL END
            WHERE Id=@id AND TrackOutAt IS NULL AND GoodQty+DefectQty+@good+@defect<=InQty
              AND (@finish=0 OR GoodQty+DefectQty+@good+@defect=InQty)", connection, transaction))
        {
            track.Parameters.Add("@id", SqlDbType.BigInt).Value = cursor.TrackId ?? throw new InvalidOperationException("缺少進站紀錄。");
            track.Parameters.Add("@good", SqlDbType.Int).Value = good;
            track.Parameters.Add("@defect", SqlDbType.Int).Value = defects;
            track.Parameters.Add("@finish", SqlDbType.Bit).Value = finishStep;
            if (track.ExecuteNonQuery() != 1) throw new InvalidOperationException("進站數量或狀態已變更。");
        }
        using (var lot = new SqlCommand("UPDATE dbo.Lot SET DefectQuantity=DefectQuantity+@defect WHERE LotNo=@lot AND Status=N'進行中'", connection, transaction))
        {
            lot.Parameters.Add("@defect", SqlDbType.Int).Value = defects;
            lot.Parameters.Add("@lot", SqlDbType.NVarChar, 30).Value = cursor.LotNo;
            if (lot.ExecuteNonQuery() != 1) throw new InvalidOperationException("批號狀態已變更。");
        }
        if (good + defects > 0)
        {
            using var production = new SqlCommand(@"INSERT dbo.ProductionRecord(WorkOrderNo,MachineName,GoodQuantity,DefectQuantity,LotNo,StationCode)
                VALUES(@order,@machine,@good,@defect,@lot,@station)", connection, transaction);
            production.Parameters.Add("@order", SqlDbType.NVarChar, 30).Value = cursor.WorkOrderNo;
            production.Parameters.Add("@machine", SqlDbType.NVarChar, 50).Value = machineName;
            production.Parameters.Add("@good", SqlDbType.Int).Value = good;
            production.Parameters.Add("@defect", SqlDbType.Int).Value = defects;
            production.Parameters.Add("@lot", SqlDbType.NVarChar, 30).Value = cursor.LotNo;
            production.Parameters.Add("@station", SqlDbType.NVarChar, 20).Value = cursor.StationCode;
            production.ExecuteNonQuery();
            foreach (var reason in reasons)
            {
                using var defect = new SqlCommand(@"UPDATE dbo.DefectRecord SET Quantity=Quantity+@qty
                    WHERE LotNo=@lot AND ReasonCode=@reason AND StationCode=@station;
                    IF @@ROWCOUNT=0 INSERT dbo.DefectRecord(LotNo,WorkOrderNo,MachineName,ReasonCode,Quantity,StationCode)
                    VALUES(@lot,@order,@machine,@reason,@qty,@station)", connection, transaction);
                defect.Parameters.Add("@lot", SqlDbType.NVarChar, 30).Value = cursor.LotNo;
                defect.Parameters.Add("@order", SqlDbType.NVarChar, 30).Value = cursor.WorkOrderNo;
                defect.Parameters.Add("@machine", SqlDbType.NVarChar, 50).Value = machineName;
                defect.Parameters.Add("@reason", SqlDbType.NVarChar, 20).Value = reason.Key;
                defect.Parameters.Add("@qty", SqlDbType.Int).Value = reason.Value;
                defect.Parameters.Add("@station", SqlDbType.NVarChar, 20).Value = cursor.StationCode;
                defect.ExecuteNonQuery();
            }
        }
        if (!finishStep) return cursor;
        using var sum = new SqlCommand("SELECT COALESCE(SUM(GoodQty),0) FROM dbo.TrackRecord WHERE LotNo=@lot AND Seq=@seq", connection, transaction);
        sum.Parameters.Add("@lot", SqlDbType.NVarChar, 30).Value = cursor.LotNo;
        sum.Parameters.Add("@seq", SqlDbType.Int).Value = cursor.Seq;
        var passed = Convert.ToInt32(sum.ExecuteScalar());
        if (next is not null && passed > 0)
        {
            using var advance = new SqlCommand(@"UPDATE dbo.Lot SET CurrentSeq=@seq,CurrentStationCode=@station,
                StationState=N'待進站',MachineId=NULL WHERE LotNo=@lot", connection, transaction);
            advance.Parameters.Add("@seq", SqlDbType.Int).Value = next.Seq;
            advance.Parameters.Add("@station", SqlDbType.NVarChar, 20).Value = next.StationCode;
            advance.Parameters.Add("@lot", SqlDbType.NVarChar, 30).Value = cursor.LotNo;
            advance.ExecuteNonQuery();
            return new RouteCursor(cursor.LotNo, cursor.WorkOrderNo, next.Seq, next.StationCode, null, null, passed, 0, 0)
                { PlannedQty = cursor.PlannedQty, QueuedAt = DateTime.Now };
        }
        using (var complete = new SqlCommand(@"UPDATE dbo.Lot SET Status=N'已完成',StationState=N'已完成',
            GoodQuantity=@good,EndedAt=SYSDATETIME() WHERE LotNo=@lot", connection, transaction))
        {
            complete.Parameters.Add("@lot", SqlDbType.NVarChar, 30).Value = cursor.LotNo;
            complete.Parameters.Add("@good", SqlDbType.Int).Value = next is null ? passed : 0;
            complete.ExecuteNonQuery();
        }
        using var end = new SqlCommand(@"UPDATE dbo.WorkOrder SET Status=N'已完成',EndedAt=SYSDATETIME()
            WHERE WorkOrderNo=@order AND Status=N'生產中' AND NOT EXISTS
            (SELECT 1 FROM dbo.Lot WHERE WorkOrderNo=@order AND Status=N'進行中' AND CurrentSeq IS NOT NULL)", connection, transaction);
        end.Parameters.Add("@order", SqlDbType.NVarChar, 30).Value = cursor.WorkOrderNo;
        end.ExecuteNonQuery();
        return null;
    }));

    public void InterruptTrack(RouteCursor cursor) => RunCommand(() => LotTransaction<bool>((connection, transaction) =>
    {
        using var cmd = new SqlCommand(@"UPDATE dbo.TrackRecord SET Interrupted=1,TrackOutAt=SYSDATETIME()
            WHERE Id=@id AND TrackOutAt IS NULL;
            IF @@ROWCOUNT=1 UPDATE dbo.Lot SET StationState=N'待進站',MachineId=NULL WHERE LotNo=@lot AND StationState=N'加工中';", connection, transaction);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = cursor.TrackId ?? throw new InvalidOperationException("缺少進站紀錄。");
        cmd.Parameters.Add("@lot", SqlDbType.NVarChar, 30).Value = cursor.LotNo;
        cmd.ExecuteNonQuery();
        return true;
    }));

    public bool CanRecoverTrack(RouteCursor cursor) => RunResult<bool>(() =>
        LotTransaction<bool>((connection, transaction) => cursor.MachineId is not null &&
            MachineAtStation(connection, transaction, cursor.MachineId, cursor.StationCode) &&
            !HasOpenDowntime(connection, transaction, cursor.MachineId) &&
            !IsMachineAssigned(connection, transaction, cursor.WorkOrderNo, cursor.MachineId)));

    public IReadOnlyList<RouteCursor> RecoverRoutes() => RunResult<IReadOnlyList<RouteCursor>>(() =>
    {
        // Orders started by the earlier sequential dispatcher may not have all lots yet.
        LotTransaction<bool>((connection, transaction) =>
        {
            var missing = new List<(string Order, int Quantity)>();
            using (var cmd = new SqlCommand(@"SELECT w.WorkOrderNo,w.TargetQuantity-SUM(l.PlannedQuantity)
                FROM dbo.WorkOrder w JOIN dbo.Lot l ON l.WorkOrderNo=w.WorkOrderNo AND l.CurrentSeq IS NOT NULL
                WHERE w.Status=N'生產中' GROUP BY w.WorkOrderNo,w.TargetQuantity
                HAVING SUM(l.PlannedQuantity)<w.TargetQuantity", connection, transaction))
            using (var reader = cmd.ExecuteReader())
                while (reader.Read()) missing.Add((reader.GetString(0), reader.GetInt32(1)));
            foreach (var item in missing)
                CreateWaitingLots(connection, transaction, item.Order,
                    NextRouteStep(connection, transaction, item.Order, 0) ?? throw new InvalidOperationException("找不到首站。"),
                    item.Quantity, ProductionSimulationService.LotSize);
            using var clear = new SqlCommand(@"UPDATE w SET MachineId=NULL FROM dbo.WorkOrder w
                WHERE w.Status=N'生產中' AND EXISTS (SELECT 1 FROM dbo.Lot l WHERE l.WorkOrderNo=w.WorkOrderNo AND l.CurrentSeq IS NOT NULL)", connection, transaction);
            clear.ExecuteNonQuery();
            return true;
        });
        foreach (var cursor in LoadRouteCursors().Where(c => c.TrackId.HasValue))
        {
            if (cursor.Remaining == 0) SaveRouteProgress(cursor, "", 0, new Dictionary<string, int>(), true);
            else if (!CanRecoverTrack(cursor)) InterruptTrack(cursor);
        }
        return LoadRouteCursors();
    });

    public DataTable QueryWip(bool includeFinished) => RunResult<DataTable>(() =>
    {
        using var connection = DatabaseService.OpenConnection();
        using var cmd = new SqlCommand(@"SELECT l.LotNo,l.WorkOrderNo,l.CurrentSeq,s.StationName,l.StationState,
            l.IsHold,l.HoldReason,l.GoodQuantity,l.DefectQuantity,
            CASE WHEN l.Status<>N'進行中' THEN 0 WHEN l.StationState=N'加工中' THEN t.InQty-t.GoodQty-t.DefectQty
                ELSE COALESCE(t.GoodQty,l.PlannedQuantity) END AS WipQty FROM dbo.Lot l
            LEFT JOIN dbo.Station s ON s.StationCode=l.CurrentStationCode
            OUTER APPLY (SELECT TOP(1) InQty,GoodQty,DefectQty FROM dbo.TrackRecord WHERE LotNo=l.LotNo ORDER BY Seq DESC,Id DESC) t
            WHERE l.CurrentSeq IS NOT NULL AND (@finished=1 OR l.Status=N'進行中') ORDER BY l.StartedAt DESC,l.LotNo", connection);
        cmd.Parameters.Add("@finished", SqlDbType.Bit).Value = includeFinished;
        return ReadTable(cmd);
    });

    public (DataTable Stations, DataTable Lots) QueryWipDashboard(string? station) => RunResult(() =>
    {
        using var connection = DatabaseService.OpenConnection();
        const string rows = @"WITH wip AS (
            SELECT l.LotNo,l.WorkOrderNo,COALESCE(p.ProductName,w.Product) Product,l.CurrentStationCode StationCode,
              s.StationName,l.StationState,l.IsHold,l.HoldReason,
              CASE WHEN l.IsHold=1 THEN N'Hold' ELSE l.StationState END DisplayState,
              COALESCE(prev.GoodQty,l.PlannedQuantity)-COALESCE(scrap.Defects,0) WipQty,
              t.TrackInAt,CASE WHEN t.Id IS NULL THEN COALESCE(lastTrack.TrackOutAt,l.StartedAt) END QueueAt,
              CASE WHEN t.Id IS NULL THEN DATEDIFF_BIG(second,COALESCE(lastTrack.TrackOutAt,l.StartedAt),SYSDATETIME()) ELSE 0 END WaitSeconds
            FROM dbo.Lot l JOIN dbo.WorkOrder w ON w.WorkOrderNo=l.WorkOrderNo
            LEFT JOIN dbo.Product p ON p.ProductCode=w.ProductCode LEFT JOIN dbo.Station s ON s.StationCode=l.CurrentStationCode
            LEFT JOIN dbo.TrackRecord t ON t.LotNo=l.LotNo AND t.TrackOutAt IS NULL
            OUTER APPLY (SELECT MAX(Seq) Seq FROM dbo.TrackRecord WHERE LotNo=l.LotNo AND Seq<l.CurrentSeq) priorSeq
            OUTER APPLY (SELECT SUM(GoodQty) GoodQty FROM dbo.TrackRecord WHERE LotNo=l.LotNo AND Seq=priorSeq.Seq) prev
            OUTER APPLY (SELECT SUM(DefectQty) Defects FROM dbo.TrackRecord WHERE LotNo=l.LotNo AND Seq=l.CurrentSeq) scrap
            OUTER APPLY (SELECT TOP(1) TrackOutAt FROM dbo.TrackRecord WHERE LotNo=l.LotNo AND TrackOutAt IS NOT NULL ORDER BY Id DESC) lastTrack
            WHERE l.CurrentSeq IS NOT NULL AND l.Status=N'進行中' AND w.Status=N'生產中') ";
        using var summary = new SqlCommand(rows + @"SELECT s.StationCode,s.StationName,
            (SELECT COUNT(*) FROM dbo.Machine m WHERE m.StationCode=s.StationCode AND m.IsActive=1) MachineCount,
            (SELECT COUNT(DISTINCT t.MachineId) FROM dbo.TrackRecord t JOIN dbo.Machine m ON m.MachineId=t.MachineId
             WHERE t.StationCode=s.StationCode AND t.TrackOutAt IS NULL AND m.IsActive=1 AND NOT EXISTS
             (SELECT 1 FROM dbo.DowntimeRecord d WHERE d.MachineId=t.MachineId AND d.EndedAt IS NULL)) RunningCount,
            SUM(CASE WHEN w.StationState=N'待進站' THEN 1 ELSE 0 END) WaitingCount,
            SUM(CASE WHEN w.StationState=N'加工中' THEN 1 ELSE 0 END) ProcessingCount, SUM(CASE WHEN w.IsHold=1 THEN 1 ELSE 0 END) HoldCount,COALESCE(SUM(w.WipQty),0) WipQty
            FROM dbo.Station s LEFT JOIN wip w ON w.StationCode=s.StationCode WHERE s.IsActive=1 OR w.LotNo IS NOT NULL
            GROUP BY s.StationCode,s.StationName,s.SortOrder ORDER BY s.SortOrder,s.StationCode", connection);
        var stations = ReadTable(summary);
        using var lots = new SqlCommand(rows + @"SELECT * FROM wip WHERE @station IS NULL OR StationCode=@station
            ORDER BY CASE WHEN QueueAt IS NULL THEN 1 ELSE 0 END,QueueAt,LotNo", connection);
        lots.Parameters.Add("@station", SqlDbType.NVarChar, 20).Value = (object?)station ?? DBNull.Value;
        return (stations, ReadTable(lots));
    });

    public bool SetLotHold(string lot, bool hold, string? reason) => RunResult<bool>(() =>
    {
        if (hold && (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 100))
            throw new DatabaseOperationException("Hold 原因必填，最多 100 字。", new ArgumentException(nameof(reason)));
        using var connection = DatabaseService.OpenConnection();
        using var cmd = new SqlCommand(@"UPDATE dbo.Lot SET IsHold=@hold,HoldReason=@reason
            WHERE LotNo=@lot AND CurrentSeq IS NOT NULL AND Status=N'進行中'", connection);
        cmd.Parameters.Add("@hold", SqlDbType.Bit).Value = hold;
        cmd.Parameters.Add("@reason", SqlDbType.NVarChar, 100).Value = hold && reason is not null ? reason.Trim() : DBNull.Value;
        cmd.Parameters.Add("@lot", SqlDbType.NVarChar, 30).Value = lot;
        return cmd.ExecuteNonQuery() == 1;
    });

    public DataTable QueryTrackHistory(string lot) => RunResult<DataTable>(() =>
    {
        using var connection = DatabaseService.OpenConnection();
        using var cmd = new SqlCommand(@"SELECT t.Seq,s.StationName,m.MachineName,t.TrackInAt,t.TrackOutAt,
            t.InQty,t.GoodQty,t.DefectQty FROM dbo.TrackRecord t JOIN dbo.Station s ON s.StationCode=t.StationCode
            JOIN dbo.Machine m ON m.MachineId=t.MachineId WHERE t.LotNo=@lot ORDER BY t.Seq,t.Id", connection);
        cmd.Parameters.Add("@lot", SqlDbType.NVarChar, 30).Value = lot;
        return ReadTable(cmd);
    });

    public void EndRoutedOrder(string order) => RunCommand(() => LotTransaction<bool>((connection, transaction) =>
    {
        using var cmd = new SqlCommand(@"UPDATE dbo.TrackRecord SET TrackOutAt=SYSDATETIME(),Interrupted=1
            WHERE WorkOrderNo=@order AND TrackOutAt IS NULL;
            UPDATE dbo.Lot SET Status=N'已中止',StationState=N'已完成',EndedAt=SYSDATETIME()
            WHERE WorkOrderNo=@order AND Status=N'進行中' AND CurrentSeq IS NOT NULL;
            UPDATE dbo.WorkOrder SET Status=N'已結束',EndedAt=SYSDATETIME()
            WHERE WorkOrderNo=@order AND Status=N'生產中';", connection, transaction);
        cmd.Parameters.Add("@order", SqlDbType.NVarChar, 30).Value = order;
        cmd.ExecuteNonQuery();
        return true;
    }));
}
