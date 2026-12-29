using System.Windows;
using System.Windows.Controls;
using Wpf = System.Windows.Controls;

namespace HMI_Dashboard;

internal abstract class DataEntryWindow : Window
{
    protected readonly StackPanel Fields = new() { Margin = new Thickness(18) };
    protected readonly TextBlock ErrorText = new() { Foreground = System.Windows.Media.Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap };

    protected DataEntryWindow(Window owner, string title)
    {
        Owner = owner;
        Title = title;
        Width = 430;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(StyleProperty, "MaterialDesignWindow");
        SetResourceReference(BackgroundProperty, "SurfaceBrush");
        Foreground = System.Windows.Media.Brushes.White;
        Content = Fields;
    }

    protected void AddField(string label, FrameworkElement control)
    {
        Fields.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 8, 0, 4) });
        Fields.Children.Add(control);
    }

    protected void AddActions(Func<bool> validate)
    {
        Fields.Children.Add(ErrorText);
        var buttons = new StackPanel { Orientation = Wpf.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var save = new Wpf.Button { Content = "確定", IsDefault = true, Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Wpf.Button { Content = "取消", IsCancel = true, Padding = new Thickness(14, 5, 14, 5) };
        save.Click += (_, _) => { if (validate()) DialogResult = true; };
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);
        Fields.Children.Add(buttons);
    }
}

internal sealed class MasterDataEditor : DataEntryWindow
{
    private readonly Wpf.TextBox _code = new();
    private readonly Wpf.TextBox _name = new();
    private readonly Wpf.TextBox _line = new();
    private readonly Wpf.TextBox _sort = new();
    private readonly Wpf.ComboBox _category = new() { ItemsSource = new[] { "計畫停機", "非計畫停機" }, SelectedIndex = 1 };
    private readonly Wpf.ComboBox _station = new() { DisplayMemberPath = nameof(MasterDataRow.DisplayName), SelectedValuePath = nameof(MasterDataRow.Code) };
    private readonly MasterDataKind _kind;
    private readonly IReadOnlyList<MasterDataRow> _existing;
    private readonly bool _isNew;
    public MasterDataRow? Result { get; private set; }

    public MasterDataEditor(Window owner, MasterDataKind kind, MasterDataRow? row, IReadOnlyList<MasterDataRow> existing,
        IReadOnlyList<MasterDataRow> stations)
        : base(owner, $"{(row is null ? "新增" : "編輯")}{KindName(kind)}")
    {
        _kind = kind;
        _existing = existing;
        _isNew = row is null;
        _code.Text = row?.Code ?? "";
        _code.IsReadOnly = !_isNew;
        _name.Text = row?.Name ?? "";
        _line.Text = row?.LineName ?? "";
        _sort.Text = (row?.SortOrder ?? 0).ToString();
        AddField("代碼", _code);
        AddField("名稱", _name);
        if (kind == MasterDataKind.Machine)
        {
            AddField("產線（可空白）", _line);
            AddField("排序", _sort);
            _station.Items.Add(new MasterDataRow("", "未指派", true));
            foreach (var station in stations.Where(s => s.IsActive || s.Code == row?.StationCode)) _station.Items.Add(station);
            _station.SelectedValue = row?.StationCode ?? "";
            AddField("站點（可留空）", _station);
        }
        if (kind == MasterDataKind.Station) AddField("排序", _sort);
        if (kind == MasterDataKind.DowntimeReason)
        {
            _category.SelectedItem = row?.Category ?? "非計畫停機";
            AddField("類別", _category);
        }
        AddActions(ValidateInput);
        Loaded += (_, _) => { if (_isNew) _code.Focus(); else _name.Focus(); };
    }

    internal static string KindName(MasterDataKind kind) => kind switch
    {
        MasterDataKind.Product => "產品",
        MasterDataKind.Machine => "機台",
        MasterDataKind.DowntimeReason => "停機原因",
        MasterDataKind.Station => "站點",
        _ => "不良原因"
    };

