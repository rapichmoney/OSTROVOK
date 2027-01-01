namespace OSTROVOK;

public partial class MainWindow
{
    private Services.YandexLyricsBridge.PlaybackState? yandexPlayback;
    private bool pollingYandex, writingYandexVolume, ratingYandex, yandexBridgeInterrupted;
    private double? pendingYandexVolume;
    private double lastYandexVolume = .5;
    private long yandexStateAt, yandexCommandRevision;
    private int yandexTransportInFlight;
    private bool HasYandexVolume => IsYandexSelected && yandexPlayback != null && Environment.TickCount64 - yandexStateAt < 8000;
    private bool IsYandexSelected => media.Source == "ru.yandex.desktop.music";
    private bool CanProbeYandex => IsYandexSelected || !media.Playing || media.IsVideo || media.Source.Length==0 ||
        Services.MediaService.GeneratedSource(media.Source);
    private bool HasLiveYandexBridge => IsYandexSelected && settings.YandexLyricsEnabled &&
        yandexPlayback != null && Environment.TickCount64 - yandexStateAt < 4000;
    private bool CanSeekSelectedPlayer => media.CanSeek || HasLiveYandexBridge;

    private long nextYandexPortCheck;
    private bool checkingYandexPort, yandexShortcutsChecked;

    private async Task EnsureYandexPortAsync()
    {
        if (!LivePlaybackEnabled || closing || !settings.YandexLyricsEnabled ||
            checkingYandexPort || Environment.TickCount64 < nextYandexPortCheck) return;
        nextYandexPortCheck = Environment.TickCount64 + 30000;
        checkingYandexPort = true;
        try
        {
            if (!yandexShortcutsChecked)
            {
                await Task.Run(() => Services.YandexLaunchSetup.Install());
                yandexShortcutsChecked = true;
            }
            if (closing || System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties()
                .GetActiveTcpListeners().Any(endpoint => endpoint.Port == yandexLyrics.Port)) return;
            foreach (string name in new[] { "Яндекс Музыка", "YandexMusic" })
            {
                var processes = System.Diagnostics.Process.GetProcessesByName(name);
                try
                {
                    if (!processes.Any(process => process.MainWindowHandle != IntPtr.Zero)) continue;
                    await yandexLyrics.ConnectPlayerAsync();
                    await RefreshYandexPlaybackAsync();
                    return;
                }
                finally { foreach (var process in processes) process.Dispose(); }
            }
        }
        catch (Exception error) when (Services.YandexLaunchSetup.IsRecoverable(error) ||
            error is InvalidOperationException or System.Net.NetworkInformation.NetworkInformationException)
        {
            App.Diagnostics?.Error(Services.DiagnosticArea.Connections, error);
        }
        finally { checkingYandexPort = false; }
    }

