using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Brushes = System.Windows.Media.Brushes;

namespace HMI_Dashboard;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly HmiRepository _repository = new();
    private readonly ProductionSimulationService _simulation = new();
    private readonly Random _random = new();
    private readonly ObservableCollection<double> _tempValues = new();
    private readonly List<string> _timeLabels = new();
    private bool _isRunning;
    private string _singleHmiState = "運轉中";
    private double _singleTemperature = 85;
    private double _singlePressure = 5.5;
    private long? _sessionId;
    private Task<long>? _sessionStartTask;
    private Task? _sessionHeartbeat;
    private DateTime _nextSessionHeartbeat;
    private bool _closing;
    private bool _startingRoutedOrder;
    private double _todayOee;
    private DateTime _nextOeeRefresh = DateTime.MinValue;
    private bool _oeeLoading;
    private bool _databaseReady;
    private int _totalGood;
    private int _totalDefects;
    private int _todayAlarms;
    private DateTime _dailyDate = DateTime.Today;
    private bool _databaseIssueReported;
    private bool _dailyStatsLoading;
    private readonly System.Windows.Forms.NotifyIcon _alertIcon = new() { Icon = System.Drawing.SystemIcons.Warning, Visible = true };
    public ObservableCollection<ISeries> Series { get; } = new();
    public ObservableCollection<Axis> XAxes { get; } = new();
    public ObservableCollection<Axis> YAxes { get; } = new();
    public SolidColorPaint LegendTextPaint { get; } = new(ThemePalette.Color("MutedBrush"));
    public SolidColorPaint LegendBackgroundPaint { get; } = new(ThemePalette.Color("SurfaceBrush"));
    public ObservableCollection<MachineCard> Machines => _simulation.Machines;
    public ObservableCollection<WorkOrderRow> WorkOrders => _simulation.WorkOrders;
    public ObservableCollection<AppToast> Toasts { get; } = new();

    public MainWindow()
    {
        InitializeComponent();
        Closed += (_, _) =>
        {
            _closing = true;
            var closedAt = DateTime.Now;
            _timer.Stop(); _clockTimer.Stop();
            try { _simulation.FlushPendingRecords(); } catch (Exception ex) { LogException("關閉時寫入產量", ex); }
            try { _sessionHeartbeat?.GetAwaiter().GetResult(); }
            catch (Exception ex) { LogException("等待工作階段更新", ex); }
            try
            {
                var id = _sessionId ?? _sessionStartTask?.GetAwaiter().GetResult();
                if (id.HasValue) DatabaseService.TouchAppSession(id.Value, closedAt);
            }
            catch (Exception ex) { LogException("關閉時更新程式工作階段", ex); }
            _alertIcon.Visible = false; _alertIcon.Dispose();
        };
        DataContext = this;
        Series.Add(new LineSeries<double> { Values = _tempValues, Name = "溫度", Stroke = new SolidColorPaint(ThemePalette.Color("AccentBrush"), 3), GeometrySize = 0, Fill = null });
        XAxes.Add(new Axis { Name = "時間", Labels = _timeLabels, LabelsPaint = new SolidColorPaint(ThemePalette.Color("MutedBrush")), NamePaint = new SolidColorPaint(ThemePalette.Color("HeadingBrush")), TextSize = 11 });
        YAxes.Add(new Axis { LabelsPaint = new SolidColorPaint(ThemePalette.Color("IdleBrush")), MinLimit = 0, MaxLimit = 150 });
        YAxes[0].Name = "溫度 (°C)";
        YAxes[0].NamePaint = new SolidColorPaint(ThemePalette.Color("HeadingBrush"));
        Loaded += InitializeDatabaseAsync;
        _timer.Tick += OnTimerTick;
        UpdateWorkOrderActionButtons();
        // Keep simulated sensors alive even while every machine is idle.
        _timer.Start();
        ClockText.Text = DateTime.Now.ToString("yyyy/MM/dd  HH:mm:ss");
        _clockTimer.Tick += (_, _) =>
        {
            ClockText.Text = DateTime.Now.ToString("yyyy/MM/dd  HH:mm:ss");
            if (_dailyDate != DateTime.Today) _ = LoadDailyStatsAsync();
        };
        _clockTimer.Start();
        Closed += (_, _) => _clockTimer.Stop();
    }

    private async void InitializeDatabaseAsync(object sender, RoutedEventArgs e)
    {
        try
        {
            var data = await Task.Run(() =>
            {
                DatabaseService.EnsureSchema();
                _repository.RepairIncompleteCompletedWorkOrders();
                var routes = _repository.RecoverRoutes();
                return (
                    Machines: _repository.LoadMasterData(MasterDataKind.Machine, activeOnly: true),
                    Reasons: _repository.LoadMasterData(MasterDataKind.DefectReason, activeOnly: true),
                    Downtimes: _repository.LoadOpenDowntimes(),
                    Orders: _repository.LoadWorkOrders(),
                    Routing: _repository.LoadRoutingConfig(),
                    Routes: routes,
                    Recipe: _repository.LoadLatestTemperatureLimit(),
                    Stats: _repository.LoadDailyStats(DateTime.Today));
            });
            if (_closing) return;
            _sessionStartTask = Task.Run(DatabaseService.StartAppSession);
            var sessionId = await _sessionStartTask;
            if (_closing) return;
            _sessionId = sessionId;
            _nextSessionHeartbeat = DateTime.Now.AddSeconds(5);
            _simulation.ApplyRouting(data.Routing);
            _simulation.LoadState(data.Machines, data.Orders, data.Downtimes, data.Routes);
            _databaseReady = true;
            _simulation.ApplyDefectReasons(data.Reasons);
            if (data.Recipe.HasValue)
            {
                TempLimitInput.Text = data.Recipe.Value.ToString("G");
                _simulation.TemperatureLimit = data.Recipe.Value;
                AddLog($"已載入上次配方：溫度上限 {data.Recipe.Value}°C");
            }
            ApplyDailyStats(data.Stats);
            await MasterDataControl.LoadAsync();
            await RefreshOeeAsync();
            CreateWorkOrderButton.IsEnabled = true;
            MasterDataTab.IsEnabled = true;
            WipTab.IsEnabled = true;
            ClearDatabaseIssue();
        }
        catch (Exception ex) { ReportDatabaseIssue("啟動資料庫服務", ex); }
    }

    private async void MasterDataView_MasterDataChanged(object? sender, EventArgs e)
    {
        try
        {
            var data = await Task.Run(() => (
                Machines: _repository.LoadMasterData(MasterDataKind.Machine),
                Reasons: _repository.LoadMasterData(MasterDataKind.DefectReason, activeOnly: true),
                Products: _repository.LoadMasterData(MasterDataKind.Product),
                Routing: _repository.LoadRoutingConfig()));
            _simulation.ApplyRouting(data.Routing);
            _simulation.ApplyMachines(data.Machines);
            _simulation.ApplyDefectReasons(data.Reasons);
            var products = data.Products.ToDictionary(product => product.Code, StringComparer.OrdinalIgnoreCase);
            foreach (var order in WorkOrders)
                if (order.ProductCode is not null && products.TryGetValue(order.ProductCode, out var product)) order.Product = product.Name;
            RefreshKpis();
        }
        catch (Exception ex)
        {
            LogException("更新產線機台", ex);
            DialogService.ShowError(this, "更新產線機台失敗", FriendlyDatabaseMessage(ex));
        }
    }

    private void BtnStart_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning) return;
        _singleHmiState = "運轉中";
        _isRunning = true; _timer.Start(); StatusLight.Fill = ThemePalette.Brush("NormalBrush"); StatusText.Text = "運轉中"; AddLog("單機 HMI 模擬啟動");
    }
    private void BtnStop_Click(object sender, RoutedEventArgs e)
    {
        _isRunning = false;
        _singleHmiState = "運轉中";
        StatusLight.Fill = ThemePalette.Brush("IdleBrush"); StatusText.Text = "待機"; AddLog("單機 HMI 模擬停止");
    }

    private async void StopMachine_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { DataContext: MachineCard machine }) return;
        try
        {
            var reasons = await Task.Run(() => _repository.LoadMasterData(MasterDataKind.DowntimeReason, activeOnly: true));
            if (reasons.Count == 0) { DialogService.ShowWarning(this, "無停機原因", "請先啟用至少一個停機原因。"); return; }
            var editor = new DowntimeEditor(this, machine.Name, reasons);
            if (editor.ShowDialog() != true || editor.Reason is null) return;
            _simulation.StopMachine(machine.MachineId, editor.Reason.Code, editor.Note);
            AddLog($"{machine.Name} 已停機：{editor.Reason.Name}");
            _ = RefreshOeeAsync();
        }
        catch (Exception ex) { ShowButtonException("機台停機", ex); }
    }

    private void ResumeMachine_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { DataContext: MachineCard machine }) return;
        try
        {
            _simulation.ResumeMachine(machine.MachineId);
            AddLog($"{machine.Name} 已復機");
            _ = RefreshOeeAsync();
        }
        catch (Exception ex) { ShowButtonException("機台復機", ex); }
    }
    private void OnTimerTick(object? sender, EventArgs e)
    {
        if (_sessionId.HasValue && DateTime.Now >= _nextSessionHeartbeat && (_sessionHeartbeat is null || _sessionHeartbeat.IsCompleted))
            _ = UpdateSessionHeartbeatAsync(_sessionId.Value);
        if (_isRunning) TickSingleMachineHmi();
        var result = _simulation.Tick();
        _totalGood += result.GoodAdded;
        _totalDefects += result.DefectAdded;
        _todayAlarms += result.AlarmCount;
        foreach (var notice in result.Notices)
        {
            var severity = notice.Status == "異常" ? AppToastSeverity.Error : AppToastSeverity.Warning;
            AddToast(severity, $"{notice.MachineName} · {notice.Status}",
                $"溫度 {notice.Temperature:F1}°C　壓力 {notice.Pressure:F1} bar　{notice.OccurredAt:HH:mm:ss}");
            if (notice.Status == "異常") ShowAlert($"{notice.MachineName} 溫度 {notice.Temperature:F1}°C 發生異常");
        }
        foreach (var error in result.DatabaseErrors) ReportDatabaseIssue("儲存產線模擬資料", error);
        if (result.DatabaseWriteSucceeded && result.DatabaseErrors.Count == 0) ClearDatabaseIssue();
        if (_databaseReady && DateTime.Now >= _nextOeeRefresh) _ = RefreshOeeAsync();
        RefreshKpis();
        UpdateWorkOrderActionButtons();
    }

    private async Task UpdateSessionHeartbeatAsync(long id)
    {
        _nextSessionHeartbeat = DateTime.Now.AddSeconds(5);
        var seen = DateTime.Now;
        _sessionHeartbeat = Task.Run(() => DatabaseService.TouchAppSession(id, seen));
        try { await _sessionHeartbeat; }
        catch (Exception ex) { if (!_closing) ReportDatabaseIssue("更新程式工作階段", ex); }
    }

    private void TickSingleMachineHmi()
    {
        _singleTemperature = Math.Clamp(_singleTemperature + (_random.NextDouble() - 0.5) * 6
            + (95 - _singleTemperature) * 0.015, 60, 125);
        _singlePressure = Math.Clamp(_singlePressure + (_random.NextDouble() - 0.5) * 0.3
            + (5.5 - _singlePressure) * 0.08, 3.5, 7.5);
        double temp = _singleTemperature, pressure = _singlePressure;
        double limit = double.TryParse(TempLimitInput.Text, out var parsed) ? parsed : 100;
        TempValue.Text = temp.ToString("F1"); PressureValue.Text = pressure.ToString("F1");
        if (_tempValues.Count >= 30) { _tempValues.RemoveAt(0); _timeLabels.RemoveAt(0); }
        _tempValues.Add(temp); _timeLabels.Add(DateTime.Now.ToString("HH:mm:ss")); XAxes[0].Labels = _timeLabels.ToList();
        var state = _singleHmiState switch
        {
            "異常" when temp >= limit - 3 => "異常",
            "警告" when temp < limit => temp < limit - 13 ? "運轉中" : "警告",
            _ => temp >= limit ? "異常" : temp >= limit - 10 || (_singleHmiState == "異常" && temp >= limit - 13)
                ? "警告" : "運轉中"
        };
        StatusLight.Fill = state == "異常" ? ThemePalette.Brush("AlarmBrush") : state == "警告" ? ThemePalette.Brush("WarningBrush") : ThemePalette.Brush("NormalBrush");
        StatusText.Text = state;
        if (state == _singleHmiState) return;
        var previousState = _singleHmiState;
        _singleHmiState = state;
        if (state == "異常")
        {
            AddLog($"⚠ 溫度異常：{temp:F0}°C 超過上限 {limit}°C");
            if (SaveEventLog("ALARM", Math.Round(temp, 1), "機台 A")) _todayAlarms++;
            ShowAlert($"機台 A 溫度異常：{temp:F0}°C");
            AddToast(AppToastSeverity.Error, "機台 A · 異常", $"溫度 {temp:F1}°C　壓力 {pressure:F1} bar　{DateTime.Now:HH:mm:ss}");
        }
        else if (state == "警告")
        {
            if (previousState == "異常") { AddLog("溫度異常已解除，目前為警告"); return; }
            AddLog($"溫度警告：{temp:F0}°C");
            SaveEventLog("WARNING", Math.Round(temp, 1), "機台 A");
            AddToast(AppToastSeverity.Warning, "機台 A · 警告", $"溫度 {temp:F1}°C　壓力 {pressure:F1} bar　{DateTime.Now:HH:mm:ss}");
        }
        else AddLog("單機 HMI 已恢復正常");
    }

    private async void CreateWorkOrder_Click(object sender, RoutedEventArgs e)
    {
        Debug.WriteLine("[UI] CreateWorkOrder_Click invoked");
        try
        {
            var products = await Task.Run(() => _repository.LoadMasterData(MasterDataKind.Product, activeOnly: true));
            if (products.Count == 0) { DialogService.ShowWarning(this, "沒有啟用的產品", "請先在基本資料新增或啟用產品。"); return; }
            var editor = new WorkOrderEditor(this, products);
            if (editor.ShowDialog() != true) return;
            await _simulation.CreateWorkOrderAsync(editor.WorkOrderNo, editor.SelectedProduct, editor.TargetQuantity);
            ClearDatabaseIssue(); AddLog($"已建立工單 {editor.WorkOrderNo}"); RefreshKpis();
        }
        catch (Exception ex) { ShowButtonException("建立工單", ex); }
    }
    private async void StartWorkOrder_Click(object sender, RoutedEventArgs e)
    {
        Debug.WriteLine("[UI] StartWorkOrder_Click invoked");
        try
        {
            if (WorkOrderGrid.SelectedItem is not WorkOrderRow row) { DialogService.ShowWarning(this, "尚未選取工單", "請先在列表中選取一張工單"); return; }
            if (row.Status == "已結束" || row.Status == "已完成") { DialogService.ShowWarning(this, "無法開始工單", "此工單已結束，無法再次開始"); return; }
            if (row.Status == "生產中") { DialogService.ShowWarning(this, "無法開始工單", "此工單已在生產中"); return; }
            if (row.Status != "待開始") { DialogService.ShowWarning(this, "無法開始工單", "只有待開始的工單可以開始"); return; }
            if (_simulation.IsRouted(row))
            {
                if (_startingRoutedOrder) return;
                _startingRoutedOrder = true;
                string routeMessage;
                try { routeMessage = await _simulation.StartRoutedOrderAsync(row); }
                finally { _startingRoutedOrder = false; }
                ClearDatabaseIssue(); _timer.Start(); AddLog(routeMessage); RefreshKpis();
                WorkOrderGrid.SelectedItem = row; WorkOrderGrid.ScrollIntoView(row);
                UpdateWorkOrderActionButtons();
                AddToast(AppToastSeverity.Info, "工單已開始", $"工單 {row.WorkOrderNo} 已加入站點佇列。");
                return;
            }
            if (!Machines.Any(machine => _simulation.CanStartOn(row, machine)))
            {
                DialogService.ShowWarning(this, "沒有閒置機台", "目前沒有待機中的機台，請稍後再試");
                return;
            }
            var assignment = new MachineAssignmentWindow(this, Machines.ToList(), machine => _simulation.CanStartOn(row, machine));
            if (assignment.ShowDialog() != true) return;
            if (!_simulation.TryStartWorkOrder(row.WorkOrderNo, assignment.MachineId, out var message)) { DialogService.ShowWarning(this, "無法開始工單", message); return; }
            ClearDatabaseIssue(); _timer.Start(); AddLog(message); RefreshKpis();
            WorkOrderGrid.SelectedItem = row;
            WorkOrderGrid.ScrollIntoView(row);
            UpdateWorkOrderActionButtons();
            var machineName = Machines.FirstOrDefault(machine => machine.MachineId == row.MachineId)?.Name ?? row.MachineId ?? "未知機台";
            machineName = machineName.Replace("機台 ", string.Empty, StringComparison.Ordinal);
            AddToast(AppToastSeverity.Info, "工單已開始", $"工單 {row.WorkOrderNo} 已開始，指派機台 {machineName}");
        }
        catch (Exception ex) { ShowButtonException("啟動工單", ex); }
    }
    private void EndWorkOrder_Click(object sender, RoutedEventArgs e)
    {
        Debug.WriteLine("[UI] EndWorkOrder_Click invoked");
        try
        {
            if (WorkOrderGrid.SelectedItem is not WorkOrderRow row) { DialogService.ShowWarning(this, "尚未選取工單", "請先在列表中選取一張工單"); return; }
            if (row.Status != "生產中") { DialogService.ShowWarning(this, "無法結束工單", "只有生產中的工單可以結束"); return; }
            if (!DialogService.ShowConfirm(this, "結束工單", $"確定手動結束工單 {row.WorkOrderNo} 嗎？")) return;
            if (!_simulation.EndWorkOrder(row.WorkOrderNo)) { DialogService.ShowWarning(this, "無法結束工單", "只有生產中的工單可以結束"); return; }
            ClearDatabaseIssue(); AddLog($"工單 {row.WorkOrderNo} 已手動結束"); RefreshKpis(); UpdateWorkOrderActionButtons();
        }
        catch (Exception ex) { ShowButtonException("結束工單", ex); }
    }
    private void WorkOrderGrid_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => UpdateWorkOrderActionButtons();

    private void ViewLots_Click(object sender, RoutedEventArgs e)
    {
        if (WorkOrderGrid.SelectedItem is not WorkOrderRow row)
        {
            DialogService.ShowWarning(this, "尚未選取工單", "請先在列表中選取一張工單");
            return;
        }
        new HistoryWindow(row.WorkOrderNo) { Owner = this }.Show();
    }

    private void UpdateWorkOrderActionButtons()
    {
        if (StartWorkOrderButton is null || EndWorkOrderButton is null || WorkOrderGrid is null) return;
        var row = WorkOrderGrid.SelectedItem as WorkOrderRow;
        StartWorkOrderButton.IsEnabled = row?.Status == "待開始";
        StartWorkOrderButton.ToolTip = row is null
            ? "請先在列表中選取一張工單"
            : row.Status switch
            {
                "待開始" => "開始選取的工單",
                "生產中" => "此工單已在生產中",
                "已結束" or "已完成" => "此工單已結束，無法再次開始",
                _ => "只有待開始的工單可以開始"
            };
        EndWorkOrderButton.IsEnabled = row?.Status == "生產中";
        EndWorkOrderButton.ToolTip = row?.Status == "生產中"
            ? "結束選取的生產中工單"
            : "只有生產中的工單可以結束";
    }
    private void RefreshKpis()
    {
        int produced = _totalGood + _totalDefects;
        TodayProduction.Text = produced.ToString("N0"); AlarmCount.Text = _todayAlarms.ToString("N0");
        double yield = produced == 0 ? 0 : (double)_totalGood / produced;
        YieldValue.Text = $"{yield:P1}"; OeeValue.Text = $"{_todayOee:P1}";
        MachineSummary.Text = $"{Machines.Count(m => m.Status is "運轉中" or "警告")} 運轉 / {Machines.Count} 台";
    }

    private async Task RefreshOeeAsync()
    {
        if (_oeeLoading) return;
        _oeeLoading = true;
        _nextOeeRefresh = DateTime.Now.AddSeconds(5);
        try
        {
            var day = DateTime.Today;
            var report = await Task.Run(() => _repository.QueryOee(day, day.AddDays(1), null));
            _todayOee = report.WeightedOee;
            foreach (var machine in Machines)
                machine.TodayOee = report.Machines.FirstOrDefault(row => row.MachineId == machine.MachineId)?.Oee ?? 0;
            RefreshKpis();
        }
        catch (Exception ex) { ReportDatabaseIssue("更新機台 OEE", ex); }
        finally { _oeeLoading = false; }
    }

    private async Task LoadDailyStatsAsync()
    {
        if (_dailyStatsLoading) return;
        _dailyStatsLoading = true;
        try
        {
            var day = DateTime.Today;
            var stats = await Task.Run(() => _repository.LoadDailyStats(day));
            ApplyDailyStats(stats);
            _dailyDate = day; ClearDatabaseIssue();
        }
        catch (Exception ex) { LogException("載入今日統計", ex); ReportDatabaseIssue("載入今日統計", ex); }
        finally { _dailyStatsLoading = false; }
    }

    private void ApplyDailyStats(DailyProductionStats stats)
    {
        _totalGood = stats.GoodQuantity; _totalDefects = stats.DefectQuantity; _todayAlarms = stats.AlarmCount;
        RefreshKpis();
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        double limit = double.TryParse(TempLimitInput.Text, out var l) ? l : 100;
        try
        {
            _repository.SaveRecipe("機台 A", limit, 10.0); _simulation.TemperatureLimit = limit; ClearDatabaseIssue(); AddLog($"✅ 配方已儲存：溫度上限 {limit}°C");
            DialogService.ShowInfo(this, "配方已儲存", $"機台 A 溫度上限已設為 {limit}°C。");
        }
        catch (Exception ex) { ReportDatabaseIssue("儲存配方", ex, showToast: false); DialogService.ShowError(this, "配方儲存失敗", FriendlyDatabaseMessage(ex)); }
    }
    private bool SaveEventLog(string eventType, double value, string machine)
    {
        try
        {
            var assigned = Machines.FirstOrDefault(item => item.Name == machine);
            var order = assigned?.CurrentWorkOrderNo;
            _repository.AddEvent(eventType, value, machine, order == "—" ? null : order, _simulation.CurrentLot(assigned?.MachineId));
            ClearDatabaseIssue(); return true;
        }
        catch (Exception ex) { ReportDatabaseIssue("儲存警報事件", ex); return false; }
    }
    private void Navigate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button button || button.CommandParameter is not string key) return;
        if ((key is "wip" or "master" or "history" or "oee") && !_databaseReady)
        {
            DialogService.ShowWarning(this, "資料庫尚未就緒", "請確認資料庫連線後再試。");
            return;
        }

        var page = key switch
        {
            "overview" => ("產線總覽", "即時掌握產線設備與工單狀態", OverviewTab),
            "wip" => ("在製品 WIP", "查看各站點的排隊與加工狀態", WipTab),
            "oee" => ("稼動分析", "檢視機台 OEE 與停機分析", HistoryTab),
            "master" => ("基本資料", "管理產品、機台與製程主檔", MasterDataTab),
            "history" => ("歷史查詢", "追溯警報、產量與批號紀錄", HistoryTab),
            "hmi" => ("單機 HMI", "監看模擬設備數值與事件", SingleHmiTab),
            _ => ("產線總覽", "即時掌握產線設備與工單狀態", OverviewTab)
        };
        Pages.SelectedItem = page.Item3;
        if (key is "oee" or "history")
        {
            HistoryControl.ShowOee(key == "oee");
            _ = HistoryControl.ActivateAsync(key == "oee");
        }
        PageTitleText.Text = page.Item1;
        PageDescription.Text = page.Item2;
        CreateWorkOrderButton.Visibility = key == "overview" ? Visibility.Visible : Visibility.Collapsed;
        HistoryExportButton.Visibility = key is "history" or "oee" ? Visibility.Visible : Visibility.Collapsed;
        foreach (var nav in NavButtons.Children.OfType<System.Windows.Controls.Button>())
            nav.Tag = nav == button ? "Selected" : null;
    }

    private void ExportHistory_Click(object sender, RoutedEventArgs e) => HistoryControl.ExportCurrent();

    private void BtnHistory_Click(object sender, RoutedEventArgs e) => new HistoryWindow().Show();
    private void BtnWip_Click(object sender, RoutedEventArgs e) => new WipWindow { Owner = this }.Show();
    private void AddLog(string message) { if (LogList != null) LogList.Items.Insert(0, $"[{DateTime.Now:HH:mm:ss}] {message}"); }
    private void ReportDatabaseIssue(string operation, Exception exception, bool showToast = true)
    {
        DbStatusLight.Fill = ThemePalette.Brush("AlarmBrush");
        DbStatusLabel.Text = "資料庫離線";
        DatabaseStatusText.Text = "資料庫離線 · 請檢查設定";
        DatabaseStatusText.Visibility = Visibility.Visible;
        if (_databaseIssueReported) return;
        _databaseIssueReported = true;
        LogException(operation, exception);
        var message = FriendlyDatabaseMessage(exception);
        AddLog($"{operation}失敗：{message}");
        if (showToast) AddToast(AppToastSeverity.Error, "資料庫連線失敗", message);
    }

    private static string FriendlyDatabaseMessage(Exception exception) => exception is DatabaseOperationException
        ? exception.Message
        : "資料庫目前無法使用，請檢查 SQL Server 與 appsettings.json 設定。";

    private void ShowButtonException(string operation, Exception exception)
    {
        LogException(operation, exception);
        AddLog($"{operation}失敗：{exception.Message}");
        if (exception is DatabaseOperationException) ReportDatabaseIssue(operation, exception, showToast: false);

        try
        {
            var details = exception is DatabaseOperationException
                ? exception.Message
                : $"{exception.Message}\n\n詳細錯誤已寫入 error.log。";
            DialogService.ShowError(this, $"{operation}失敗", details);
        }
        catch (Exception dialogException)
        {
            LogException("顯示錯誤對話框", dialogException);
        }
    }

    internal static void LogException(string context, Exception exception)
    {
        var entry = $"[{DateTime.Now:O}] {context}{Environment.NewLine}{exception}{Environment.NewLine}{new string('-', 80)}{Environment.NewLine}";
        Debug.WriteLine(entry);
        try
        {
            File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "error.log"), entry);
        }
        catch (Exception logException)
        {
            Debug.WriteLine($"無法寫入 error.log：{logException}");
        }
    }

    private void AddToast(AppToastSeverity severity, string title, string message)
    {
        var toast = new AppToast(severity, title, message);
        if (Toasts.Count >= 5) Toasts.RemoveAt(0);
        Toasts.Add(toast);
        var expiry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        expiry.Tick += (_, _) => { expiry.Stop(); Toasts.Remove(toast); };
        expiry.Start();
    }

    private void ClearDatabaseIssue()
    {
        _databaseIssueReported = false;
        DbStatusLight.Fill = ThemePalette.Brush("NormalBrush");
        DbStatusLabel.Text = "資料庫連線正常";
        DatabaseStatusText.Visibility = Visibility.Collapsed;
    }
    private void ShowAlert(string message)
    {
        try
        {
            _alertIcon.BalloonTipTitle = "HMI 設備警報";
            _alertIcon.BalloonTipText = message;
            _alertIcon.BalloonTipIcon = System.Windows.Forms.ToolTipIcon.Warning;
            _alertIcon.ShowBalloonTip(5000);
        }
        catch (Exception ex) { LogException("顯示 Windows 警報", ex); }
    }
}
