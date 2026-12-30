using System.Globalization;
using System.Windows.Data;

namespace HMI_Dashboard;

public sealed class OeeColorConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var oee = value is double number ? number : 0;
        return ThemePalette.Brush(oee >= 0.8 ? "NormalBrush" : oee >= 0.7 ? "WarningBrush" : "AlarmBrush");
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
