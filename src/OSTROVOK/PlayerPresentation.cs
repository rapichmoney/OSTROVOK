using System.Windows.Controls;

namespace DesktopIsland;

public partial class MainWindow
{
    private bool titleOnlyVideo;
    private bool albumLayout;
    private bool MusicCarousel=>media.Available&&!media.IsVideo&&!clipMode;
    private double artworkTargetWidth=-1,artworkTargetHeight=-1;
    private string nextArtworkShown="";
    private bool nextAlbumVisible;
    private bool AlbumLayoutWanted=>media.Available&&!media.IsVideo&&!clipMode&&!PlayerHasLyrics;
    private bool HasNextAlbumTrack=>AlbumLayoutWanted&&IsYandexSelected&&yandexPlayback?.TrackId==yandexLyrics.NextOwner&&Environment.TickCount64-yandexStateAt<8000&&!string.IsNullOrWhiteSpace(yandexLyrics.NextTitle);
    private void RefreshVideoPresentation()
    {
        if(draggingWindow||seeking||writingYandexVolume)return;
        CaptureTrackNeighbors();
        bool video=media.IsVideo&&!clipMode;
        bool titleOnly=video&&media.Artwork==null;
        bool changed=titleOnlyVideo!=titleOnly;
        titleOnlyVideo=titleOnly;
        ArtworkFrame.Visibility=titleOnly?System.Windows.Visibility.Collapsed:System.Windows.Visibility.Visible;
        bool album=MusicCarousel&&(CoverRollActive||WaitingForTrackIdentity)?albumLayout:AlbumLayoutWanted;
        bool centered=MusicCarousel;
        bool layoutChanged=albumLayout!=album;
        bool moveDetails=layoutChanged&&TrackDetails.IsVisible&&Motion.Enabled;
        var oldDetails=moveDetails?TrackDetails.TranslatePoint(new System.Windows.Point(),TrackIdentity):new System.Windows.Point();
        var oldArt=moveDetails?ArtworkFrame.TranslatePoint(new System.Windows.Point(),TrackIdentity):new System.Windows.Point();
        albumLayout=album;
        double artWidth=video?144:album?176:96,artHeight=video?81:album?176:96;
        if(artworkTargetWidth!=artWidth||artworkTargetHeight!=artHeight)
        {
            artworkTargetWidth=artWidth;artworkTargetHeight=artHeight;
            foreach(var element in new System.Windows.FrameworkElement[]{ArtworkFrame,ArtworkViewport,Artwork})
            {
                Motion.Tween(element,WidthProperty,artWidth,layoutChanged?560:0);
                Motion.Tween(element,HeightProperty,artHeight,layoutChanged?560:0);
            }
        }
        double coverRadius=video?8:Math.Clamp(artWidth/8,8,16);
        ArtworkFrame.CornerRadius=new System.Windows.CornerRadius(coverRadius);
        ArtworkViewport.Clip=new System.Windows.Media.RectangleGeometry(new System.Windows.Rect(0,0,artWidth,artHeight),coverRadius,coverRadius);
        ArtworkColumn.Width=new System.Windows.GridLength(titleOnly||centered?0:video?160:112);
        System.Windows.Controls.Grid.SetColumn(ArtworkFrame,centered?1:0);
        ArtworkFrame.HorizontalAlignment=centered?System.Windows.HorizontalAlignment.Center:System.Windows.HorizontalAlignment.Left;
        System.Windows.Controls.Grid.SetRow(TrackDetails,centered?1:0);
        TrackDetails.Margin=centered?new System.Windows.Thickness(0,12,0,0):new System.Windows.Thickness(0);
        TrackTitle.TextAlignment=TrackArtist.TextAlignment=centered?System.Windows.TextAlignment.Center:System.Windows.TextAlignment.Left;
        TrackDetails.HorizontalAlignment=centered?System.Windows.HorizontalAlignment.Center:System.Windows.HorizontalAlignment.Stretch;
        TrackDetails.MaxWidth=centered?Math.Max(120,TrackIdentity.ActualWidth-224):double.PositiveInfinity;
        ClipAvailableMark.HorizontalAlignment=centered?System.Windows.HorizontalAlignment.Center:System.Windows.HorizontalAlignment.Left;
        RefreshCarouselNeighbors();
        if(moveDetails)
        {
            TrackIdentity.UpdateLayout();
            foreach(var pair in new[]{(Element:(System.Windows.FrameworkElement)TrackDetails,Before:oldDetails),(Element:(System.Windows.FrameworkElement)ArtworkFrame,Before:oldArt)})
            {
                var now=pair.Element.TranslatePoint(new System.Windows.Point(),TrackIdentity);
                var transform=new System.Windows.Media.TranslateTransform(pair.Before.X-now.X,pair.Before.Y-now.Y);
                pair.Element.RenderTransform=transform;
                Motion.Tween(transform,System.Windows.Media.TranslateTransform.XProperty,0,560);
                Motion.Tween(transform,System.Windows.Media.TranslateTransform.YProperty,0,560);
            }
        }
        AlbumActions.Visibility=album?System.Windows.Visibility.Visible:System.Windows.Visibility.Collapsed;
        bool queueChanged=nextAlbumVisible!=HasNextAlbumTrack;nextAlbumVisible=HasNextAlbumTrack;
        NextTrackRow.Visibility=nextAlbumVisible?System.Windows.Visibility.Visible:System.Windows.Visibility.Collapsed;
        NextTrackTitle.Text=HasNextAlbumTrack?yandexLyrics.NextTitle:"";
        NextTrackArtist.Text=HasNextAlbumTrack?yandexLyrics.NextArtist:"";
        string nextArt=HasNextAlbumTrack?yandexLyrics.NextArtwork:"";
        if(nextArt!=nextArtworkShown)
        {
            nextArtworkShown=nextArt;NextTrackArtwork.Source=null;
            NextTrackArtwork.Visibility=System.Windows.Visibility.Collapsed;
            if(System.Uri.TryCreate(nextArt,System.UriKind.Absolute,out var uri)&&uri.Scheme=="https"&&uri.Host.EndsWith(".yandex.net",System.StringComparison.OrdinalIgnoreCase))
            {NextTrackArtwork.Source=new System.Windows.Media.Imaging.BitmapImage(uri);NextTrackArtwork.Visibility=System.Windows.Visibility.Visible;}
        }
        FindAlbumLyrics.Content=lyricsLoading?"Поиск текста…":"Найти текст";
        FindAlbumLyrics.IsEnabled=!lyricsLoading;
        bool youtube=media.Source.StartsWith("youtube",System.StringComparison.OrdinalIgnoreCase)||string.Equals(media.Artist,"YouTube",System.StringComparison.OrdinalIgnoreCase);
        VideoSourceBadge.Visibility=titleOnly&&youtube?System.Windows.Visibility.Visible:System.Windows.Visibility.Collapsed;
        TrackTitle.MaxHeight=video?140:58;
        TrackArtist.Visibility=video&&string.Equals(media.Artist,"YouTube",System.StringComparison.OrdinalIgnoreCase)?System.Windows.Visibility.Collapsed:System.Windows.Visibility.Visible;
        OpenYouTubeButton.Visibility=video&&media.TrackPageUrl.StartsWith("https://www.youtube.com/watch?v=",System.StringComparison.Ordinal)?System.Windows.Visibility.Visible:System.Windows.Visibility.Collapsed;
        bool hasTime=!video||media.Duration>0;
        Timeline.Visibility=TimelineLabels.Visibility=hasTime?System.Windows.Visibility.Visible:System.Windows.Visibility.Collapsed;
        TransportButtons.Visibility=!video||media.CanPlay?System.Windows.Visibility.Visible:System.Windows.Visibility.Collapsed;
        if(!clipMode)PlayerLyricsArea.Visibility=video||album?System.Windows.Visibility.Collapsed:System.Windows.Visibility.Visible;
        if((changed||layoutChanged||queueChanged)&&expanded&&Navigation.SelectedIndex==0)AnimateExpansion(true);
    }
    private void OpenYouTubeVideo(object sender,System.Windows.RoutedEventArgs e)
    {
        if(media.IsVideo&&media.TrackPageUrl.StartsWith("https://www.youtube.com/watch?v=",System.StringComparison.Ordinal))Open(media.TrackPageUrl);
    }
    private bool? lastPlaybackVisual;
    private void UpdatePlaybackButton(bool playing)
    {
        if (lastPlaybackVisual != playing) PolishedMotion.Swap(PlaybackIcon, () => PlaybackIcon.Data = System.Windows.Media.Geometry.Parse(playing ? "M 2,2 L 8,2 L 8,22 L 2,22 Z M 14,2 L 20,2 L 20,22 L 14,22 Z" : "M 5,2 L 19,12 L 5,22 Z"), 180, 0);
        lastPlaybackVisual = playing;
        string action = playing ? "Пауза" : "Воспроизвести";
        PlayButton.ToolTip = action;
        System.Windows.Automation.AutomationProperties.SetName(PlayButton, action);
    }
    internal KeyValuePair<string,string>[] PlaybackSources => new[] { new KeyValuePair<string,string>("", "Автоматически") }
        .Concat(media.Sessions.Select(x => x.SourceAppUserModelId).Distinct().Select(x => new KeyValuePair<string,string>(x, FriendlyPlayerName(x)))).ToArray();
    internal string PlaybackSource => media.SelectedSource ?? "";
    internal string ReadAlongTimingStatus => lyricsResult?.Synced != true ? "Для текущего трека синхронизированный текст пока не найден."
        : lyricsResult.Lines.Any(x => x.Words?.Length > 0) ? "В текущем тексте есть метки слов. Учитываются начало и окончание слова, включая паузы."
        : "В текущем тексте есть только метки строк. Подсветка слов рассчитывается приблизительно.";
    internal async Task SelectPlaybackSourceAsync(string id) { media.SelectedSource = id.Length == 0 ? null : id; await media.RefreshAsync(); }
    internal void RetryCurrentLyrics() => RetryLyrics(this, new RoutedEventArgs());
    internal void OpenCurrentLyricsFile() => OpenLyricsFile(this, new RoutedEventArgs());
    internal void OpenWindowsSoundSettings() => OpenSound(this, new RoutedEventArgs());
    internal string YouTubeConnectionAction => Services.YouTubeBrowserBridge.Shared.IsConnected ? "Отключить YouTube" : Services.YouTubeBrowserBridge.Shared.IsConnecting ? "Отменить подключение YouTube" : "Подключить YouTube";
    internal async Task ToggleYouTubeConnectionAsync()
    {
        var youtube = Services.YouTubeBrowserBridge.Shared;
        if (youtube.IsConnected || youtube.IsConnecting) await youtube.DisconnectAsync(); else youtube.RequestConnection();
        await media.RefreshAsync(); Status.Text = youtube.Status;
    }
    private static string FriendlyPlayerName(string source)
    {
        if (source.Contains("yandex", StringComparison.OrdinalIgnoreCase)) return "Яндекс Музыка";
        if (source.Contains("spotify", StringComparison.OrdinalIgnoreCase)) return "Spotify";
        if (source.Contains("chrome", StringComparison.OrdinalIgnoreCase)) return "Google Chrome";
        if (source.Contains("firefox", StringComparison.OrdinalIgnoreCase)) return "Firefox";
        if (source.Contains("msedge", StringComparison.OrdinalIgnoreCase)) return "Microsoft Edge";
        return source;
    }
}
