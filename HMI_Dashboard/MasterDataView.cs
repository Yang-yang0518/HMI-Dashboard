using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Binding = System.Windows.Data.Binding;
using Wpf = System.Windows.Controls;

namespace HMI_Dashboard;

public sealed class MasterDataView : Wpf.UserControl
{
    private readonly HmiRepository _repository = new();
    private readonly List<Page> _pages = new();
    private bool _loaded;
    private readonly RouteEditorView _routes = new();
    public event EventHandler? MasterDataChanged;

    public MasterDataView()
    {
        var tabs = new Wpf.TabControl { Margin = new Thickness(8) };
        foreach (var kind in Enum.GetValues<MasterDataKind>())
        {
            var page = new Page(kind);
            _pages.Add(page);
            tabs.Items.Add(new Wpf.TabItem { Header = MasterDataEditor.KindName(kind), Padding = new Thickness(16, 8, 16, 8), Content = BuildPage(page) });
        }
        tabs.Items.Add(new Wpf.TabItem { Header = "製程路線", Padding = new Thickness(16, 8, 16, 8), Content = _routes });
        _routes.RouteChanged += (_, _) => MasterDataChanged?.Invoke(this, EventArgs.Empty);
        Content = tabs;
    }

    // Called after EnsureSchema completes so new master tables are available.
    public async Task LoadAsync()
    {
        if (_loaded) return;
        try
        {
            await Task.WhenAll(_pages.Select(ReloadAsync));
            await _routes.LoadAsync();
            _loaded = true;
        }
        catch (Exception ex) { ReportError("載入基本資料", ex); }
    }

