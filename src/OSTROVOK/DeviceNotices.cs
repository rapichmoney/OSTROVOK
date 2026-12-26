using System.ComponentModel;
using System.Threading;
using System.Windows.Media;
using System.Windows.Threading;
using OSTROVOK.Services;

namespace OSTROVOK;

public partial class MainWindow
{
    private readonly UsbIphoneConnections usbConnections = new();
    private readonly CancellationTokenSource usbCancellation = new();
    private readonly DispatcherTimer usbPoll = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly DispatcherTimer usbDebounce = new() { Interval = TimeSpan.FromMilliseconds(650) };
    private readonly DispatcherTimer deviceNoticeTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private bool usbScanning, usbScanAgain, deviceNoticeActive, deviceNoticePaused;
    private int usbRetries;
    private bool deviceNoticeVpn,deviceNoticeConnected;
    private string deviceNoticeName="";
    private bool DeviceNoticeVisible => deviceNoticeActive && !UpdateNoticeActive && !telegramNoticeActive && !(clipboardNoticeActive && settings.ClipboardNotifications);

    private string connectedPlayer = "", playerBanner = "";
    private long lastPlayerSeen;

    private void ObservePlayerConnection(string source, long now)
    {
        string player = MediaService.CanonicalSource(source) switch
        {
            "ru.yandex.desktop.music" or "yandex.web" => "Яндекс Музыка",
            _ when source.Contains("spotify", StringComparison.OrdinalIgnoreCase) => "Spotify",
            _ => ""
        };
        if (player.Length == 0)
        {
            if (now - lastPlayerSeen >= 8000) connectedPlayer = "";
            return;
        }
        lastPlayerSeen = now;
        if (connectedPlayer == player) return;
        if (!settings.PlayerConnectionNotices || !PlaybackSurfaceVisible || clipMode || hiddenByFullscreen)
        {
            connectedPlayer = player;
            return;
        }
        if (HasPrimaryCompactNotification || draggingWindow || shellMoving) return;
        connectedPlayer = player;
        playerBanner = player;
        deviceNoticeVpn = false;
        deviceNoticeActive = true;
        deviceNoticeTimer.Stop();
        deviceNoticeTimer.Interval = TimeSpan.FromMilliseconds(2400);
        deviceNoticeTimer.Start();
        UpdateClipboardNoticeVisibility();
        if (Motion.Enabled && DeviceNoticeVisible)
            Motion.Pop(CompactCardBrand, .74, 420);
    }

    private void InitializeDeviceNotices()
    {
        deviceNoticeTimer.Tick += DismissDeviceNotice;
        usbPoll.Tick += async (_, _) => await ScanUsbAsync();
        usbDebounce.Tick += async (_, _) =>
        {
            usbDebounce.Stop();
            await ScanUsbAsync();
            if (!closing && usbRetries-- > 0) { usbDebounce.Interval = TimeSpan.FromSeconds(2); usbDebounce.Start(); }
        };
        if (IsolatedMode) return;
        InitializeVpnNotices();
        StartBluetoothNotices();
        usbPoll.Start();
        _ = ScanUsbAsync();
    }

    private void UsbDevicesChanged()
    {
        if (closing || IsolatedMode) return;
        usbRetries = 3;
        usbDebounce.Stop(); usbDebounce.Interval = TimeSpan.FromMilliseconds(650); usbDebounce.Start();
    }

    private async Task ScanUsbAsync()
    {
        if (closing) return;
        if (usbScanning) { usbScanAgain = true; return; }
        usbScanning = true;
        try
        {
            do
            {
                usbScanAgain = false;
                var token = usbCancellation.Token;
                var identities = await Task.Run(() => UsbIphoneMonitor.ReadConnected(token), token);
                if (!closing) ApplyUsbSnapshot(identities);
            } while (usbScanAgain && !closing);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is Win32Exception or System.Runtime.InteropServices.ExternalException or InvalidOperationException)
        { App.Diagnostics?.Error(DiagnosticArea.Devices, ex); }
        finally { usbScanning = false; }
    }

    private void ShowIphoneNotice()
    {
        if (closing) return;
        volumeNotice = null; bluetoothNotice = null;
        deviceNoticeTimer.Stop(); deviceNoticeActive = true;
        playerBanner = "";
        deviceNoticeTimer.Interval = TimeSpan.FromSeconds(5);
        deviceNoticeVpn=false;
        App.Diagnostics?.Event(DiagnosticEvent.UsbNoticeShown, DiagnosticArea.Devices, usbConnections.Count);
        UpdateClipboardNoticeVisibility();
    }

