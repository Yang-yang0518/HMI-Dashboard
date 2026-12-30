using Application = System.Windows.Application;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using SkiaSharp;

namespace HMI_Dashboard;

internal static class ThemePalette
{
    public static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);

    public static double Size(string key) => (double)Application.Current.FindResource(key);

    public static System.Windows.Thickness Insets(string key) => (System.Windows.Thickness)Application.Current.FindResource(key);

    public static SKColor Color(string key)
    {
        var color = ((SolidColorBrush)Brush(key)).Color;
        return new SKColor(color.R, color.G, color.B, color.A);
    }
}
