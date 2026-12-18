using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace HMI_Dashboard;

/// <summary>Temporary native dialog implementation; public signatures stay stable for callers.</summary>
public static class DialogService
{
    public static void ShowInfo(Window? owner, string title, string message) =>
        System.Windows.MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Information);

    public static void ShowWarning(Window? owner, string title, string message) =>
        System.Windows.MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Warning);

    public static void ShowError(Window? owner, string title, string message) =>
        System.Windows.MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Error);

    public static bool ShowConfirm(Window? owner, string title, string message) =>
        System.Windows.MessageBox.Show(owner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No) == MessageBoxResult.Yes;

    public static string? ShowInput(Window? owner, string title, string prompt, string defaultValue) =>
        ShowInput(owner, title, prompt, defaultValue, null);

    public static string? ShowInput(Window? owner, string title, string prompt, string defaultValue,
        Func<string, string?>? validator)
    {
        var input = new TextBox { Text = defaultValue ?? string.Empty, MinWidth = 320, Margin = new Thickness(0, 8, 0, 0) };
        var error = new TextBlock { Foreground = System.Windows.Media.Brushes.Red, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0), Visibility = Visibility.Collapsed };
        var dialog = new Window
        {
            Title = title,
            Width = 420,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.SingleBorderWindow,
            ShowInTaskbar = false,
            Owner = owner,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner
        };

        var content = new StackPanel { Margin = new Thickness(18) };
        content.Children.Add(new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap });
        content.Children.Add(input);
        content.Children.Add(error);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var accept = new Button { Content = "確定", IsDefault = true, MinWidth = 76, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(10, 5, 10, 5) };
        var cancel = new Button { Content = "取消", IsCancel = true, MinWidth = 76, Padding = new Thickness(10, 5, 10, 5) };
        accept.Click += (_, _) =>
        {
            var validationMessage = string.IsNullOrWhiteSpace(input.Text)
                ? "此欄位不可空白。"
                : validator?.Invoke(input.Text);
            if (!string.IsNullOrWhiteSpace(validationMessage))
            {
                error.Text = validationMessage;
                error.Visibility = Visibility.Visible;
                input.Focus();
                input.SelectAll();
                return;
            }

            dialog.DialogResult = true;
        };
        buttons.Children.Add(accept);
        buttons.Children.Add(cancel);
        content.Children.Add(buttons);
        dialog.Content = content;
        dialog.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        dialog.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                dialog.DialogResult = false;
            }
        };

        return dialog.ShowDialog() == true ? input.Text : null;
    }
}