    private void ApplyUsbSnapshot(string[] identities)
    {
        int before = usbConnections.Count;
        int arrived = usbConnections.Observe(identities);
        UsbPhoneStatus.Visibility = usbConnections.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UsbPhoneStatus.ToolTip = usbConnections.Count > 1 ? "iPhone по USB: " + usbConnections.Count : "iPhone подключён по USB";
        if (before != usbConnections.Count)
        {
            App.Diagnostics?.Event(DiagnosticEvent.UsbConnectionCount, DiagnosticArea.Devices, usbConnections.Count);
            if (IsLoaded && !expanded && !HasCompactNotification) UpdateCompactNotification(true);
        }
        if (arrived > 0) ShowIphoneNotice();
        else if (usbConnections.Count == 0 && deviceNoticeActive && volumeNotice == null && bluetoothNotice == null && !deviceNoticeVpn && playerBanner.Length == 0) DismissDeviceNotice(this, EventArgs.Empty);
    }

    private void OpenIphoneStatus(object sender, RoutedEventArgs e)
    {
        if (usbConnections.Count > 0) ShowIphoneNotice();
        e.Handled = true;
    }

    private void DismissDeviceNotice(object? sender, EventArgs e)
    {
        deviceNoticeTimer.Stop(); deviceNoticeActive = false; playerBanner = ""; volumeNotice = null; bluetoothNotice = null;
        UpdateClipboardNoticeVisibility();
    }

    private void RenderDeviceNotice()
    {
        StopTelegramPlaneFlight();
        Motion.ClearContentMotion(CompactCardTitle); Motion.ClearContentMotion(CompactCardText); Motion.ClearContentMotion(CompactCardIcon);
        PolishedMotion.CancelSwap(CompactCardTitle); PolishedMotion.CancelSwap(CompactCardText);
        CompactCardTitle.Text = deviceNoticeVpn?deviceNoticeConnected?"VPN подключён":"VPN отключён":"iPhone подключён";
        CompactCardText.Text = deviceNoticeVpn?deviceNoticeName:"По USB";
        if(InlineVpnNotice)
        {
            CompactCardTitle.Inlines.Add(" · ");
            CompactCardTitle.Inlines.Add(new System.Windows.Documents.Run(deviceNoticeName)
                { Foreground=CompactCardText.Foreground });
        }
        CompactCardIcon.Data = Geometry.Parse(deviceNoticeVpn?"M 5,11 L 19,11 L 19,23 L 5,23 Z M 8,11 L 8,7 A 4,4 0 0 1 16,7 L 16,11 M 12,16 L 12,19":"M 7,1 L 17,1 Q 20,1 20,4 L 20,22 Q 20,25 17,25 L 7,25 Q 4,25 4,22 L 4,4 Q 4,1 7,1 Z M 9,4 L 15,4 M 10,22 L 14,22");
        if (playerBanner.Length > 0)
        {
            CompactCardTitle.Text = playerBanner == "Spotify" ? "Spotify подключён" : "Яндекс Музыка подключена";
            CompactCardText.Text = !settings.LyricsEnabled ? "Поиск текста выключен"
                : settings.ReadAlong ? "Read Along включён" : "Read Along выключен";
            CompactCardIcon.Visibility = Visibility.Collapsed;
            CompactCardBrand.Source = NotificationBrandIcons.Get(playerBanner == "Spotify" ? "spotify" : "yandex-music");
            CompactCardBrand.Visibility = Visibility.Visible;
        }
        if (volumeNotice != null) RenderVolumeNotice();
        CompactCardIcon.Stroke = (Brush)FindResource("Ink"); CompactCardIcon.Fill = Brushes.Transparent;
        CompactCardIcon.StrokeDashArray = null; CompactCardIcon.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty, null); CompactCardIcon.StrokeDashOffset = 0;
        CompactCardGhostIcon.BeginAnimation(OpacityProperty, null); CompactCardGhostIcon.Opacity = 0;
        CompactCardAction.Visibility = Visibility.Collapsed;
        RenderBluetoothNotice();
        NoticeQueueCount.Text = ""; NoticeLifetime.Visibility = Visibility.Collapsed;
        NoticeLifetimeScale.ApplyAnimationClock(ScaleTransform.ScaleXProperty, null); noticeLifetimeClock = null;
        compactNotificationWidth = bluetoothNotice != null ? 460 : deviceNoticeVpn ? 440 : 360; compactNoticeSignature = deviceNoticeVpn?"vpn-state":"iphone-usb";
        if (playerBanner.Length > 0) compactNoticeSignature = "player-" + playerBanner;
        if (!deviceNoticeTimer.IsEnabled && !deviceNoticePaused&&!deviceNoticeVpn) deviceNoticeTimer.Start();
    }

    private void StopDeviceNotices()
    {
        StopVpnNotices();
        StopBluetoothNotices();
        usbPoll.Stop(); usbDebounce.Stop(); deviceNoticeTimer.Stop(); usbCancellation.Cancel();
        usbCancellation.Dispose();
    }
}
