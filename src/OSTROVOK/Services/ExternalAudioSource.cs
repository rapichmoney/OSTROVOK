using System.Text.Json;

namespace DesktopIsland.Services;

public sealed record ExternalAudioSource(string Provider, string Id, string Sha256)
{
    public string Fingerprint => Provider + ":" + Id + ":" + Sha256;
    public static ExternalAudioSource? Parse(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("provider", out var provider)
            || provider.ValueKind != JsonValueKind.String || provider.GetString() != "uncensored"
            || !value.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String
            || !value.TryGetProperty("sha256", out var hash) || hash.ValueKind != JsonValueKind.String) return null;
        string trackId = id.GetString() ?? "", digest = hash.GetString() ?? "";
        return trackId.Length is >= 1 and <= 20 && trackId.All(char.IsAsciiDigit)
            && digest.Length == 64 && digest.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')
            ? new("uncensored", trackId, digest) : null;
    }
}
