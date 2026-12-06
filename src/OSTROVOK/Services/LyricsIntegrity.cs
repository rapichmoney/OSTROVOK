using System.Security.Cryptography;
using System.Text;

namespace DesktopIsland.Services;

internal static class LyricsIntegrity
{
    // Audio audit of Yandex 140085076 established these source/cache editions do
    // not match the vocals. Fingerprints reject only the known wrong text; a
    // corrected edition of this track is still eligible for synchronization.
    private static readonly HashSet<string> rejected=[
        "DDAD1CA9E3F285FE58CB21EF736D83A242A99AE0D999CE0AED804C65071FC91B",
        "6C526550176F43A5CF51149B76D1D322F8669B737BA88C04AA70DDFA29130DFC"];
    internal static string Fingerprint(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(new string(text.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray()))));
    internal static bool Accepted(LyricsResult result)=>!rejected.Contains(Fingerprint(result.PlainText))&&!rejected.Contains(Fingerprint(string.Concat(result.Lines.Select(line=>line.Text))));
}
