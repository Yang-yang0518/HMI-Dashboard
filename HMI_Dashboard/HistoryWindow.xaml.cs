using System.Data;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace HMI_Dashboard;

public partial class HistoryWindow : Window
{
    private readonly HmiRepository _repository = new();
    private DataTable _currentData = new();

    public HistoryWindow()
    {
        InitializeComponent();
        StartDate.SelectedDate = DateTime.Today;
        EndDate.SelectedDate = DateTime.Today;
        MachineFilter.Items.Add("全部機台");
        WorkOrderFilter.Items.Add("全部工單");
        try
        {
            var options = _repository.LoadHistoryFilterOptions();
            foreach (var machine in options.Machines) MachineFilter.Items.Add(machine);
            foreach (var workOrder in options.WorkOrders) WorkOrderFilter.Items.Add(workOrder);
        }
        catch (Exception ex)
        {
            var message = FriendlyDatabaseMessage(ex);
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => DialogService.ShowError(this, "歷史資料庫連線失敗", message)));
        }
        MachineFilter.SelectedIndex = 0;
        WorkOrderFilter.SelectedIndex = 0;
    }

    private void BtnQuery_Click(object sender, RoutedEventArgs e)
    {
        if (StartDate.SelectedDate == null || EndDate.SelectedDate == null)
        {
            DialogService.ShowWarning(this, "日期範圍未完成", "請選擇開始日期與結束日期。");
            return;
        }

        var start = StartDate.SelectedDate.Value.Date;
        var endExclusive = EndDate.SelectedDate.Value.Date.AddDays(1);
        if (endExclusive <= start)
        {
            DialogService.ShowWarning(this, "日期範圍錯誤", "結束日期必須晚於或等於開始日期。");
            return;
        }

        try
        {
            _currentData = _repository.QueryHistory(start, endExclusive,
                MachineFilter.SelectedIndex <= 0 ? null : MachineFilter.SelectedItem?.ToString(),
                WorkOrderFilter.SelectedIndex <= 0 ? null : WorkOrderFilter.SelectedItem?.ToString());
            ResultGrid.ItemsSource = _currentData.DefaultView;
            int alarmCount = _currentData.AsEnumerable().Count(r => r["EventType"].ToString() == "ALARM");
            int warningCount = _currentData.AsEnumerable().Count(r => r["EventType"].ToString() == "WARNING");
            SummaryText.Text = $"共 {_currentData.Rows.Count} 筆記錄　｜　異常：{alarmCount} 筆　警告：{warningCount} 筆";
        }
        catch (Exception ex) { DialogService.ShowError(this, "歷史查詢失敗", FriendlyDatabaseMessage(ex)); }
    }

    private void BtnExport_Click(object sender, RoutedEventArgs e)
    {
        if (_currentData.Rows.Count == 0)
        {
            DialogService.ShowWarning(this, "沒有可匯出的資料", "請先執行查詢，再匯出 CSV。");
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"EventLog_{DateTime.Now:yyyyMMdd_HHmmss}",
            DefaultExt = ".csv",
            Filter = "CSV 檔案|*.csv"
        };

        if (dialog.ShowDialog() != true) return;
        try
        {
            using var writer = new StreamWriter(dialog.FileName, false, System.Text.Encoding.UTF8);
            writer.WriteLine("編號,事件類型,溫度數值,發生時間,機台,工單");
            foreach (DataRow row in _currentData.Rows)
                writer.WriteLine(string.Join(",", new[] { row["Id"], row["EventType"], row["Value"], row["OccurredAt"], row["MachineName"], row["WorkOrderNo"] }.Select(Csv)));
            DialogService.ShowInfo(this, "CSV 匯出完成", $"檔案已儲存至：\n{dialog.FileName}");
        }
        catch (Exception ex) { DialogService.ShowError(this, "CSV 匯出失敗", ex.Message); }
    }

    private static string Csv(object value) => $"\"{(value == DBNull.Value ? "" : value.ToString())?.Replace("\"", "\"\"")}\"";

    private static string FriendlyDatabaseMessage(Exception exception) => exception is DatabaseOperationException
        ? exception.Message
        : "資料庫目前無法使用，請確認 SQL Server 與 appsettings.json 的連線設定。";
}
