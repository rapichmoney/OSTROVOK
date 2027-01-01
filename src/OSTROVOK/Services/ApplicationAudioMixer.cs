using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace OSTROVOK.Services;

/// <summary>Snapshot of one application's active render sessions on the multimedia endpoint.</summary>
internal sealed record ApplicationAudioSession(
    string EndpointId,
    string Key,
    string DisplayName,
    string ExecutablePath,
    IReadOnlyList<uint> ProcessIds,
    IReadOnlyList<string> SessionInstanceIds,
    float Volume,
    bool IsMuted,
    bool IsActive)
{
    internal string SessionKey => Key;
}

/// <summary>
/// Enumerates and controls active per-application Core Audio sessions.
/// Call from a worker thread. Each write reopens the current endpoint and resolves
/// session instance identifiers again, so stale snapshots cannot target a new device/session.
/// </summary>
internal static class ApplicationAudioMixer
{
    internal static IReadOnlyList<ApplicationAudioSession> ListActiveSessions()
    {
        using var enumerator = new MMDeviceEnumerator();
        using var endpoint = GetDefaultEndpoint(enumerator);
        return ListActiveSessions(endpoint);
    }

    internal static IReadOnlyList<ApplicationAudioSession> ListActiveSessionsAcrossOutputs()
    {
        using var enumerator = new MMDeviceEnumerator();
        var sessions = new List<ApplicationAudioSession>();
        foreach (var endpoint in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (endpoint)
            {
                try { sessions.AddRange(ListActiveSessions(endpoint)); }
                catch (Exception error) when (IsSessionRace(error)) { }
            }
        }
        return sessions;
    }

    private static IReadOnlyList<ApplicationAudioSession> ListActiveSessions(MMDevice endpoint)
    {
        using var manager = endpoint.AudioSessionManager;
        var groups = new Dictionary<string, MutableSessionGroup>(StringComparer.OrdinalIgnoreCase);
        var sessions = manager.Sessions;

        for (var index = 0; index < sessions.Count; index++)
        {
            AudioSessionControl? session = null;
            try
            {
                session = sessions[index];
                if (session.State != AudioSessionState.AudioSessionStateActive || session.IsSystemSoundsSession)
                    continue;

                var instanceId = session.GetSessionInstanceIdentifier;
                if (string.IsNullOrWhiteSpace(instanceId))
                    continue;

                var processId = session.GetProcessID;
                if (processId == 0)
                    continue;

                var (path, processName) = GetProcessIdentity(processId);
                var identity = string.IsNullOrWhiteSpace(path) ? $"pid:{processId}" : path;
                if (!groups.TryGetValue(identity, out var group))
                {
                    var sessionName = FirstNonEmpty(session.DisplayName, processName, Path.GetFileNameWithoutExtension(path), "Приложение");
                    group = new MutableSessionGroup(identity, path, sessionName);
                    groups.Add(identity, group);
                }

                var volume = session.SimpleAudioVolume;
                group.ProcessIds.Add(processId);
                group.SessionInstanceIds.Add(instanceId);
                group.VolumeSum += Math.Clamp(volume.Volume, 0f, 1f);
                group.Muted |= volume.Mute;
            }
            catch (Exception ex) when (IsSessionRace(ex))
            {
                // Sessions can disappear between collection enumeration and property access.
            }
            finally
            {
                session?.Dispose();
            }
        }

        var endpointId = endpoint.ID;
        return groups.Values
            .Select(group => new ApplicationAudioSession(
                endpointId,
                group.Identity,
                group.DisplayName,
                group.ExecutablePath,
                group.ProcessIds.Order().ToArray(),
                group.SessionInstanceIds.Order(StringComparer.OrdinalIgnoreCase).ToArray(),
                group.SessionInstanceIds.Count == 0 ? 0f : group.VolumeSum / group.SessionInstanceIds.Count,
                group.Muted,
                IsActive: true))
            .OrderBy(x => x.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    internal static IReadOnlyList<ApplicationAudioSession> GetSessions() => ListActiveSessions();

    internal static bool SetVolume(ApplicationAudioSession snapshot, float volume)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.SessionInstanceIds.Count == 0 || !float.IsFinite(volume))
            return false;

        return ApplyToSnapshot(snapshot, session => session.SimpleAudioVolume.Volume = Math.Clamp(volume, 0f, 1f));
    }

    private static bool ApplyToSnapshot(ApplicationAudioSession snapshot, Action<AudioSessionControl> apply)
    {
        using var enumerator = new MMDeviceEnumerator();
        MMDevice endpoint;
        try
        {
            endpoint = GetDefaultEndpoint(enumerator);
        }
        catch (Exception ex) when (IsSessionRace(ex))
        {
            return false;
        }

        using (endpoint)
        {
            // Only apply to the endpoint the user saw in the snapshot. Device switches
            // between list refresh and slider input must not redirect a write silently.
            if (!string.Equals(endpoint.ID, snapshot.EndpointId, StringComparison.OrdinalIgnoreCase))
                return false;

            using var manager = endpoint.AudioSessionManager;
            var targets = new HashSet<string>(snapshot.SessionInstanceIds, StringComparer.OrdinalIgnoreCase);
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sessions = manager.Sessions;
            for (var index = 0; index < sessions.Count; index++)
            {
                AudioSessionControl? session = null;
                try
                {
                    session = sessions[index];
                    var instanceId = session.GetSessionInstanceIdentifier;
                    if (!targets.Contains(instanceId))
                        continue;

                    // A key is endpoint + Core Audio session instance identifier. Also
                    // verify the process still belongs to the snapshot before writing.
                    var processId = session.GetProcessID;
                    if (!snapshot.ProcessIds.Contains(processId))
                        continue;

                    apply(session);
                    found.Add(instanceId);
                }
                catch (Exception ex) when (IsSessionRace(ex))
                {
                    // If one grouped session vanished, continue with remaining live sessions.
                }
                finally
                {
                    session?.Dispose();
                }
            }

            return found.Count > 0;
        }
    }

    private static MMDevice GetDefaultEndpoint(MMDeviceEnumerator enumerator)
    {
        try
        {
            return enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        }
        catch (COMException)
        {
            return enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console);
        }
    }

    private static (string Path, string ProcessName) GetProcessIdentity(uint processId)
    {
        try
        {
            using var process = Process.GetProcessById(checked((int)processId));
            string path = "";
            try { path = process.MainModule?.FileName ?? ""; }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException) { }
            return (path, process.ProcessName);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return ("", $"PID {processId}");
        }
    }

    private static string FirstNonEmpty(params string[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? "Приложение";

    private static bool IsSessionRace(Exception ex) =>
        ex is COMException or InvalidOperationException or ArgumentException or ObjectDisposedException or Win32Exception;

    private sealed class MutableSessionGroup(string identity, string executablePath, string displayName)
    {
        internal string Identity { get; } = identity;
        internal string ExecutablePath { get; } = executablePath;
        internal string DisplayName { get; } = displayName;
        internal HashSet<uint> ProcessIds { get; } = [];
        internal HashSet<string> SessionInstanceIds { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal float VolumeSum { get; set; }
        internal bool Muted { get; set; }
    }
}
