using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;

namespace Autoclicker.Platforms.Linux;

/// <summary>
/// Configures full-screen X11/XWayland overlay windows with <c>override_redirect = 1</c> so Wayland
/// compositors (such as COSMIC <c>cosmic-comp</c> and GNOME <c>mutter</c>) place each monitor's overlay
/// at its exact global monitor coordinates instead of centering all overlays on the currently active monitor.
/// <para>
/// Because Wayland compositors do not assign <c>wl_keyboard</c> focus to unmanaged
/// <c>override_redirect = 1</c> X11 windows when no managed X11 window is visible, this helper also
/// manages an invisible 1×1 managed focus-proxy window underneath the overlays (plus an
/// <c>XQueryKeymap</c> fallback poller) so <c>Escape</c> is delivered reliably across all monitors.
/// </para>
/// </summary>
internal static partial class X11OverlayWindowHelper
{
    private const ulong CwOverrideRedirect = 1UL << 9;
    private const int RevertToParent = 2;

    // X11 keysym for Escape
    private const nuint XK_Escape = 0xff1b;

    // Polling interval for XQueryKeymap (ms). Short enough to feel instant, long enough not to spin.
    private const int KeyPollIntervalMs = 20;

    [StructLayout(LayoutKind.Sequential)]
    private struct XSetWindowAttributes
    {
        public IntPtr background_pixmap;
        public IntPtr background_pixel;
        public IntPtr border_pixmap;
        public IntPtr border_pixel;
        public int bit_gravity;
        public int win_gravity;
        public int backing_store;
        public IntPtr backing_planes;
        public IntPtr backing_pixel;
        public int save_under;
        public IntPtr event_mask;
        public IntPtr do_not_propagate_mask;
        public int override_redirect;
        public IntPtr colormap;
        public IntPtr cursor;
    }

