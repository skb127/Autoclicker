using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Autoclicker.Platforms.Linux;
using Autoclicker.Services;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Autoclicker.Platforms.Common;

public sealed class CrossPlatformCoordinatePicker : ICoordinatePicker
{
    private const string SinglePointBannerText =
        "⊕ Click anywhere to capture coordinate  ·  Right-click or ESC to cancel";

    private const string DragPhase1BannerText =
        "⊕ (1/2) Click DRAG START point  ·  Right-click or ESC to cancel";

    private const string DragPhase2BannerText =
        "⊕ (2/2) Click DRAG END point  ·  Right-click or ESC to cancel";

    private readonly ILogger<CrossPlatformCoordinatePicker> _logger;

    public CrossPlatformCoordinatePicker(ILogger<CrossPlatformCoordinatePicker>? logger = null)
    {
        _logger = logger ?? NullLogger<CrossPlatformCoordinatePicker>.Instance;
    }

    public Task<(int X, int Y)?> PickCoordinateAsync()
    {
        return RunOverlayCaptureAsync<(int X, int Y)>(
            (screen, tcs, _, _) => CreateSinglePointOverlayForScreen(screen, tcs, _logger),
            "Starting coordinate capture across {ScreenCount} screen(s)");
    }

    public Task<((int StartX, int StartY) Start, (int EndX, int EndY) End)?> PickDragCoordinatesAsync()
    {
        var state = new DragCaptureState();
        return RunOverlayCaptureAsync<((int StartX, int StartY) Start, (int EndX, int EndY) End)>(
            (screen, tcs, bannerBlocks, _) =>
                CreateDragOverlayForScreen(screen, tcs, state, bannerBlocks, _logger),
            "Starting drag coordinate capture across {ScreenCount} screen(s)");
    }

    // Milliseconds to wait after hiding MainWindow so the compositor repaints
    // the desktop before overlay windows appear on top of it.
    private const int HideSettleDelayMs = 120;

