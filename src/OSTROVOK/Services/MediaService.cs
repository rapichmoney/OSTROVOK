using Windows.Media.Control;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Threading;

namespace OSTROVOK.Services;

public sealed partial class MediaService : IDisposable
{
    private readonly bool nativeOnly;
    public MediaService() : this(false) { }
    public MediaService(bool nativeOnly) { this.nativeOnly = nativeOnly; }
    private GlobalSystemMediaTransportControlsSessionManager? manager;
    private GlobalSystemMediaTransportControlsSession? session;
    private string lastTrack = "";
    private bool thumbnailDirty;
    private bool updating;
    private readonly PlaybackClock clock = new();
    private readonly SynchronizedPlaybackClock externalClock = new();
    private bool externalPositionAvailable;
    private bool nativeAvailable;
    private bool windowVideoAvailable;
    private readonly YouTubeWindowProbe youTube = new();
    private long nativeUpdatedAt;
    private string nativeTrackId = "";
    internal string? ClipOwnerTrackId { get; set; }
    private YandexLyricsBridge.PlaybackState? lastNativeState;
    private long nativeMetadataAt;
    public bool ArtworkReady { get; private set; } = true;
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private bool disposed, refreshPending;
    private int refreshQueued;
    private long nativeRevision;
    private readonly MediaSourceStability sourceStability = new();
    private string source = "";
    public int SourceChangeCount { get; private set; }
    public string Title { get; private set; } = "Ничего не играет";
    public string Artist { get; private set; } = "Откройте музыку или видео в плеере";
    public string Source { get => source; private set { if (source != value) { source = value; SourceChangeCount++; } } }
    public string Album { get; private set; } = "";
    public bool IsVideo { get; private set; }
    public static bool VideoSource(string source, string artist, Windows.Media.MediaPlaybackType? type) =>
        type == Windows.Media.MediaPlaybackType.Video || artist.Contains("YouTube", StringComparison.OrdinalIgnoreCase) || source.Contains("youtube", StringComparison.OrdinalIgnoreCase) ||
        (type != Windows.Media.MediaPlaybackType.Music && new[] { "chrome", "msedge", "firefox", "browser" }.Any(x => source.Contains(x, StringComparison.OrdinalIgnoreCase)));
    public static int SessionPriority(bool playing, bool video) => playing ? video ? 2 : 3 : 0;
    internal static string CanonicalSource(string source) => source.Equals("Яндекс Музыка.exe", StringComparison.OrdinalIgnoreCase) || source.Equals("YandexMusic.exe", StringComparison.OrdinalIgnoreCase) ? "ru.yandex.desktop.music" : source;
    public static bool ExcludedMediaSource(string source) => source.Contains("telegram", StringComparison.OrdinalIgnoreCase) || source.Contains("tdesktop", StringComparison.OrdinalIgnoreCase) || source.Contains("msedgewebview2", StringComparison.OrdinalIgnoreCase) || source.Contains("DesktopIsland", StringComparison.OrdinalIgnoreCase) || source.Equals("OSTROVOK",StringComparison.OrdinalIgnoreCase) || source.Equals("OSTROVOK.exe",StringComparison.OrdinalIgnoreCase) || source.Equals("rapichmoney.OSTROVOK",StringComparison.OrdinalIgnoreCase);
    private string youtubeId = "";
    public string ArtworkUrl => (Source is "youtube.bridge" or "youtube.window")&&youtubeId.Length==11 ? "https://i.ytimg.com/vi/" + youtubeId + "/hqdefault.jpg" : Source == "ru.yandex.desktop.music" && lastNativeState is { } native && native.TrackId == nativeTrackId && native.Title == Title ? native.ArtworkUrl : "";
    public string TrackPageUrl => (Source is "youtube.bridge" or "youtube.window")&&youtubeId.Length==11 ? "https://www.youtube.com/watch?v=" + youtubeId : Source == "ru.yandex.desktop.music" && nativeTrackId.Length > 0 && nativeTrackId.All(char.IsAsciiDigit) ? "https://music.yandex.ru/track/" + nativeTrackId : "";
    public ExternalAudioSource? AudioSource => Source == "ru.yandex.desktop.music" && lastNativeState is { } native && native.TrackId == nativeTrackId && native.Title == Title ? native.AudioSource : null;
    public bool AudioPending => Source == "ru.yandex.desktop.music" && lastNativeState?.AudioPending == true;
    public bool Playing { get; private set; }
    private (string Source,string NativeId,string VideoId,string Title,string Artist) keyParts;
    private string? cachedTrackKey;
    internal string TrackKey
    {
        get
        {
            var parts=(Source,nativeTrackId,youtubeId,Title,Artist);
            if(cachedTrackKey!=null && keyParts==parts)return cachedTrackKey;
            keyParts=parts;
            return cachedTrackKey=string.Concat(Source,"\n",TrackPageUrl,"\n",Title,"\n",Artist);
        }
    }
    internal readonly record struct Presentation(string Key,string Title,string Artist,BitmapImage? Cover,bool Ready);
    internal Presentation Snapshot() => new(TrackKey,Title,Artist,Artwork,ArtworkReady);
    public bool Available => session != null || nativeAvailable || windowVideoAvailable;
    private long lastProgressAt;
    private double lastProgressPosition;
    private string? progressOwner;
    private bool nativeStalled;
    internal void CheckPlaybackHealth(long now)
    {
        if(disposed || previewSource!=null || ClipOwnerTrackId!=null || !Playing || IsVideo)return;
        if(Source=="ru.yandex.desktop.music" && externalPositionAvailable && now-lastProgressAt>=3200)
        {
            nativeStalled=true;
            FreezeLostPlayback(lastProgressPosition);
        }
        else if(!externalPositionAvailable && now-lastGoodPoll>=5500 && Source!="yandex.web")
            FreezeLostPlayback();
    }

