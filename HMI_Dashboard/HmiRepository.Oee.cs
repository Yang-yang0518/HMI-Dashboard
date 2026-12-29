using Microsoft.Data.SqlClient;
using System.Data;

namespace HMI_Dashboard;

public sealed record OeeMetric(string MachineId, string MachineName, double PlannedSeconds, double RunSeconds,
    double PlannedStopSeconds, double UnplannedStopSeconds, long Good, long Defect)
{
    public double Availability => PlannedSeconds <= 0 ? 0 : Math.Clamp(RunSeconds / PlannedSeconds, 0, 1);
    public double Performance => RunSeconds <= 0 ? 0 : Math.Clamp((Good + Defect) / (RunSeconds * ProductionSimulationService.NominalUnitsPerSecond), 0, 1);
    public double Quality => Good + Defect == 0 ? 0 : Good / (double)(Good + Defect);
    public double Oee => Availability * Performance * Quality;
    public string PlannedTime => OeeTime.Format(PlannedSeconds);
    public string RunTime => OeeTime.Format(RunSeconds);
    public string PlannedStopTime => OeeTime.Format(PlannedStopSeconds);
    public string UnplannedStopTime => OeeTime.Format(UnplannedStopSeconds);
}

public static class OeeTime
{
    public static string Format(double seconds)
    {
        var span = TimeSpan.FromSeconds(Math.Max(0, Math.Floor(seconds)));
        return $"{(long)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}";
    }
}

public sealed record DowntimeDetail(string MachineName, string? WorkOrderNo, string ReasonName, string Category,
    DateTime StartedAt, DateTime? EndedAt, double Seconds, string Source, string? Note, string ReasonCode)
{
    public string Duration => OeeTime.Format(Seconds);
}
public sealed record DowntimeSummary(string ReasonCode, string ReasonName, int Count, double Seconds, double Share)
{
    public string Duration => OeeTime.Format(Seconds);
}
public sealed record OeeTrend(DateTime Day, string MachineId, string MachineName, double Oee);
public sealed record OeeReport(IReadOnlyList<OeeMetric> Machines, IReadOnlyList<DowntimeDetail> Details,
    IReadOnlyList<DowntimeSummary> Reasons, IReadOnlyList<OeeTrend> Trend)
{
    public double WeightedOee => Machines.Sum(m => m.PlannedSeconds) <= 0 ? 0 :
        Machines.Sum(m => m.Oee * m.PlannedSeconds) / Machines.Sum(m => m.PlannedSeconds);
}

public sealed partial class HmiRepository
{
    private sealed record Interval(DateTime Start, DateTime End);
    private sealed record OrderInterval(string Machine, DateTime Start, DateTime End);
    private sealed record StopInterval(string Machine, DateTime Start, DateTime End, bool Planned);
    private sealed record OutputDay(string Machine, DateTime Day, long Good, long Defect);