    private bool ValidateInput()
    {
        var code = _code.Text.Trim();
        var name = _name.Text.Trim();
        var maxName = _kind == MasterDataKind.Product ? 100 : 50;
        if (code.Length is 0 or > 20) { ErrorText.Text = "代碼必填，最多 20 個字元。"; return false; }
        if (_isNew && _existing.Any(row => string.Equals(row.Code, code, StringComparison.OrdinalIgnoreCase)))
        { ErrorText.Text = "此代碼已存在。"; return false; }
        if (name.Length == 0 || name.Length > maxName) { ErrorText.Text = $"名稱必填，最多 {maxName} 個字元。"; return false; }
        if (_kind == MasterDataKind.Machine && _existing.Any(row => row.Code != code && string.Equals(row.Name, name, StringComparison.OrdinalIgnoreCase)))
        { ErrorText.Text = "此機台名稱已存在。"; return false; }
        var line = _line.Text.Trim();
        if (line.Length > 50) { ErrorText.Text = "產線最多 50 個字元。"; return false; }
        if (!int.TryParse(_sort.Text, out var sort)) { ErrorText.Text = "排序必須是整數。"; return false; }
        Result = new MasterDataRow(code, name, true, line.Length == 0 ? null : line, sort,
            _kind == MasterDataKind.DowntimeReason ? _category.SelectedItem as string : null,
            _kind == MasterDataKind.Machine && _station.SelectedValue is string codeValue && codeValue.Length > 0 ? codeValue : null);
        return true;
    }
}

internal sealed class DowntimeEditor : DataEntryWindow
{
    private readonly Wpf.ComboBox _reason;
    private readonly Wpf.TextBox _note = new() { MaxLength = 200, AcceptsReturn = true, MinHeight = 55 };
    public MasterDataRow? Reason => _reason.SelectedItem as MasterDataRow;
    public string? Note => string.IsNullOrWhiteSpace(_note.Text) ? null : _note.Text.Trim();

    public DowntimeEditor(Window owner, string machine, IReadOnlyList<MasterDataRow> reasons)
        : base(owner, $"{machine} 停機")
    {
        _reason = new Wpf.ComboBox { ItemsSource = reasons, DisplayMemberPath = nameof(MasterDataRow.DisplayName), SelectedIndex = reasons.Count > 0 ? 0 : -1 };
        AddField("停機原因", _reason);
        AddField("備註（最多 200 字）", _note);
        AddActions(() => { if (Reason is not null) return true; ErrorText.Text = "請選擇停機原因。"; return false; });
    }
}

internal sealed class WorkOrderEditor : DataEntryWindow
{
    private readonly Wpf.TextBox _number = new();
    private readonly Wpf.ComboBox _product = new() { DisplayMemberPath = nameof(MasterDataRow.DisplayName) };
    private readonly Wpf.TextBox _quantity = new() { Text = "100" };
    public string WorkOrderNo => _number.Text.Trim();
    public MasterDataRow SelectedProduct => (MasterDataRow)_product.SelectedItem;
    public int TargetQuantity { get; private set; }

    public WorkOrderEditor(Window owner, IReadOnlyList<MasterDataRow> products) : base(owner, "建立工單")
    {
        _number.Text = $"WO-{DateTime.Now:yyMMdd-HHmmss}";
        _product.ItemsSource = products;
        if (products.Count > 0) _product.SelectedIndex = 0;
        AddField("工單號", _number);
        AddField("產品", _product);
        AddField("目標數量", _quantity);
        AddActions(ValidateInput);
        Loaded += (_, _) => { _number.Focus(); _number.SelectAll(); };
    }

    private bool ValidateInput()
    {
        if (WorkOrderNo.Length is 0 or > 30) { ErrorText.Text = "工單號必填，最多 30 個字元。"; return false; }
        if (_product.SelectedItem is not MasterDataRow) { ErrorText.Text = "請選擇啟用中的產品。"; return false; }
        if (!int.TryParse(_quantity.Text, out var quantity) || quantity <= 0) { ErrorText.Text = "請輸入大於 0 的整數。"; return false; }
        TargetQuantity = quantity;
        return true;
    }
}

internal sealed class MachineAssignmentWindow : DataEntryWindow
{
    private readonly Wpf.ComboBox _machine = new();
    public string? MachineId => (_machine.SelectedItem as Wpf.ComboBoxItem)?.Tag as string;

    public MachineAssignmentWindow(Window owner, IReadOnlyList<MachineCard> machines, Func<MachineCard, bool> canAssign) : base(owner, "指派機台")
    {
        _machine.Items.Add(new Wpf.ComboBoxItem { Content = "自動（第一台閒置機台）" });
        foreach (var machine in machines)
            _machine.Items.Add(new Wpf.ComboBoxItem
            {
                Content = $"{machine.Name}（{machine.Status}）",
                Tag = machine.MachineId,
                IsEnabled = canAssign(machine)
            });
        _machine.SelectedIndex = 0;
        AddField("選擇機台", _machine);
        AddActions(() =>
        {
            if (_machine.SelectedItem is Wpf.ComboBoxItem { IsEnabled: true }) return true;
            ErrorText.Text = "請選擇待機中的機台。";
            return false;
        });
    }
}
