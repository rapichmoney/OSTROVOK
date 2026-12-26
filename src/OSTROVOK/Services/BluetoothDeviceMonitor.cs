using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Storage.Streams;

namespace OSTROVOK.Services;

/// <summary>
/// Observes paired Bluetooth endpoints through Windows device-enumeration APIs.
/// It does not pair, connect, disconnect, or scan for nearby devices.
/// </summary>
internal sealed class BluetoothDeviceMonitor : IAsyncDisposable
{
    private const string ConnectedProperty = "System.Devices.Aep.IsConnected";
    private const string AddressProperty = "System.Devices.Aep.DeviceAddress";
    private const string BatteryProperty = "System.Devices.BatteryLife";
    private static readonly Guid BatteryServiceId = new("0000180F-0000-1000-8000-00805F9B34FB");
    private static readonly Guid BatteryLevelCharacteristicId = new("00002A19-0000-1000-8000-00805F9B34FB");
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan BatteryRefreshInterval = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan BatteryExpiryInterval = TimeSpan.FromMinutes(15);

    private readonly object _gate = new();
    private CancellationTokenSource? _stop;
    private Task? _pollTask;
    private BluetoothDeviceSnapshot[] _snapshot = Array.Empty<BluetoothDeviceSnapshot>();
    private bool _hasSnapshot;
    private readonly Dictionary<string, BatteryCacheEntry> _batteryCache = new(StringComparer.OrdinalIgnoreCase);

    internal event EventHandler<IReadOnlyList<BluetoothDeviceSnapshot>>? DevicesChanged;

    internal IReadOnlyList<BluetoothDeviceSnapshot> Snapshot
    {
        get { lock (_gate) return _snapshot.ToArray(); }
    }