    private async Task<TResult?> RunOverlayCaptureAsync<TResult>(
        Func<Screen?, TaskCompletionSource<TResult?>, List<TextBlock>, ILogger<CrossPlatformCoordinatePicker>, Window>
            createOverlay,
        string startLogTemplate) where TResult : struct
    {
        var mainWindow = GetMainWindow();
        // Enumerate screens before hiding MainWindow so screen metadata remains accessible.
        var screens = GetAvailableScreens(mainWindow);

        bool wasMainWindowVisible = mainWindow is { IsVisible: true };
        WindowState savedWindowState = mainWindow?.WindowState ?? WindowState.Normal;
        PixelPoint? savedPosition = mainWindow is not null && savedWindowState == WindowState.Normal
            ? mainWindow.Position
            : null;

        var tcs = new TaskCompletionSource<TResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var overlayWindows = new List<Window>();
        var bannerBlocks = new List<TextBlock>();
        Window? focusProxy = null;
        IDisposable? keyboardFocusLease = null;
        bool isClosingAll = false;

        PixelPoint? focusProxyPosition = X11OverlayWindowHelper.ResolveFocusProxyPosition(screens, mainWindow);

        void CancelWithEscape(string source)
        {
            if (tcs.TrySetResult(null))
            {
                _logger.LogInformation("Coordinate capture canceled by user (Escape via {Source})", source);
            }
        }

        void CloseFocusProxy()
        {
            keyboardFocusLease?.Dispose();
            keyboardFocusLease = null;

            if (focusProxy is not null)
            {
                try
                {
                    focusProxy.Close();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to close coordinate picker focus-proxy window");
                }

                focusProxy = null;
            }
        }

        void CloseAllOverlays()
        {
            if (isClosingAll) return;
            isClosingAll = true;

            CloseFocusProxy();

            foreach (var win in overlayWindows)
            {
                try
                {
                    win.Close();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to close coordinate picker overlay window");
                }
            }
        }

        try
        {
            _logger.LogInformation(startLogTemplate, screens.Count);

            // IMPORTANT: Hide MainWindow BEFORE showing overlays so the compositor repaints
            // the desktop background. Without this settle delay the overlay windows appear
            // over the application chrome instead of the bare desktop.
            if (mainWindow is not null && wasMainWindowVisible)
            {
                mainWindow.Hide();
                await Task.Delay(HideSettleDelayMs);
            }

            if (screens.Count > 0)
            {
                foreach (var screen in screens)
                {
                    overlayWindows.Add(createOverlay(screen, tcs, bannerBlocks, _logger));
                }
            }
            else
            {
                // Fallback if screen enumeration is unavailable
                overlayWindows.Add(createOverlay(null, tcs, bannerBlocks, _logger));
            }

            // On Linux/XWayland, keep an invisible 1x1 managed window mapped underneath the
            // override-redirect overlays so the Wayland compositor retains wl_keyboard focus
            // on XWayland and delivers Escape presses.
            focusProxy = X11OverlayWindowHelper.CreateAndShowManagedFocusProxy(
                focusProxyPosition,
                () => CancelWithEscape("focus proxy"),
                _logger);

            foreach (var window in overlayWindows)
            {
                window.Show();
            }

            // Allow XWayland/COSMIC to map the windows before raising overlays above the proxy
            // and assigning X11 input focus.
            if (overlayWindows.Count > 0)
            {
                await Task.Delay(80);
                if (focusProxy is not null)
                {
                    keyboardFocusLease = X11OverlayWindowHelper.AcquireKeyboardFocus(
                        overlayWindows,
                        focusProxy,
                        _logger,
                        onEscapePressed: () => CancelWithEscape("X11 keymap"));
                }
                else
                {
                    overlayWindows[0].Activate();
                    overlayWindows[0].Focus();
                }
            }

            return await tcs.Task;
        }
        finally
        {
            // Close the managed focus-proxy first so COSMIC doesn't shift MainWindow away from it,
            // while keeping the override-redirect overlays briefly open until MainWindow is restored.
            CloseFocusProxy();

            WindowRestoreHelper.RestoreWindow(
                mainWindow,
                wasMainWindowVisible,
                savedWindowState,
                savedPosition);

            CloseAllOverlays();

            if (mainWindow is not null && wasMainWindowVisible)
            {
                mainWindow.Activate();
            }
        }
    }

    private static Window CreateSinglePointOverlayForScreen(
        Screen? screen,
        TaskCompletionSource<(int X, int Y)?> tcs,
        ILogger<CrossPlatformCoordinatePicker> logger)
    {
        var (overlayWindow, _, _, liveBadge, liveCoordText) =
            BuildBaseOverlayWindow(screen, SinglePointBannerText, logger);

        AttachSharedPointerAndKeyboardHandlers(
            overlayWindow,
            liveBadge,
            liveCoordText,
            tcs,
            onLeftClick: (localPos, screenPoint) =>
            {
                logger.LogInformation(
                    "Coordinate picked at ({X}, {Y}) on screen {ScreenName} (Bounds={Bounds}, Scaling={Scaling}, Transparency={ActualTransparency})",
                    screenPoint.X,
                    screenPoint.Y,
                    screen?.DisplayName ?? "Fallback",
                    screen?.Bounds,
                    screen?.Scaling,
                    overlayWindow.ActualTransparencyLevel);

                tcs.TrySetResult((screenPoint.X, screenPoint.Y));
            },
            logger: logger);

        return overlayWindow;
    }

