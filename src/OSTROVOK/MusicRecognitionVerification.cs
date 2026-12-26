using NAudio.Wave;
using OSTROVOK.Services;

namespace OSTROVOK;

internal static class MusicRecognitionVerification
{
    internal static async Task RunAsync(Action<string,bool,string> check)
    {
        using var stopped = new System.Threading.CancellationTokenSource();
        stopped.Cancel();
        bool cancelled = false;
        try { await MusicRecognition.IdentifyAsync([], stopped.Token); }
        catch (OperationCanceledException) { cancelled = true; }
        check("recognition can cancel before upload", cancelled, "");
        var service = new MusicRecognition();
        check("new sessions have no recognition history", service.History().Length == 0, "");
        const string example = """{"artist":"A & B","title":"Test #1"}""";
        var match = MusicRecognition.Parse(example);
        check("recognition handles match and no match", match == new IdentifiedSong("A & B", "Test #1")
            && MusicRecognition.Parse("""null""") == null, "");
        bool rejected = false;
        try { MusicRecognition.Parse("""{"title":"Missing artist"}"""); }
        catch (InvalidDataException) { rejected = true; }
        check("recognition rejects incomplete results", rejected, "");
        var withCover = MusicRecognition.Parse("""{"artist":"A & B","title":"Test #1","artwork":"https://is1-ssl.mzstatic.com/image/thumb/Music/a/{w}x{h}bb.jpg"}""");
        check("recognition uses thumbnails from the artwork host only", withCover?.Artwork ==
            "https://is1-ssl.mzstatic.com/image/thumb/Music/a/96x96bb.jpg" &&
            MusicRecognition.ArtworkAddress("https://is1-ssl.mzstatic.com.example.org/image/thumb/test.jpg") == null &&
            MusicRecognition.ArtworkAddress("file:///C:/test.jpg") == null, "");
        check("recognition search escapes titles", match!.Search(false).EndsWith("A%20%26%20B%20Test%20%231") &&
            match.Search(true).StartsWith("https://open.spotify.com/search/"), "");
        service.Remember(match);
        service.Remember(new("C", "Second"));
        service.Remember(withCover!);
        check("recognition history is session-only and moves repeats to front", service.History().Length == 2 &&
            service.History()[0] == withCover && new MusicRecognition().History().Length == 0, "");
        service.Clear();
        check("recognition session history clears", service.History().Length == 0, "");
        short[] mono = new short[2];
        int frames = MusicRecognition.Downmix(new WaveFormat(48000, 16, 2), [2,0,4,0,0,0,0,0,5,0,5,0], mono);
        check("recognition caps stereo frames and averages both channels", frames == 2 && mono[0] == 3 && mono[1] == 0, "");
        var floating = new byte[8];
        BitConverter.TryWriteBytes(floating.AsSpan(), 0.5f);
        MusicRecognition.Downmix(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2), floating, mono);
        check("recognition scales system float samples", mono[0] == 8192, "");
    }
}