    internal Task StartAsync()
    {
        lock (_gate)
        {
            if (_pollTask is not null)
                return Task.CompletedTask;

            _stop = new CancellationTokenSource();
            var token = _stop.Token;
            _pollTask = Task.Run(() => PollAsync(token), token);
        }

        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        CancellationTokenSource? stop;
        Task? pollTask;
        lock (_gate)
        {
            stop = _stop;
            pollTask = _pollTask;
            _stop = null;
            _pollTask = null;
        }

        if (stop is null)
            return;

        stop.Cancel();
        if (pollTask is not null)
        {
            try { await pollTask.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        stop.Dispose();
    }

    private async Task PollAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(PollInterval);
        bool queryFailed = false;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await RefreshAsync(cancellationToken).ConfigureAwait(false);
                queryFailed = false;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // A missing radio, driver error, or denied device access must not
                // take down the host application or turn a failed query into a disconnect.
                MarkConnectionStateUnknown();
                if (!queryFailed) App.Diagnostics?.Error(DiagnosticArea.Connections, ex);
                queryFailed = true;
            }
        }
        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
    }

    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        var endpoints = (await Task.WhenAll(
            FindEndpointsAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true),
                BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected), false, cancellationToken),
            FindEndpointsAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true),
                BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected), true, cancellationToken)
        ).ConfigureAwait(false)).SelectMany(items => items).ToArray();

        var refreshed = new List<BluetoothDeviceSnapshot>(endpoints.Length);
        var now = DateTimeOffset.UtcNow;
        foreach (var endpoint in endpoints)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var info = endpoint.Info;
            var connected = endpoint.Connected;
            var battery = ReadBatteryProperty(info.Properties);
            DateTimeOffset? batteryReadAt = null;
            if (battery.HasValue)
                (battery, batteryReadAt) = CacheBattery(info.Id, battery, now);

            if (!battery.HasValue && endpoint.IsLowEnergy && connected == true)
            {
                var cached = GetCachedBattery(info.Id, now);
                battery = cached.Percent;
                batteryReadAt = cached.ReadAt;
                if (!cached.LastAttemptAt.HasValue || now - cached.LastAttemptAt.Value >= BatteryRefreshInterval)
                {
                    var gattBattery = await TryReadGattBatteryAsync(info.Id, cancellationToken).ConfigureAwait(false);
                    (battery, batteryReadAt) = CacheBatteryReadResult(info.Id, gattBattery, now);
                }
            }
            else if (!battery.HasValue)
            {
                var cached = GetCachedBattery(info.Id, now);
                battery = cached.Percent;
                batteryReadAt = cached.ReadAt;
            }

            refreshed.Add(new BluetoothDeviceSnapshot(
                info.Id,
                string.IsNullOrWhiteSpace(info.Name) ? "Bluetooth device" : info.Name,
                connected,
                endpoint.IsLowEnergy,
                battery,
                batteryReadAt,
                ReadString(info.Properties, AddressProperty)));
        }

        var next = refreshed
            .GroupBy(item => string.IsNullOrWhiteSpace(item.Address) ? "id:" + item.Id : "address:" + item.Address, StringComparer.OrdinalIgnoreCase)
            .Select(MergeDuplicateEndpoints)
            .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();

        EventHandler<IReadOnlyList<BluetoothDeviceSnapshot>>? handler = null;
        lock (_gate)
        {
            var changed = !_hasSnapshot || !_snapshot.SequenceEqual(next, BluetoothSnapshotComparer.Instance);
            _hasSnapshot = true;
            _snapshot = next;
            if (!changed)
                return;
            handler = DevicesChanged;
        }

        NotifyChanged(handler, next);
    }

    private static async Task<(DeviceInformation Info, bool IsLowEnergy, bool Connected)[]> FindEndpointsAsync(
        string pairedSelector, string connectedSelector, bool lowEnergy, CancellationToken token)
    {
        string[] properties = [ConnectedProperty, BatteryProperty, AddressProperty];
        var paired = await DeviceInformation.FindAllAsync(pairedSelector, properties, DeviceInformationKind.AssociationEndpoint).AsTask(token);
        var active = await DeviceInformation.FindAllAsync(connectedSelector, properties, DeviceInformationKind.AssociationEndpoint).AsTask(token);
        var activeIds = active.Where(info => info.Pairing.IsPaired && ReadBoolean(info.Properties, ConnectedProperty) != false)
            .Select(info => info.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return paired.Concat(active).Where(info => info.Pairing.IsPaired)
            .DistinctBy(info => info.Id, StringComparer.OrdinalIgnoreCase)
            .Select(info => (info, lowEnergy, activeIds.Contains(info.Id) || ReadBoolean(info.Properties, ConnectedProperty) == true))
            .ToArray();
    }

    private void MarkConnectionStateUnknown()
    {
        EventHandler<IReadOnlyList<BluetoothDeviceSnapshot>>? handler;
        BluetoothDeviceSnapshot[] updated;
        lock (_gate)
        {
            if (_snapshot.All(item => item.IsConnected is null))
                return;
            updated = _snapshot.Select(item => item with { IsConnected = null }).ToArray();
            _snapshot = updated;
            handler = DevicesChanged;
        }
        NotifyChanged(handler, updated);
    }

    private (int? Percent, DateTimeOffset? ReadAt, DateTimeOffset? LastAttemptAt) GetCachedBattery(string id, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_batteryCache.TryGetValue(id, out var cached))
            {
                var isFresh = cached.ReadAt.HasValue && now - cached.ReadAt.Value <= BatteryExpiryInterval;
                return (isFresh ? cached.Percent : null, isFresh ? cached.ReadAt : null, cached.LastAttemptAt);
            }
        }
        return (null, null, null);
    }

    private (int? Percent, DateTimeOffset? ReadAt) CacheBattery(string id, int? percent, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_batteryCache.TryGetValue(id, out var cached) && cached.Percent == percent)
            {
                _batteryCache[id] = new BatteryCacheEntry(percent, now, now);
                return (percent, now);
            }

            _batteryCache[id] = new BatteryCacheEntry(percent, now, now);
            return (percent, now);
        }
    }

    private (int? Percent, DateTimeOffset? ReadAt) CacheBatteryReadResult(string id, int? percent, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_batteryCache.TryGetValue(id, out var cached))
            {
                var validPrevious = cached.ReadAt.HasValue && now - cached.ReadAt.Value <= BatteryExpiryInterval;
                var next = percent.HasValue
                    ? new BatteryCacheEntry(percent, now, now)
                    : new BatteryCacheEntry(validPrevious ? cached.Percent : null, validPrevious ? cached.ReadAt : null, now);
                _batteryCache[id] = next;
                return (next.Percent, next.ReadAt);
            }

            var first = new BatteryCacheEntry(percent, percent.HasValue ? now : null, now);
            _batteryCache[id] = first;
            return (first.Percent, first.ReadAt);
        }
    }

    private static bool? ReadBoolean(IReadOnlyDictionary<string, object> properties, string key)
    {
        return properties.TryGetValue(key, out var value) && value is bool connected ? connected : null;
    }

    private static string? ReadString(IReadOnlyDictionary<string, object> properties, string key)
    {
        return properties.TryGetValue(key, out var value) ? value as string : null;
    }

    private static BluetoothDeviceSnapshot MergeDuplicateEndpoints(IEnumerable<BluetoothDeviceSnapshot> endpoints)
    {
        var items = endpoints.ToArray();
        var preferred = items.OrderByDescending(item => item.IsLowEnergy).First();
        var batteryItem = items.Where(item => item.BatteryPercent.HasValue)
            .OrderByDescending(item => item.BatteryReadAtUtc)
            .FirstOrDefault();
        bool? connected = items.Any(item => item.IsConnected == true)
            ? true
            : items.Any(item => item.IsConnected is null) ? null : false;

        return preferred with
        {
            IsConnected = connected,
            BatteryPercent = batteryItem?.BatteryPercent,
            BatteryReadAtUtc = batteryItem?.BatteryReadAtUtc
        };
    }

    private static int? ReadBatteryProperty(IReadOnlyDictionary<string, object> properties)
    {
        if (!properties.TryGetValue(BatteryProperty, out var value) || value is null)
            return null;

        try
        {
            var percent = Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
            return percent is >= 0 and <= 100 ? percent : null;
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return null;
        }
    }

    private static async Task<int?> TryReadGattBatteryAsync(string deviceId, CancellationToken cancellationToken)
    {
        BluetoothLEDevice? device = null;
        try
        {
            device = await BluetoothLEDevice.FromIdAsync(deviceId);
            cancellationToken.ThrowIfCancellationRequested();
            if (device is null || device.ConnectionStatus != BluetoothConnectionStatus.Connected)
                return null;

            var services = await device.GetGattServicesForUuidAsync(BatteryServiceId, BluetoothCacheMode.Uncached);
            if (services.Status != GattCommunicationStatus.Success || services.Services.Count == 0)
                return null;

            var serviceList = services.Services;
            try
            {
                foreach (var service in serviceList)
                {
                    var characteristics = await service.GetCharacteristicsForUuidAsync(BatteryLevelCharacteristicId);
                    if (characteristics.Status != GattCommunicationStatus.Success)
                        continue;

                    foreach (var characteristic in characteristics.Characteristics)
                    {
                        var read = await characteristic.ReadValueAsync(BluetoothCacheMode.Uncached);
                        cancellationToken.ThrowIfCancellationRequested();
                        if (read.Status != GattCommunicationStatus.Success || read.Value is null || read.Value.Length < 1)
                            continue;

                        using var reader = DataReader.FromBuffer(read.Value);
                        var percent = reader.ReadByte();
                        if (percent <= 100)
                            return percent;
                    }
                }
            }
            finally
            {
                foreach (var service in serviceList)
                    service.Dispose();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Unsupported GATT service, unavailable radio, and access errors all
            // mean "no reading". They are never represented as a zero percent value.
        }
        finally
        {
            device?.Dispose();
        }

        return null;
    }

    private void NotifyChanged(EventHandler<IReadOnlyList<BluetoothDeviceSnapshot>>? handler, IReadOnlyList<BluetoothDeviceSnapshot> devices)
    {
        if (handler is null)
            return;

        foreach (EventHandler<IReadOnlyList<BluetoothDeviceSnapshot>> subscriber in handler.GetInvocationList())
        {
            try { subscriber(this, devices); }
            catch { }
        }
    }
}

internal sealed record BluetoothDeviceSnapshot(
    string Id,
    string Name,
    bool? IsConnected,
    bool IsLowEnergy,
    int? BatteryPercent,
    DateTimeOffset? BatteryReadAtUtc,
    string? Address);

internal sealed record BatteryCacheEntry(int? Percent, DateTimeOffset? ReadAt, DateTimeOffset? LastAttemptAt);

internal sealed class BluetoothSnapshotComparer : IEqualityComparer<BluetoothDeviceSnapshot>
{
    internal static readonly BluetoothSnapshotComparer Instance = new();
    public bool Equals(BluetoothDeviceSnapshot? left, BluetoothDeviceSnapshot? right)
    {
        return ReferenceEquals(left, right) || (left is not null && right is not null
            && left.Id == right.Id && left.Name == right.Name && left.IsConnected == right.IsConnected
            && left.IsLowEnergy == right.IsLowEnergy && left.BatteryPercent == right.BatteryPercent
            && left.Address == right.Address);
    }
    public int GetHashCode(BluetoothDeviceSnapshot item) => HashCode.Combine(item.Id, item.Name, item.IsConnected, item.IsLowEnergy, item.BatteryPercent, item.Address);
}
