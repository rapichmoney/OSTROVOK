using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Threading;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Storage.Streams;

namespace OSTROVOK.Services;

internal sealed record AirPodsCharge(int? Left, int? Right, int? Case)
{
    internal string Summary => $"Левый {Display(Left)} · Правый {Display(Right)} · Кейс {Display(Case)}";

    private static string Display(int? charge) => charge is int percent ? $"≈{percent}%" : "—";
}

internal static class AirPodsBattery
{
    internal static AirPodsCharge? Parse(ReadOnlySpan<byte> manufacturerData)
    {
        // Apple Continuity proximity pairing. Read only the public status bytes.
        while (manufacturerData.Length >= 2)
        {
            int packetLength = manufacturerData[1] + 2;
            if (packetLength > manufacturerData.Length) return null;
            var packet = manufacturerData[..packetLength];
            manufacturerData = manufacturerData[packetLength..];
            if (packetLength != 27 || packet[0] != 0x07 || packet[2] != 0x01 ||
                BinaryPrimitives.ReadUInt16LittleEndian(packet[3..]) is not (0x200E or 0x2014 or 0x2024 or 0x2027))
                continue;
            int? primary = Percent(packet[6] & 15);
            int? secondary = Percent(packet[6] >> 4);
            bool primaryLeft = (packet[5] & 0x20) != 0;
            var reading = new AirPodsCharge(primaryLeft ? primary : secondary,
                primaryLeft ? secondary : primary, Percent(packet[7] & 15));
            if (reading.Left != null || reading.Right != null || reading.Case != null) return reading;
        }
        return null;
    }

    private static int? Percent(int level) => level <= 10 ? level * 10 : null;

    internal static async Task<AirPodsCharge?> ReadNearbyAsync(CancellationToken token, string? address = null, string? name = null)
    {
        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Passive };
        bool targeted = address != null || name != null;
        var matched = new TaskCompletionSource<AirPodsCharge>(TaskCreationOptions.RunContinuationsAsynchronously);
        var received = new ConcurrentDictionary<ulong, AirPodsCharge>();
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.Received += (_, args) =>
        {
            if (args.RawSignalStrengthInDBm < -72) return;
            if (targeted && !MatchesDevice(address, name, args.BluetoothAddress, args.Advertisement.LocalName)) return;
            foreach (var section in args.Advertisement.ManufacturerData)
            {
                if (section.CompanyId != 0x004C || section.Data.Length > 255) continue;
                using var reader = DataReader.FromBuffer(section.Data);
                var bytes = new byte[reader.UnconsumedBufferLength];
                reader.ReadBytes(bytes);
                if (Parse(bytes) is { } charge)
                {
                    received[args.BluetoothAddress] = charge;
                    if (targeted && charge.Left != null && charge.Right != null && charge.Case != null)
                        matched.TrySetResult(charge);
                }
            }
        };
        watcher.Stopped += (_, _) => stopped.TrySetResult();
        watcher.Start();
        try
        {
            var delay = Task.Delay(TimeSpan.FromSeconds(targeted ? 4 : 8), token);
            var completed = await Task.WhenAny(delay, stopped.Task, matched.Task).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (completed == matched.Task) return await matched.Task.ConfigureAwait(false);
            if (completed == stopped.Task)
                throw new InvalidOperationException("Windows остановила поиск Bluetooth LE.");
            await delay.ConfigureAwait(false);
            var readings = received.Values.ToArray();
            if (readings.Length > 1)
                throw new InvalidDataException("Поблизости несколько комплектов AirPods Pro. Закройте остальные кейсы.");
            return readings.SingleOrDefault();
        }
        finally { watcher.Stop(); }
    }

    internal static bool MatchesDevice(string? address, string? name, ulong advertisedAddress, string advertisedName)
    {
        string? normalized = address?.Replace(":", "").Replace("-", "");
        return (normalized?.Length == 12 && ulong.TryParse(normalized, System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out ulong expected) && expected == advertisedAddress)
            || (!string.IsNullOrWhiteSpace(name) && string.Equals(name, advertisedName, StringComparison.OrdinalIgnoreCase));
    }
}
