using System.Windows;

namespace HMI_Dashboard;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        System.Windows.EventManager.RegisterClassHandler(typeof(System.Windows.Controls.TabControl),
            System.Windows.Controls.Primitives.Selector.SelectionChangedEvent,
            new System.Windows.Controls.SelectionChangedEventHandler((sender, args) =>
            {
                if (sender != args.OriginalSource || sender is not System.Windows.Controls.TabControl tabs) return;
                tabs.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (tabs.SelectedContent is not UIElement content) return;
                    content.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation
                    {
                        From = 0.65, To = 1, Duration = TimeSpan.FromMilliseconds(180)
                    });
                }));
            }));
        try
        {
            MainWindow = new MainWindow();
            MainWindow.Show();
        }
        catch (Exception ex)
        {
            HMI_Dashboard.MainWindow.LogException("啟動主視窗", ex);
            System.Windows.MessageBox.Show("主視窗無法啟動，詳細資訊已寫入 error.log。", "啟動失敗",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }
}