    public bool UpdateNativePlayback(YandexLyricsBridge.PlaybackState state)
        => ApplyNativePlayback(state,Environment.TickCount64,true);

    internal bool ApplyNativePlayback(YandexLyricsBridge.PlaybackState state,long now,bool fresh)
    {
        if (string.IsNullOrWhiteSpace(state.Title) || state.Duration <= 0) return false;
        if(fresh)
        {
            string owner=state.TrackId+"\n"+state.Title+"\n"+state.Artist;
            if(owner!=progressOwner || !state.Playing || lastNativeState?.Playing==false && !nativeStalled ||
                Math.Abs(state.Position-lastProgressPosition)>.01)
            {
                progressOwner=owner;
                lastProgressPosition=state.Position;
                lastProgressAt=now;
                nativeStalled=false;
            }
            else if(now-lastProgressAt>=3200)nativeStalled=true;
            nativeMetadataAt=now;
        }
        if(nativeStalled && state.Playing)state=state with {Playing=false};
        bool audioSourceChanged = lastNativeState?.AudioSource?.Fingerprint != state.AudioSource?.Fingerprint || (lastNativeState?.AudioPending ?? false) != state.AudioPending;
        if (audioSourceChanged || lastNativeState == null || lastNativeState.Playing != state.Playing || lastNativeState.TrackId != state.TrackId || lastNativeState.Title != state.Title || lastNativeState.Artist != state.Artist) nativeRevision++;
        lastNativeState = state;
        if (ClipOwnerTrackId!=state.TrackId && Source != "ru.yandex.desktop.music" && (session != null && !IsVideo || IsVideo && !state.Playing)) return false;
        if (state.Playing) sourceStability.Accept(Source, "ru.yandex.desktop.music", true, Environment.TickCount64);
        bool sourceChanged = Source != "ru.yandex.desktop.music";
        bool changed = sourceChanged || audioSourceChanged || !Available || nativeTrackId != state.TrackId || Title != state.Title || Artist != state.Artist || Playing != state.Playing;
        bool trackChanged = sourceChanged || audioSourceChanged || nativeTrackId != state.TrackId || Title != state.Title || Artist != state.Artist;
        if (trackChanged) { SelectArtworkOwner("ru.yandex.desktop.music\n" + state.Title + "\n" + state.Artist, true); ArtworkReady = string.IsNullOrEmpty(state.ArtworkUrl); Album = ""; }
        if (IsVideo) DisconnectSession();
        windowVideoAvailable = false;
        IsVideo = false;
        nativeAvailable = session == null; nativeUpdatedAt = Environment.TickCount64; nativeTrackId = state.TrackId;
        Source = "ru.yandex.desktop.music"; Title = state.Title; Artist = state.Artist; Duration = state.Duration; Playing = state.Playing;
        CanPlay = CanSeek = true; CanNext = CanPrevious = true;
        UpdateExternalPosition(state.Position, trackChanged, state.Playing);
        nativeUpdatedAt=now;
        LoadNativeArtwork(state);
        return changed;
    }
    public bool CanPlay { get; private set; }
    public bool CanNext { get; private set; }
    public bool CanPrevious { get; private set; }
    public bool CanSeek { get; private set; }
    public double Duration { get; private set; }
    private MediaService? previewSource;
    public double Position => previewSource != null ? previewSource.Position : externalPositionAvailable && Source == "ru.yandex.desktop.music" ? externalClock.At(DateTimeOffset.UtcNow) : clock.At(DateTimeOffset.UtcNow);
    public void UpdateExternalPosition(double? position, bool discontinuity = false, bool? isPlaying = null)
    {
        bool first = !externalPositionAvailable;
        externalPositionAvailable = position.HasValue;
        if (position.HasValue)
        {
            nativeUpdatedAt = Environment.TickCount64;
            externalClock.Sample(position.Value, Duration, isPlaying ?? Playing, DateTimeOffset.UtcNow, discontinuity || first);
        }
    }
    public BitmapImage? Artwork { get; private set; }
    internal void SetPreviewArtwork(BitmapImage? image) { Artwork = image; ArtworkReady = true; }
    internal void CopyPreviewState(MediaService original)
    {
        if (ReferenceEquals(original, this)) throw new ArgumentException("Preview source must be another media service", nameof(original));
        previewSource=original;
        nativeAvailable=original.Available;windowVideoAvailable=false;externalPositionAvailable=false;
        Source=original.Source;Title=original.Title;Artist=original.Artist;Album=original.Album;IsVideo=original.IsVideo;
        Duration=original.Duration;Playing=original.Playing;Artwork=original.Artwork;ArtworkReady=original.ArtworkReady;
        CanPlay=original.CanPlay;CanSeek=original.CanSeek;CanNext=original.CanNext;CanPrevious=original.CanPrevious;
        clock.Sample(original.Position,Duration,Playing,1,DateTimeOffset.UtcNow,DateTimeOffset.UtcNow);
    }
    public string? Error { get; private set; }
    public event Action? Updated;
    public IReadOnlyList<GlobalSystemMediaTransportControlsSession> Sessions { get; private set; } = [];
    public string? SelectedSource { get; set; }
    public async Task InitializeAsync()
    {
        if (manager != null) { await RefreshAsync(); return; }
        try { manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync(); manager.CurrentSessionChanged += ManagerChanged; manager.SessionsChanged += ManagerChanged; }
        catch (Exception ex) { Error = "Windows не предоставила доступ к плеерам: " + ex.Message; }
        await RefreshAsync();
    }
    private long metadataGeneration;
    private sealed record SessionSample(GlobalSystemMediaTransportControlsSession Session,
        GlobalSystemMediaTransportControlsSessionMediaProperties Properties, PlaybackCandidate Rank);

