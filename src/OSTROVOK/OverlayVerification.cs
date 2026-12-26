namespace OSTROVOK;

public partial class MainWindow
{
    private void VerifyFullscreenOverlay(Action<string, bool> check)
    {
        var previousTopmost = settings.Topmost;
        var previousHidden = settings.HideInFullscreen;
        var area = Services.WindowInterop.MonitorArea(handle);
        var fixture = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, Topmost = true, Left = area.Left, Top = area.Top,
            Width = area.Width, Height = area.Height
        };
        try
        {
            settings.Topmost = false;
            settings.HideInFullscreen = false;
            Topmost = false;
            fixture.Show();
            fixture.Activate();
            var target = new System.Windows.Interop.WindowInteropHelper(fixture).Handle;
            check("borderless window covers the island monitor", Services.WindowInterop.CoversMonitor(handle, target));
            var focus = GetForegroundWindow();
            bool wasAbove = Services.WindowInterop.IsAbove(handle, target);
            ApplyFullscreenPresentation(target);
            check("overlay raises without activation", !wasAbove && Topmost && IsHitTestVisible && Opacity == 1 &&
                Services.WindowInterop.IsAbove(handle, target) && focus == GetForegroundWindow());
            YieldFullscreenToCapture(target);
            check("capture stays above the island without hiding it", IsHitTestVisible && Opacity == 1 &&
                !fullscreenOverlayActive && Services.WindowInterop.IsAbove(target, handle) && focus == GetForegroundWindow());
            settings.HideInFullscreen = true;
            ApplyFullscreenPresentation(target);
            check("opt-out hides the overlay and releases hit testing", hiddenByFullscreen && !IsHitTestVisible && Opacity == 0);
            fixture.Height = area.Height / 2;
            check("ordinary windows do not trigger fullscreen mode", !Services.WindowInterop.CoversMonitor(handle, target));
            ApplyFullscreenPresentation(IntPtr.Zero);
            check("leaving fullscreen restores desktop preference", !Topmost && IsHitTestVisible && Opacity == 1);
        }
        finally
        {
            fixture.Close();
            settings.Topmost = previousTopmost;
            settings.HideInFullscreen = previousHidden;
            ApplyFullscreenPresentation(IntPtr.Zero);
        }
    }
}
