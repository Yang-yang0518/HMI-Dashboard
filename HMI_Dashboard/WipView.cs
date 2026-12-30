using System.Data;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Binding = System.Windows.Data.Binding;
using Wpf = System.Windows.Controls;

namespace HMI_Dashboard;

public sealed class WipView : Wpf.UserControl
{
    private readonly HmiRepository _repository = new();
    private readonly Wpf.WrapPanel _cards = new();
    private readonly Wpf.DataGrid _grid = new() { IsReadOnly = true, AutoGenerateColumns = false, SelectionMode = Wpf.DataGridSelectionMode.Single };
    private readonly Wpf.Button _hold = new() { Content = "Hold 選取批號", IsEnabled = false };
    private readonly Wpf.TextBlock _empty = new() { Text = "目前沒有符合條件的在製批號。", Visibility = Visibility.Collapsed };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private string? _station;
    private string _cardSignature = "";
    private bool _loading, _errorReported;

    public WipView()
    {
        var layout = new Wpf.Grid();
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star) })
            layout.RowDefinitions.Add(new() { Height = height });
        var scroll = new Wpf.ScrollViewer { Content = _cards, MaxHeight = 220, VerticalScrollBarVisibility = Wpf.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Wpf.ScrollBarVisibility.Disabled };
        layout.Children.Add(scroll);
        var toolbar = new Wpf.WrapPanel { HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = ThemePalette.Insets("Spacing0_0_0_12") };
        var refresh = new Wpf.Button { Content = "重新整理", Margin = ThemePalette.Insets("Spacing0_0_8_0") };
        _hold.SetResourceReference(StyleProperty, "DangerButton");
        refresh.Click += async (_, _) => await RefreshAsync();
        _hold.Click += async (_, _) => await ChangeHoldAsync();
        toolbar.Children.Add(refresh); toolbar.Children.Add(_hold);
        Wpf.Grid.SetRow(toolbar, 1); layout.Children.Add(toolbar);
        foreach (var column in new[] { ("LotNo", "批號"), ("WorkOrderNo", "工單"), ("StationName", "目前站點"), ("DisplayState", "站點狀態"), ("WipQty", "數量"), ("HoldReason", "備註") })
        {
            if (column.Item1 == "DisplayState")
            {
                var badge = new FrameworkElementFactory(typeof(Wpf.ContentControl));
                badge.SetBinding(Wpf.ContentControl.ContentProperty, new Binding("DisplayState"));
                badge.SetValue(StyleProperty, System.Windows.Application.Current.FindResource("StatusBadge"));
                _grid.Columns.Add(new Wpf.DataGridTemplateColumn { Header = column.Item2, CellTemplate = new DataTemplate { VisualTree = badge } });
            }
            else
            {
                var col = new Wpf.DataGridTextColumn { Header = column.Item2, Binding = new Binding(column.Item1) { StringFormat = column.Item1 == "WipQty" ? "N0" : null },
                    Width = column.Item1 == "HoldReason" ? new Wpf.DataGridLength(1, Wpf.DataGridLengthUnitType.Star) : new Wpf.DataGridLength(120) };
                if (column.Item1 == "WipQty") col.ElementStyle = (Style)System.Windows.Application.Current.FindResource("NumericCell");
                _grid.Columns.Add(col);
            }
        }
        var rowStyle = new Style(typeof(Wpf.DataGridRow), (Style)System.Windows.Application.Current.FindResource(typeof(Wpf.DataGridRow)));
        var held = new DataTrigger { Binding = new Binding("IsHold"), Value = true };
        held.Setters.Add(new Setter(Wpf.Control.BackgroundProperty, System.Windows.Application.Current.FindResource("AlarmSurfaceBrush")));
        rowStyle.Triggers.Add(held); _grid.RowStyle = rowStyle;
        _grid.SelectionChanged += (_, _) =>
        {
            bool hold = _grid.SelectedItem is DataRowView r && Convert.ToBoolean(r["IsHold"]);
            _hold.Content = hold ? "Release" : "Hold 選取批號";
            _hold.SetResourceReference(StyleProperty, hold ? "AccentOutlineButton" : "DangerButton");
            _hold.IsEnabled = _grid.SelectedItem is DataRowView;
        };
        Wpf.Grid.SetRow(_grid, 3); layout.Children.Add(_grid); Content = layout;
        _timer.Tick += async (_, _) => { if (IsVisible) await RefreshAsync(); };
        Loaded += async (_, _) => { _timer.Start(); if (IsVisible) await RefreshAsync(); };
        Unloaded += (_, _) => _timer.Stop();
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
            var signature = string.Join("|", data.Stations.Rows.Cast<DataRow>().Select(r =>
                $"{r["StationCode"]}:{r["RunningCount"]}:{r["MachineCount"]}:{r["WaitingCount"]}:{r["ProcessingCount"]}:{r["WipQty"]}:{r["HoldCount"]}")) + ":" + station;
            if (signature != _cardSignature)
            {
                _cardSignature = signature; _cards.Children.Clear();
                foreach (DataRow row in data.Stations.Rows)
                {
                    var code = (string)row["StationCode"];
                    if (_cards.Children.Count > 0)
                        _cards.Children.Add(new Wpf.TextBlock { Text = "→", VerticalAlignment = VerticalAlignment.Center, Margin = ThemePalette.Insets("Space8") });
                    var panel = new Wpf.StackPanel();
                    panel.Children.Add(new Wpf.TextBlock { Text = (string)row["StationName"], FontSize = ThemePalette.Size("SectionSize"), FontWeight = FontWeights.SemiBold });
                    panel.Children.Add(new Wpf.TextBlock { Text = $"機台 {row["RunningCount"]} / {row["MachineCount"]} 運轉" });
                    panel.Children.Add(new Wpf.TextBlock { Text = $"待進站 {row["WaitingCount"]}　加工中 {row["ProcessingCount"]}\nWIP {Convert.ToInt64(row["WipQty"]):N0} 件" });
                    if (Convert.ToInt32(row["HoldCount"]) > 0)
                    {
                        var label = new Wpf.TextBlock { Text = $"{row["HoldCount"]} 批 Hold 中" };
                        label.SetResourceReference(Wpf.TextBlock.ForegroundProperty, "AlarmBrush"); panel.Children.Add(label);
                    }
                    var button = new Wpf.Button { Content = panel };
                    button.SetResourceReference(StyleProperty, "StationCardButton");
                    if (_station == code) button.Tag = "Selected";
                    button.Click += async (_, _) => { _station = _station == code ? null : code; await RefreshAsync(); };
                    _cards.Children.Add(button);
                }
            }
            _grid.ItemsSource = data.Lots.DefaultView;
            if (selected is not null) _grid.SelectedItem = data.Lots.DefaultView.Cast<DataRowView>().FirstOrDefault(r => r["LotNo"].ToString() == selected);
        }
        catch (Exception ex) { Report(ex); }
        finally { _loading = false; }
    }

    private async Task ChangeHoldAsync()
    {
        if (_grid.SelectedItem is not DataRowView row) return;
        var lot = (string)row["LotNo"];
        bool hold = !Convert.ToBoolean(row["IsHold"]);
        string? reason = null;
        if (hold)
        {
            reason = DialogService.ShowInput(Window.GetWindow(this), "暫停批號", "請輸入原因（最多 100 字）", "",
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
