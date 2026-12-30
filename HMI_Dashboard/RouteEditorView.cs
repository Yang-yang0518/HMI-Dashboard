using System.Windows;
using Wpf = System.Windows.Controls;

namespace HMI_Dashboard;

internal sealed class RouteEditorView : Wpf.UserControl
{
    private readonly HmiRepository _repository = new();
    private readonly Wpf.ListBox _products = new() { DisplayMemberPath = nameof(MasterDataRow.DisplayName) };
    private readonly Wpf.ListBox _steps = new() { DisplayMemberPath = nameof(MasterDataRow.DisplayName) };
    private readonly Wpf.ComboBox _stations = new() { DisplayMemberPath = nameof(MasterDataRow.DisplayName) };
    private readonly Wpf.TextBlock _status = new() { Margin = ThemePalette.Insets("Spacing0_8_0_8"), TextWrapping = TextWrapping.Wrap };
    private readonly Wpf.StackPanel _actions = new();
    private List<MasterDataRow> _stationRows = new();
    private int _request;
    private bool _loading;
    public event EventHandler? RouteChanged;

    public RouteEditorView()
    {
        var grid = new Wpf.Grid { Margin = ThemePalette.Insets("Space12") };
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(260) });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        var left = new Wpf.DockPanel { Margin = ThemePalette.Insets("Spacing0_0_16_0") };
        var title = new Wpf.TextBlock { Text = "選擇產品", Margin = ThemePalette.Insets("Spacing0_0_0_8") };
        Wpf.DockPanel.SetDock(title, Wpf.Dock.Top); left.Children.Add(title); left.Children.Add(_products);
        grid.Children.Add(left);
        var right = new Wpf.DockPanel();
        Wpf.Grid.SetColumn(right, 1); grid.Children.Add(right);
        var top = new Wpf.StackPanel();
        top.Children.Add(new Wpf.TextBlock { Text = "站點順序" }); top.Children.Add(_status);
        _actions.Children.Add(_stations);
        var buttons = new Wpf.WrapPanel { Margin = ThemePalette.Insets("Spacing0_8_0_8") };
        void AddButton(string label, Action action)
        {
            var button = new Wpf.Button { Content = label, Margin = ThemePalette.Insets("Spacing0_0_8_4"), Padding = ThemePalette.Insets("Spacing12_4_12_4") };
            button.Click += (_, _) => action(); buttons.Children.Add(button);
        }
        AddButton("新增站點", () => { if (_stations.SelectedItem is MasterDataRow station) _steps.Items.Add(station); UpdateEmpty(); });
        AddButton("上移", () => Move(-1)); AddButton("下移", () => Move(1));
        AddButton("移除", () => { if (_steps.SelectedIndex >= 0) _steps.Items.RemoveAt(_steps.SelectedIndex); UpdateEmpty(); });
        AddButton("儲存路線", () => _ = SaveAsync());
        _actions.Children.Add(buttons); top.Children.Add(_actions);
        Wpf.DockPanel.SetDock(top, Wpf.Dock.Top); right.Children.Add(top); right.Children.Add(_steps);
        Content = grid;
        _products.SelectionChanged += async (_, _) => { if (!_loading) await SelectProductAsync(); };
    }

    public async Task LoadAsync()
    {
        try
        {
            _loading = true;
            var selected = (_products.SelectedItem as MasterDataRow)?.Code;
            var data = await Task.Run(() => (_repository.LoadMasterData(MasterDataKind.Product), _repository.LoadMasterData(MasterDataKind.Station)));
            _stationRows = data.Item2.ToList();
            _stations.ItemsSource = _stationRows.Where(s => s.IsActive).ToList();
            _stations.SelectedIndex = _stations.Items.Count > 0 ? 0 : -1;
            _products.ItemsSource = data.Item1;
            _products.SelectedItem = data.Item1.FirstOrDefault(p => p.Code == selected) ?? data.Item1.FirstOrDefault();
        }
        catch (Exception ex) { Report(ex); }
        finally { _loading = false; }
        await SelectProductAsync();
    }

    private async Task SelectProductAsync()
    {
        var request = ++_request;
        _steps.Items.Clear(); _actions.IsEnabled = false;
        if (_products.SelectedItem is not MasterDataRow product) { _status.Text = "請先選擇產品。"; return; }
        _status.Text = "載入中…";
        try
        {
            var data = await Task.Run(() => (_repository.LoadRoutingConfig(), _repository.HasRunningProductOrder(product.Code)));
            if (request != _request) return;
            if (data.Item1.Routes.TryGetValue(product.Code, out var steps))
                foreach (var step in steps)
                    _steps.Items.Add(_stationRows.FirstOrDefault(s => s.Code == step.StationCode) ?? new MasterDataRow(step.StationCode, step.StationCode, false));
            _actions.IsEnabled = !data.Item2;
            _status.Text = data.Item2 ? "此產品有生產中的工單，無法修改製程路線。" : "依序加工，可調整站點順序。";
            if (_steps.Items.Count == 0 && !data.Item2) UpdateEmpty();
            _steps.IsEnabled = !data.Item2;
        }
        catch (Exception ex) { if (request == _request) Report(ex); }
    }

    private void Move(int delta)
    {
        var from = _steps.SelectedIndex; var to = from + delta;
        if (from < 0 || to < 0 || to >= _steps.Items.Count) return;
        var item = _steps.Items[from]; _steps.Items.RemoveAt(from); _steps.Items.Insert(to, item); _steps.SelectedIndex = to;
    }

    private void UpdateEmpty() => _status.Text = _steps.Items.Count == 0 ? "單站直產（無路線）" : "依序加工，可調整站點順序。";

    private async Task SaveAsync()
    {
        if (_products.SelectedItem is not MasterDataRow product) return;
        var stations = _steps.Items.Cast<MasterDataRow>().Select(s => s.Code).ToList();
        _actions.IsEnabled = false; _products.IsEnabled = false;
        try
        {
            await Task.Run(() => _repository.SaveProductRoute(product.Code, stations));
            RouteChanged?.Invoke(this, EventArgs.Empty);
            await SelectProductAsync();
        }
        catch (Exception ex) { Report(ex); }
        finally { _products.IsEnabled = true; }
    }

    private void Report(Exception ex)
    {
        MainWindow.LogException("製程路線管理", ex);
        DialogService.ShowError(Window.GetWindow(this), "製程路線操作失敗", ex.Message);
        _actions.IsEnabled = true;
    }
}
