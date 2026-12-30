using System.Windows;
using System.Windows.Controls;
using Wpf = System.Windows.Controls;

namespace HMI_Dashboard;

internal abstract class DataEntryWindow : Window
{
    protected readonly StackPanel Fields = new() { Margin = ThemePalette.Insets("Space16") };
    private readonly Dictionary<FrameworkElement, TextBlock> _fieldErrors = new();
    protected readonly TextBlock ErrorText = new() { TextWrapping = TextWrapping.Wrap };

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
        SetResourceReference(ForegroundProperty, "HeadingBrush");
        ErrorText.SetResourceReference(TextBlock.ForegroundProperty, "AlarmBrush");
        Content = Fields;
    }

    protected void AddField(string label, FrameworkElement control)
    {
        var required = label is "代碼" or "名稱" or "工單號" or "產品" or "目標數量";
        Fields.Children.Add(new TextBlock { Text = required ? label + " *" : label, Margin = ThemePalette.Insets("Spacing0_8_0_4") });
        Fields.Children.Add(control);
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        error.SetResourceReference(TextBlock.ForegroundProperty, "AlarmBrush");
        Fields.Children.Add(error);
        _fieldErrors[control] = error;
    }

    protected void FieldError(FrameworkElement field, string message)
    {
        foreach (var error in _fieldErrors.Values) error.Visibility = Visibility.Collapsed;
        if (_fieldErrors.TryGetValue(field, out var label)) { label.Text = message; label.Visibility = Visibility.Visible; }
        else ErrorText.Text = message;
        field.Focus();
    }

    protected void AddActions(Func<bool> validate)
    {
        Fields.Children.Add(ErrorText);
        var buttons = new StackPanel { Orientation = Wpf.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = ThemePalette.Insets("Spacing0_16_0_0") };
        var save = new Wpf.Button { Content = "確定", IsDefault = true, Padding = ThemePalette.Insets("Spacing16_4_16_4"), Margin = ThemePalette.Insets("Spacing0_0_8_0") };
        var cancel = new Wpf.Button { Content = "取消", IsCancel = true, Padding = ThemePalette.Insets("Spacing16_4_16_4") };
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
        if (code.Length is 0 or > 20) { FieldError(_code, "代碼必填，最多 20 個字元。"); return false; }
        if (_isNew && _existing.Any(row => string.Equals(row.Code, code, StringComparison.OrdinalIgnoreCase)))
        { FieldError(_code, "此代碼已存在。"); return false; }
        if (name.Length == 0 || name.Length > maxName) { FieldError(_name, $"名稱必填，最多 {maxName} 個字元。"); return false; }
        if (_kind == MasterDataKind.Machine && _existing.Any(row => row.Code != code && string.Equals(row.Name, name, StringComparison.OrdinalIgnoreCase)))
        { FieldError(_name, "此機台名稱已存在。"); return false; }
        var line = _line.Text.Trim();
        if (line.Length > 50) { FieldError(_line, "產線最多 50 個字元。"); return false; }
        if (!int.TryParse(_sort.Text, out var sort)) { FieldError(_sort, "排序必須是整數。"); return false; }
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
        AddActions(() => { if (Reason is not null) return true; FieldError(_reason, "請選擇停機原因。"); return false; });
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
        if (WorkOrderNo.Length is 0 or > 30) { FieldError(_number, "工單號必填，最多 30 個字元。"); return false; }
        if (_product.SelectedItem is not MasterDataRow) { FieldError(_product, "請選擇啟用中的產品。"); return false; }
        if (!int.TryParse(_quantity.Text, out var quantity) || quantity <= 0) { FieldError(_quantity, "請輸入大於 0 的整數。"); return false; }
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
