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
        var capture = WindowInterop.CaptureForeground();
        if (capture != IntPtr.Zero)
        {
            YieldFullscreenToCapture(capture);
            return;
        }

        // The normal shell tick also covers F11 and display changes on the same HWND.
        ApplyFullscreenPresentation(clipFullscreen ? IntPtr.Zero : WindowInterop.FullscreenTarget(handle));
    }

    private void YieldFullscreenToCapture(IntPtr capture)
    {
        // Keep the island visible for the capture, with selection and focus on the capture tool.
        if (hiddenByFullscreen) ApplyFullscreenPresentation(IntPtr.Zero);
        fullscreenTargetActive = false;
        fullscreenOverlayActive = false;
        if (!WindowInterop.IsTopmost(capture) && Topmost) Topmost = false;
        if (IsVisible) WindowInterop.YieldToCapture(handle, capture);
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
