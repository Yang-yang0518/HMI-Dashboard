using System.Data;
using System.Windows;
using Binding = System.Windows.Data.Binding;
using Wpf = System.Windows.Controls;

namespace HMI_Dashboard;

internal sealed class WipWindow : Window
{
    private readonly HmiRepository _repository = new();
    private readonly Wpf.DataGrid _lots = new() { IsReadOnly = true, AutoGenerateColumns = false, SelectionMode = Wpf.DataGridSelectionMode.Single };
    private readonly Wpf.DataGrid _tracks = new() { IsReadOnly = true, AutoGenerateColumns = false };
    private readonly Wpf.CheckBox _finished = new() { Content = "顯示已結束批號", VerticalAlignment = VerticalAlignment.Center };
    private int _selectionVersion;

    public WipWindow()
    {
        Title = "在製品／站點進出紀錄";
        Width = 1000; Height = 620; MinWidth = 740; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(StyleProperty, "MaterialDesignWindow");
        SetResourceReference(BackgroundProperty, "SurfaceBrush");
        var layout = new Wpf.Grid { Margin = ThemePalette.Insets("Space16") };
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        var actions = new Wpf.WrapPanel();
        void Button(string text, Func<Task> action)
        {
            var button = new Wpf.Button { Content = text, Margin = ThemePalette.Insets("Spacing0_0_8_8"), Padding = ThemePalette.Insets("Spacing12_4_12_4") };
            button.Click += async (_, _) =>
            {
                button.IsEnabled = false;
                try { await action(); }
                catch (Exception ex) { Report(ex); }
                finally { button.IsEnabled = true; }
            };
            actions.Children.Add(button);
        }
        Button("重新整理", LoadAsync);
        Button("Hold", () => ChangeHoldAsync(true));
        Button("Release", () => ChangeHoldAsync(false));
        actions.Children.Add(_finished);
        _finished.Click += async (_, _) => { try { await LoadAsync(); } catch (Exception ex) { Report(ex); } };
        layout.Children.Add(actions);
        AddColumns(_lots, ("LotNo", "批號"), ("WorkOrderNo", "工單"), ("StationName", "站點"),
            ("StationState", "站點狀態"), ("WipQty", "在製數量"), ("IsHold", "暫停"), ("HoldReason", "暫停原因"), ("GoodQuantity", "累計良品"), ("DefectQuantity", "累計不良"));
        Wpf.Grid.SetRow(_lots, 1); layout.Children.Add(_lots);
        var heading = new Wpf.TextBlock { Text = "站點進出紀錄", Margin = ThemePalette.Insets("Spacing0_12_0_8") };
        Wpf.Grid.SetRow(heading, 2); layout.Children.Add(heading);
        AddColumns(_tracks, ("Seq", "順序"), ("StationName", "站點"), ("MachineName", "機台"),
            ("TrackInAt", "進站時間"), ("TrackOutAt", "出站時間"), ("InQty", "投入"), ("GoodQty", "良品"), ("DefectQty", "不良"));
        Wpf.Grid.SetRow(_tracks, 3); layout.Children.Add(_tracks);
        _lots.SelectionChanged += async (_, _) =>
        {
            var version = ++_selectionVersion;
            _tracks.ItemsSource = null;
            if (_lots.SelectedItem is not DataRowView row) return;
            try
            {
                var lot = (string)row["LotNo"];
                var data = await Task.Run(() => _repository.QueryTrackHistory(lot));
                if (version == _selectionVersion) _tracks.ItemsSource = data.DefaultView;
            }
            catch (Exception ex) { Report(ex); }
        };
        Loaded += async (_, _) => { try { await LoadAsync(); } catch (Exception ex) { Report(ex); } };
        Content = layout;
    }

    private static void AddColumns(Wpf.DataGrid grid, params (string Field, string Title)[] columns)
    {
        foreach (var column in columns)
            grid.Columns.Add(new Wpf.DataGridTextColumn { Header = column.Title, Binding = new Binding(column.Field) });
    }

    private async Task LoadAsync()
    {
        var includeFinished = _finished.IsChecked == true;
        var data = await Task.Run(() => _repository.QueryWip(includeFinished));
        _lots.ItemsSource = data.DefaultView;
    }

    private async Task ChangeHoldAsync(bool hold)
    {
        if (_lots.SelectedItem is not DataRowView row) { DialogService.ShowWarning(this, "尚未選取", "請先選取批號。"); return; }
        var lot = (string)row["LotNo"];
        string? reason = null;
        if (hold)
        {
            reason = DialogService.ShowInput(this, "暫停批號", "請輸入暫停原因（最多 100 字）", "", text =>
                text.Trim().Length > 100 ? "原因最多 100 字。" : null);
            if (reason is null) return;
            reason = reason.Trim();
        }
        if (!await Task.Run(() => _repository.SetLotHold(lot, hold, reason)))
            DialogService.ShowWarning(this, "無法變更", "批號已結束或狀態已變更。");
        await LoadAsync();
    }

    private void Report(Exception ex)
    {
        MainWindow.LogException("在製品管理", ex);
        DialogService.ShowError(this, "在製品操作失敗", ex is DatabaseOperationException ? ex.Message : "操作失敗，請查看 error.log。");
    }
}
