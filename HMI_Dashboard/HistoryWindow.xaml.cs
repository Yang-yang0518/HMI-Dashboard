using System.Data;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace HMI_Dashboard;

public partial class HistoryWindow : Window
{
    private readonly HmiRepository _repository = new();
    private DataTable _currentData = new();
    private DataTable _productionData = new();

    public HistoryWindow()
    {
        InitializeComponent();
        StartDate.SelectedDate = ProductionStartDate.SelectedDate = DateTime.Today;
        EndDate.SelectedDate = ProductionEndDate.SelectedDate = DateTime.Today;
        MachineFilter.Items.Add("全部機台");
        WorkOrderFilter.Items.Add("全部工單");
        ProductionMachineFilter.Items.Add("全部機台");
        ProductionWorkOrderFilter.Items.Add("全部工單");
        MachineFilter.SelectedIndex = WorkOrderFilter.SelectedIndex = 0;
        ProductionMachineFilter.SelectedIndex = ProductionWorkOrderFilter.SelectedIndex = 0;
        Loaded += HistoryWindow_Loaded;
    }

    private async void HistoryWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var alarmOptionsTask = Task.Run(_repository.LoadHistoryFilterOptions);
            var productionOptionsTask = Task.Run(_repository.LoadProductionFilterOptions);
            await Task.WhenAll(alarmOptionsTask, productionOptionsTask);
            var alarmOptions = await alarmOptionsTask;
            var productionOptions = await productionOptionsTask;

            foreach (var machine in alarmOptions.Machines) MachineFilter.Items.Add(machine);
            foreach (var workOrder in alarmOptions.WorkOrders) WorkOrderFilter.Items.Add(workOrder);
            foreach (var machine in productionOptions.Machines) ProductionMachineFilter.Items.Add(machine);
            foreach (var workOrder in productionOptions.WorkOrders) ProductionWorkOrderFilter.Items.Add(workOrder);
            MachineFilter.SelectedIndex = WorkOrderFilter.SelectedIndex = 0;
            ProductionMachineFilter.SelectedIndex = ProductionWorkOrderFilter.SelectedIndex = 0;

