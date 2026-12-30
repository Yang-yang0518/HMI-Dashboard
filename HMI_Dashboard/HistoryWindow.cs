using System.Windows;

namespace HMI_Dashboard;

public sealed class HistoryWindow : Window
{
    public HistoryWindow(string? workOrder = null)
    {
        Title = "MES 歷史查詢";
        Width = 1180; Height = 680; MinWidth = 820; MinHeight = 500;
        SetResourceReference(StyleProperty, "MaterialDesignWindow");
        SetResourceReference(BackgroundProperty, "BackgroundBrush");
        SetResourceReference(FontFamilyProperty, "AppFont");
        var view = new HistoryView(workOrder);
        Content = view;
        Loaded += async (_, _) => await view.ActivateAsync(false);
    }
}
