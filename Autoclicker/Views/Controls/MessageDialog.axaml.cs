using System.Windows.Input;
using Autoclicker.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;

namespace Autoclicker.Views.Controls;

public partial class MessageDialog : UserControl
{
    private static readonly IBrush InfoAccentBrush = new SolidColorBrush(Color.Parse("#3B82F6"));
    private static readonly IBrush WarningAccentBrush = new SolidColorBrush(Color.Parse("#F59E0B"));
    private static readonly IBrush ErrorAccentBrush = new SolidColorBrush(Color.Parse("#EF4444"));

    private static readonly Geometry FallbackInfoGeometry =
        StreamGeometry.Parse("M12,2 C6.48,2 2,6.48 2,12 C2,17.52 6.48,22 12,22 C17.52,22 22,17.52 22,12 C22,6.48 17.52,2 12,2 Z M13,17 H11 V11 H13 V17 Z M13,9 H11 V7 H13 V9 Z");

    private static readonly Geometry FallbackWarningGeometry =
        StreamGeometry.Parse("M1,21 H23 L12,2 L1,21 Z M13,18 H11 V16 H13 V18 Z M13,14 H11 V10 H13 V14 Z");

    private static readonly Geometry FallbackErrorGeometry =
        StreamGeometry.Parse("M12,2 C6.48,2 2,6.48 2,12 C2,17.52 6.48,22 12,22 C17.52,22 22,17.52 22,12 C22,6.48 17.52,2 12,2 Z M13,13 H11 V7 H13 V13 Z M13,17 H11 V15 H13 V17 Z");

    public static readonly StyledProperty<DialogMessage?> MessageProperty =
        AvaloniaProperty.Register<MessageDialog, DialogMessage?>(nameof(Message));

    public static readonly StyledProperty<ICommand?> CloseCommandProperty =
        AvaloniaProperty.Register<MessageDialog, ICommand?>(nameof(CloseCommand));

    private IInputElement? _previouslyFocusedElement;

    public MessageDialog()
    {
        InitializeComponent();
    }

    public DialogMessage? Message
    {
        get => GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    public ICommand? CloseCommand
    {
        get => GetValue(CloseCommandProperty);
        set => SetValue(CloseCommandProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == MessageProperty)
        {
            ApplyDialogMessage(change.GetNewValue<DialogMessage?>());
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (!e.Handled && Message is not null && e.Key is Key.Enter or Key.Escape)
        {
            e.Handled = true;
            ExecuteCloseCommand();
        }
    }

    private void OnOkButtonClick(object? sender, RoutedEventArgs e)
    {
        ExecuteCloseCommand();
    }

    private void ApplyDialogMessage(DialogMessage? message)
    {
        if (message is null)
        {
            OkButton.IsDefault = false;
            OkButton.IsCancel = false;
            IsVisible = false;
            RestorePreviousFocus();
            return;
        }

        // Capture current focused element before moving focus into the modal
        _previouslyFocusedElement = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();

        (string resourceKey, Geometry fallbackGeometry, IBrush accentBrush) = message.Severity switch
        {
            DialogSeverity.Info => ("InfoCircleGeometry", FallbackInfoGeometry, InfoAccentBrush),
            DialogSeverity.Warning => ("WarningTriangleGeometry", FallbackWarningGeometry, WarningAccentBrush),
            DialogSeverity.Error => ("ErrorCircleGeometry", FallbackErrorGeometry, ErrorAccentBrush),
            _ => ("InfoCircleGeometry", FallbackInfoGeometry, InfoAccentBrush)
        };

        SeverityIcon.Data = ResolveGeometry(resourceKey, fallbackGeometry);
        SeverityIcon.Foreground = accentBrush;
        CardBorder.BorderBrush = accentBrush;

        TitleText.Text = message.Title;
        MessageText.Text = message.Message;
        OkButton.Content = string.IsNullOrWhiteSpace(message.ConfirmText) ? "OK" : message.ConfirmText;

        OkButton.IsDefault = true;
        OkButton.IsCancel = true;
        IsVisible = true;

        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible)
            {
                OkButton.Focus();
            }
        }, DispatcherPriority.Input);
    }

    private static Geometry ResolveGeometry(string key, Geometry fallback)
    {
        if (Application.Current is { } app &&
            app.TryFindResource(key, app.ActualThemeVariant, out object? resource) &&
            resource is Geometry geometry)
        {
            return geometry;
        }

        return fallback;
    }

    private void ExecuteCloseCommand()
    {
        if (CloseCommand is { } command && command.CanExecute(null))
        {
            command.Execute(null);
        }
        else
        {
            SetCurrentValue(MessageProperty, null);
        }
    }

    private void RestorePreviousFocus()
    {
        var previous = _previouslyFocusedElement;
        _previouslyFocusedElement = null;

        if (previous is Control { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Focusable: true } control)
        {
            Dispatcher.UIThread.Post(() => control.Focus(), DispatcherPriority.Input);
        }
    }
}