            await Task.WhenAll(QueryAlarmHistoryAsync(), QueryProductionHistoryAsync());
        }
        catch (Exception ex)
        {
            MainWindow.LogException("載入歷史查詢篩選條件", ex);
            DialogService.ShowError(this, "歷史資料庫連線失敗", FriendlyDatabaseMessage(ex));
        }
    }

    private async void BtnQuery_Click(object sender, RoutedEventArgs e) => await QueryAlarmHistoryAsync();

    private async Task QueryAlarmHistoryAsync()
    {
        if (!TryGetDateRange(StartDate, EndDate, out var start, out var endExclusive)) return;
        var originalContent = BtnQuery.Content;
        BtnQuery.IsEnabled = false;
        BtnQuery.Content = "查詢中…";
        try
        {
            var machine = MachineFilter.SelectedIndex <= 0 ? null : MachineFilter.SelectedItem?.ToString();
            var workOrder = WorkOrderFilter.SelectedIndex <= 0 ? null : WorkOrderFilter.SelectedItem?.ToString();
            var data = await Task.Run(() => _repository.QueryHistory(start, endExclusive, machine, workOrder));
            _currentData = data;
            ResultGrid.ItemsSource = data.DefaultView;
            int alarmCount = data.AsEnumerable().Count(row => row["EventType"].ToString() == "ALARM");
            int warningCount = data.AsEnumerable().Count(row => row["EventType"].ToString() == "WARNING");
            SummaryText.Text = $"共 {data.Rows.Count} 筆記錄　｜　異常：{alarmCount} 筆　警告：{warningCount} 筆";
        }
        catch (Exception ex)
        {
            MainWindow.LogException("查詢警報事件", ex);
            DialogService.ShowError(this, "歷史查詢失敗", FriendlyDatabaseMessage(ex));
        }
        finally
        {
            BtnQuery.Content = originalContent;
            BtnQuery.IsEnabled = true;
        }
    }

    private async void BtnProductionQuery_Click(object sender, RoutedEventArgs e) => await QueryProductionHistoryAsync();

    private async Task QueryProductionHistoryAsync()
    {
        if (!TryGetDateRange(ProductionStartDate, ProductionEndDate, out var start, out var endExclusive)) return;
        var originalContent = BtnProductionQuery.Content;
        BtnProductionQuery.IsEnabled = false;
        BtnProductionQuery.Content = "查詢中…";
        try
        {
            var machine = ProductionMachineFilter.SelectedIndex <= 0 ? null : ProductionMachineFilter.SelectedItem?.ToString();
            var workOrder = ProductionWorkOrderFilter.SelectedIndex <= 0 ? null : ProductionWorkOrderFilter.SelectedItem?.ToString();
            var data = await Task.Run(() => _repository.QueryProductionHistory(start, endExclusive, machine, workOrder));
            AddProductionYieldColumn(data);
            _productionData = data;
            ProductionResultGrid.ItemsSource = data.DefaultView;
            ProductionNoDataText.Visibility = data.Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            long goodTotal = data.AsEnumerable().Sum(row => Convert.ToInt64(row["GoodQuantity"]));
            long defectTotal = data.AsEnumerable().Sum(row => Convert.ToInt64(row["DefectQuantity"]));
            var total = goodTotal + defectTotal;
            var yield = total == 0 ? "—" : (goodTotal / (double)total).ToString("P1");
            ProductionSummaryText.Text = $"共 {data.Rows.Count} 筆　｜　總良品：{goodTotal:N0}　總不良：{defectTotal:N0}　整體良率：{yield}";
        }
        catch (Exception ex)
        {
            MainWindow.LogException("查詢生產紀錄", ex);
            DialogService.ShowError(this, "生產紀錄查詢失敗", FriendlyDatabaseMessage(ex));
        }
        finally
        {
            BtnProductionQuery.Content = originalContent;
            BtnProductionQuery.IsEnabled = true;
        }
    }

    private static void AddProductionYieldColumn(DataTable data)
    {
        data.Columns.Add("Yield", typeof(string));
        foreach (DataRow row in data.Rows)
        {
            var good = Convert.ToInt64(row["GoodQuantity"]);
            var defect = Convert.ToInt64(row["DefectQuantity"]);
            var total = good + defect;
            row["Yield"] = total == 0 ? "—" : (good / (double)total).ToString("P1");
        }
    }

    private bool TryGetDateRange(DatePicker startPicker, DatePicker endPicker, out DateTime start, out DateTime endExclusive)
    {
        start = default;
        endExclusive = default;
        if (startPicker.SelectedDate is null || endPicker.SelectedDate is null)
        {
            DialogService.ShowWarning(this, "日期範圍未完成", "請選擇開始日期與結束日期。");
            return false;
        }

        start = startPicker.SelectedDate.Value.Date;
        endExclusive = endPicker.SelectedDate.Value.Date.AddDays(1);
        if (endExclusive <= start)
        {
            DialogService.ShowWarning(this, "日期範圍錯誤", "結束日期必須晚於或等於開始日期。");
            return false;
        }
        return true;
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
            FileName = $"EventLog_{DateTime.Now:yyyyMMdd_HHmmss}.csv",
            DefaultExt = ".csv",
            Filter = "CSV 檔案|*.csv"
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            using var writer = new StreamWriter(dialog.FileName, false, Encoding.UTF8);
            writer.WriteLine("編號,事件類型,溫度數值,發生時間,機台,工單");
            foreach (DataRow row in _currentData.Rows)
                writer.WriteLine(string.Join(",", new[] { row["Id"], row["EventType"], row["Value"], row["OccurredAt"], row["MachineName"], row["WorkOrderNo"] }.Select(Csv)));
            DialogService.ShowInfo(this, "CSV 匯出完成", $"檔案已儲存至：\n{dialog.FileName}");
        }
        catch (Exception ex)
        {
            MainWindow.LogException("匯出警報事件 CSV", ex);
            DialogService.ShowError(this, "CSV 匯出失敗", ex.Message);
        }
    }

    private void BtnProductionExport_Click(object sender, RoutedEventArgs e)
    {
        if (_productionData.Rows.Count == 0)
        {
            DialogService.ShowWarning(this, "沒有可匯出的資料", "此範圍內沒有生產紀錄。");
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"Production_{DateTime.Now:yyyyMMdd_HHmmss}.csv",
            DefaultExt = ".csv",
            Filter = "CSV 檔案|*.csv"
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            using var writer = new StreamWriter(dialog.FileName, false, new UTF8Encoding(true));
            writer.WriteLine("編號,工單號,產品,機台,良品,不良,良率,記錄時間");
            foreach (DataRow row in _productionData.Rows)
            {
                var values = new object[]
                {
                    row["Id"], row["WorkOrderNo"], row["Product"], row["MachineName"],
                    row["GoodQuantity"], row["DefectQuantity"], row["Yield"],
                    Convert.ToDateTime(row["RecordedAt"]).ToString("yyyy-MM-dd HH:mm:ss")
                };
                writer.WriteLine(string.Join(",", values.Select(Csv)));
            }
            DialogService.ShowInfo(this, "CSV 匯出完成", $"檔案已儲存至：\n{dialog.FileName}");
        }
        catch (Exception ex)
        {
            MainWindow.LogException("匯出生產紀錄 CSV", ex);
            DialogService.ShowError(this, "CSV 匯出失敗", ex.Message);
        }
    }

    private static string Csv(object value) => $"\"{(value == DBNull.Value ? "" : value.ToString())?.Replace("\"", "\"\"")}\"";

    private static string FriendlyDatabaseMessage(Exception exception) => exception is DatabaseOperationException
        ? exception.Message
        : "資料庫目前無法使用，請確認 SQL Server 與 appsettings.json 的連線設定。";
}