    private static Window CreateDragOverlayForScreen(
        Screen? screen,
        TaskCompletionSource<((int StartX, int StartY) Start, (int EndX, int EndY) End)?> tcs,
        DragCaptureState state,
        List<TextBlock> bannerBlocks,
        ILogger<CrossPlatformCoordinatePicker> logger)
    {
        var (overlayWindow, bannerText, canvas, liveBadge, liveCoordText) =
            BuildBaseOverlayWindow(screen, DragPhase1BannerText, logger);

        bannerBlocks.Add(bannerText);

        var originMarker = new Ellipse
        {
            Width = 12,
            Height = 12,
            Stroke = Brushes.Orange,
            StrokeThickness = 2.5,
            Fill = new SolidColorBrush(Color.FromArgb(140, 255, 165, 0)),
            IsVisible = false,
            IsHitTestVisible = false
        };

        var guideLine = new Line
        {
            Stroke = Brushes.Orange,
            StrokeThickness = 2,
            StrokeDashArray = new AvaloniaList<double> { 4, 3 },
            IsVisible = false,
            IsHitTestVisible = false
        };

        canvas.Children.Insert(0, guideLine);
        canvas.Children.Insert(1, originMarker);

        Point? localStartOnThisWindow = null;

        overlayWindow.PointerMoved += (_, e) =>
        {
            if (localStartOnThisWindow is not null)
            {
                var localPos = e.GetPosition(overlayWindow);
                guideLine.EndPoint = localPos;
                guideLine.IsVisible = true;
            }
        };

        overlayWindow.PointerExited += (_, _) => { guideLine.IsVisible = false; };

        AttachSharedPointerAndKeyboardHandlers(
            overlayWindow,
            liveBadge,
            liveCoordText,
            tcs,
            onLeftClick: (localPos, screenPoint) =>
            {
                if (state.CapturedStart is null)
                {
                    state.CapturedStart = (screenPoint.X, screenPoint.Y);
                    localStartOnThisWindow = localPos;

                    Canvas.SetLeft(originMarker, localPos.X - 6);
                    Canvas.SetTop(originMarker, localPos.Y - 6);
                    originMarker.IsVisible = true;

                    guideLine.StartPoint = localPos;
                    guideLine.EndPoint = localPos;
                    guideLine.IsVisible = true;

                    foreach (var block in bannerBlocks)
                    {
                        block.Text = DragPhase2BannerText;
                    }

                    logger.LogInformation(
                        "Drag start picked at ({X}, {Y}) on screen {ScreenName}",
                        screenPoint.X,
                        screenPoint.Y,
                        screen?.DisplayName ?? "Fallback");
                }
                else
                {
                    var start = state.CapturedStart.Value;
                    var end = (screenPoint.X, screenPoint.Y);

                    logger.LogInformation(
                        "Drag end picked at ({EndX}, {EndY}) on screen {ScreenName} (Start=({StartX}, {StartY}))",
                        end.X,
                        end.Y,
                        screen?.DisplayName ?? "Fallback",
                        start.X,
                        start.Y);

                    tcs.TrySetResult((start, end));
                }
            },
            logger: logger);

        return overlayWindow;
    }