    public OeeReport QueryOee(DateTime start, DateTime endExclusive, string? machineId) => RunResult<OeeReport>(() =>
    {
        var now = DateTime.Now;
        using var connection = DatabaseService.OpenConnection();
        SqlCommand Command(string sql)
        {
            var cmd = new SqlCommand(sql, connection);
            cmd.Parameters.Add("@start", SqlDbType.DateTime2).Value = start;
            cmd.Parameters.Add("@end", SqlDbType.DateTime2).Value = endExclusive;
            cmd.Parameters.Add("@now", SqlDbType.DateTime2).Value = now;
            cmd.Parameters.Add("@machine", SqlDbType.NVarChar, 20).Value = (object?)machineId ?? DBNull.Value;
            return cmd;
        }
        var machines = new List<(string Id, string Name)>();
        using (var cmd = Command("SELECT MachineId,MachineName FROM dbo.Machine WHERE @machine IS NULL OR MachineId=@machine ORDER BY SortOrder,MachineId"))
        using (var reader = cmd.ExecuteReader())
            while (reader.Read()) machines.Add((reader.GetString(0), reader.GetString(1)));
        var orders = new List<OrderInterval>();
        using (var cmd = Command(@"SELECT COALESCE(w.MachineId,l.MachineId),w.StartedAt,COALESCE(w.EndedAt,@now)
            FROM dbo.WorkOrder w OUTER APPLY (SELECT TOP (1) MachineId FROM dbo.Lot
                WHERE WorkOrderNo=w.WorkOrderNo AND MachineId IS NOT NULL ORDER BY StartedAt DESC) l
            WHERE w.StartedAt<@end AND COALESCE(w.EndedAt,@now)>@start
              AND NOT EXISTS (SELECT 1 FROM dbo.TrackRecord t WHERE t.WorkOrderNo=w.WorkOrderNo)
              AND (@machine IS NULL OR COALESCE(w.MachineId,l.MachineId)=@machine)"))
        using (var reader = cmd.ExecuteReader())
            while (reader.Read())
                if (!reader.IsDBNull(0)) orders.Add(new(reader.GetString(0), reader.GetDateTime(1), reader.GetDateTime(2)));
        using (var cmd = Command(@"SELECT MachineId,TrackInAt,COALESCE(TrackOutAt,@now) FROM dbo.TrackRecord
            WHERE TrackInAt<@end AND COALESCE(TrackOutAt,@now)>@start AND (@machine IS NULL OR MachineId=@machine)"))
        using (var reader = cmd.ExecuteReader())
            while (reader.Read()) orders.Add(new(reader.GetString(0), reader.GetDateTime(1), reader.GetDateTime(2)));
        DateTime? firstSession;
        using (var cmd = Command("SELECT MIN(StartedAt) FROM dbo.AppSession"))
        {
            var value = cmd.ExecuteScalar();
            firstSession = value is DateTime date ? date : null;
        }
        var sessionIntervals = new List<Interval>();
        if (firstSession is null || firstSession > start)
            sessionIntervals.Add(new(start, firstSession is null || firstSession > endExclusive ? endExclusive : firstSession.Value));
        using (var cmd = Command(@"SELECT StartedAt,LastSeenAt FROM dbo.AppSession
            WHERE StartedAt<@end AND LastSeenAt>@start"))
        using (var reader = cmd.ExecuteReader())
            while (reader.Read()) sessionIntervals.Add(new(reader.GetDateTime(0), reader.GetDateTime(1)));
        var sessions = Merge(sessionIntervals, start, endExclusive);
        var stops = new List<StopInterval>();
        var details = new List<DowntimeDetail>();
        using (var cmd = Command(@"SELECT d.MachineId,m.MachineName,d.WorkOrderNo,r.ReasonName,r.Category,
            d.StartedAt,d.EndedAt,d.Source,d.Note,d.ReasonCode FROM dbo.DowntimeRecord d
            JOIN dbo.Machine m ON m.MachineId=d.MachineId JOIN dbo.DowntimeReason r ON r.ReasonCode=d.ReasonCode
            WHERE d.StartedAt<@end AND COALESCE(d.EndedAt,@now)>@start
              AND (@machine IS NULL OR d.MachineId=@machine) ORDER BY d.StartedAt DESC"))
        using (var reader = cmd.ExecuteReader())
            while (reader.Read())
            {
                var from = reader.GetDateTime(5);
                DateTime? to = reader.IsDBNull(6) ? null : reader.GetDateTime(6);
                var category = reader.GetString(4);
                stops.Add(new(reader.GetString(0), from, to ?? now, category == "計畫停機"));
                var seconds = (Math.Min((to ?? now).Ticks, endExclusive.Ticks) - Math.Max(from.Ticks, start.Ticks)) / (double)TimeSpan.TicksPerSecond;
                details.Add(new(reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetString(3),
                    category, from, to, Math.Max(0, seconds), reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetString(8), reader.GetString(9)));
            }
        var output = new List<OutputDay>();
        using (var cmd = Command(@"SELECT COALESCE(m.MachineId,l.MachineId),CONVERT(date,p.RecordedAt),
            SUM(CONVERT(bigint,p.GoodQuantity)),SUM(CONVERT(bigint,p.DefectQuantity))
            FROM dbo.ProductionRecord p LEFT JOIN dbo.Machine m ON m.MachineName=p.MachineName
            LEFT JOIN dbo.Lot l ON l.LotNo=p.LotNo AND p.StationCode IS NULL
            WHERE p.RecordedAt>=@start AND p.RecordedAt<@end
              AND (@machine IS NULL OR COALESCE(m.MachineId,l.MachineId)=@machine)
            GROUP BY COALESCE(m.MachineId,l.MachineId),CONVERT(date,p.RecordedAt)"))
        using (var reader = cmd.ExecuteReader())
            while (reader.Read())
                if (!reader.IsDBNull(0)) output.Add(new(reader.GetString(0), reader.GetDateTime(1), reader.GetInt64(2), reader.GetInt64(3)));

        OeeMetric Measure(string id, string name, DateTime from, DateTime to)
        {
            to = to < now ? to : now;
            var orderTimes = Merge(orders.Where(o => o.Machine == id).Select(o => new Interval(o.Start, o.End)), from, to);
            var work = Intersect(orderTimes, sessions);
            var planned = Merge(stops.Where(s => s.Machine == id && s.Planned).Select(s => new Interval(s.Start, s.End)), from, to);
            var allStops = Merge(stops.Where(s => s.Machine == id).Select(s => new Interval(s.Start, s.End)), from, to);
            double workSeconds = Seconds(work);
            double plannedSeconds = IntersectionSeconds(work, planned);
            double stopSeconds = IntersectionSeconds(work, allStops);
            var counts = output.Where(p => p.Machine == id && p.Day >= from.Date && p.Day < to).ToList();
            return new(id, name, Math.Max(0, workSeconds - plannedSeconds), Math.Max(0, workSeconds - stopSeconds),
                plannedSeconds, Math.Max(0, stopSeconds - plannedSeconds), counts.Sum(p => p.Good), counts.Sum(p => p.Defect));
        }
        var metrics = machines.Select(m => Measure(m.Id, m.Name, start, endExclusive)).ToList();
        var trend = new List<OeeTrend>();
        for (var day = start.Date; day < endExclusive; day = day.AddDays(1))
            foreach (var m in machines)
                trend.Add(new(day, m.Id, m.Name, Measure(m.Id, m.Name, day, day.AddDays(1)).Oee));
        var groups = details.GroupBy(d => (d.ReasonCode, d.ReasonName)).Select(g => (g.Key.ReasonCode, g.Key.ReasonName, Count: g.Count(), Seconds: g.Sum(d => d.Seconds)))
            .OrderByDescending(g => g.Seconds).ToList();
        var total = groups.Sum(g => g.Seconds);
        var units = groups.Select(g => total <= 0 ? 0 : g.Seconds / total * 1000).ToArray();
        var rounded = units.Select(Math.Floor).Select(n => (int)n).ToArray();
        if (total > 0)
            foreach (var index in Enumerable.Range(0, units.Length).OrderByDescending(i => units[i] - rounded[i])
                         .Take(1000 - rounded.Sum()))
                rounded[index]++;
        var reasons = groups.Select((g, i) => new DowntimeSummary(g.ReasonCode, g.ReasonName, g.Count, g.Seconds, rounded[i] / 1000.0)).ToList();
        return new OeeReport(metrics, details, reasons, trend);
    });

    private static List<Interval> Merge(IEnumerable<Interval> intervals, DateTime start, DateTime end)
    {
        var result = new List<Interval>();
        foreach (var item in intervals.Select(i => new Interval(i.Start > start ? i.Start : start, i.End < end ? i.End : end))
                     .Where(i => i.End > i.Start).OrderBy(i => i.Start))
        {
            if (result.Count == 0 || item.Start > result[^1].End) result.Add(item);
            else if (item.End > result[^1].End) result[^1] = result[^1] with { End = item.End };
        }
        return result;
    }
    private static double Seconds(IEnumerable<Interval> intervals) => intervals.Sum(i => (i.End - i.Start).TotalSeconds);
    private static List<Interval> Intersect(List<Interval> a, List<Interval> b)
    {
        var result = new List<Interval>();
        int i = 0, j = 0;
        while (i < a.Count && j < b.Count)
        {
            var start = a[i].Start > b[j].Start ? a[i].Start : b[j].Start;
            var end = a[i].End < b[j].End ? a[i].End : b[j].End;
            if (end > start) result.Add(new(start, end));
            if (a[i].End < b[j].End) i++; else j++;
        }
        return result;
    }
    private static double IntersectionSeconds(List<Interval> a, List<Interval> b)
    {
        double seconds = 0;
        int i = 0, j = 0;
        while (i < a.Count && j < b.Count)
        {
            var start = a[i].Start > b[j].Start ? a[i].Start : b[j].Start;
            var end = a[i].End < b[j].End ? a[i].End : b[j].End;
            if (end > start) seconds += (end - start).TotalSeconds;
            if (a[i].End < b[j].End) i++; else j++;
        }
        return seconds;
    }
}
