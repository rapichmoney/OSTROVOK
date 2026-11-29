using DesktopIsland.Services;

namespace DesktopIsland;

public partial class MainWindow
{
    private WelcomeWindow? welcome;
    private bool firstWelcomePending;

    private void InitializeWelcomeState(bool hadSettings)
    {
        firstWelcomePending = WelcomeProgress.Initialize(settings, hadSettings);
    }

    internal void ShowWelcome(bool restart = false)
    {
        if (closing) return;
        if (welcome == null)
        {
            if (restart) settings.WelcomeStep = 0;
            welcome = new WelcomeWindow(this, settings);
            welcome.Closed += (_, _) => { welcome = null; UpdateIdleGlow(); };
        }
        if (welcome.WindowState == WindowState.Minimized) welcome.WindowState = WindowState.Normal;
        welcome.Show(); welcome.Activate(); idleGlow?.Hide();
    }

    internal void SaveWelcomeStep(int step) { settings.WelcomeStep = Math.Clamp(step, 0, 4); SaveSettings(); }
    internal void CompleteWelcome() { settings.WelcomeVersion = 1; settings.WelcomeStep = 0; settings.SetupVersion = Math.Max(1, settings.SetupVersion); firstWelcomePending = false; SaveSettings(); }
    internal void WelcomePractice() { Reveal(); }
    internal void WelcomeOpenSettings(int page)
    {
        if (welcome != null) welcome.Topmost = false;
        OpenPreferences(page);
        preferences?.Activate();
    }
    internal bool WelcomeMusicConnected => yandexPlayback != null && Environment.TickCount64 - yandexStateAt < 8000;
    internal bool WelcomeNotificationsConnected => telegramNotifications.Connected;
    internal void WelcomeSetClipboard(bool enabled) => SetPrivacyOptions(enabled, settings.DownloadsEnabled);
    internal void WelcomeSetReadAlong(bool enabled) { settings.ReadAlong = enabled; ApplyPreferences(); }
    internal void WelcomeSetTab(int id, bool visible)
    {
        settings.HiddenTabs = DisplayLayout.NormalizeHidden(visible ? settings.HiddenTabs.Where(x => x != id) : settings.HiddenTabs.Append(id));
        ApplyTabVisibility(); SaveSettings();
    }
    internal void WelcomeSetFont(string name) { settings.InterfaceFont = name; ApplyPreferences(); }
}
