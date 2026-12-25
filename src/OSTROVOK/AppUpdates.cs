using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Threading;
using System.Windows.Media;
using OSTROVOK.Services;

namespace OSTROVOK;

public partial class MainWindow
{
    private readonly AppUpdateService appUpdates = new();
    private AppRelease? availableRelease;
    private bool checkingUpdate, installingUpdate;
    private bool updateDownloadComplete, updateCheckmarkAnimationStarted;
    private bool updateSuccessNoticeActive;
    private string updateSuccessVersion = "";
    private readonly DispatcherTimer updateSuccessTimer = new() { Interval = TimeSpan.FromSeconds(7) };
    private int updateDownloadPercent;
    private DateTime nextUpdateCheck = DateTime.UtcNow.AddSeconds(8), postponeUpdateUntil;
    private string updateDetail = "", updateStatus = "Проверка обновлений ещё не выполнялась";
    private bool UpdateNoticeActive => updateSuccessNoticeActive || availableRelease != null && (installingUpdate || DateTime.UtcNow >= postponeUpdateUntil && !telegramNoticeActive && !clipboardNoticeActive);
    internal string UpdateStatus => updateStatus;
    internal void ShowUpdateSuccessNotice(Version version)
    {
        updateSuccessNoticeActive = true;
        updateSuccessVersion = version.ToString(3);
        updateCheckmarkAnimationStarted = false;
        updateSuccessTimer.Stop();
        updateSuccessTimer.Tick -= ExpireUpdateSuccessNotice;
        updateSuccessTimer.Tick += ExpireUpdateSuccessNotice;
        updateSuccessTimer.Start();
        UpdateCompactNotification(true);
    }

    private void ExpireUpdateSuccessNotice(object? sender, EventArgs e)
    {
        DismissUpdateSuccessNotice();
    }

