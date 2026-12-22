using System.Security.Cryptography;
using System.Text;

namespace OSTROVOK.Services;

internal static class LyricsIntegrity
{
    // Audio audit of Yandex 140085076 established these source/cache editions do
    // not match the vocals. Fingerprints reject only the known wrong text; a
    // corrected edition of this track is still eligible for synchronization.
    private static readonly HashSet<string> rejected=[
        "DDAD1CA9E3F285FE58CB21EF736D83A242A99AE0D999CE0AED804C65071FC91B",
        "6C526550176F43A5CF51149B76D1D322F8669B737BA88C04AA70DDFA29130DFC"];
    internal static string Fingerprint(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(new string(text.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray()))));
    internal static bool AllowedEdition(string? yandexId, string fingerprint) =>
        !rejected.Contains(fingerprint) &&
        !(yandexId == "54989056" && fingerprint == "FA2A430782F2659A830BD2D3957ECBE25506A8B635FE4E60F57841CDEE92E75B");

    internal static string Edition(LyricsResult result) =>
        Fingerprint(string.Concat(result.Lines.Select(line => line.Text)));

    internal static bool CanRepair(LyricsResult? current, LyricsResult next) =>
        current?.Synced == true && next.ServerWordsComplete &&
        next.ReplacedEdition is {Length:64} before && next.VerifiedEdition is {Length:64} after &&
        before != after && Edition(current) == before && Edition(next) == after;

    internal static bool Accepted(LyricsResult result, string? yandexId = null) =>
        AllowedEdition(yandexId, Fingerprint(result.PlainText)) &&
        AllowedEdition(yandexId, Fingerprint(string.Concat(result.Lines.Select(line => line.Text))));
}
