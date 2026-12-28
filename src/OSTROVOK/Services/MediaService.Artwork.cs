using System.Net.Http;
using System.Windows.Media.Imaging;
using System.Threading;

namespace OSTROVOK.Services;

public sealed partial class MediaService
{
    private static readonly HttpClient artworkHttp = new(new SocketsHttpHandler{ConnectTimeout=TimeSpan.FromSeconds(3),PooledConnectionLifetime=TimeSpan.FromMinutes(2)}) { Timeout = TimeSpan.FromSeconds(8) };
    private readonly Dictionary<string, BitmapImage> nativeCovers = new(StringComparer.Ordinal);
    internal BitmapImage? CachedNativeCover(string url) => nativeCovers.GetValueOrDefault(url);
    internal void RememberNativeCover(string url, BitmapImage cover)
    {
        if (nativeCovers.Count >= 48 && !nativeCovers.ContainsKey(url))
            nativeCovers.Remove(nativeCovers.Keys.First());
        nativeCovers[url] = cover;
    }
    private string requestedArtwork = "";
    private string artworkOwner = "", completedNativeArtwork = "";
    private long artworkRevision, nextArtworkRetry;
    private int artworkFailures;
    private bool nativeArtworkLoading;
    internal string ArtworkError {get;private set;}="";
    private CancellationTokenSource? artworkCancellation;
    internal Func<Uri, CancellationToken, Task<byte[]>> FetchArtwork { get; set; } = (uri, token) => artworkHttp.GetByteArrayAsync(uri, token);
    internal Func<long> ArtworkNow { get; set; } = () => Environment.TickCount64;
    private string CurrentArtworkOwner => Source + "\n" + Title + "\n" + Artist;
    private void SelectArtworkOwner(string owner, bool force = false)
    {
        if (!force && artworkOwner == owner) return;
        artworkOwner = owner; ++artworkRevision;
        artworkCancellation?.Cancel(); artworkCancellation?.Dispose(); artworkCancellation = null;
        requestedArtwork = completedNativeArtwork = ""; nativeArtworkLoading = false;
        nextArtworkRetry = 0; artworkFailures = 0;
        Artwork = null; ArtworkReady = true;
    }
    private bool PreferNativeArtwork => Source == "ru.yandex.desktop.music" && lastNativeState is { } state && state.TrackId == nativeTrackId && state.Title == Title && state.Artist == Artist && ValidNativeArtwork(state.ArtworkUrl) && (completedNativeArtwork.Length>0||nativeArtworkLoading||artworkFailures==0);
    private static bool ValidNativeArtwork(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.Host.EndsWith(".yandex.net", StringComparison.OrdinalIgnoreCase);
    private async void LoadYouTubeArtwork(string id)
    {
        long version=++artworkRevision;
        try
        {
            var bytes = await artworkHttp.GetByteArrayAsync("https://i.ytimg.com/vi/" + id + "/hqdefault.jpg");
            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.DecodePixelWidth = 240; image.StreamSource = stream; image.EndInit(); image.Freeze();
            if (disposed || version!=artworkRevision || Source is not ("youtube.bridge" or "youtube.window") || youtubeId != id) return;
            Artwork = image;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException or NotSupportedException or ArgumentException) { }
        finally { if (!disposed && version==artworkRevision && (Source is "youtube.bridge" or "youtube.window") && youtubeId == id) { ArtworkReady = true; Updated?.Invoke(); } }
    }
    private async void LoadNativeArtwork(YandexLyricsBridge.PlaybackState state)
    {
        string owner = CurrentArtworkOwner;
        string request = state.TrackId + "\n" + owner + "\n" + state.ArtworkUrl;
        if (!ValidNativeArtwork(state.ArtworkUrl)) { if (!nativeArtworkLoading) ArtworkReady = true; return; }
        if (completedNativeArtwork == request || requestedArtwork == request && (nativeArtworkLoading || ArtworkNow() < nextArtworkRetry)) return;
        artworkCancellation?.Cancel(); artworkCancellation?.Dispose();
        artworkCancellation = new CancellationTokenSource();
        var token = artworkCancellation.Token;
        long revision = ++artworkRevision;
        requestedArtwork = request;
        if (CachedNativeCover(state.ArtworkUrl) is { } cached)
        {
            nativeArtworkLoading = false;
            completedNativeArtwork = request;
            Artwork = cached;
            ArtworkReady = true;
            return;
        }
        nativeArtworkLoading = true;
        bool current() => !disposed && revision == artworkRevision && requestedArtwork == request && artworkOwner == owner && Source == "ru.yandex.desktop.music" && nativeTrackId == state.TrackId && Title == state.Title && Artist == state.Artist;
        try
        {
            var bytes = await FetchArtwork(new Uri(state.ArtworkUrl), token);
            if(!current())return;
            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.DecodePixelWidth = 240; image.StreamSource = stream; image.EndInit(); image.Freeze();
            if (!current()) return;
            RememberNativeCover(state.ArtworkUrl, image);
            completedNativeArtwork = request; artworkFailures = 0;ArtworkError="";
            Artwork = image; ArtworkReady = true; Updated?.Invoke();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or InvalidOperationException or NotSupportedException or ArgumentException)
        {
            if (current())
            {
                ArtworkError=ex.GetType().Name+(ex is HttpRequestException httpError?" "+httpError.StatusCode:"");
                nextArtworkRetry = ArtworkNow() + Math.Min(30000, 2000 * (1 << Math.Min(4, artworkFailures++)));
                ArtworkReady = true; Updated?.Invoke();
            }
        }
        finally { if (current()) nativeArtworkLoading = false; }
    }
}
