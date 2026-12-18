using MaterialDesignThemes.Wpf;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Brush = System.Windows.Media.Brush;

namespace HMI_Dashboard;

public enum AppDialogKind { Info, Warning, Error, Confirm, Input }

public partial class AppDialog : Window
{
    private readonly Func<string, string?>? _validator;
    private bool _closeAnimationStarted;
    private bool _allowClose;
    public Brush AccentBrush { get; }
    public string? InputValue { get; private set; }

    internal AppDialog(Window? owner, AppDialogKind kind, string title, string message,
        string? prompt = null, string? defaultValue = null, Func<string, string?>? validator = null)
    {
        InitializeComponent();
        Owner = owner;
        _validator = validator;
        TitleText.Text = title;
        MessageText.Text = message;
        ConfirmButton.Content = kind == AppDialogKind.Info ? "關閉" : "確定";

        AccentBrush = kind switch
        {
            AppDialogKind.Warning => (Brush)System.Windows.Application.Current.FindResource("DialogWarningBrush"),
            AppDialogKind.Error => (Brush)System.Windows.Application.Current.FindResource("DialogErrorBrush"),
            _ => (Brush)System.Windows.Application.Current.FindResource("DialogBlueBrush")
        };
        DataContext = this;
        DialogIcon.Kind = kind switch
        {
            AppDialogKind.Warning => PackIconKind.AlertOutline,
            AppDialogKind.Error => PackIconKind.AlertCircleOutline,
            AppDialogKind.Confirm => PackIconKind.HelpCircleOutline,
            AppDialogKind.Input => PackIconKind.FormTextbox,
            _ => PackIconKind.InformationOutline
        };

        if (kind == AppDialogKind.Confirm)
        {
            CancelButton.Visibility = Visibility.Visible;
            ConfirmButton.Content = "確定";
        }
        else if (kind == AppDialogKind.Input)
        {
            InputPanel.Visibility = Visibility.Visible;
            PromptText.Text = prompt ?? "請輸入內容";
            InputTextBox.Text = defaultValue ?? string.Empty;
            CancelButton.Visibility = Visibility.Visible;
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        });
        if (InputPanel.Visibility == Visibility.Visible)
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { InputTextBox.Focus(); InputTextBox.SelectAll(); }));
        else ConfirmButton.Focus();
    }

    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CancelDialog();
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            AcceptDialog();
        }
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e) => AcceptDialog();
    private void CancelButton_Click(object sender, RoutedEventArgs e) => CancelDialog();

    private void AcceptDialog()
    {
        if (InputPanel.Visibility == Visibility.Visible)
        {
            var value = InputTextBox.Text;
            var error = string.IsNullOrWhiteSpace(value) ? "此欄位不可空白。" : _validator?.Invoke(value);
            if (!string.IsNullOrWhiteSpace(error))
            {
                ValidationText.Text = error;
                ValidationText.Visibility = Visibility.Visible;
                InputTextBox.Focus();
                InputTextBox.SelectAll();
                return;
            }
            InputValue = value;
        }
        DialogResult = true;
    }

    private void CancelDialog() => DialogResult = false;

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose || _closeAnimationStarted) return;
        e.Cancel = true;
        _closeAnimationStarted = true;
        var fadeOut = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(130))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
        };
        fadeOut.Completed += (_, _) => { _allowClose = true; Close(); };
        BeginAnimation(OpacityProperty, fadeOut);
    }
}