    [LibraryImport("libX11.so.6", StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr XOpenDisplay(string? display);

    [LibraryImport("libX11.so.6")]
    private static partial int XCloseDisplay(IntPtr display);

    [LibraryImport("libX11.so.6")]
    private static partial int XChangeWindowAttributes(
        IntPtr display,
        IntPtr w,
        ulong valuemask,
        ref XSetWindowAttributes attributes);

    [LibraryImport("libX11.so.6")]
    private static partial int XMoveResizeWindow(
        IntPtr display,
        IntPtr w,
        int x,
        int y,
        uint width,
        uint height);

    [LibraryImport("libX11.so.6")]
    private static partial int XRaiseWindow(IntPtr display, IntPtr w);

    [LibraryImport("libX11.so.6")]
    private static partial int XSetInputFocus(IntPtr display, IntPtr focus, int revertTo, IntPtr time);

    [LibraryImport("libX11.so.6")]
    private static partial int XFlush(IntPtr display);

    /// <summary>
    /// Returns the X11 keycode (<c>KeyCode</c>, unsigned char) for the given keysym.
    /// Returns 0 if the mapping cannot be found.
    /// </summary>
    [LibraryImport("libX11.so.6")]
    private static partial byte XKeysymToKeycode(IntPtr display, nuint keysym);

    /// <summary>
    /// Fills a 32-byte (256-bit) buffer representing the pressed state of every key on the keyboard.
    /// </summary>
    [LibraryImport("libX11.so.6")]
    private static unsafe partial int XQueryKeymap(IntPtr display, byte* keysReturn);

    /// <summary>
    /// Marks <paramref name="window"/> as an X11 override-redirect window before it is mapped and
    /// sets its explicit physical screen geometry so XWayland/X11 window managers never relocate or
    /// stack multi-monitor overlays onto a single screen.
    /// </summary>
    public static void ConfigureOverrideRedirect(
        Window window,
        int x,
        int y,
        int width,
        int height,
        ILogger? logger = null)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        try
        {
            if (window.TryGetPlatformHandle()?.Handle is not { } xid || xid == IntPtr.Zero)
            {
                return;
            }

            IntPtr display = XOpenDisplay(null);
            if (display == IntPtr.Zero)
            {
                return;
            }

            try
            {
                var attrs = new XSetWindowAttributes
                {
                    override_redirect = 1
                };
                _ = XChangeWindowAttributes(display, xid, CwOverrideRedirect, ref attrs);

                if (width > 0 && height > 0)
                {
                    _ = XMoveResizeWindow(display, xid, x, y, (uint)width, (uint)height);
                }

                _ = XFlush(display);
            }
            finally
            {
                _ = XCloseDisplay(display);
            }
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Could not set X11 override_redirect on overlay window");
        }
    }

    /// <summary>
    /// Chooses the top-left position of the screen containing <paramref name="referenceWindow"/>
    /// (falling back to the first available screen) so the invisible focus-proxy window sits
    /// cleanly underneath an active overlay.
    /// </summary>
    public static PixelPoint? ResolveFocusProxyPosition(
        IReadOnlyList<Screen> screens,
        Window? referenceWindow)
    {
        if (screens.Count == 0)
        {
            return null;
        }

        if (referenceWindow is not null)
        {
            var anchor = new PixelPoint(
                referenceWindow.Position.X + (int)(referenceWindow.Bounds.Width / 2),
                referenceWindow.Position.Y + (int)(referenceWindow.Bounds.Height / 2));

            foreach (var screen in screens)
            {
                if (screen.Bounds.Contains(anchor))
                {
                    return screen.Bounds.Position;
                }
            }
        }

        return screens[0].Bounds.Position;
    }

    /// <summary>
    /// Creates and shows an invisible 1×1 managed X11 window on Linux so the Wayland compositor keeps
    /// <c>wl_keyboard</c> focus on XWayland even when <c>MainWindow</c> is hidden and all visual
    /// overlays use <c>override_redirect = 1</c>. Returns <c>null</c> on non-Linux platforms.
    /// </summary>
    public static Window? CreateAndShowManagedFocusProxy(
        PixelPoint? position,
        Action onEscapePressed,
        ILogger? logger = null)
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        var proxy = new Window
        {
            Width = 1,
            Height = 1,
            MinWidth = 1,
            MinHeight = 1,
            MaxWidth = 1,
            MaxHeight = 1,
            SystemDecorations = SystemDecorations.None,
            CanResize = false,
            ShowInTaskbar = false,
            Topmost = false,
            Focusable = true,
            IsHitTestVisible = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Position = position ?? new PixelPoint(0, 0),
            TransparencyLevelHint =
            [
                WindowTransparencyLevel.Transparent,
                WindowTransparencyLevel.None
            ],
            Background = Brushes.Transparent,
            Content = new Grid
            {
                Focusable = true,
                Background = Brushes.Transparent,
                IsHitTestVisible = false
            }
        };

        proxy.AddHandler(
            InputElement.KeyDownEvent,
            (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    onEscapePressed();
                }
            },
            RoutingStrategies.Tunnel | RoutingStrategies.Bubble);

        proxy.Show();
        proxy.Activate();
        proxy.Focus();

