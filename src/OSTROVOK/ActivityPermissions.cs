using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OSTROVOK;

public sealed record ActivityPermission(string Source, string Name, string TokenHash);

public partial class MainWindow
{
    internal IReadOnlyList<ActivityPermission> ActivityPermissions => settings.LiveActivitySources ?? [];

    private string ActivityCredentialsFolder => Path.Combine(store.Root, "activity-keys");

    internal string? GrantActivityPermission(string name)
    {
        name = name.Trim();
        if (IsolatedMode || name.Length is < 1 or > 48 || name.Any(char.IsControl) ||
            ActivityPermissions.Count >= 12) return null;
        var id = "app-" + Guid.NewGuid().ToString("N");
        string token = Services.LocalActivityServer.CreateBearerToken();
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        string path = Path.Combine(ActivityCredentialsFolder, id + ".json");
        try
        {
            Directory.CreateDirectory(ActivityCredentialsFolder);
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            JsonSerializer.Serialize(stream, new { version = 1, source = id, token });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Diagnostics?.Error(Services.DiagnosticArea.Storage, ex);
            return null;
        }
        settings.LiveActivitySources = [..ActivityPermissions, new(id, name, hash)];
        SaveSettings();
        return path;
    }

    internal void RevokeActivityPermission(string source)
    {
        if (IsolatedMode) return;
        settings.LiveActivitySources = ActivityPermissions.Where(x => x.Source != source).ToArray();
        foreach (var id in liveActivityStore.Keys.Where(x => x.StartsWith("external:" + source + ":", StringComparison.Ordinal)).ToArray())
            liveActivityStore.Remove(id);
        RefreshLiveActivityRows();
        SaveSettings();
    }

    internal void OpenActivityKeyFolder()
    {
        if (Directory.Exists(ActivityCredentialsFolder)) Open(ActivityCredentialsFolder);
    }

    private ActivityPermission? CheckActivityPermission(string source, string token)
    {
        if (!settings.ExternalActivities || token.Length != 64) return null;
        var permission = ActivityPermissions.FirstOrDefault(x => x.Source == source);
        if (permission?.TokenHash is not { Length: 64 } hash) return null;
        try
        {
            return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(hash), SHA256.HashData(Encoding.UTF8.GetBytes(token)))
                ? permission : null;
        }
        catch (FormatException) { return null; }
    }
}
