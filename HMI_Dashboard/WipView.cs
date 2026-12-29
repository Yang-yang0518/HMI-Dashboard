using System.Data;
using System.Windows;
using System.Windows.Threading;
using Binding = System.Windows.Data.Binding;
using Wpf = System.Windows.Controls;

namespace HMI_Dashboard;

public sealed class WipView : Wpf.UserControl
{
    private sealed record StationFilter(string? Code, string Name);
    private readonly HmiRepository _repository = new();
    private readonly Wpf.WrapPanel _cards = new();
    private readonly Wpf.ComboBox _filter = new() { Width = 180, DisplayMemberPath = nameof(StationFilter.Name) };
    private readonly Wpf.DataGrid _grid = new() { IsReadOnly = true, AutoGenerateColumns = false, SelectionMode = Wpf.DataGridSelectionMode.Single };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private bool _loading, _updatingFilter, _errorReported;
    private string? _station;

    public WipView()
    {
        var layout = new Wpf.Grid { Margin = new Thickness(12) };
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        var scroll = new Wpf.ScrollViewer { Content = _cards, MaxHeight = 190, VerticalScrollBarVisibility = Wpf.ScrollBarVisibility.Auto };
        layout.Children.Add(scroll);
        var toolbar = new Wpf.WrapPanel { Margin = new Thickness(0, 12, 0, 8) };
        toolbar.Children.Add(new Wpf.TextBlock { Text = "站點篩選", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        toolbar.Children.Add(_filter);
        _filter.ItemsSource = new[] { new StationFilter(null, "全部站點") }; _filter.SelectedIndex = 0;
        _filter.SelectionChanged += async (_, _) =>
        {
            if (_updatingFilter) return;
            _station = (_filter.SelectedItem as StationFilter)?.Code;
            await RefreshAsync();
        };
        void AddButton(string name, Func<Task> action)
        {
            var button = new Wpf.Button { Content = name, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(12, 5, 12, 5) };
            button.Click += async (_, _) =>
            {
                button.IsEnabled = false;
                try { await action(); } catch (Exception ex) { Report(ex); }
                finally { button.IsEnabled = true; }
            };
            toolbar.Children.Add(button);
        }
        AddButton("Hold", () => ChangeHoldAsync(true)); AddButton("Release", () => ChangeHoldAsync(false));
        AddButton("重新整理", RefreshAsync);
        Wpf.Grid.SetRow(toolbar, 1); layout.Children.Add(toolbar);
        foreach (var column in new[] { ("LotNo", "批號"), ("WorkOrderNo", "工單"), ("Product", "產品"),
                     ("StationName", "目前站點"), ("DisplayState", "狀態"), ("WipQty", "數量"),
                     ("EnterAt", "進站／排隊時間"), ("WaitTime", "已等待時間"), ("HoldReason", "Hold 原因") })
            _grid.Columns.Add(new Wpf.DataGridTextColumn { Header = column.Item2, Binding = new Binding(column.Item1) });
        Wpf.Grid.SetRow(_grid, 2); layout.Children.Add(_grid); Content = layout;
        _timer.Tick += async (_, _) => { if (IsVisible) await RefreshAsync(); };
        Loaded += async (_, _) => { _timer.Start(); if (IsVisible) await RefreshAsync(); };
        Unloaded += (_, _) => _timer.Stop();
        IsVisibleChanged += async (_, _) => { if (IsVisible && IsLoaded) await RefreshAsync(); };
    }

    private async Task RefreshAsync()
    {
        if (_loading) return;
        _loading = true;
        var station = _station;
        var selected = (_grid.SelectedItem as DataRowView)?["LotNo"]?.ToString();
        try
        {
            var data = await Task.Run(() => _repository.QueryWipDashboard(station));
            _errorReported = false;
            if (station != _station) return;
            _updatingFilter = true;
            try
            {
                var options = new List<StationFilter> { new(null, "全部站點") };
                options.AddRange(data.Stations.AsEnumerable().Select(r => new StationFilter((string)r["StationCode"], (string)r["StationName"])));
                if (_filter.Items.Count != options.Count || !_filter.Items.Cast<StationFilter>().SequenceEqual(options))
                {
                    _filter.ItemsSource = options;
                    _filter.SelectedItem = options.FirstOrDefault(o => o.Code == _station) ?? options[0];
                    _station = (_filter.SelectedItem as StationFilter)?.Code;
                }
            }
            finally { _updatingFilter = false; }
            _cards.Children.Clear();
            foreach (DataRow row in data.Stations.Rows)
            {
                var code = (string)row["StationCode"];
                var panel = new Wpf.StackPanel();
                panel.Children.Add(new Wpf.TextBlock { Text = (string)row["StationName"], FontSize = 17, FontWeight = FontWeights.SemiBold });
                panel.Children.Add(new Wpf.TextBlock { Text = $"機台 {row["RunningCount"]}／{row["MachineCount"]} 運轉　待進站 {row["WaitingCount"]} 批　加工中 {row["ProcessingCount"]} 批\nWIP {row["WipQty"]} 件" });
                var button = new Wpf.Button { Content = panel, Height = double.NaN, Margin = new Thickness(0, 0, 10, 8), Padding = new Thickness(12, 8, 12, 8) };
                button.Click += (_, _) => _filter.SelectedItem = _filter.Items.Cast<StationFilter>().FirstOrDefault(f => f.Code == code);
                _cards.Children.Add(button);
            }
            var lots = data.Lots;
            lots.Columns.Add("EnterAt", typeof(DateTime)); lots.Columns.Add("WaitTime", typeof(string));
            foreach (DataRow row in lots.Rows)
            {
                row["EnterAt"] = row.IsNull("TrackInAt") ? row["QueueAt"] : row["TrackInAt"];
                row["WaitTime"] = OeeTime.Format(Convert.ToDouble(row["WaitSeconds"]));
            }
            _grid.ItemsSource = lots.DefaultView;
            if (selected is not null) _grid.SelectedItem = lots.DefaultView.Cast<DataRowView>().FirstOrDefault(r => r["LotNo"].ToString() == selected);
        }
        catch (Exception ex) { Report(ex); }
        finally { _loading = false; }
    }

    private async Task ChangeHoldAsync(bool hold)
    {
        if (_grid.SelectedItem is not DataRowView row) { DialogService.ShowWarning(Window.GetWindow(this), "尚未選取", "請先選取批號。"); return; }
        var lot = (string)row["LotNo"];
        string? reason = null;
        if (hold)
        {
            reason = DialogService.ShowInput(Window.GetWindow(this), "Hold 批號", "請輸入原因（最多 100 字）", "",
                value => value.Trim().Length > 100 ? "原因最多 100 字。" : null);
            if (reason is null) return;
        }
        try
        {
            if (!await Task.Run(() => _repository.SetLotHold(lot, hold, reason)))
                DialogService.ShowWarning(Window.GetWindow(this), "無法變更", "批號已結束或狀態已變更。");
            await RefreshAsync();
        }
        catch (Exception ex) { Report(ex); }
    }

    private void Report(Exception ex)
    {
        if (_errorReported) return;
        _errorReported = true;
        MainWindow.LogException("在製品分頁", ex);
        DialogService.ShowError(Window.GetWindow(this), "在製品操作失敗", ex is DatabaseOperationException ? ex.Message : "操作失敗，請查看 error.log。");
    }
}
