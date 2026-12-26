using NAudio.Wave;
using OSTROVOK.Services;

namespace OSTROVOK;

internal static class MusicRecognitionVerification
{
    internal static void Run(string root, Action<string,bool,string> check)
    {
        var dir = Path.Combine(root, "recognition-fixture");
        var service = new MusicRecognition(new LocalStore(dir));
        check("recognition is opt-in", !service.Configured && service.History().Length == 0, "");
        const string example = "dummy-recognition-credential";
        check("recognition key is protected for Windows account",
            service.SetKey(example) && service.GetKey() == example &&
            !File.ReadAllText(Path.Combine(dir, "audd.bin")).Contains(example) &&
            service.SetKey("") && !service.Configured && service.GetKey() == "", "");
        var match = MusicRecognition.Parse("""{"status":"success","result":{"artist":"A & B","title":"Test #1"}}""");
        check("recognition handles match and missing result", match == new IdentifiedSong("A & B", "Test #1")
            && MusicRecognition.Parse("""{"status":"success","result":null}""") == null, "");
        var withCover = MusicRecognition.Parse("""{"status":"success","result":{"artist":"A & B","title":"Test #1","apple_music":{"artwork":{"url":"https://is1-ssl.mzstatic.com/image/thumb/Music/a/{w}x{h}bb.jpg"}}}}""");
        check("recognition uses thumbnails from the artwork host only", withCover?.Artwork ==
            "https://is1-ssl.mzstatic.com/image/thumb/Music/a/96x96bb.jpg" &&
            MusicRecognition.ArtworkAddress("https://is1-ssl.mzstatic.com.example.org/image/thumb/test.jpg") == null &&
            MusicRecognition.ArtworkAddress("file:///C:/test.jpg") == null, "");
        check("recognition search escapes titles", match!.Search(false).EndsWith("A%20%26%20B%20Test%20%231") &&
            match.Search(true).StartsWith("https://open.spotify.com/search/"), "");
        service.Remember(match);
        service.Remember(new("C", "Second"));
        service.Remember(withCover!);
        check("recognition history moves repeats to front and clears", service.History().Length == 2 &&
            service.History()[0] == withCover && service.Clear() && service.History().Length == 0, "");
        short[] mono = new short[2];
        int frames = MusicRecognition.Downmix(new WaveFormat(48000, 16, 2), [2,0,4,0,0,0,0,0,5,0,5,0], mono);
        check("recognition caps stereo frames and averages both channels", frames == 2 && mono[0] == 3 && mono[1] == 0, "");
        var floating = new byte[8];
        BitConverter.TryWriteBytes(floating.AsSpan(), 0.5f);
        MusicRecognition.Downmix(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2), floating, mono);
        check("recognition scales system float samples", mono[0] == 8192, "");
    }
}