    private static (
        Window OverlayWindow,
        TextBlock BannerText,
        Canvas OverlayCanvas,
        Border LiveBadge,
        TextBlock LiveCoordText) BuildBaseOverlayWindow(
            Screen? screen,
            string initialBannerText,
            ILogger<CrossPlatformCoordinatePicker> logger)
    {
        var liveCoordText = new TextBlock
        {
            Text = "X: —, Y: —",
            Foreground = Brushes.White,
            FontWeight = FontWeight.SemiBold,
            FontSize = 13
        };

        var liveBadge = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(220, 24, 24, 28)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(220, 255, 165, 0)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 4),
            IsVisible = false,
            IsHitTestVisible = false,
            Child = liveCoordText
        };

        var bannerText = new TextBlock
        {
            Text = initialBannerText,
            Foreground = Brushes.White,
            FontSize = 14,
            FontWeight = FontWeight.Medium
        };

        var banner = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(215, 24, 24, 28)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(180, 255, 165, 0)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 8),
            Margin = new Thickness(0, 24, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Child = bannerText
        };

        var canvas = new Canvas
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false
        };
        canvas.Children.Add(liveBadge);

        var rootGrid = new Grid
        {
            // Light translucent veil (#33000000) so the desktop remains visible underneath
            Background = new SolidColorBrush(Color.FromArgb(51, 0, 0, 0)),
            Focusable = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        rootGrid.Children.Add(banner);
        rootGrid.Children.Add(canvas);

        var overlayWindow = new Window
        {
            SystemDecorations = SystemDecorations.None,
            Topmost = true,
            CanResize = false,
            ShowInTaskbar = false,
            Focusable = true,
            TransparencyLevelHint =
            [
                WindowTransparencyLevel.Transparent,
                WindowTransparencyLevel.Blur,
                WindowTransparencyLevel.None
            ],
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Cross),
            Content = rootGrid
        };

        if (screen is not null)
        {
            double scale = screen.Scaling > 0 ? screen.Scaling : 1.0;
            double logicalWidth = screen.Bounds.Width / scale;
            // On Linux/XWayland, subtracting 1 px in height prevents compositors (like COSMIC)
            // from treating the window as an opaque unredirected fullscreen surface.
            double logicalHeight = OperatingSystem.IsLinux()
                ? Math.Max(100, (screen.Bounds.Height / scale) - 1.0)
                : screen.Bounds.Height / scale;

            overlayWindow.WindowStartupLocation = WindowStartupLocation.Manual;
            overlayWindow.Position = screen.Bounds.Position;
            overlayWindow.Width = logicalWidth;
            overlayWindow.Height = logicalHeight;

            X11OverlayWindowHelper.ConfigureOverrideRedirect(
                overlayWindow,
                screen.Bounds.X,
                screen.Bounds.Y,
                screen.Bounds.Width,
                OperatingSystem.IsLinux() ? Math.Max(100, screen.Bounds.Height - 1) : screen.Bounds.Height,
                logger);
        }
        else
        {
            overlayWindow.WindowState = WindowState.FullScreen;
        }

        return (overlayWindow, bannerText, canvas, liveBadge, liveCoordText);
    }

    private static void AttachSharedPointerAndKeyboardHandlers<TResult>(
        Window overlayWindow,
        Border liveBadge,
        TextBlock liveCoordText,
        TaskCompletionSource<TResult?> tcs,
        Action<Point, PixelPoint> onLeftClick,
        ILogger<CrossPlatformCoordinatePicker> logger) where TResult : struct
    {
        overlayWindow.PointerMoved += (_, e) =>
        {
            var localPos = e.GetPosition(overlayWindow);
            var screenPoint = overlayWindow.PointToScreen(localPos);

            liveCoordText.Text = $"X: {screenPoint.X}, Y: {screenPoint.Y}";
            liveBadge.IsVisible = true;

            // Offset the floating coordinate badge slightly down and right from the crosshair
            Canvas.SetLeft(liveBadge, localPos.X + 16);
            Canvas.SetTop(liveBadge, localPos.Y + 16);
        };

        overlayWindow.PointerExited += (_, _) => { liveBadge.IsVisible = false; };

        overlayWindow.PointerPressed += (_, e) =>
        {
            if (tcs.Task.IsCompleted) return;

            var props = e.GetCurrentPoint(overlayWindow).Properties;
            if (props.IsRightButtonPressed)
            {
                // Right-click also cancels coordinate capture
                logger.LogInformation("Coordinate capture canceled by user (right-click)");
                tcs.TrySetResult(null);
                return;
            }

            if (!props.IsLeftButtonPressed)
            {
                return;
            }

            var localPos = e.GetPosition(overlayWindow);
            var screenPoint = overlayWindow.PointToScreen(localPos);
            onLeftClick(localPos, screenPoint);
        };

        overlayWindow.AddHandler(
            InputElement.KeyDownEvent,
            (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    logger.LogInformation("Coordinate capture canceled by user (Escape)");
                    tcs.TrySetResult(null);
                }
            },
            RoutingStrategies.Tunnel | RoutingStrategies.Bubble);

        overlayWindow.Closed += (_, _) =>
        {
            if (!tcs.Task.IsCompleted)
            {
                tcs.TrySetResult(null);
            }
        };
    }

    private sealed class DragCaptureState
    {
        public (int X, int Y)? CapturedStart { get; set; }
    }

    private static Window? GetMainWindow()
    {
        return Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
    }

    private static IReadOnlyList<Screen> GetAvailableScreens(Window? mainWindow)
    {
        if (mainWindow?.Screens.All is { Count: > 0 } screens)
        {
            return screens;
        }

        return [];
    }
}