        logger?.LogDebug("Shown managed X11 focus-proxy window at {Position}", proxy.Position);
        return proxy;
    }

    /// <summary>
    /// Raises all <paramref name="overlayWindows"/> above any managed focus-proxy window, assigns
    /// X11 input focus to <paramref name="focusTarget"/> (the managed focus-proxy on Linux, or the
    /// primary overlay), and starts an <c>XQueryKeymap</c> fallback poller for <c>Escape</c>.
    /// </summary>
    public static IDisposable? AcquireKeyboardFocus(
        IReadOnlyList<Window> overlayWindows,
        Window? focusTarget,
        ILogger? logger = null,
        Action? onEscapePressed = null)
    {
        if (!OperatingSystem.IsLinux() || focusTarget is null)
        {
            return null;
        }

        try
        {
            IntPtr display = XOpenDisplay(null);
            if (display == IntPtr.Zero)
            {
                logger?.LogWarning("X11 AcquireKeyboardFocus: XOpenDisplay returned null");
                return null;
            }

            // Ensure override-redirect overlays remain stacked above the managed focus-proxy window.
            foreach (var overlay in overlayWindows)
            {
                if (overlay.TryGetPlatformHandle()?.Handle is { } overlayXid && overlayXid != IntPtr.Zero)
                {
                    _ = XRaiseWindow(display, overlayXid);
                }
            }

            if (focusTarget.TryGetPlatformHandle()?.Handle is { } xid && xid != IntPtr.Zero)
            {
                _ = XSetInputFocus(display, xid, RevertToParent, IntPtr.Zero);
            }

            _ = XFlush(display);

            focusTarget.Activate();
            focusTarget.Focus();

            byte escapeKeycode = XKeysymToKeycode(display, XK_Escape);
            logger?.LogDebug(
                "X11 keyboard focus assigned to target (xid=0x{Xid:X}), Escape keycode={EscapeKeycode}",
                focusTarget.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero,
                escapeKeycode);

            var lease = new KeyboardFocusLease(display, escapeKeycode, onEscapePressed, logger);
            lease.StartPollingThread();
            return lease;
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Could not acquire X11 keyboard focus for overlay window");
            return null;
        }
    }

    private sealed class KeyboardFocusLease : IDisposable
    {
        private IntPtr _display;
        private readonly byte _escapeKeycode;
        private readonly Action? _onEscapePressed;
        private readonly ILogger? _logger;
        private volatile bool _disposed;
        private Thread? _pollThread;

        public KeyboardFocusLease(
            IntPtr display,
            byte escapeKeycode,
            Action? onEscapePressed,
            ILogger? logger)
        {
            _display = display;
            _escapeKeycode = escapeKeycode;
            _onEscapePressed = onEscapePressed;
            _logger = logger;
        }

        public void StartPollingThread()
        {
            if (_escapeKeycode == 0 || _onEscapePressed is null)
            {
                return;
            }

            _pollThread = new Thread(PollLoop)
            {
                IsBackground = true,
                Name = "X11EscapeKeyPoller"
            };
            _pollThread.Start();
        }

        private unsafe void PollLoop()
        {
            IntPtr display = _display;
            if (display == IntPtr.Zero || _escapeKeycode == 0) return;

            byte* keysBuffer = stackalloc byte[32];
            bool wasPressed = false;
            int byteIndex = _escapeKeycode / 8;
            byte bitMask = (byte)(1 << (_escapeKeycode % 8));

            _logger?.LogDebug("X11EscapeKeyPoller thread started (keycode={Keycode})", _escapeKeycode);

            try
            {
                while (!_disposed)
                {
                    Thread.Sleep(KeyPollIntervalMs);
                    if (_disposed) break;

                    _ = XQueryKeymap(display, keysBuffer);

                    bool isPressed = (keysBuffer[byteIndex] & bitMask) != 0;

                    if (isPressed && !wasPressed)
                    {
                        _logger?.LogInformation(
                            "X11 Escape key detected via XQueryKeymap polling — canceling overlay");

                        if (_onEscapePressed is not null)
                        {
                            Dispatcher.UIThread.Post(_onEscapePressed);
                        }
                    }

                    wasPressed = isPressed;
                }
            }
            catch (Exception ex) when (!_disposed)
            {
                _logger?.LogWarning(ex, "X11EscapeKeyPoller thread exited unexpectedly");
            }

            _logger?.LogDebug("X11EscapeKeyPoller thread stopped");
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            // Wait for PollLoop to exit before closing the X11 Display connection so
            // XQueryKeymap never touches a freed Display*.
            _pollThread?.Join(millisecondsTimeout: 100);

            IntPtr display = _display;
            _display = IntPtr.Zero;

            if (display != IntPtr.Zero)
            {
                try
                {
                    _ = XCloseDisplay(display);
                }
                catch
                {
                    // Ignore display close errors during shutdown
                }
            }
        }
    }
}
