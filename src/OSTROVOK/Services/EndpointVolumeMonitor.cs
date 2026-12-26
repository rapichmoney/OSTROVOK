using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace OSTROVOK.Services;

internal sealed class EndpointVolumeMonitor(Func<MMDevice>? resolveOutput = null) : IDisposable
{
    private MMDevice? device;
    private AudioEndpointVolume? volume;
    private string? endpointId;
    private AudioEndpointVolumeNotificationDelegate? callback;

    internal static readonly Guid IslandContext = new("676CD816-447D-4D09-84E0-EEAC4EF0632B");

    internal void FollowDefault(Action<AudioVolumeNotificationData> onChanged)
    {
        MMDevice? candidate = null;
        try
        {
            // A WinRT device interface path is not a Core Audio endpoint ID.
            candidate = (resolveOutput ?? DefaultOutput)();
            string id = candidate.ID;
            if (id == endpointId) return;
            Dispose();
            device = candidate;
            candidate = null;
            volume = device.AudioEndpointVolume;
            var boundVolume = volume;
            callback = data =>
            {
                if (ReferenceEquals(volume, boundVolume) && data.EventContext != IslandContext) onChanged(data);
            };
            volume.OnVolumeNotification += callback;
            endpointId = id;
        }
        catch (Exception error) when (DeviceUnavailable(error))
        {
            // The default device can disappear between resolution and subscription.
            // Leave no stale ID so the next refresh will bind again.
            Dispose();
        }
        finally { Release(candidate); }
    }

    private static MMDevice DefaultOutput()
    {
        using var enumerator = new MMDeviceEnumerator();
        try { return enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); }
        catch (Exception ex) when (DeviceUnavailable(ex))
        {
            return enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console);
        }
    }

    private static bool DeviceUnavailable(Exception error) => error is COMException or InvalidOperationException
        or UnauthorizedAccessException or ArgumentException or InvalidCastException or System.ComponentModel.Win32Exception;

    private static void Release(MMDevice? endpoint)
    {
        try { endpoint?.Dispose(); }
        catch (Exception ex) when (DeviceUnavailable(ex)) { }
    }

    public void Dispose()
    {
        var oldDevice = device;
        var oldVolume = volume;
        var oldCallback = callback;
        volume = null;
        callback = null;
        endpointId = null;
        device = null;
        try
        {
            if (oldVolume != null && oldCallback != null) oldVolume.OnVolumeNotification -= oldCallback;
        }
        catch (Exception ex) when (DeviceUnavailable(ex)) { }
        finally { Release(oldDevice); }
    }
}
