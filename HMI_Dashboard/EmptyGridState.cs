using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Grid = System.Windows.Controls.DataGrid;

namespace HMI_Dashboard;

public static class EmptyGridState
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(EmptyGridState), new PropertyMetadata(false, OnEnabledChanged));

    public static bool GetEnabled(DependencyObject target) => (bool)target.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject target, bool value) => target.SetValue(EnabledProperty, value);

    private static void OnEnabledChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
    {
        if (target is not Grid grid) return;
        if ((bool)e.NewValue) { grid.Loaded += Loaded; grid.Unloaded += Unloaded; }
        else { grid.Loaded -= Loaded; grid.Unloaded -= Unloaded; }
    }

    private static void Loaded(object sender, RoutedEventArgs e)
    {
        var grid = (Grid)sender;
        var layer = AdornerLayer.GetAdornerLayer(grid);
        if (layer is null || layer.GetAdorners(grid)?.OfType<Placeholder>().Any() == true) return;
        layer.Add(new Placeholder(grid));
    }

    private static void Unloaded(object sender, RoutedEventArgs e)
    {
        var grid = (Grid)sender;
        var layer = AdornerLayer.GetAdornerLayer(grid);
        if (layer?.GetAdorners(grid) is not { } adorners) return;
        foreach (var adorner in adorners.OfType<Placeholder>()) { adorner.Detach(); layer.Remove(adorner); }
    }

    private sealed class Placeholder : Adorner
    {
        private readonly Grid _grid;
        private readonly INotifyCollectionChanged _items;

        public Placeholder(Grid grid) : base(grid)
        {
            _grid = grid;
            _items = grid.Items;
            _items.CollectionChanged += Changed;
            IsHitTestVisible = false;
        }

        public void Detach() => _items.CollectionChanged -= Changed;
        private void Changed(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateVisual();

        protected override void OnRender(DrawingContext drawing)
        {
            if (_grid.Items.Count != 0) return;
            var text = new FormattedText("目前沒有資料", CultureInfo.CurrentUICulture, System.Windows.FlowDirection.LeftToRight,
                new Typeface("Microsoft JhengHei UI"), ThemePalette.Size("SmallSize"),
                ThemePalette.Brush("MutedBrush"), VisualTreeHelper.GetDpi(this).PixelsPerDip);
            drawing.DrawText(text, new System.Windows.Point(Math.Max(0, (_grid.ActualWidth - text.Width) / 2),
                Math.Max(32, (_grid.ActualHeight - text.Height) / 2)));
        }
    }
}

