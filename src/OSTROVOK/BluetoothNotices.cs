using System.Windows.Media;
using System.Threading;
using System.Windows.Threading;
using OSTROVOK.Services;

namespace OSTROVOK;

public partial class MainWindow
{
    private readonly BluetoothDeviceMonitor bluetoothMonitor = new();
    private readonly Queue<BluetoothNotice> bluetoothNotices = new();
    private readonly HashSet<string> bluetoothLowBattery = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, BluetoothDeviceSnapshot>? bluetoothSnapshot;
    private BluetoothNotice? bluetoothNotice;
    private sealed class BluetoothNotice(string title, string detail)
    {
        internal string Title { get; } = title;
        internal string Detail { get; set; } = detail;
    }
    private readonly CancellationTokenSource bluetoothChargeLifetime = new();
    internal IReadOnlyList<BluetoothDeviceSnapshot> BluetoothDevices => bluetoothMonitor.Snapshot;

    internal void ShowAirPodsCharge(AirPodsCharge charge)
    {
        QueueBluetoothNotice(new("Заряд AirPods Pro", charge.Summary));
        ShowNextBluetoothNotice();
    }

    private void StartBluetoothNotices()
    {
        bluetoothMonitor.DevicesChanged += OnBluetoothDevicesChanged;
        _ = bluetoothMonitor.StartAsync();
    }

    private void StopBluetoothNotices()
    {
        bluetoothMonitor.DevicesChanged -= OnBluetoothDevicesChanged;
        bluetoothChargeLifetime.Cancel();
        bluetoothChargeLifetime.Dispose();
        _ = bluetoothMonitor.DisposeAsync();
        bluetoothNotices.Clear();
    }

    private void OnBluetoothDevicesChanged(object? sender, IReadOnlyList<BluetoothDeviceSnapshot> connected)
    {
        if (Dispatcher.HasShutdownStarted) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (!closing) UpdateBluetoothNotices(connected);
        }));
    }

    private void UpdateBluetoothNotices(IReadOnlyList<BluetoothDeviceSnapshot> devices)
    {
        var before = bluetoothSnapshot;
        bluetoothSnapshot = new(StringComparer.OrdinalIgnoreCase);
        foreach (var device in devices)
        {
            string key = string.IsNullOrWhiteSpace(device.Address) ? device.Id : device.Address;
            if (device.IsConnected == true) bluetoothSnapshot[key] = device;
            else if (device.IsConnected == null && before?.TryGetValue(key, out var previous) == true)
                bluetoothSnapshot[key] = previous with { BatteryPercent = null, BatteryReadAtUtc = null };
        }
        if (!settings.BluetoothNotifications)
        {
            bluetoothNotices.Clear();
            return;
        }

        if (before != null)
        {
            foreach (var (key, device) in before)
                if (!bluetoothSnapshot.ContainsKey(key))
                {
                    bluetoothLowBattery.Remove(key);
                    QueueBluetoothNotice(new("Bluetooth отключён", device.Name));
                }
        }
        foreach (var (key, device) in bluetoothSnapshot)
        {
            string detail = device.BatteryPercent is int percent ? $"{device.Name} · {percent}%" : device.Name;
            bool low = device.BatteryPercent is <= 20;
            if (device.BatteryPercent is >= 25) bluetoothLowBattery.Remove(key);
            if (before != null && !before.ContainsKey(key))
            {
                var notice = new BluetoothNotice("Bluetooth подключён", detail);
                QueueBluetoothNotice(notice);
                if (!IsolatedMode) _ = AddConnectedAirPodsChargeAsync(key, device, notice, bluetoothChargeLifetime.Token);
            }
            if (low && bluetoothLowBattery.Add(key))
                QueueBluetoothNotice(new("Низкий заряд Bluetooth", detail));
        }
        ShowNextBluetoothNotice();
    }

    private async Task AddConnectedAirPodsChargeAsync(string key, BluetoothDeviceSnapshot device,
        BluetoothNotice notice, CancellationToken token)
    {
        try
        {
            var charge = await AirPodsBattery.ReadNearbyAsync(token, device.Address, device.Name);
            if (charge == null || closing || !settings.BluetoothNotifications ||
                bluetoothSnapshot?.ContainsKey(key) != true) return;
            notice.Detail = charge.Summary;
            if (ReferenceEquals(bluetoothNotice, notice) && DeviceNoticeVisible)
            {
                RenderBluetoothNotice();
                if (deviceNoticeTimer.IsEnabled)
                {
                    deviceNoticeTimer.Stop();
                    deviceNoticeTimer.Start();
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidDataException or
            InvalidOperationException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { }
    }

    private void QueueBluetoothNotice(BluetoothNotice notice)
    {
        if (bluetoothNotices.Count >= 12) bluetoothNotices.Dequeue();
        bluetoothNotices.Enqueue(notice);
    }

    private void ShowNextBluetoothNotice()
    {
        if (!settings.BluetoothNotifications) { bluetoothNotices.Clear(); return; }
        if (closing || draggingWindow || clipMode || !PlaybackSurfaceVisible || HasPrimaryCompactNotification ||
            !bluetoothNotices.TryDequeue(out var next)) return;

        bluetoothNotice = next;
        volumeNotice = null;
        playerBanner = "";
        deviceNoticeVpn = false;
        deviceNoticeActive = true;
        deviceNoticeTimer.Stop();
        deviceNoticeTimer.Interval = TimeSpan.FromSeconds(5);
        deviceNoticeTimer.Start();
        UpdateClipboardNoticeVisibility();
    }

    private void RenderBluetoothNotice()
    {
        if (bluetoothNotice == null) return;
        CompactCardTitle.Text = bluetoothNotice.Title;
        CompactCardText.Text = bluetoothNotice.Detail;
        CompactCardIcon.Data = Geometry.Parse("M 7,7 L 17,17 L 12,22 L 12,2 L 17,7 L 7,17");
        CompactCardAction.Content = "Устройства";
        CompactCardAction.Visibility = Visibility.Visible;
    }
}
