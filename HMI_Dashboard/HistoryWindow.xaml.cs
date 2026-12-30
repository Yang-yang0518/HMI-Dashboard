using System.Data;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace HMI_Dashboard;

public partial class HistoryView : System.Windows.Controls.UserControl
{
    private readonly HmiRepository _repository = new();
    private DataTable _currentData = new();
    private DataTable _productionData = new();
    private DataTable _lots = new();
    private int _traceRequest;
    private readonly string? _initialWorkOrder;

    public HistoryView() : this(null) { }

    public HistoryView(string? workOrder)
    {
        _initialWorkOrder = workOrder;
        InitializeComponent();
        StartDate.SelectedDate = ProductionStartDate.SelectedDate = DateTime.Today;
        EndDate.SelectedDate = ProductionEndDate.SelectedDate = DateTime.Today;
        MachineFilter.Items.Add("全部機台");
        WorkOrderFilter.Items.Add("全部工單");
        ProductionMachineFilter.Items.Add("全部機台");
        ProductionWorkOrderFilter.Items.Add("全部工單");
        MachineFilter.SelectedIndex = WorkOrderFilter.SelectedIndex = 0;
        ProductionMachineFilter.SelectedIndex = ProductionWorkOrderFilter.SelectedIndex = 0;
        InitializeOeeControls();
    }

    private bool _initialized;
    private Window? DialogOwner => Window.GetWindow(this);
    public void ShowOee(bool show)
    {
        foreach (var tab in HistoryTabs.Items.OfType<TabItem>())
            tab.Visibility = (tab == OeeTab) == show ? Visibility.Visible : Visibility.Collapsed;
        HistoryTabs.SelectedItem = show ? OeeTab : HistoryTabs.Items[0];
        BtnExport.Visibility = BtnProductionExport.Visibility = LotExportButton.Visibility =
            OeeExportButton.Visibility = Visibility.Collapsed;
    }

    private void HistoryTabs_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (sender == HistoryTabs && QuickRangePanel is not null)
            QuickRangePanel.Visibility = HistoryTabs.SelectedItem == LotTraceTab ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void QuickRange_Click(object sender, RoutedEventArgs e)
    {
        var tag = (sender as System.Windows.Controls.Button)?.Tag as string;
        var today = DateTime.Today;
        var start = tag == "week" ? today.AddDays(-6) : tag == "month" ? new DateTime(today.Year, today.Month, 1) : today;
        if (HistoryTabs.SelectedItem == OeeTab) { OeeStartDate.SelectedDate = start; OeeEndDate.SelectedDate = today; await QueryOeeAsync(); }
        else if (HistoryTabs.SelectedIndex == 1) { ProductionStartDate.SelectedDate = start; ProductionEndDate.SelectedDate = today; await QueryProductionHistoryAsync(); }
        else { StartDate.SelectedDate = start; EndDate.SelectedDate = today; await QueryAlarmHistoryAsync(); }
    }

    public void ExportCurrent()
    {
        var args = new RoutedEventArgs();
        if (HistoryTabs.SelectedItem == OeeTab) OeeExport_Click(this, args);
        else if (HistoryTabs.SelectedItem == LotTraceTab) LotExport_Click(this, args);
        else if (HistoryTabs.SelectedIndex == 1) BtnProductionExport_Click(this, args);
        else BtnExport_Click(this, args);
    }

    public Task ActivateAsync(bool oee) => oee ? LoadOeeAsync() : LoadHistoryAsync();

