using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using MaterialDesignThemes.Wpf;
using Brush = System.Windows.Media.Brush;

namespace HMI_Dashboard;

public sealed class MachineCard : INotifyPropertyChanged
{
    public string MachineId { get; set; } = "";
    private string _name = ""; public string Name { get => _name; set { _name = value; Changed(); } }
    private string _status = "待機"; public string Status { get => _status; set { _status = value; Changed(); Changed(nameof(CanStop)); Changed(nameof(CanResume)); } }
    private double _temperature; public double Temperature { get => _temperature; set { _temperature = value; Changed(); } }
    private double _pressure; public double Pressure { get => _pressure; set { _pressure = value; Changed(); } }
    private string _currentWorkOrderNo = "—"; public string CurrentWorkOrderNo { get => _currentWorkOrderNo; set { _currentWorkOrderNo = value; Changed(); } }
    private string _currentLotNo = "—"; public string CurrentLotNo { get => _currentLotNo; set { _currentLotNo = value; Changed(); } }
    private string _stationName = "—"; public string StationName { get => _stationName; set { if (_stationName == value) return; _stationName = value; Changed(); } }
    public bool WarningActive { get; set; }
    public int RecoverySeconds { get; set; }
    private string? _downtimeReason;
    public string? DowntimeReason { get => _downtimeReason; set { _downtimeReason = value; Changed(); } }
    private double _todayOee;
    public double TodayOee { get => _todayOee; set { _todayOee = value; Changed(); } }
    public bool CanStop => Status is "待機" or "運轉中" or "警告";
    public bool CanResume => Status is "停機" or "異常";
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class WorkOrderRow : INotifyPropertyChanged
{
    private string _currentStation = "";
    public string CurrentStation { get => _currentStation; set { if (_currentStation == value) return; _currentStation = value; Changed(); } }
    public string WorkOrderNo { get; set; } = "";
    private string _product = ""; public string Product { get => _product; set { _product = value; Changed(); } }
    public string? ProductCode { get; set; }
    public int TargetQuantity { get; set; }
    private string _status = ""; public string Status { get => _status; set { _status = value; Changed(); } }
    private string? _machineId; public string? MachineId { get => _machineId; set { _machineId = value; _machineName = null; Changed(); Changed(nameof(MachineDisplayName)); } }
    private string? _machineName;
    public string? MachineName { get => _machineName; set { _machineName = value; Changed(); Changed(nameof(MachineDisplayName)); } }
    public string MachineDisplayName => string.IsNullOrWhiteSpace(MachineId) ? "" :
        string.IsNullOrWhiteSpace(MachineName) ? MachineId : MachineName;
    private int _completed; public int Completed { get => _completed; set { _completed = value; Changed(); Changed(nameof(Progress)); } }
    private int _goodQuantity; public int GoodQuantity { get => _goodQuantity; set { _goodQuantity = value; Changed(); } }
    private int _defectQuantity; public int DefectQuantity { get => _defectQuantity; set { _defectQuantity = value; Changed(); } }
    public DateTime? StartedAt { get; set; }
    public DateTime? EndedAt { get; set; }
    private int? _routeProgressQuantity;
    public int CompletedLotPlannedQuantity { get; set; }
    public int? RouteProgressQuantity { get => _routeProgressQuantity; set { _routeProgressQuantity = value; Changed(); Changed(nameof(Progress)); } }
    public double Progress => TargetQuantity == 0 ? 0 : Math.Min(100, (RouteProgressQuantity ?? Completed) * 100.0 / TargetQuantity);
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public enum MasterDataKind { Product, Machine, DefectReason, DowntimeReason, Station }

public sealed record MasterDataRow(string Code, string Name, bool IsActive, string? LineName = null, int SortOrder = 0, string? Category = null, string? StationCode = null)
{
    public string DisplayName => $"{Code} {Name}";
    public string StatusText => IsActive ? "啟用" : "停用";
}

public sealed class StatusToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value?.ToString() switch
    {
        "運轉" or "運轉中" or "正常" or "運行中" => new SolidColorBrush(System.Windows.Media.Color.FromRgb(34, 197, 94)),
        "警告" => new SolidColorBrush(System.Windows.Media.Color.FromRgb(250, 204, 21)),
        "待機" => new SolidColorBrush(System.Windows.Media.Color.FromRgb(156, 163, 175)),
        "異常" => new SolidColorBrush(System.Windows.Media.Color.FromRgb(239, 68, 68)),
        "停機" => new SolidColorBrush(System.Windows.Media.Color.FromRgb(180, 94, 72)),
        _ => new SolidColorBrush(System.Windows.Media.Color.FromRgb(156, 163, 175))
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public enum AppToastSeverity { Info, Warning, Error }

public sealed class AppToast
{
    public string Title { get; }
    public string Message { get; }
    public Brush AccentBrush { get; }
    public PackIconKind Icon { get; }

    public AppToast(AppToastSeverity severity, string title, string message)
    {
        Title = title;
        Message = message;
        (AccentBrush, Icon) = severity switch
        {
            AppToastSeverity.Warning => ((Brush)System.Windows.Application.Current.FindResource("ToastWarningBrush"), PackIconKind.AlertOutline),
            AppToastSeverity.Error => ((Brush)System.Windows.Application.Current.FindResource("ToastErrorBrush"), PackIconKind.AlertCircleOutline),
            _ => ((Brush)System.Windows.Application.Current.FindResource("ToastBlueBrush"), PackIconKind.InformationOutline)
        };
    }
}
