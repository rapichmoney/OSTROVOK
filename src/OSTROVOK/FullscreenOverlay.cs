using OSTROVOK.Services;
using System.Windows.Threading;

namespace OSTROVOK;

public partial class MainWindow
{
    private WindowInterop.ForegroundEvent? foregroundListener;
    private IntPtr foregroundHook;
    private bool fullscreenTargetActive;
    private bool fullscreenOverlayActive;
    private bool overlayRefreshQueued;

    private void StartFullscreenOverlay()
    {
        foregroundListener = OnForegroundChanged;
        foregroundHook = WindowInterop.WatchForeground(foregroundListener);
        IsVisibleChanged += OverlayVisibilityChanged;
        RefreshFullscreenOverlay();
    }

    private void StopFullscreenOverlay()
    {
        IsVisibleChanged -= OverlayVisibilityChanged;
        if (foregroundHook != IntPtr.Zero) WindowInterop.UnhookWinEvent(foregroundHook);
        foregroundHook = IntPtr.Zero;
        foregroundListener = null;
    }

    private void OverlayVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (IsVisible) RefreshFullscreenOverlay();
    }

    private void OnForegroundChanged(IntPtr hook, uint eventId, IntPtr hwnd,
        int objectId, int childId, uint threadId, uint eventTime)
    {
        // Out-of-context events arrive on our UI thread. Leave the native callback
        // before WPF changes the window order, and coalesce Alt+Tab bursts.
        if (closing || overlayRefreshQueued || !IsVisible) return;
        overlayRefreshQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            overlayRefreshQueued = false;
            RefreshFullscreenOverlay();
        }));
    }

    private void RefreshFullscreenOverlay()
    {
        if (IsolatedMode || closing || draggingWindow || hiding || handle == IntPtr.Zero) return;
        // The normal shell tick also covers F11 and display changes on the same HWND.
        ApplyFullscreenPresentation(clipFullscreen ? IntPtr.Zero : WindowInterop.FullscreenTarget(handle));
    }

    private void ApplyFullscreenPresentation(IntPtr target)
    {
        fullscreenTargetActive = target != IntPtr.Zero;
        bool hide = fullscreenTargetActive && settings.HideInFullscreen;
        fullscreenOverlayActive = fullscreenTargetActive && !hide;
        bool above = settings.Topmost || fullscreenOverlayActive;
        if (Topmost != above) Topmost = above;
        if (hiddenByFullscreen != hide)
        {
            hiddenByFullscreen = hide;
            Opacity = hide ? 0 : 1;
            IsHitTestVisible = !hide;
            if (settings.AdaptiveGlass) SyncGlass();
            RefreshPlaybackWork();
            UpdateIdleGlow();
        }
        if (fullscreenOverlayActive && IsVisible && WindowState != WindowState.Minimized)
            WindowInterop.RaiseOverlay(handle, target);
    }
}
