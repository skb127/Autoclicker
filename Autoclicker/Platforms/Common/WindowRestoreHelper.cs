using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Autoclicker.Platforms.Common;

/// <summary>
/// Restores a <see cref="Window"/>'s visibility state and screen position after it has been hidden
/// for a full-screen overlay. Re-checks position shortly after <c>Show()</c> so Wayland/XWayland
/// compositors (such as COSMIC) that relocate re-mapped windows on <c>ConfigureNotify</c> snap back
/// to the user's original position.
/// </summary>
internal static class WindowRestoreHelper
{
    private const int PostMapRestoreDelayMs = 80;

    /// <summary>
    /// Shows and activates <paramref name="window"/> if it was previously visible, restoring its
    /// <see cref="WindowState"/> and <see cref="Window.Position"/> both immediately and once after
    /// asynchronous window-manager mapping completes.
    /// </summary>
    public static void RestoreWindow(
        Window? window,
        bool wasVisible,
        WindowState savedWindowState,
        PixelPoint? savedPosition)
    {
        if (window is null || !wasVisible)
        {
            return;
        }

        if (savedWindowState == WindowState.Normal && savedPosition is { } preShowPos)
        {
            window.Position = preShowPos;
        }

        window.Show();
        ApplySavedStateAndPosition(window, savedWindowState, savedPosition);
        window.Activate();

        // X11/XWayland compositors apply placement rules asynchronously after MapRequest and notify
        // Avalonia via ConfigureNotify a few frames later. Re-check once after mapping settles so
        // the window returns to savedPosition if the compositor relocated it.
        if (savedWindowState == WindowState.Maximized || savedPosition is not null)
        {
            DispatcherTimer.RunOnce(
                () =>
                {
                    if (!window.IsVisible)
                    {
                        return;
                    }

                    ApplySavedStateAndPosition(window, savedWindowState, savedPosition);
                },
                TimeSpan.FromMilliseconds(PostMapRestoreDelayMs),
                DispatcherPriority.Background);
        }
    }

    private static void ApplySavedStateAndPosition(
        Window window,
        WindowState savedWindowState,
        PixelPoint? savedPosition)
    {
        if (savedWindowState == WindowState.Maximized &&
            window.WindowState != WindowState.Maximized)
        {
            window.WindowState = WindowState.Maximized;
        }
        else if (savedWindowState == WindowState.Normal &&
                 savedPosition is { } pos &&
                 window.Position != pos)
        {
            window.Position = pos;
        }
    }
}