    private async Task LoadHistoryAsync()
    {
        if (_initialized) return;
        _initialized = true;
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
            if (_initialWorkOrder is not null)
            {
                LotSearch.Text = _initialWorkOrder;
                LotTraceTab.IsSelected = true;
            }
            await QueryLotsAsync();
        }
        catch (Exception ex)
        {
            _initialized = false;
            MainWindow.LogException("載入歷史查詢篩選條件", ex);
            DialogService.ShowError(DialogOwner, "歷史資料庫連線失敗", FriendlyDatabaseMessage(ex));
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
            var lot = string.IsNullOrWhiteSpace(AlarmLotFilter.Text) ? null : AlarmLotFilter.Text.Trim();
            var data = await Task.Run(() => _repository.QueryHistory(start, endExclusive, machine, workOrder, lot));
            _currentData = data;
            ResultGrid.ItemsSource = data.DefaultView;
            int alarmCount = data.AsEnumerable().Count(row => row["EventType"].ToString() == "ALARM");
            int warningCount = data.AsEnumerable().Count(row => row["EventType"].ToString() == "WARNING");
            SummaryText.Text = data.Rows.Count.ToString("N0");
            AlarmSummary.Text = alarmCount.ToString("N0");
            WarningSummary.Text = warningCount.ToString("N0");
        }
        catch (Exception ex)
        {
            MainWindow.LogException("查詢警報事件", ex);
            DialogService.ShowError(DialogOwner, "歷史查詢失敗", FriendlyDatabaseMessage(ex));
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
            var lot = string.IsNullOrWhiteSpace(ProductionLotFilter.Text) ? null : ProductionLotFilter.Text.Trim();
            var data = await Task.Run(() => _repository.QueryProductionHistory(start, endExclusive, machine, workOrder, lot));
            AddProductionYieldColumn(data);
            _productionData = data;
            ProductionResultGrid.ItemsSource = data.DefaultView;
            ProductionNoDataText.Visibility = data.Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            long goodTotal = data.AsEnumerable().Sum(row => Convert.ToInt64(row["GoodQuantity"]));
            long defectTotal = data.AsEnumerable().Sum(row => Convert.ToInt64(row["DefectQuantity"]));
            var total = goodTotal + defectTotal;
            var yield = total == 0 ? "—" : (goodTotal / (double)total).ToString("P1");
            ProductionSummaryText.Text = data.Rows.Count.ToString("N0");
            GoodSummary.Text = goodTotal.ToString("N0");
            DefectSummary.Text = defectTotal.ToString("N0");
            YieldSummary.Text = yield;
        }
        catch (Exception ex)
        {
            MainWindow.LogException("查詢生產紀錄", ex);
            DialogService.ShowError(DialogOwner, "生產紀錄查詢失敗", FriendlyDatabaseMessage(ex));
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
            DialogService.ShowWarning(DialogOwner, "日期範圍未完成", "請選擇開始日期與結束日期。");
            return false;
        }

