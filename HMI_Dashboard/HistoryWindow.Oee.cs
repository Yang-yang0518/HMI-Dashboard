using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;
using System.IO;
using System.Text;
using System.Windows;

namespace HMI_Dashboard;

public partial class HistoryWindow
{
    private OeeReport? _oeeReport;

    private void InitializeOeeControls()
    {
        OeeStartDate.SelectedDate = OeeEndDate.SelectedDate = DateTime.Today;
        OeeChart.LegendTextPaint = new SolidColorPaint(new SKColor(229, 231, 235));
        OeeChart.LegendBackgroundPaint = new SolidColorPaint(new SKColor(31, 41, 55));
        Loaded += OeeLoaded;
    }

    private async void OeeLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var machines = await Task.Run(() => _repository.LoadMasterData(MasterDataKind.Machine));
            OeeMachineFilter.ItemsSource = new[] { new MasterDataRow("", "全部機台", true) }.Concat(machines).ToList();
            OeeMachineFilter.SelectedIndex = 0;
            await QueryOeeAsync();
        }
        catch (Exception ex) { ReportOeeError("載入稼動分析", ex); }
    }

    private async void OeeQuery_Click(object sender, RoutedEventArgs e) => await QueryOeeAsync();

    private async Task QueryOeeAsync()
    {
        if (!TryGetDateRange(OeeStartDate, OeeEndDate, out var start, out var end)) return;
        OeeQueryButton.IsEnabled = false;
        OeeQueryButton.Content = "查詢中…";
        try
        {
            var machine = OeeMachineFilter.SelectedValue as string;
            var report = await Task.Run(() => _repository.QueryOee(start, end, string.IsNullOrEmpty(machine) ? null : machine));
            _oeeReport = report;
            OeeSummaryGrid.ItemsSource = report.Machines;
            DowntimeGrid.ItemsSource = report.Details;
            DowntimeReasonGrid.ItemsSource = report.Reasons;
            var days = report.Trend.Select(t => t.Day).Distinct().OrderBy(d => d).ToList();
            var colors = new[] { new SKColor(56,189,248), new SKColor(34,197,94), new SKColor(250,204,21), new SKColor(244,114,182), new SKColor(167,139,250) };
            var series = new List<ISeries>();
            foreach (var group in report.Trend.GroupBy(t => (t.MachineId, t.MachineName)))
            {
                var color = colors[series.Count % colors.Length];
                series.Add(new LineSeries<double>
                {
                    Name = group.Key.MachineName,
                    Values = group.OrderBy(t => t.Day).Select(t => t.Oee).ToArray(),
                    Stroke = new SolidColorPaint(color, 2), Fill = null, GeometrySize = 5
                });
            }
            OeeChart.Series = series;
            OeeChart.XAxes = new[] { new Axis { Labels = days.Select(d => d.ToString("MM/dd")).ToArray(),
                LabelsPaint = new SolidColorPaint(new SKColor(156,163,175)) } };
            OeeChart.YAxes = new[] { new Axis { MinLimit = 0, MaxLimit = 1, Labeler = value => value.ToString("P0"),
                LabelsPaint = new SolidColorPaint(new SKColor(156,163,175)) } };
        }
        catch (Exception ex) { ReportOeeError("查詢稼動分析", ex); }
        finally { OeeQueryButton.Content = "查詢"; OeeQueryButton.IsEnabled = true; }
    }

    private void ReportOeeError(string operation, Exception ex)
    {
        MainWindow.LogException(operation, ex);
        DialogService.ShowError(this, $"{operation}失敗", FriendlyDatabaseMessage(ex));
    }

    private void OeeExport_Click(object sender, RoutedEventArgs e)
    {
        if (_oeeReport is null) { DialogService.ShowWarning(this, "沒有分析資料", "請先執行查詢。"); return; }
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"OEE_{DateTime.Now:yyyyMMdd_HHmmss}.csv", DefaultExt = ".csv", Filter = "CSV 檔案|*.csv"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            using var writer = new StreamWriter(dialog.FileName, false, new UTF8Encoding(true));
            void Row(params object?[] values) => writer.WriteLine(string.Join(",", values.Select(v => Csv(v ?? ""))));
            writer.WriteLine("機台摘要");
            Row("機台", "計畫生產時間", "運轉時間", "計畫停機", "非計畫停機", "可用率", "效能率", "良率", "OEE");
            foreach (var m in _oeeReport.Machines)
                Row(m.MachineName, m.PlannedTime, m.RunTime, m.PlannedStopTime, m.UnplannedStopTime,
                    m.Availability.ToString("P1"), m.Performance.ToString("P1"), m.Quality.ToString("P1"), m.Oee.ToString("P1"));
            writer.WriteLine();
            writer.WriteLine("停機原因統計");
            Row("代碼", "原因", "次數", "總時間", "占比");
            foreach (var r in _oeeReport.Reasons) Row(r.ReasonCode, r.ReasonName, r.Count, r.Duration, r.Share.ToString("P1"));
            writer.WriteLine();
            writer.WriteLine("停機明細");
            Row("機台", "工單", "原因", "類別", "開始", "結束", "區間持續", "來源", "備註");
            foreach (var d in _oeeReport.Details)
                Row(d.MachineName, d.WorkOrderNo, d.ReasonName, d.Category, d.StartedAt.ToString("yyyy-MM-dd HH:mm:ss"),
                    d.EndedAt?.ToString("yyyy-MM-dd HH:mm:ss") ?? "進行中", d.Duration, d.Source, d.Note);
            DialogService.ShowInfo(this, "CSV 匯出完成", $"檔案已儲存至：\n{dialog.FileName}");
        }
        catch (Exception ex)
        {
            MainWindow.LogException("匯出稼動分析", ex);
            DialogService.ShowError(this, "CSV 匯出失敗", ex.Message);
        }
    }
}