    private async Task<SessionSample?> ReadCandidateAsync(GlobalSystemMediaTransportControlsSession candidate,
        GlobalSystemMediaTransportControlsSession? current)
    {
        try
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromMilliseconds(1200));
            var metadata=await candidate.TryGetMediaPropertiesAsync().AsTask(timeout.Token).WaitAsync(timeout.Token);
            if(disposed || metadata==null)return null;
            string source=CanonicalSource(candidate.SourceAppUserModelId);
            bool video=VideoSource(source,metadata.Artist,metadata.PlaybackType);
            bool playing=source=="ru.yandex.desktop.music" && lastNativeState!=null && Environment.TickCount64-nativeMetadataAt<3200
                ?lastNativeState.Playing
                :candidate.GetPlaybackInfo().PlaybackStatus==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            return new(candidate,metadata,new(source,SessionPriority(playing,video),ReferenceEquals(candidate,current)));
        }
        catch(Exception) { return null; } // A closed or stalled session must not block other players.
    }

    public async Task RefreshAsync()
    {
        if (disposed) return;
        if (updating) { refreshPending = true; return; }
        updating = true;
        try
        {
            long revision = nativeRevision;
            long generation=Interlocked.Read(ref metadataGeneration);
            Sessions = manager?.GetSessions().Where(x => !ExcludedMediaSource(x.SourceAppUserModelId)).ToArray() ?? [];
            if(ClipOwnerTrackId is {} clipOwner && lastNativeState is {} clipTrack && clipTrack.TrackId==clipOwner)
            { ApplyNativePlayback(clipTrack,nativeMetadataAt,false); Updated?.Invoke(); return; }
            bool desktopGone=Sessions.Any(s=>CanonicalSource(s.SourceAppUserModelId)=="ru.yandex.desktop.music")
                && Environment.TickCount64-nativeMetadataAt>=3200 && !await Task.Run(DesktopPlayerExists);
            var currentSession=manager?.GetCurrentSession();
            var reads=Sessions.Where(s=>!desktopGone || CanonicalSource(s.SourceAppUserModelId)!="ru.yandex.desktop.music")
                .Select(s=>ReadCandidateAsync(s,currentSession)).ToArray();
            var results=await Task.WhenAll(reads);
            if (disposed || revision!=nativeRevision || generation!=System.Threading.Interlocked.Read(ref metadataGeneration))
            { refreshPending=!disposed; return; }
            var candidates=results.OfType<SessionSample>().ToArray();
            var winner=PlaybackSelection.Choose(candidates.Select(c=>c.Rank).ToArray(),
                CanonicalSource(SelectedSource??""),Source);
            var selected=winner<0?null:candidates[winner];
            var next=selected?.Session;
            bool playingMusic=selected?.Rank.Priority==3;
            var browserVideo = nativeOnly || App.SelfTestMode || App.VerificationMode || playingMusic ||
                (lastNativeState is {Playing:true} && Environment.TickCount64-nativeMetadataAt<3200)
                ? null : await YouTubeBrowserBridge.Shared.ReadAsync();
            if (disposed || revision!=nativeRevision || generation!=Interlocked.Read(ref metadataGeneration))
            { refreshPending=!disposed; return; }
            bool nativeMusicPlaying = lastNativeState is { Playing: true } && Environment.TickCount64 - nativeMetadataAt < 3200;
            if (nativeMusicPlaying && Source != "ru.yandex.desktop.music" && !candidates.Any(x => x.Rank.Priority == 3 && x.Rank.Source != "ru.yandex.desktop.music"))
            {
                DisconnectSession();
                if(ApplyNativePlayback(lastNativeState!,nativeMetadataAt,false))
                {
                    Updated?.Invoke(); return;
                }
            }
            if (!nativeMusicPlaying && !playingMusic && browserVideo != null && (browserVideo.Playing || Source == "youtube.bridge" || next == null && lastNativeState == null))
            {
                if (!sourceStability.Accept(Source, "youtube.bridge", false, Environment.TickCount64)) return;
                bool changed = Source != "youtube.bridge" || youtubeId != browserVideo.Id;
                DisconnectSession(); nativeAvailable = false; windowVideoAvailable = true;
                Source = "youtube.bridge"; IsVideo = true; youtubeId = browserVideo.Id;
                Title = browserVideo.Title; Artist = browserVideo.Artist; Album = "";
                Playing = browserVideo.Playing; Duration = browserVideo.Duration;
                CanPlay = YouTubeBrowserBridge.Shared.CanControl(youtubeId); CanNext = CanPrevious = CanSeek = false;
                clock.Sample(browserVideo.Position + (Playing ? (Environment.TickCount64 - browserVideo.Received) / 1000d : 0), Duration, Playing, 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
                if (changed) { SelectArtworkOwner(CurrentArtworkOwner); ArtworkReady = false; LoadYouTubeArtwork(youtubeId); }
                Updated?.Invoke(); return;
            }
            if (!nativeOnly && !App.SelfTestMode && !App.VerificationMode && !nativeMusicPlaying && !candidates.Any(x => x.Rank.Priority > 0))
            {
                var video = await youTube.ReadAsync();
                if (disposed || revision!=nativeRevision || generation!=Interlocked.Read(ref metadataGeneration)) { refreshPending=!disposed; return; }
                if (video != null)
                {
                    string windowSource=video.Music?"yandex.web":"youtube.window";
                    if (!sourceStability.Accept(Source, windowSource, video.Music, Environment.TickCount64)) return;
                    DisconnectSession(); nativeAvailable = false; windowVideoAvailable = true;
                    bool changed=Source!=windowSource||youtubeId!=video.Id||Title!=video.Title;
                    Source = windowSource; IsVideo = !video.Music; Title = video.Title; Artist = video.Artist; Album = "";youtubeId=video.Id;
                    Playing = video.Playing; Duration = 0;
                    if(changed){SelectArtworkOwner(CurrentArtworkOwner);if(youtubeId.Length==11){ArtworkReady=false;LoadYouTubeArtwork(youtubeId);}}
                    CanPlay = CanNext = CanPrevious = CanSeek = false;
                    clock.Sample(0, 0, false, 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
                    Updated?.Invoke(); return;
                }
            }
            if (Source == "ru.yandex.desktop.music" && lastNativeState is { Playing: true } && Environment.TickCount64 - nativeUpdatedAt < 3200 &&
                !playingMusic)
            {
                DisconnectSession(); nativeAvailable = true; IsVideo = false; return;
            }
            if (next == null)
            {
                if ((nativeAvailable || externalPositionAvailable && Source == "ru.yandex.desktop.music") && Environment.TickCount64 - nativeUpdatedAt < 3200)
                {
                    DisconnectSession(); session = null; nativeAvailable = true; return;
                }
                FreezeLostPlayback();
                if (!sourceStability.Accept(Source, "", false, Environment.TickCount64, IsVideo)) return;
                windowVideoAvailable=false;
                nativeAvailable = false;
                DisconnectSession();
                session = null; Title = "Ничего не играет"; Artist = "Откройте музыку или видео в плеере";
                Artwork = null; Source = ""; Playing = false; IsVideo = false; CanPlay = CanNext = CanPrevious = CanSeek = false;
                SelectArtworkOwner(CurrentArtworkOwner);
                Duration = 0; Album = ""; clock.Sample(0, 0, false, 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow); lastTrack = ""; Updated?.Invoke(); return;
            }
            var properties = selected!.Properties;
            if (disposed || revision!=nativeRevision || generation!=Interlocked.Read(ref metadataGeneration)) { refreshPending=!disposed; return; }
            var playback = next.GetPlaybackInfo();
            if (!sourceStability.Accept(Source, selected.Rank.Source, playingMusic, Environment.TickCount64)) return;
            var timeline = next.GetTimelineProperties();
            if (!ReferenceEquals(session, next))
            {
                DisconnectSession(); session = next;
                thumbnailDirty = true;
                session.MediaPropertiesChanged += MediaPropertiesChanged; session.PlaybackInfoChanged += SessionChanged; session.TimelinePropertiesChanged += SessionChanged;
            }
            windowVideoAvailable=false;
            nativeAvailable = false;
            var native = CanonicalSource(next.SourceAppUserModelId) == "ru.yandex.desktop.music" && Environment.TickCount64 - nativeMetadataAt < 3200 ? lastNativeState : null;
            if(native!=null&&!string.IsNullOrWhiteSpace(properties.Title)&&!string.Equals(properties.Title,native.Title,StringComparison.OrdinalIgnoreCase)&&Environment.TickCount64-nativeMetadataAt>1500)
            {
                native=null;externalPositionAvailable=false;nativeTrackId="";
            }
            Title = native?.Title ?? (string.IsNullOrWhiteSpace(properties.Title) ? "Без названия" : properties.Title);
            Artist = native?.Artist ?? (string.IsNullOrWhiteSpace(properties.Artist) ? properties.AlbumArtist : properties.Artist);
            Album = properties.AlbumTitle;
            Source = CanonicalSource(next.SourceAppUserModelId);
            IsVideo = VideoSource(Source, Artist, properties.PlaybackType);
            if(native==null && Source=="ru.yandex.desktop.music" &&
               (lastNativeState?.Title!=Title || lastNativeState?.Artist!=Artist))nativeTrackId="";
            if(native==null && externalPositionAvailable && Source=="ru.yandex.desktop.music" &&
               lastNativeState?.Title==Title && Environment.TickCount64-lastProgressAt>=3200)
                nativeStalled=true;
            if(native==null)externalPositionAvailable=false;
            Playing = native?.Playing ?? playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            if(native==null && Source=="ru.yandex.desktop.music" && nativeStalled && lastNativeState?.Title==Title)
            {
                if((timeline.Position-timeline.StartTime).TotalSeconds>lastProgressPosition+.1)nativeStalled=false;
                else Playing=false;
            }
            CanPlay = playback.Controls.IsPlayPauseToggleEnabled;
            CanNext = playback.Controls.IsNextEnabled;
            CanPrevious = playback.Controls.IsPreviousEnabled;
            CanSeek = playback.Controls.IsPlaybackPositionEnabled;
            Duration = native?.Duration ?? Math.Max(0, (timeline.EndTime - timeline.StartTime).TotalSeconds);
            double position=Math.Max(0,(timeline.Position-timeline.StartTime).TotalSeconds);
            if(!Playing && nativeStalled && Source=="ru.yandex.desktop.music" && lastNativeState?.Title==Title)
                position=lastProgressPosition;
            clock.Sample(position, Duration, Playing, playback.PlaybackRate ?? 1, timeline.LastUpdatedTime, DateTimeOffset.UtcNow);
            var track = Source + "\n" + Title + "\n" + Artist;
            SelectArtworkOwner(track);
            if (!PreferNativeArtwork && (thumbnailDirty || track != lastTrack || (Artwork == null && properties.Thumbnail != null)))
            {
                thumbnailDirty = false;
                lastTrack = track;
                if (properties.Thumbnail != null && (native == null || string.Equals(properties.Title, native.Title, StringComparison.OrdinalIgnoreCase)))
                {
                    long thumbnailRevision = artworkRevision;
                    ArtworkReady = false;
                    try
                    {
                        using var timeout=new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
                        using var input = await properties.Thumbnail.OpenReadAsync().AsTask(timeout.Token).WaitAsync(timeout.Token);
                        using var stream = input.AsStreamForRead();
                        var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad;
                        bitmap.DecodePixelWidth = 240; bitmap.StreamSource = stream; bitmap.EndInit(); bitmap.Freeze();
                        if (disposed || generation!=Interlocked.Read(ref metadataGeneration) || track != CurrentArtworkOwner || thumbnailRevision != artworkRevision || PreferNativeArtwork) { refreshPending = true; return; }
                        Artwork = bitmap; ArtworkReady = true;
                    }
                    catch (Exception) { if (track == CurrentArtworkOwner && thumbnailRevision == artworkRevision) ArtworkReady = true; }
                }
                else
                {
                    if(Source!="ru.yandex.desktop.music")Artwork=null;
                    ArtworkReady=true;
                }
            }
            if(disposed || generation!=Interlocked.Read(ref metadataGeneration) || revision!=nativeRevision)
            { refreshPending=!disposed; return; }
            lastGoodPoll=Environment.TickCount64; Error = null; Updated?.Invoke();
        }
        catch (Exception ex) { if(Environment.TickCount64-lastGoodPoll>5000)FreezeLostPlayback(); Error = "Плеер недоступен: " + ex.Message; Updated?.Invoke(); }
        finally { updating = false; if (refreshPending && !disposed) { refreshPending = false; RequestRefresh(); } }
    }
    private static bool DesktopPlayerExists()
    {
        foreach(string name in new[]{"Яндекс Музыка","YandexMusic"})
        {
            var processes=System.Diagnostics.Process.GetProcessesByName(name);
            foreach(var process in processes)process.Dispose();
            if(processes.Length!=0)return true;
        }
        return false;
    }
    private long lastGoodPoll;
    internal void FreezeLostPlayback(double? confirmed=null)
    {
        if(!Playing)return;
        double position=confirmed??Position;
        Playing=false;
        if(Source=="ru.yandex.desktop.music" && lastNativeState!=null)
        {
            lastNativeState=lastNativeState with {Playing=false,Position=position};
            nativeRevision++;
        }
        externalPositionAvailable=false;
        var now=DateTimeOffset.UtcNow;
        clock.Sample(position,Duration,false,1,now,now);
        Updated?.Invoke();
    }
    private void ManagerChanged(GlobalSystemMediaTransportControlsSessionManager sender, object args) { Interlocked.Increment(ref metadataGeneration); RequestRefresh(); }
    private void SessionChanged(GlobalSystemMediaTransportControlsSession sender, object args) => RequestRefresh();
    private void MediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, object args) { Interlocked.Increment(ref metadataGeneration); thumbnailDirty = true; RequestRefresh(); }
    private void RequestRefresh()
    {
        if (disposed || dispatcher.HasShutdownStarted || Interlocked.Exchange(ref refreshQueued, 1) != 0) return;
        dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(async () => { Interlocked.Exchange(ref refreshQueued, 0); if (!disposed) await RefreshAsync(); }));
    }
    private void DisconnectSession()
    {
        if (session == null) return;
        session.MediaPropertiesChanged -= MediaPropertiesChanged; session.PlaybackInfoChanged -= SessionChanged; session.TimelinePropertiesChanged -= SessionChanged; session = null;
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true; DisconnectSession();
        artworkCancellation?.Cancel(); artworkCancellation?.Dispose();
        if (manager != null) { manager.CurrentSessionChanged -= ManagerChanged; manager.SessionsChanged -= ManagerChanged; }
    }
    public async Task<bool> CommandAsync(string command, double seconds = 0)
    {
        if (Source == "youtube.bridge")
        {
            if (command != "toggle") return false;
            bool success = await YouTubeBrowserBridge.Shared.SetPlayingAsync(youtubeId, !Playing);
            if (success) await RefreshAsync();
            return success;
        }
        var current = session;
        if (current == null) return false;
        try
        {
            return command switch
            {
                "toggle" => await current.TryTogglePlayPauseAsync(),
                "next" => await current.TrySkipNextAsync(),
                "previous" => await current.TrySkipPreviousAsync(),
                "seek" => await current.TryChangePlaybackPositionAsync(current.GetTimelineProperties().StartTime.Ticks + TimeSpan.FromSeconds(Math.Clamp(seconds, 0, Duration)).Ticks),
                _ => false
            };
        }
        catch (Exception ex) { Error = ex.Message; return false; }
    }
}