    private void DismissUpdateSuccessNotice()
    {
        if (!updateSuccessNoticeActive) return;
        updateSuccessTimer.Stop();
        updateSuccessNoticeActive = false;
        UpdateCompactNotification(true);
    }
    internal async Task CheckAppUpdatesAsync(bool manual = false)
    {
        if (IsolatedMode || checkingUpdate || installingUpdate || closing || !manual && !settings.CheckUpdates) return;
        checkingUpdate = true; nextUpdateCheck = DateTime.UtcNow.AddHours(4);
        App.Diagnostics?.Event(DiagnosticEvent.UpdateCheckStarted, DiagnosticArea.Updates);
        try
        {
            availableRelease = await appUpdates.CheckAsync();
            updateStatus = availableRelease == null ? "Установлена последняя версия" : "Доступна OSTROVOK " + availableRelease.Version;
            if (manual) postponeUpdateUntil = DateTime.MinValue;
            updateDetail = "Настройки сохранятся";

            UpdateCompactNotification(true);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or KeyNotFoundException)
        { App.Diagnostics?.Error(DiagnosticArea.Updates, ex); updateStatus = "Не удалось проверить обновления. Повторите позже."; }
        finally { checkingUpdate = false; }
    }
    private void RenderUpdateNotice()
    {
        if (compactNoticeSignature != "update")
        {
            StopTelegramPlaneFlight();
            CompactCardGhostIcon.BeginAnimation(OpacityProperty, null);
            CompactCardGhostIcon.Opacity = 0;
        }
        compactNotificationWidth = Math.Min(530, Services.WindowInterop.WorkArea(handle).Width - 16);
        string title = updateSuccessNoticeActive ? "Обновлено до " + updateSuccessVersion : installingUpdate ? "Обновляем OSTROVOK" : "Обновление " + availableRelease!.Version;
        CompactCardIcon.Data = Geometry.Parse("M 12,2 L 12,17 M 6,11 L 12,17 L 18,11 M 3,20 L 3,23 L 21,23 L 21,20");
        CompactCardIcon.Stroke = (Brush)FindResource("Ink"); CompactCardIcon.Fill = Brushes.Transparent;
        CompactCardIcon.Opacity = 1; CompactCardIcon.RenderTransform = Transform.Identity;
        bool showCheckmark = updateSuccessNoticeActive || installingUpdate && updateDownloadComplete;
        UpdateRing.Visibility=installingUpdate&&!updateDownloadComplete?Visibility.Visible:Visibility.Collapsed;
        CompactCardIcon.Visibility=installingUpdate&&!showCheckmark?Visibility.Collapsed:Visibility.Visible;
        if (showCheckmark)
        {
            CompactCardIcon.Data = Geometry.Parse("M 3,12 L 9,18 L 21,5");
            CompactCardIcon.Stroke = new SolidColorBrush(Color.FromRgb(0x72, 0xD5, 0x8C));
            if (!updateCheckmarkAnimationStarted)
            {
                updateCheckmarkAnimationStarted = true;
                CompactCardIcon.StrokeDashArray = new DoubleCollection { 28, 28 };
                CompactCardIcon.StrokeDashOffset = 28;
                if (Motion.Enabled)
                    Motion.Tween(CompactCardIcon, System.Windows.Shapes.Shape.StrokeDashOffsetProperty, 0, 360,
                        completed: () => CompactCardIcon.StrokeDashArray = null);
                else CompactCardIcon.StrokeDashArray = null;
            }
        }
        else
        {
            CompactCardIcon.StrokeDashArray = null;
            CompactCardIcon.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty, null);
            CompactCardIcon.StrokeDashOffset = 0;
            CompactCardIcon.Data = Geometry.Parse("M 12,2 L 12,17 M 6,11 L 12,17 L 18,11 M 3,20 L 3,23 L 21,23 L 21,20");
            CompactCardIcon.Stroke = (Brush)FindResource("Ink");
            if(installingUpdate)UpdateRing.SetProgress(updateDownloadPercent);
        }
        CompactCardAction.Content = installingUpdate ? "Установка…" : "Обновить"; CompactCardAction.IsEnabled = !installingUpdate;
        CompactCardAction.Visibility = updateSuccessNoticeActive ? Visibility.Collapsed : Visibility.Visible;
        UpdateLaterButton.Visibility = updateSuccessNoticeActive ? Visibility.Collapsed : Visibility.Visible; UpdateLaterButton.IsEnabled = !installingUpdate;
        if (updateSuccessNoticeActive) CompactCardIcon.Visibility = Visibility.Visible;
        if (updateSuccessNoticeActive) { CompactCardTitle.Text = title; CompactCardText.Text = "Настройки сохранены"; }
        else
        {
            if (CompactCardTitle.Text != title) PolishedMotion.Swap(CompactCardTitle, () => CompactCardTitle.Text = title, 280, 0);
            CompactCardText.Text = updateDetail;
        }
        CompactCardText.ToolTip = CompactCardText.Text;
        NoticeQueueCount.Text = ""; NoticeLifetime.Visibility = Visibility.Collapsed;
        compactNoticeSignature = "update";
    }
    private void PostponeAppUpdate(object sender, RoutedEventArgs e)
    {
        postponeUpdateUntil = DateTime.UtcNow.AddHours(24); UpdateCompactNotification(true);
    }
    internal async Task InstallAppUpdateAsync()
    {
        if (installingUpdate || availableRelease == null || IsolatedMode) return;
        installingUpdate = true; updateDownloadComplete=false; updateCheckmarkAnimationStarted=false; updateDownloadPercent=0; UpdateRing.Progress=0; UpdateCompactNotification(true);
        App.Diagnostics?.Event(DiagnosticEvent.UpdateInstallStarted, DiagnosticArea.Updates);
        try
        {
            string target = Path.GetDirectoryName(Environment.ProcessPath!)!;
            string test = Path.Combine(target, ".ostrovok-write-" + Guid.NewGuid().ToString("N"));
            using (new FileStream(test, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            int last = -1;
            var progress = new Progress<int>(percent =>
            {
                if (percent == last || closing) return; last = percent;
                updateDownloadPercent=percent;
                updateDownloadComplete=percent>=100;
                updateDetail = percent < 100 ? "Скачивание: " + percent + "%" : "Проверяем архив и версию приложения…";
                UpdateCompactNotification(false);
            });
            string stage = await appUpdates.DownloadAsync(availableRelease, progress);
            string folder = Directory.GetParent(stage)!.FullName;
            string script = Path.Combine(folder, "apply-update.ps1"), plan = Path.Combine(folder, "plan.json");
            using (var resource = typeof(App).Assembly.GetManifestResourceStream("OSTROVOK.tools.apply-update.ps1")!)
            using (var file = File.Create(script)) resource.CopyTo(file);
            using var own = Process.GetCurrentProcess();
            File.WriteAllText(plan, JsonSerializer.Serialize(new { stage, target, pid = own.Id, started = own.StartTime.ToUniversalTime().ToString("O"), version = availableRelease.Version.ToString(), restart = true }));
            var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            foreach (string argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, "-PlanFile", plan }) start.ArgumentList.Add(argument);
            using var helper = Process.Start(start) ?? throw new IOException("Не запущен установщик");
            updateDetail = "Перезапускаем приложение…"; UpdateCompactNotification(false);
            preferences?.Close(); SaveSettings(); Close();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or TaskCanceledException or System.ComponentModel.Win32Exception or InvalidOperationException or InvalidDataException)
        {
            App.Diagnostics?.Error(DiagnosticArea.Updates, ex);
            installingUpdate = false; updateDownloadComplete=false; updateCheckmarkAnimationStarted=false; updateDetail = "Не удалось установить. Проверьте соединение и доступ к папке приложения.";
            updateStatus = updateDetail; UpdateCompactNotification(true);
        }
    }
}