    private FrameworkElement BuildPage(Page page)
    {
        var grid = new Wpf.Grid { Margin = new Thickness(8) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        var toolbar = new Wpf.WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        toolbar.Children.Add(new Wpf.TextBlock { Text = "搜尋代碼或名稱", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        page.Search.Width = 180;
        page.Search.Margin = new Thickness(0, 0, 12, 0);
        toolbar.Children.Add(page.Search);
        page.ShowInactive.Content = "顯示已停用";
        page.ShowInactive.Margin = new Thickness(0, 0, 14, 0);
        toolbar.Children.Add(page.ShowInactive);
        var add = MakeButton("新增");
        var edit = MakeButton("編輯");
        var toggle = MakeButton("停用／啟用");
        add.Click += async (_, _) => await EditAsync(page, true);
        edit.Click += async (_, _) => await EditAsync(page, false);
        toggle.Click += async (_, _) => await ToggleAsync(page);
        toolbar.Children.Add(add);
        toolbar.Children.Add(edit);
        toolbar.Children.Add(toggle);
        grid.Children.Add(toolbar);

        page.Grid.AutoGenerateColumns = false;
        page.Grid.IsReadOnly = true;
        page.Grid.CanUserAddRows = false;
        page.Grid.SelectionMode = Wpf.DataGridSelectionMode.Single;
        page.Grid.Columns.Add(new Wpf.DataGridTextColumn { Header = "代碼", Binding = new Binding(nameof(MasterDataRow.Code)), Width = 150 });
        page.Grid.Columns.Add(new Wpf.DataGridTextColumn { Header = "名稱", Binding = new Binding(nameof(MasterDataRow.Name)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        if (page.Kind == MasterDataKind.Machine)
        {
            page.Grid.Columns.Add(new Wpf.DataGridTextColumn { Header = "產線", Binding = new Binding(nameof(MasterDataRow.LineName)), Width = 130 });
            page.Grid.Columns.Add(new Wpf.DataGridTextColumn { Header = "排序", Binding = new Binding(nameof(MasterDataRow.SortOrder)), Width = 90 });
            page.Grid.Columns.Add(new Wpf.DataGridTextColumn { Header = "站點代碼", Binding = new Binding(nameof(MasterDataRow.StationCode)), Width = 110 });
        }
        if (page.Kind == MasterDataKind.DowntimeReason)
            page.Grid.Columns.Add(new Wpf.DataGridTextColumn { Header = "類別", Binding = new Binding(nameof(MasterDataRow.Category)), Width = 130 });
        page.Grid.Columns.Add(new Wpf.DataGridTextColumn { Header = "狀態", Binding = new Binding(nameof(MasterDataRow.StatusText)), Width = 90 });
        page.Grid.ItemsSource = page.View;
        Wpf.Grid.SetRow(page.Grid, 1);
        grid.Children.Add(page.Grid);
        return grid;
    }

    private static Wpf.Button MakeButton(string text) => new() { Content = text, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(3, 0, 3, 0) };

    private async Task ReloadAsync(Page page)
    {
        var rows = await Task.Run(() => _repository.LoadMasterData(page.Kind));
        page.Rows.Clear();
        foreach (var row in rows) page.Rows.Add(row);
        page.View.Refresh();
    }

    private async Task EditAsync(Page page, bool isNew)
    {
        var owner = Window.GetWindow(this);
        if (owner is null) return;
        var selected = page.Grid.SelectedItem as MasterDataRow;
        if (!isNew && selected is null) { DialogService.ShowWarning(owner, "尚未選取", "請先選取一筆基本資料。"); return; }
        var editor = new MasterDataEditor(owner, page.Kind, isNew ? null : selected, page.Rows.ToList(),
            _pages.First(p => p.Kind == MasterDataKind.Station).Rows.ToList());
        if (editor.ShowDialog() != true || editor.Result is null) return;
        IsEnabled = false;
        try
        {
            await Task.Run(() => _repository.SaveMasterData(page.Kind, editor.Result, isNew));
            MasterDataChanged?.Invoke(this, EventArgs.Empty);
            await ReloadAsync(page);
            if (page.Kind == MasterDataKind.Product || page.Kind == MasterDataKind.Station) await _routes.LoadAsync();
        }
        catch (Exception ex) { ReportError("儲存基本資料", ex); }
        finally { IsEnabled = true; }
    }

    private async Task ToggleAsync(Page page)
    {
        var owner = Window.GetWindow(this);
        if (owner is null) return;
        if (page.Grid.SelectedItem is not MasterDataRow row) { DialogService.ShowWarning(owner, "尚未選取", "請先選取一筆基本資料。"); return; }
        if (!DialogService.ShowConfirm(owner, "變更狀態", $"確定要{(row.IsActive ? "停用" : "啟用")}「{row.Name}」嗎？")) return;
        IsEnabled = false;
        try
        {
            var updated = await Task.Run(() => _repository.SetMasterDataActive(page.Kind, row.Code, !row.IsActive));
            if (!updated)
            {
                DialogService.ShowWarning(owner, "無法變更狀態", page.Kind == MasterDataKind.Machine && row.IsActive
                    ? "機台正在生產或停機中，無法停用。" : page.Kind == MasterDataKind.DefectReason && row.IsActive
                        ? "請至少保留一個啟用的不良原因。" : page.Kind == MasterDataKind.Station && row.IsActive
                            ? "站點仍有生產中的工單或加工紀錄，無法停用。" : "資料已變更，請重新整理後再試。");
                return;
            }
            MasterDataChanged?.Invoke(this, EventArgs.Empty);
            await ReloadAsync(page);
            if (page.Kind == MasterDataKind.Product || page.Kind == MasterDataKind.Station) await _routes.LoadAsync();
        }
        catch (Exception ex) { ReportError("變更基本資料狀態", ex); }
        finally { IsEnabled = true; }
    }

    private void ReportError(string operation, Exception exception)
    {
        MainWindow.LogException(operation, exception);
        DialogService.ShowError(Window.GetWindow(this), $"{operation}失敗", exception.Message);
    }

    private sealed class Page
    {
        public MasterDataKind Kind { get; }
        public ObservableCollection<MasterDataRow> Rows { get; } = new();
        public ICollectionView View { get; }
        public Wpf.TextBox Search { get; } = new();
        public Wpf.CheckBox ShowInactive { get; } = new();
        public Wpf.DataGrid Grid { get; } = new();

        public Page(MasterDataKind kind)
        {
            Kind = kind;
            View = CollectionViewSource.GetDefaultView(Rows);
            View.Filter = item => item is MasterDataRow row && (ShowInactive.IsChecked == true || row.IsActive) &&
                (row.Code.Contains(Search.Text.Trim(), StringComparison.OrdinalIgnoreCase) || row.Name.Contains(Search.Text.Trim(), StringComparison.OrdinalIgnoreCase));
            Search.TextChanged += (_, _) => View.Refresh();
            ShowInactive.Checked += (_, _) => View.Refresh();
            ShowInactive.Unchecked += (_, _) => View.Refresh();
        }
    }
}