        start = startPicker.SelectedDate.Value.Date;
        endExclusive = endPicker.SelectedDate.Value.Date.AddDays(1);
        if (endExclusive <= start)
        {
            DialogService.ShowWarning(DialogOwner, "日期範圍錯誤", "結束日期必須晚於或等於開始日期。");
            return false;
        }
        return true;
    }

    private void BtnExport_Click(object sender, RoutedEventArgs e)
    {
        if (_currentData.Rows.Count == 0)
        {
            DialogService.ShowWarning(DialogOwner, "沒有可匯出的資料", "請先執行查詢，再匯出 CSV。");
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
            writer.WriteLine("編號,事件類型,溫度數值,發生時間,機台,工單,批號");
            foreach (DataRow row in _currentData.Rows)
                writer.WriteLine(string.Join(",", new[] { row["Id"], row["EventType"], EventTemperature(row["Value"]), row["OccurredAt"], row["MachineName"], row["WorkOrderNo"], row["LotNo"] }.Select(Csv)));
            DialogService.ShowInfo(DialogOwner, "CSV 匯出完成", $"檔案已儲存至：\n{dialog.FileName}");
        }
        catch (Exception ex)
        {
            MainWindow.LogException("匯出警報事件 CSV", ex);
            DialogService.ShowError(DialogOwner, "CSV 匯出失敗", ex.Message);
        }
    }

    private void BtnProductionExport_Click(object sender, RoutedEventArgs e)
    {
        if (_productionData.Rows.Count == 0)
        {
            DialogService.ShowWarning(DialogOwner, "沒有可匯出的資料", "此範圍內沒有生產紀錄。");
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
            writer.WriteLine("編號,工單號,批號,產品,機台,良品,不良,良率,記錄時間");
            foreach (DataRow row in _productionData.Rows)
            {
                var values = new object[]
                {
                    row["Id"], row["WorkOrderNo"], row["LotNo"], row["Product"], row["MachineName"],
                    row["GoodQuantity"], row["DefectQuantity"], row["Yield"],
                    Convert.ToDateTime(row["RecordedAt"]).ToString("yyyy-MM-dd HH:mm:ss")
                };
                writer.WriteLine(string.Join(",", values.Select(Csv)));
            }
            DialogService.ShowInfo(DialogOwner, "CSV 匯出完成", $"檔案已儲存至：\n{dialog.FileName}");
        }
        catch (Exception ex)
        {
            MainWindow.LogException("匯出生產紀錄 CSV", ex);
            DialogService.ShowError(DialogOwner, "CSV 匯出失敗", ex.Message);
        }
    }

    private async void LotQuery_Click(object sender, RoutedEventArgs e) => await QueryLotsAsync();

    private async Task QueryLotsAsync()
    {
        LotQueryButton.IsEnabled = false;
        LotQueryButton.Content = "查詢中…";
        try
        {
            var search = LotSearch.Text.Trim();
            var data = await Task.Run(() => _repository.QueryLots(search));
            _lots = data;
            LotGrid.ItemsSource = data.DefaultView;
            if (data.Rows.Count > 0) LotGrid.SelectedIndex = 0;
            else ClearLotDetails("此搜尋條件沒有批號");
        }
        catch (Exception ex)
        {
            MainWindow.LogException("查詢批號", ex);
            DialogService.ShowError(DialogOwner, "批號查詢失敗", FriendlyDatabaseMessage(ex));
        }
        finally { LotQueryButton.Content = "查詢"; LotQueryButton.IsEnabled = true; }
    }

    private void ClearLotDetails(string message)
    {
        _traceRequest++;
        LotSummary.Text = message;
        ReasonGrid.ItemsSource = LotEventGrid.ItemsSource = LotProductionGrid.ItemsSource = null;
        LotTrackGrid.ItemsSource = null; LotTrackMessage.Visibility = Visibility.Collapsed;
    }

    private async void LotGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LotGrid.SelectedItem is not DataRowView row) { ClearLotDetails("請選取批號查看詳情"); return; }
        var request = ++_traceRequest;
        var lotNo = row["LotNo"].ToString()!;
        var total = Convert.ToInt64(row["GoodQuantity"]) + Convert.ToInt64(row["DefectQuantity"]);
        var yield = total == 0 ? "—" : (Convert.ToDouble(row["GoodQuantity"]) / total).ToString("P1");
        string end = row["EndedAt"] == DBNull.Value ? "—" : Convert.ToDateTime(row["EndedAt"]).ToString("yyyy-MM-dd HH:mm:ss");
        LotSummary.Text = $"批號 {lotNo}　｜　工單 {row["WorkOrderNo"]}　｜　產品 {row["Product"]}　｜　機台 {row["MachineName"]}\n開始 {Convert.ToDateTime(row["StartedAt"]):yyyy-MM-dd HH:mm:ss}　｜　結束 {end}　｜　良率 {yield}";
        ReasonGrid.ItemsSource = LotEventGrid.ItemsSource = LotProductionGrid.ItemsSource = null;
        LotTrackGrid.ItemsSource = null; LotTrackMessage.Visibility = Visibility.Collapsed;
        try
        {
            var details = await Task.Run(() => _repository.LoadLotTrace(lotNo));
            if (request != _traceRequest) return;
            ReasonGrid.ItemsSource = details.Reasons.DefaultView;
            LotEventGrid.ItemsSource = details.Events.DefaultView;
            LotProductionGrid.ItemsSource = details.Production.DefaultView;
            LotTrackGrid.ItemsSource = details.Tracks.DefaultView;
            if (details.Tracks.Rows.Count == 0)
            {
                LotTrackMessage.Text = row.Row.IsNull("CurrentSeq") ? "單站直產，無進出站紀錄" : "尚未進站，暫無進出站紀錄";
                LotTrackMessage.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            MainWindow.LogException("載入批號詳情", ex);
            if (request == _traceRequest) DialogService.ShowError(DialogOwner, "批號詳情載入失敗", FriendlyDatabaseMessage(ex));
        }
    }

    private async void LotExport_Click(object sender, RoutedEventArgs e)
    {
        if (_lots.Rows.Count == 0) { DialogService.ShowWarning(DialogOwner, "沒有可匯出的資料", "請先查詢批號。"); return; }
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"LotTrace_{DateTime.Now:yyyyMMdd_HHmmss}.csv",
            DefaultExt = ".csv", Filter = "CSV 檔案|*.csv"
        };
        if (dialog.ShowDialog() != true) return;
        LotExportButton.IsEnabled = false;
        try
        {
            var snapshot = _lots.Copy();
            await Task.Run(() =>
            {
                using var writer = new StreamWriter(dialog.FileName, false, new UTF8Encoding(true));
                writer.WriteLine("批號摘要");
                writer.WriteLine("批號,工單,產品,機台,開始,結束,良品,不良,良率,狀態");
                foreach (DataRow row in snapshot.Rows)
                {
                    var total = Convert.ToInt64(row["GoodQuantity"]) + Convert.ToInt64(row["DefectQuantity"]);
                    var yield = total == 0 ? "—" : (Convert.ToDouble(row["GoodQuantity"]) / total).ToString("P1");
                    writer.WriteLine(string.Join(",", new object[] { row["LotNo"], row["WorkOrderNo"], row["Product"], row["MachineName"],
                        row["StartedAt"], row["EndedAt"], row["GoodQuantity"], row["DefectQuantity"], yield, row["Status"] }.Select(Csv)));
                }
                var details = snapshot.AsEnumerable().Select(row => (Lot: row["LotNo"].ToString()!, Details: _repository.LoadLotTrace(row["LotNo"].ToString()!))).ToList();
                writer.WriteLine();
                writer.WriteLine("不良原因");
                writer.WriteLine("批號,代碼,原因,數量,占比");
                foreach (var entry in details)
                    foreach (DataRow row in entry.Details.Reasons.Rows)
                        writer.WriteLine(string.Join(",", new object[] { entry.Lot, row["ReasonCode"], row["ReasonName"], row["Quantity"],
                            Convert.ToDouble(row["Share"]).ToString("P1") }.Select(Csv)));
                writer.WriteLine();
                writer.WriteLine("警報與警告");
                writer.WriteLine("批號,類型,數值,機台,時間");
                foreach (var entry in details)
                    foreach (DataRow row in entry.Details.Events.Rows)
                        writer.WriteLine(string.Join(",", new object[] { entry.Lot, row["EventType"], EventTemperature(row["Value"]), row["MachineName"], row["OccurredAt"] }.Select(Csv)));
                writer.WriteLine();
                writer.WriteLine("進出站履歷");
                writer.WriteLine("批號,順序,站點,機台,進站時間,出站時間,加工時間,投入,良品,不良");
                foreach (var entry in details)
                    foreach (DataRow row in entry.Details.Tracks.Rows)
                        writer.WriteLine(string.Join(",", new object[] { entry.Lot, row["Seq"], row["StationName"], row["MachineName"],
                            row["TrackInAt"], row["TrackOutAt"], row["Duration"], row["InQty"], row["GoodQty"], row["DefectQty"] }.Select(Csv)));
            });
            DialogService.ShowInfo(DialogOwner, "CSV 匯出完成", $"檔案已儲存至：\n{dialog.FileName}");
        }
        catch (Exception ex)
        {
            MainWindow.LogException("匯出批號追溯", ex);
            DialogService.ShowError(DialogOwner, "批號追溯匯出失敗", ex.Message);
        }
        finally { LotExportButton.IsEnabled = true; }
    }

    private static string Csv(object value) => $"\"{(value == DBNull.Value ? "" : value.ToString())?.Replace("\"", "\"\"")}\"";

    private static string EventTemperature(object value) => value == DBNull.Value ? "" :
        Convert.ToDouble(value, CultureInfo.InvariantCulture).ToString("F1", CultureInfo.InvariantCulture);

    private static string FriendlyDatabaseMessage(Exception exception) => exception is DatabaseOperationException
        ? exception.Message
        : "資料庫目前無法使用，請確認 SQL Server 與 appsettings.json 的連線設定。";
}
