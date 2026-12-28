using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OSTROVOK.Services;

namespace OSTROVOK;

internal static class ArtworkTests
{
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static long MeasureKeyReads(MediaService player,string expected)
    {
        long before=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<10000;i++)
            if(!ReferenceEquals(expected,player.TrackKey))return long.MaxValue;
        return GC.GetAllocatedBytesForCurrentThread()-before;
    }

    internal static async Task RunAsync(Action<string, bool, string> check)
    {
        var colored=new byte[16*16*4];
        for(int i=0;i<256;i++){colored[i*4]=colored[i*4+1]=colored[i*4+2]=190;colored[i*4+3]=255;if(i<64){colored[i*4]=25;colored[i*4+1]=30;colored[i*4+2]=175;}}
        var redCover=BitmapSource.Create(16,16,96,96,PixelFormats.Bgra32,null,colored,64);
        var dominant=MainWindow.SampleArtworkColor(redCover);
        check("cover accent keeps its red hue instead of averaging with a gray background",dominant is Color red&&red.R>red.G*1.5&&red.R>red.B*1.5,dominant?.ToString()??"");
        var accent=ControlContrast.AccentFor(dominant??Colors.Gray);
        check("colored playback bars retain visible saturation on a dark island",accent.R-accent.G>65&&ControlContrast.Ratio(accent,Color.FromRgb(25,25,25))>=4.5,accent.ToString());
        var neutral=ControlContrast.AccentFor(Colors.Gray);
        check("monochrome artwork does not invent a saturated playback accent",Math.Abs(neutral.R-neutral.B)<12,neutral.ToString());
        byte[] Image(byte red)
        {
            var bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 0, 0, red, 255 }, 4);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = new MemoryStream(); encoder.Save(stream); return stream.ToArray();
        }
        byte Pixel(BitmapSource? image) { if (image == null) return 0; var pixel = new byte[4]; image.CopyPixels(new System.Windows.Int32Rect(0, 0, 1, 1), pixel, 4, 0); return pixel[2]; }
        YandexLyricsBridge.PlaybackState State(string id, string title) => new(10, .5, id, false, false, true, true, title, "Artist", 120, true, "https://avatars.yandex.net/" + id);
        async Task Drain() { for (int i = 0; i < 8; i++) await Task.Delay(10); }
        using var media = new MediaService();
        using(var rapid=new MediaService())
        {
            var old=new TaskCompletionSource<byte[]>();
            var current=new TaskCompletionSource<byte[]>();
            rapid.FetchArtwork=(uri,_)=>uri.AbsolutePath=="/101"?old.Task:current.Task;
            rapid.UpdateNativePlayback(State("101","Same"));
            var stale=rapid.Snapshot();
            long warmup=MeasureKeyReads(rapid,stale.Key);
            long allocatedKeys=MeasureKeyReads(rapid,stale.Key);
            check("same recording key is reused on the rendering path",warmup!=long.MaxValue && allocatedKeys<1024,
                $"warmup={warmup}, bytes={allocatedKeys}, calls=10000");
            rapid.UpdateNativePlayback(State("102","Same"));
            current.SetResult(Image(220));await Drain();
            old.SetResult(Image(50));await Drain();
            check("same-name song change invalidates pending artwork and controls",
                stale.Key!=rapid.TrackKey && Pixel(rapid.Snapshot().Cover)==220,"");
        }
        var first = new TaskCompletionSource<byte[]>();
        var second = new TaskCompletionSource<byte[]>();
        media.FetchArtwork = (uri, _) => uri.AbsolutePath == "/a" ? first.Task : second.Task;
        media.UpdateNativePlayback(State("a", "First"));
        media.UpdateNativePlayback(State("b", "Second"));
        second.SetResult(Image(200)); await Drain();
        check("current track commits its matching cover", Pixel(media.Artwork) == 200 && media.Title == "Second", "");
        first.SetResult(Image(40)); await Drain();
        check("late artwork from the previous track never overwrites the current cover", Pixel(media.Artwork) == 200 && media.Title == "Second", "");
        var pending = new TaskCompletionSource<byte[]>(); media.FetchArtwork = (_, _) => pending.Task;
        media.UpdateNativePlayback(State("c", "Third"));
        check("a new track never displays the previous track cover while loading", media.Artwork == null && !media.ArtworkReady, "");
        media.UpdateNativePlayback(State("d", "Fourth") with { ArtworkUrl = "" });
        pending.SetResult(Image(70)); await Drain();
        check("a track without a cover cannot receive a previous pending image", media.Artwork == null && media.Title == "Fourth", "");
        int attempts = 0; long now = 1000;
        media.ArtworkNow = () => now;
        media.FetchArtwork = (_, _) => ++attempts == 1 ? Task.FromException<byte[]>(new System.Net.Http.HttpRequestException("fixture")) : Task.FromResult(Image(150));
        var retry = State("retry", "Retry"); media.UpdateNativePlayback(retry); await Drain();
        media.UpdateNativePlayback(retry);
        check("failed cover requests are throttled rather than retried every media poll", attempts == 1 && media.ArtworkReady && media.Artwork == null, "");
        using var fallbackStream=new MemoryStream(Image(180));var decodedFallback=new BitmapImage();decodedFallback.BeginInit();decodedFallback.CacheOption=BitmapCacheOption.OnLoad;decodedFallback.StreamSource=fallbackStream;decodedFallback.EndInit();decodedFallback.Freeze();media.SetPreviewArtwork(decodedFallback);
        var fallbackImage=media.Artwork;
        now += 2001; media.UpdateNativePlayback(retry); await Drain();
        check("failed covers recover automatically on the same track without a restart", attempts == 2 && Pixel(media.Artwork) == 150, "");
        var delayedRetry=new TaskCompletionSource<byte[]>();media.FetchArtwork=(_,_)=>Task.FromException<byte[]>(new System.Net.Http.HttpRequestException("fixture"));
        var retained=State("retained","Retained fallback");media.UpdateNativePlayback(retained);await Drain();
        media.SetPreviewArtwork(fallbackImage);media.FetchArtwork=(_,_)=>delayedRetry.Task;now+=30001;media.UpdateNativePlayback(retained);
        check("retrying the same track retains its Windows fallback artwork",ReferenceEquals(media.Artwork,fallbackImage),"");
        delayedRetry.SetResult(Image(170));await Drain();
        var preloaded = State("cached", "Preloaded");
        media.RememberNativeCover(preloaded.ArtworkUrl, decodedFallback);
        int fetches = 0;
        media.FetchArtwork = (_, _) => { fetches++; return Task.FromResult(Image(220)); };
        media.UpdateNativePlayback(retained with { Next = new(preloaded.TrackId, preloaded.Title, preloaded.Artist, preloaded.ArtworkUrl) });
        media.UpdateNativePlayback(preloaded with { ArtworkUrl = "" });
        check("carousel artwork is immediately ready on promotion without a second fetch",
            media.ArtworkReady && ReferenceEquals(media.Artwork, decodedFallback) && fetches == 0, "");
        media.UpdateNativePlayback(preloaded with { ArtworkUrl = "", AudioPending = !preloaded.AudioPending });
        check("audio metadata changes leave the current cover intact",
            ReferenceEquals(media.Artwork, decodedFallback) && fetches == 0, "");
        media.UpdateNativePlayback(retry with { Title = "Changed title", ArtworkUrl = "" });
        check("reused track IDs with changed metadata clear stale artwork", media.Artwork == null && media.Title == "Changed title", "");
    }
}