    private async Task RefreshYandexPlaybackAsync()
    {
        if (closing || pollingYandex || yandexTransportInFlight > 0 || !CanProbeYandex || !settings.YandexLyricsEnabled || writingYandexVolume || seeking || ratingYandex) return;
        pollingYandex = true;
        long revision = yandexCommandRevision;
        try
        {
            yandexLyrics.PrefetchEnabled = settings.LyricsEnabled && settings.YandexLyricsEnabled;
            var state = await yandexLyrics.PlaybackAsync();
            if (closing || !CanProbeYandex || seeking || writingYandexVolume || ratingYandex || revision != yandexCommandRevision) return;
            if (state == null)
            {
                yandexBridgeInterrupted = true;
                if (Environment.TickCount64 - yandexStateAt < 3200) return;
            }
            if(state!=null && Services.MediaService.GeneratedSource(media.Source) &&
                !Services.MediaService.MatchesYandexSession(media.Source,media.Title,media.Artist,media.Duration,media.Playing,state))
            {
                yandexPlayback=null;
                UpdateYandexRating();
                return;
            }
            yandexPlayback = state;
            if (state != null)
            {
                yandexStateAt = Environment.TickCount64;
                bool reconnected = yandexBridgeInterrupted;
                yandexBridgeInterrupted = false;
                if (reconnected) media.ResetNativePlaybackProgress();
                if (media.UpdateNativePlayback(state) || reconnected) UpdateMedia();
            }
            // MediaService commits playback and position together, including stalled samples.
            if (state?.Volume > .001) lastYandexVolume = state.Volume;
            Timeline.IsEnabled = media.Duration > 0 && CanSeekSelectedPlayer;
            RefreshVolume(); UpdateYandexRating();RefreshTrackClip();RefreshClipPresentation();RefreshVideoPresentation();
        }
        finally { pollingYandex = false; }
    }
    private string? artistOwner;
    private void RefreshArtistLinks()
    {
        var state=yandexPlayback;
        if(!IsYandexSelected || demonstration || state==null || state.TrackId!=media.YandexTrackId || state.Artist!=TrackArtist.Text ||
           state.Title!=TrackTitle.Text || !state.Artists.Any(a=>a.Id.Length>0) ||
           string.Join(", ",state.Artists.Select(a=>a.Name))!=state.Artist)
        {
            if(artistOwner!=null){var text=TrackArtist.Text;TrackArtist.Inlines.Clear();TrackArtist.Text=text;artistOwner=null;}
            return;
        }
        var owner=state.TrackId+":"+state.Artist+":"+string.Join(",",state.Artists.Select(a=>a.Id));
        if(artistOwner==owner)return;
        artistOwner=owner;
        TrackArtist.Inlines.Clear();
        foreach(var artist in state.Artists)
        {
            if(TrackArtist.Inlines.Count>0)TrackArtist.Inlines.Add(", ");
            if(artist.Id.Length==0){TrackArtist.Inlines.Add(artist.Name);continue;}
            var link=new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(artist.Name))
            {
                Foreground=playbackAccent,TextDecorations=null,ToolTip="Перейти к исполнителю в Яндекс Музыке",
                Cursor=System.Windows.Input.Cursors.Hand
            };
            link.MouseEnter+=(_,_)=>link.TextDecorations=System.Windows.TextDecorations.Underline;
            link.MouseLeave+=(_,_)=>link.TextDecorations=null;
            link.Click+=async (_,e)=>
            {
                e.Handled=true;
                if(IsolatedMode || artistOwner!=owner || media.YandexTrackId!=state.TrackId || yandexPlayback?.TrackId!=state.TrackId)return;
                if(!await yandexLyrics.OpenArtistAsync(state.TrackId,artist.Id) && !closing)
                    link.ToolTip="Не удалось открыть исполнителя. Проверьте подключение Яндекс Музыки.";
            };
            TrackArtist.Inlines.Add(link);
        }
    }
    private bool? lastLikedVisual;
    private void UpdateYandexRating()
    {
        RefreshArtistLinks();
        var visible = IsYandexSelected ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        YandexLikeButton.Visibility = YandexDislikeButton.Visibility = visible;
        YandexLikeButton.IsEnabled = !ratingYandex && yandexPlayback?.CanLike == true;
        YandexDislikeButton.IsEnabled = !ratingYandex && yandexPlayback?.CanDislike == true;
        bool liked = yandexPlayback?.Liked == true, disliked = yandexPlayback?.Disliked == true;
        if (lastLikedVisual != liked)
            {
            YandexLikeIcon.Clip = null;
            if (liked) PolishedMotion.FillFromBottom(YandexLikeIcon, () => YandexLikeIcon.Data = (System.Windows.Media.Geometry)FindResource("Yandex_liked_xs"));
            else PolishedMotion.Swap(YandexLikeIcon, () => YandexLikeIcon.Data = (System.Windows.Media.Geometry)FindResource("Yandex_like_xs"), 300, 0);
        }
        lastLikedVisual = liked;
        YandexDislikeIcon.Data = (System.Windows.Media.Geometry)FindResource(disliked ? "Yandex_disliked_xs" : "Yandex_dislike_xs");
        var likeColor = liked ? System.Windows.Media.Color.FromRgb(233, 78, 96) : ((System.Windows.Media.SolidColorBrush)FindResource("Secondary")).Color;
        if (YandexLikeIcon.Fill is not System.Windows.Media.SolidColorBrush likeBrush || likeBrush.IsFrozen)
        { likeBrush = new System.Windows.Media.SolidColorBrush(likeColor); YandexLikeIcon.Fill = likeBrush; }
        if (likeBrush.Color != likeColor) PolishedMotion.Color(likeBrush, likeColor, 300);
        YandexDislikeIcon.Fill = (System.Windows.Media.Brush)FindResource(disliked ? "Ink" : "Secondary");
        YandexLikeButton.ToolTip = liked ? "Убрать из «Мне нравится»" : "Нравится — добавить в «Мне нравится»";
        System.Windows.Controls.ToolTipService.SetShowOnDisabled(YandexLikeButton, true);
        System.Windows.Controls.ToolTipService.SetShowOnDisabled(YandexDislikeButton, true);
        string unavailable = yandexPlayback == null ? "Нет прямого подключения. Настройки → Музыка → Подключить Яндекс Музыку." : "Панель Яндекс Музыки не разрешает оценку этого трека.";
        if (!ratingYandex && yandexPlayback?.CanLike != true) YandexLikeButton.ToolTip = unavailable;
        if (!ratingYandex && yandexPlayback?.CanDislike != true) YandexDislikeButton.ToolTip = unavailable;
        System.Windows.Automation.AutomationProperties.SetItemStatus(YandexLikeButton, liked ? "Нравится" : "Без оценки");
        System.Windows.Automation.AutomationProperties.SetItemStatus(YandexDislikeButton, disliked ? "Не нравится" : "Без оценки");
    }
    private async void RateYandexTrack(object sender, System.Windows.RoutedEventArgs e)
    {
        if (demonstration) { WelcomeExampleCommand((sender as System.Windows.Controls.Button)?.Tag as string ?? "like"); return; }
        if (!IsYandexSelected || ratingYandex || yandexPlayback == null) return;
        string? command = (sender as System.Windows.Controls.Button)?.Tag as string;
        if (command is not ("like" or "dislike")) return;
        ratingYandex = true; UpdateYandexRating();
        long revision = ++yandexCommandRevision;
        try
        {
            var state = await yandexLyrics.PlaybackAsync(command, expectedTrackId: yandexPlayback.TrackId);
            if (closing || !IsYandexSelected || revision != yandexCommandRevision) return;
            if (state == null) Status.Text = "Яндекс Музыка не приняла оценку. Проверьте подключение и повторите.";
            else { yandexPlayback = state; await media.RefreshAsync(); }
        }
        finally { ratingYandex = false; if (!closing) { UpdateYandexRating(); await RefreshYandexPlaybackAsync(); } }
    }
    private async Task<bool> SeekSelectedPlayerAsync(double seconds)
    {
        long revision = ++yandexCommandRevision;
        if (HasLiveYandexBridge)
        {
            string expected=yandexPlayback?.TrackId??"";
            if(expected.Length==0)return false;
            var state = await yandexLyrics.PlaybackAsync("seek", Math.Clamp(seconds, 0, media.Duration),expectedTrackId:expected);
            if(closing || !IsYandexSelected || revision != yandexCommandRevision || state?.TrackId!=expected)return false;
            if (state != null) { yandexPlayback = state; media.UpdateNativePlayback(state); media.UpdateExternalPosition(state.Position, discontinuity: true, isPlaying: state.Playing); return true; }
            return false;
        }
        return await media.CommandAsync("seek", seconds);
    }
    private async void QueueYandexVolume(double value)
    {
        pendingYandexVolume = Math.Clamp(value, 0, 1);
        yandexCommandRevision++;
        if (writingYandexVolume) return;
        writingYandexVolume = true;
        try
        {
            while (pendingYandexVolume is double next && !closing && IsYandexSelected)
            {
                pendingYandexVolume = null;
                long revision = yandexCommandRevision;
                var state = await yandexLyrics.PlaybackAsync("volume", next);
                if (closing || !IsYandexSelected || revision != yandexCommandRevision) continue;
                if (state == null)
                {
                    yandexPlayback = null;
                    if (audio.SetVolume((float)next)) Status.Text = "Используется системная громкость. Прямое подключение Яндекс Музыки восстанавливается.";
                    else Status.Text = "Нет доступа к звуку: проверьте устройство вывода Windows.";
                    break;
                }
                yandexPlayback = state;
                if (state.Volume > .001) lastYandexVolume = state.Volume;
            }
        }
        finally { writingYandexVolume = false; pendingYandexVolume = null; if (!closing) RefreshVolume(); }
    }
    private async Task<bool> CommandSelectedPlayerAsync(string command)
    {
        if (IsYandexSelected && command is ("next" or "previous")) media.HoldYandexDuringSkip();
        if (HasLiveYandexBridge)
        {
            long revision = ++yandexCommandRevision;
            yandexTransportInFlight++;
            try
            {
                var state = await yandexLyrics.PlaybackAsync(command);
                if (closing || !IsYandexSelected || revision != yandexCommandRevision) return true;
                if (state == null) return false;
                yandexPlayback = state;
                yandexStateAt = Environment.TickCount64;
                media.UpdateNativePlayback(state);
                UpdateMedia();
                return true;
            }
            finally
            {
                yandexTransportInFlight--;
                if (!IsolatedMode) _ = RefreshYandexPlaybackAsync();
            }
        }
        return await media.CommandAsync(command);
    }
}
