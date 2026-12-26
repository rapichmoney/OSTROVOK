using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace OSTROVOK.Services;

internal sealed class EndpointVolumeMonitor : IDisposable
{
    private MMDevice? device;
    private AudioEndpointVolume? volume;
    private string? endpointId;
    private AudioEndpointVolumeNotificationDelegate? callback;

    internal static readonly Guid IslandContext = new("676CD816-447D-4D09-84E0-EEAC4EF0632B");

    internal void FollowDefault(Action<AudioVolumeNotificationData> onChanged)
    {
        try
        {
            string id = Windows.Media.Devices.MediaDevice.GetDefaultAudioRenderId(
                Windows.Media.Devices.AudioDeviceRole.Default);
            if (id == endpointId) return;
            Dispose();
            if (string.IsNullOrEmpty(id)) return;
            using var enumerator = new MMDeviceEnumerator();
            device = enumerator.GetDevice(id);
            volume = device.AudioEndpointVolume;
            var boundVolume = volume;
            callback = data =>
            {
                if (ReferenceEquals(volume, boundVolume) && data.EventContext != IslandContext) onChanged(data);
            };
            volume.OnVolumeNotification += callback;
            endpointId = id;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            Dispose();
        }
    }

    public void Dispose()
    {
        var old = volume;
        volume = null;
        if (old != null)
        {
            if (callback != null) old.OnVolumeNotification -= callback;

        }
        try { device?.Dispose(); } catch (COMException) { }
        device = null;
        callback = null;
        endpointId = null;
    }
}
