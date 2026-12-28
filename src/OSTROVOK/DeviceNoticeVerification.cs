namespace OSTROVOK;

public partial class MainWindow
{
    private async Task VerifyDeviceNoticeAsync(Action<string, bool, string> check, string output)
    {
        bool reduced = Motion.Reduced;
        Motion.Reduced = false;
        SetExpanded(false); await AwaitShellAsync();
        int tab = Navigation.SelectedIndex, entries = clipboard.Count;
        ApplyUsbSnapshot(["USB\\VID_05AC&PID_12A8\\test-phone"]); await AwaitShellAsync(); UpdateLayout();
        check("an iPhone already connected on startup triggers a notice", DeviceNoticeVisible && usbConnections.Count == 1 && UsbPhoneStatus.Visibility == Visibility.Visible, "");
        check("iPhone notice uses a static phone icon without an action button", DeviceNoticeVisible && CompactCard.IsVisible && CompactCardTitle.Text == "iPhone подключён" && CompactCardText.Text == "По USB" && CompactCardAction.Visibility == Visibility.Collapsed && !CompactCardIcon.HasAnimatedProperties && !CompactCard.HasAnimatedProperties && !shellMoving && CompactSnapshot.Source == null, "");
        check("device notification does not navigate or use clipboard history", Navigation.SelectedIndex == tab && clipboard.Count == entries, "");
        check("device notification hides playback header and fits available space", Header.Visibility == Visibility.Collapsed && CompactCardTitle.ActualWidth > 100 && Height <= CompactPresentationHeight + .1, "");
        await Task.Delay(100); Capture(Path.Combine(output, "iphone-usb-notice.png"));
        PauseCompactNotificationTimers(); UpdateCompactNotification(false);
        check("hover pauses the USB notice until pointer leaves", !deviceNoticeTimer.IsEnabled, "");
        ResumeCompactNotificationTimers();
        var copied = new ClipboardEntry { Text = "Проверка приоритета" };
        ShowClipboardNotice(copied, "Текст скопирован", copied.Text, 5);
        check("clipboard notifications take priority and restore their action", !DeviceNoticeVisible && CompactCardTitle.Text == "Текст скопирован" && CompactCardAction.Visibility == Visibility.Visible && !deviceNoticeTimer.IsEnabled, "");
        DismissClipboardNotice(this, EventArgs.Empty);
        check("USB notice resumes after another notification", DeviceNoticeVisible && CompactCardTitle.Text == "iPhone подключён" && deviceNoticeTimer.IsEnabled, "");
        SetExpanded(true); await AwaitShellAsync();
        check("USB notice is visible above expanded content without changing tabs", DeviceNoticeVisible && CompactCard.IsVisible && System.Windows.Controls.Grid.GetRow(CompactCard) == 1 && Navigation.SelectedIndex == tab, "");
        DismissDeviceNotice(this, EventArgs.Empty);
        SetExpanded(false); await AwaitShellAsync();
        ShowIphoneNotice();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (deviceNoticeActive && watch.Elapsed < TimeSpan.FromSeconds(6)) await Task.Delay(50);
        await AwaitShellAsync();
        check("USB notice expires after five seconds and restores compact content after the closing animation", !deviceNoticeActive && Header.IsVisible && !CompactCard.IsVisible && !shellMoving && CompactSnapshot.Source == null && watch.Elapsed.TotalSeconds >= 4.9, watch.Elapsed.TotalSeconds.ToString("0.00"));
        UpdateLayout();
        var phoneBounds = UsbPhoneStatus.TransformToAncestor(Header).TransformBounds(new Rect(UsbPhoneStatus.RenderSize));
        check("connected iPhone keeps a visible status icon inside the compact header", UsbPhoneStatus.IsVisible && phoneBounds.Right <= Header.ActualWidth && phoneBounds.Left >= 0, "");
        Capture(Path.Combine(output, "iphone-usb-status.png"));
        UsbPhoneStatus.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        check("clicking phone status reopens its static notification", DeviceNoticeVisible && CompactCardTitle.Text == "iPhone подключён" && !CompactCardIcon.HasAnimatedProperties, "");
        ApplyUsbSnapshot([]); await AwaitShellAsync(); UpdateLayout();
        check("unplugging clears both status icon and stale connection notice", usbConnections.Count == 0 && UsbPhoneStatus.Visibility == Visibility.Collapsed && !deviceNoticeActive && Header.IsVisible, "");
        ApplyVpnSnapshot([]);
        ApplyVpnSnapshot([new OSTROVOK.Services.VpnConnection("test-vpn","Test tunnel")]);await AwaitShellAsync();UpdateLayout();
        check("VPN connection appears as a compact lock status with its connection name",DeviceNoticeVisible&&deviceNoticeVpn&&CompactCardTitle.Text.Contains("VPN подключён")&&CompactCardTitle.Text.Contains("Test tunnel")&&Height<=CompactHeight+.1&&CompactCardText.Visibility==Visibility.Collapsed,"");
        DismissDeviceNotice(this,EventArgs.Empty);ApplyVpnSnapshot([new OSTROVOK.Services.VpnConnection("test-vpn","Test tunnel")]);
        check("a repeated VPN snapshot does not repeat the banner",!deviceNoticeActive,"");
        ApplyVpnSnapshot([]);UpdateLayout();
        check("VPN disconnect restores a matching status banner",DeviceNoticeVisible&&CompactCardTitle.Text.Contains("VPN отключён"),"");
        Capture(Path.Combine(output,"vpn-disconnected.png"));DismissDeviceNotice(this,EventArgs.Empty);
        ApplyVpnSnapshot([new OSTROVOK.Services.VpnConnection("test-vpn","Test tunnel")]);
        SetExpanded(true);await AwaitShellAsync();PauseCompactNotificationTimers();
        check("hover and expanded playback cannot pause the five-second VPN notification",deviceNoticeTimer.IsEnabled,"");
        watch.Restart();while(deviceNoticeActive&&watch.Elapsed<TimeSpan.FromSeconds(6))await Task.Delay(50);
        await Task.Delay(480);
        check("VPN banner expires while the pointer remains over expanded playback",!deviceNoticeActive&&!CompactCard.IsVisible&&expanded,watch.Elapsed.TotalSeconds.ToString("0.00"));
        ResumeCompactNotificationTimers();
        ObservePlayerConnection("ru.yandex.desktop.music", 1000);
        await AwaitShellAsync();
        watch.Restart();
        while (DeviceNoticeVisible && !CompactCardBrand.IsVisible && watch.ElapsedMilliseconds < 750) await Task.Delay(25);
        check("Yandex connection uses the shared notice", DeviceNoticeVisible && CompactCardTitle.Text == "Яндекс Музыка подключена" && CompactCardIcon.Visibility == Visibility.Collapsed && CompactCardBrand.IsVisible && ReferenceEquals(CompactCardBrand.Source, Services.NotificationBrandIcons.Get("yandex-music")),
            $"notice={DeviceNoticeVisible}, title={CompactCardTitle.Text}, icon={CompactCardIcon.Visibility}, brand={CompactCardBrand.IsVisible}");
        await Task.Delay(650);
        Capture(Path.Combine(output,"player-connected.png"));
        DismissDeviceNotice(this,EventArgs.Empty);
        ObservePlayerConnection("", 2000);
        ObservePlayerConnection("yandex.web", 3000);
        check("track gaps and Yandex source changes do not repeat notice", !deviceNoticeActive, "");
        ObservePlayerConnection("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", 4000);
        check("Spotify session announces the selected player", DeviceNoticeVisible && CompactCardTitle.Text == "Spotify подключён" && CompactCardIcon.Visibility == Visibility.Collapsed && CompactCardBrand.IsVisible && ReferenceEquals(CompactCardBrand.Source, Services.NotificationBrandIcons.Get("spotify")), "");
        PauseCompactNotificationTimers();
        await Task.Delay(2900);
        ResumeCompactNotificationTimers();
        check("player notice expires without closing playback", !deviceNoticeActive && expanded, "");
        ObservePlayerConnection("youtube.bridge", 13000);
        SetExpanded(false); await AwaitShellAsync();
        ObservePlayerConnection("Spotify.exe", 14000);
        await Task.Delay(900);
        Capture(Path.Combine(output,"player-compact.png"));
        check("reconnection announces Spotify again", DeviceNoticeVisible, "");
        DismissDeviceNotice(this,EventArgs.Empty);
        await AwaitShellAsync();
        ShowVolumeNotice(.42, false);
        check("external endpoint volume uses a separate notice", DeviceNoticeVisible &&
            CompactCardTitle.Text == "Громкость" && CompactCardText.Text == "42%" && CompactCardAction.Visibility == Visibility.Collapsed, "");
        DismissDeviceNotice(this, EventArgs.Empty);
        await AwaitShellAsync();
        var headphones = new Services.BluetoothDeviceSnapshot("test-pair", "Тестовые наушники", true, true, null, null, null);
        UpdateBluetoothNotices([]);
        UpdateBluetoothNotices([headphones]);
        check("Bluetooth notice shows the device and a settings action without a fabricated battery percentage",
            DeviceNoticeVisible && CompactCardTitle.Text == "Bluetooth подключён" &&
            CompactCardText.Text == headphones.Name && CompactCardAction.Visibility == Visibility.Visible, "");
        DismissDeviceNotice(this, EventArgs.Empty);
        await AwaitShellAsync();
        UpdateBluetoothNotices([headphones with { BatteryPercent = 19, BatteryReadAtUtc = DateTimeOffset.UtcNow }]);
        check("Bluetooth warns once on a low reported battery", CompactCardTitle.Text == "Низкий заряд Bluetooth" &&
            CompactCardText.Text.Contains("19%"), "");
        DismissDeviceNotice(this, EventArgs.Empty);
        UpdateBluetoothNotices([headphones with { BatteryPercent = 18, BatteryReadAtUtc = DateTimeOffset.UtcNow }]);
        check("Bluetooth low battery warning does not repeat for each update", !deviceNoticeActive, "");
        UpdateBluetoothNotices([]);
        check("Bluetooth connection loss has a distinct notice", DeviceNoticeVisible &&
            CompactCardTitle.Text == "Bluetooth отключён", "");
        DismissDeviceNotice(this, EventArgs.Empty);
        await AwaitShellAsync(); SetExpanded(true); await AwaitShellAsync();
        Motion.Reduced = reduced;
    }
}
