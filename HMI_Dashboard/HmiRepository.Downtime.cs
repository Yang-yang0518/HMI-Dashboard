using Microsoft.Data.SqlClient;
using System.Data;

namespace HMI_Dashboard;

public sealed record DowntimeInfo(long Id, string MachineId, string? WorkOrderNo, string ReasonCode,
    string ReasonName, string Category, DateTime StartedAt, string Source, string? Note);

public sealed partial class HmiRepository
{
    private static bool HasOpenDowntime(SqlConnection connection, SqlTransaction transaction, string machineId)
    {
        using var command = new SqlCommand(@"SELECT COUNT(*) FROM dbo.DowntimeRecord WITH (UPDLOCK,HOLDLOCK)
            WHERE MachineId=@machine AND EndedAt IS NULL", connection, transaction);
        command.Parameters.Add("@machine", SqlDbType.NVarChar, 20).Value = machineId;
        return Convert.ToInt32(command.ExecuteScalar()) > 0;
    }

    public IReadOnlyList<DowntimeInfo> LoadOpenDowntimes() => RunResult<IReadOnlyList<DowntimeInfo>>(() =>
    {
        using var connection = DatabaseService.OpenConnection();
        using var command = new SqlCommand(@"SELECT d.Id,d.MachineId,d.WorkOrderNo,d.ReasonCode,r.ReasonName,
            r.Category,d.StartedAt,d.Source,d.Note FROM dbo.DowntimeRecord d
            JOIN dbo.DowntimeReason r ON r.ReasonCode=d.ReasonCode WHERE d.EndedAt IS NULL", connection);
        using var reader = command.ExecuteReader();
        var rows = new List<DowntimeInfo>();
        while (reader.Read()) rows.Add(new DowntimeInfo(reader.GetInt64(0), reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetString(3), reader.GetString(4),
            reader.GetString(5), reader.GetDateTime(6), reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetString(8)));
        return rows;
    });

    public DowntimeInfo StartDowntime(string machine, string? order, string reason, string source, string? note) =>
        RunResult<DowntimeInfo>(() => LotTransaction((connection, transaction) =>
    {
        using (var machineLock = new SqlCommand("SELECT IsActive FROM dbo.Machine WITH (UPDLOCK,HOLDLOCK) WHERE MachineId=@machine", connection, transaction))
        {
            machineLock.Parameters.Add("@machine", SqlDbType.NVarChar, 20).Value = machine;
            if (machineLock.ExecuteScalar() is not true) throw new InvalidOperationException("機台不存在或已停用。");
        }
        if (HasOpenDowntime(connection, transaction, machine)) throw new InvalidOperationException("此機台已有停機紀錄。");
        using var command = new SqlCommand(@"INSERT dbo.DowntimeRecord(MachineId,WorkOrderNo,ReasonCode,StartedAt,Source,Note)
            OUTPUT INSERTED.Id SELECT @machine,@order,ReasonCode,@start,@source,@note
            FROM dbo.DowntimeReason WHERE ReasonCode=@reason AND (IsActive=1 OR @source=@automatic)", connection, transaction);
        var now = DateTime.Now;
        command.Parameters.Add("@machine", SqlDbType.NVarChar, 20).Value = machine;
        command.Parameters.Add("@order", SqlDbType.NVarChar, 30).Value = (object?)order ?? DBNull.Value;
        command.Parameters.Add("@reason", SqlDbType.NVarChar, 20).Value = reason;
        command.Parameters.Add("@start", SqlDbType.DateTime2).Value = now;
        command.Parameters.Add("@source", SqlDbType.NVarChar, 20).Value = source;
        command.Parameters.Add("@automatic", SqlDbType.NVarChar, 20).Value = "系統自動";
        command.Parameters.Add("@note", SqlDbType.NVarChar, 200).Value = (object?)note ?? DBNull.Value;
        var id = command.ExecuteScalar() as long? ?? throw new InvalidOperationException("停機原因不存在或已停用。");
        using var lookup = new SqlCommand("SELECT ReasonName,Category FROM dbo.DowntimeReason WHERE ReasonCode=@reason", connection, transaction);
        lookup.Parameters.Add("@reason", SqlDbType.NVarChar, 20).Value = reason;
        using var reader = lookup.ExecuteReader();
        if (!reader.Read()) throw new InvalidOperationException("找不到停機原因。");
        return new DowntimeInfo(id, machine, order, reason, reader.GetString(0), reader.GetString(1), now, source, note);
    }));

    public void EndDowntime(long id) => RunCommand(() =>
    {
        using var connection = DatabaseService.OpenConnection();
        using var command = new SqlCommand(@"UPDATE dbo.DowntimeRecord SET EndedAt=@end,
            DurationSeconds=CASE WHEN @end>StartedAt THEN CONVERT(int, DATEDIFF_BIG(millisecond,StartedAt,@end)/1000) ELSE 0 END
            WHERE Id=@id AND EndedAt IS NULL", connection);
        command.Parameters.Add("@end", SqlDbType.DateTime2).Value = DateTime.Now;
        command.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("停機紀錄已結束，請重新整理。");
    });
}
