namespace DesktopIsland.Services;

internal static class WelcomeProgress
{
    internal static bool Initialize(AppSettings settings, bool hadSettings)
    {
        if (settings.WelcomeVersion == null)
        {
            settings.WelcomeVersion = hadSettings ? 1 : 0;
            if (!hadSettings) settings.ClipboardFeatureVersion = 1;
        }
        settings.WelcomeStep = Math.Clamp(settings.WelcomeStep, 0, 4);
        return settings.WelcomeVersion == 0;
    }
}
