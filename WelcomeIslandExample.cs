using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopIsland.Services;

namespace DesktopIsland;

internal sealed record WelcomeTrack(string Title, string Artist, double Duration, double Position, BitmapImage? Artwork, LyricsResult? Lyrics, AppSettings Presentation, bool Custom = true, bool Playing = true, double Volume = .64, bool Liked = false, bool Disliked = false);

public partial class MainWindow
{
    internal event Action? WelcomeMediaUpdated;
    private WelcomeTrack? welcomeOriginalTrack;
    private bool welcomeSecondTrack;
    private bool welcomeExampleMuted;
    private MediaService? welcomeProbe;
    internal static WelcomeTrack WelcomeBuiltInTrack(string id, AppSettings style)
    {
        using var metadata = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Welcome/"+id+".json")).Stream;
        using var document = System.Text.Json.JsonDocument.Parse(metadata); var item = document.RootElement;
        string cover = item.TryGetProperty("Cover",out var coverName)?coverName.GetString()!:id+".png";
        var image = new BitmapImage(new Uri("pack://application:,,,/Assets/Welcome/"+cover)); image.Freeze();
        return new(item.GetProperty("Title").GetString()!,item.GetProperty("Artist").GetString()!,item.GetProperty("Duration").GetDouble(),0,image,null,style,false);
    }
    internal FrameworkElement WelcomeExampleVisual => (FrameworkElement)Content;
    internal AppSettings WelcomePresentation => settings;
    internal string WelcomeExampleTitle => TrackTitle.Text;
    internal double WelcomeExamplePosition => media.Position;
    internal int WelcomeExampleLyricIndex => currentLyricIndex;
    internal object? WelcomeExampleLyricVisual => lyricViews.FirstOrDefault();
    internal UpdateProgressRing WelcomeExampleRing => UpdateRing;
    internal System.Windows.Shapes.Path WelcomeExampleAudioGlyph => VolumeGlyph;
    internal bool WelcomeExampleSkeleton => SkeletonLoading.IsActive(LyricsScroll);
    internal Size WelcomeExampleExtent => new(Math.Max(440, ExpandedBaseWidth), Math.Max(620, settings.PlayerHeight));
    internal bool WelcomeExampleIsIsolated => demonstration && tray == null && !clipboardRegistered && !hotkeyRegistered;
    internal async Task<WelcomeTrack> WelcomeCurrentTrackAsync()
    {
        if (media.Available && !media.IsVideo) return new(media.Title, media.Artist, media.Duration, media.Position, media.Artwork, lyricsResult, settings,true,media.Playing,HasYandexVolume?yandexPlayback!.Volume:audio.Available?audio.Volume:.64,yandexPlayback?.Liked==true,yandexPlayback?.Disliked==true);
        if (!IsolatedMode) return WelcomeBuiltInTrack("gta-vi",settings);
        if (welcomeProbe == null) { welcomeProbe = new MediaService(nativeOnly:true); welcomeProbe.Updated += () => WelcomeMediaUpdated?.Invoke(); }
        var probe = welcomeProbe;
        await probe.InitializeAsync();
        var state = probe.Source == "ru.yandex.desktop.music" ? await yandexLyrics.PlaybackAsync() : null;
        long sampledAt = Environment.TickCount64;
        LyricsResult? lines = null;
        if (probe.Available && probe.Playing && Environment.GetCommandLineArgs().Contains("--preview-welcome"))
        {
            using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { lines = await yandexLyrics.FindAsync(new LyricTrack(probe.Title, probe.Artist, probe.Album, probe.Duration), timeout.Token); }
            catch (OperationCanceledException) { }
        }
        bool same = state!=null && state.Title==probe.Title && state.Artist==probe.Artist;
        double position = same ? Math.Min(probe.Duration,state!.Position+(state.Playing?(Environment.TickCount64-sampledAt)/1000d:0)) : probe.Position;
        return probe.Available && !probe.IsVideo ? new(probe.Title,probe.Artist,probe.Duration,position,probe.Artwork,lines,settings,true,same?state!.Playing:probe.Playing,same?state!.Volume:.64,same&&state!.Liked,same&&state!.Disliked) : WelcomeBuiltInTrack("gta-vi",settings);
    }
    private void LoadWelcomeReviewPreferences()
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopIsland", "settings.json");
        try
        {
            if (!File.Exists(path)) return;
            var saved = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)); if (saved == null) return;
            settings.InterfaceFont = saved.InterfaceFont; settings.ReadAlong = saved.ReadAlong; settings.Radius = saved.Radius;
            settings.PlayerHeight = saved.PlayerHeight; settings.ExpandedWidthOverride = saved.ExpandedWidthOverride;
            settings.CompactWidthOverride = saved.CompactWidthOverride; settings.AnimationStyle = saved.AnimationStyle;
            settings.AnimationSpeed = saved.AnimationSpeed; settings.SpringStrength = saved.SpringStrength; settings.HiddenTabs = saved.HiddenTabs.ToArray();
            settings.LyricsAdjustment=saved.LyricsAdjustment;settings.ReadAlongAdjustment=saved.ReadAlongAdjustment;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
    }
    internal void WelcomeExampleInitialize(WelcomeTrack track)
    {
        if (!demonstration) throw new InvalidOperationException("Example requires an isolated window");
        var style = track.Presentation;
        settings.Detached = true; settings.Topmost = false; settings.ReducedMotion = Motion.Reduced; settings.PlayerHeight = style.PlayerHeight; settings.ExpandedWidthOverride = style.ExpandedWidthOverride; settings.CompactWidthOverride = style.CompactWidthOverride;
        settings.InterfaceFont = style.InterfaceFont; settings.TelegramNotificationsEnabled = true; settings.ReadAlong = style.ReadAlong; settings.Radius = style.Radius;
        settings.AnimationStyle = style.AnimationStyle; settings.AnimationSpeed = style.AnimationSpeed; settings.SpringStrength = style.SpringStrength;
        settings.LyricsAdjustment = style.LyricsAdjustment; settings.ReadAlongAdjustment = style.ReadAlongAdjustment;
        settings.CompactScale = settings.ExpandedScale = 100; settings.Pinned = false;Pin.IsChecked=false;
        yandexPlayback = new(Math.Max(0,track.Position),track.Volume,"welcome-"+track.Title,track.Liked,track.Disliked,true,true,track.Title,track.Artist,track.Duration,track.Playing);
        yandexStateAt = Environment.TickCount64; media.UpdateNativePlayback(yandexPlayback); media.SetPreviewArtwork(track.Artwork);
        UpdateMedia(); ShowLyrics(track.Lyrics, track.Lyrics?.Status ?? "У текущей песни текст пока не загружен");
        HomePanel.Visibility = Visibility.Collapsed; MediaPanel.Visibility = Visibility.Visible;
        Width = 380; Height = 44; Left = Top = 80; ApplyShellAppearance(); RefreshIdleContent();
        updatingVolume = true; Volume.Value = 64; VolumeText.Text = "64%"; updatingVolume = false;
        notesExample();
        void notesExample() { Notes.Text = "Заметка для примера\n\nЭтот текст находится в отдельном учебном окне."; }
        welcomeOriginalTrack = track;
    }
    internal void WelcomeExampleLoadTrack(WelcomeTrack track, bool original = true)
    {
        if (!demonstration) return;
        if (original) { welcomeOriginalTrack = track; welcomeSecondTrack = false; }
        yandexPlayback = new(track.Position,track.Volume,"welcome-"+track.Title,track.Liked,track.Disliked,true,true,track.Title,track.Artist,track.Duration,track.Playing);
        yandexStateAt = Environment.TickCount64; media.UpdateNativePlayback(yandexPlayback);media.SetPreviewArtwork(track.Artwork);
        UpdateMedia();ShowLyrics(track.Lyrics,track.Lyrics?.Status??"Включите свою песню — здесь появится её текст");
        UpdateLyricPosition(track.Position);RefreshIdleContent();if(expanded)AnimateExpansion(true);
    }
    internal void WelcomeExampleSynchronize(WelcomeTrack track)
    {
        if (!demonstration) return;
        if (media.Title!=track.Title||media.Artist!=track.Artist) { WelcomeExampleLoadTrack(track); return; }
        bool stateChanged = media.Playing!=track.Playing;
        yandexPlayback=new(track.Position,track.Volume,"welcome-"+track.Title,track.Liked,track.Disliked,true,true,track.Title,track.Artist,track.Duration,track.Playing);
        yandexStateAt=Environment.TickCount64;media.UpdateNativePlayback(yandexPlayback);UpdatePlaybackButton(track.Playing);UpdateYandexRating();
        if (track.Lyrics!=null&&!SameWelcomeLyrics(lyricsResult,track.Lyrics)) ShowLyrics(track.Lyrics,track.Lyrics.Status);
        if(track.Artwork!=null&&!ReferenceEquals(media.Artwork,track.Artwork)){media.SetPreviewArtwork(track.Artwork);Artwork.Source=track.Artwork;CompactArtwork.Source=track.Artwork;}
        updatingVolume=true;Volume.Value=track.Volume*100;VolumeText.Text=$"{track.Volume*100:0}%";updatingVolume=false;
        WelcomeExampleTick();
        if(stateChanged)RefreshIdleContent();
    }
    private static bool SameWelcomeLyrics(LyricsResult? a,LyricsResult b) => ReferenceEquals(a,b)||a!=null&&a.PlainText==b.PlainText&&a.Lines.Length==b.Lines.Length&&a.Lines.Zip(b.Lines).All(pair=>pair.First.Seconds==pair.Second.Seconds&&pair.First.EndSeconds==pair.Second.EndSeconds&&pair.First.Text==pair.Second.Text&&(pair.First.Words??[]).SequenceEqual(pair.Second.Words??[]));
    internal void WelcomeExampleCommand(string command, double seconds = 0)
    {
        if (!demonstration || yandexPlayback == null) return;
        if (command is "next" or "previous")
        {
            welcomeSecondTrack = command == "next";
            var next = welcomeSecondTrack ? WelcomeBuiltInTrack("revenge",settings) : welcomeOriginalTrack ?? WelcomeBuiltInTrack("gta-vi",settings);
            WelcomeExampleLoadTrack(next,false); return;
        }
        var state = yandexPlayback with { Position = media.Position };
        state = command switch { "toggle" => state with { Playing = !state.Playing }, "seek" => state with { Position = Math.Clamp(seconds, 0, state.Duration) }, "like" => state with { Liked = !state.Liked }, "dislike" => state with { Disliked = !state.Disliked }, _ => state };
        yandexPlayback = state; yandexStateAt = Environment.TickCount64; media.UpdateNativePlayback(state); media.UpdateExternalPosition(state.Position, command == "seek", state.Playing);
        UpdateMedia(); UpdateYandexRating();
    }
    internal void WelcomeExampleRestoreOriginal() { if (welcomeSecondTrack && welcomeOriginalTrack != null) { welcomeSecondTrack = false; WelcomeExampleLoadTrack(welcomeOriginalTrack,false); } }
    internal void WelcomeExampleStep(int step)
    {
        if (!demonstration) return;
        telegramNoticeTimer.Stop(); clipboardNoticeTimer.Stop(); telegramNoticeActive = clipboardNoticeActive = false; telegramQueue.Clear();
        settings.Pinned=false;Pin.IsChecked=false;
        if(step==3)WelcomeExampleTemporaryTab(2,true);
        Navigation.SelectedIndex = step == 3 ? 2 : 0;
        if (step == 3 && clipboard.Count == 0) clipboard.Add(new ClipboardEntry { Text = "Хорошего дня", Translation = "Have a nice day" });
        installingUpdate=false;availableRelease=null;UpdateRing.Visibility=Visibility.Collapsed;CompactCardIcon.Visibility=Visibility.Visible;
        SetExpanded(step is 1 or 3 or 4);
    }
    internal void WelcomeExampleExpand(bool value) { if(!value&&Pin.IsChecked==true)return;SetExpanded(value); }
    internal void WelcomeExampleUnpin(){Pin.IsChecked=false;settings.Pinned=false;}
    internal void WelcomeExampleResize(double target)
    {
        if(!demonstration)return;double from=Width;settings.CompactWidthOverride=target;Motion.Tween(this,WidthProperty,target,700);if(expanded)SetExpanded(false);
    }
    internal void WelcomeExampleSelect(int tab)
    {
        telegramNoticeTimer.Stop(); clipboardNoticeTimer.Stop(); telegramNoticeActive = clipboardNoticeActive = false; telegramQueue.Clear();
        UpdateTelegramNoticeVisibility();UpdateCompactNotification(false); Navigation.SelectedIndex = tab; SetExpanded(true);
        if(tab==11){NotificationFilter.Visibility=Visibility.Collapsed;NotificationSourcesButton.Visibility=Visibility.Collapsed;}
    }
    internal void WelcomeExampleTabs(IEnumerable<int> ids)
    {
        settings.HiddenTabs = CustomTabs.Select(x => x.Id).Except(ids).ToArray(); ApplyTabVisibility();
        if (settings.HiddenTabs.Contains(Navigation.SelectedIndex)) Navigation.SelectedIndex = 0;
    }
    internal void WelcomeExampleTemporaryTab(int id,bool enabled)
    {
        settings.HiddenTabs=enabled?settings.HiddenTabs.Where(x=>x!=id).ToArray():settings.HiddenTabs.Append(id).Distinct().ToArray();ApplyTabVisibility();
    }
    internal bool WelcomeExampleTabEnabled(int id)=>TabEnabled(id);
    internal int[] WelcomeExampleVisibleTabs=>toolbar.Where(x=>x.Value.Button.IsVisible&&x.Value.Button.ActualWidth>1).Select(x=>x.Key).ToArray();
    internal void WelcomeExamplePrepareShelf()
    {
        if(!demonstration)return;WelcomeExampleTemporaryTab(1,true);files.Clear();
        string path=Path.Combine(store.Root,"Пример.txt");if(!File.Exists(path))File.WriteAllText(path,"Файл для знакомства с полкой OSTROVOK.");
    }
    internal void WelcomeExampleDropFile()
    {
        if(!demonstration)return;WelcomeExampleTemporaryTab(1,true);AddPaths([Path.Combine(store.Root,"Пример.txt")]);
        if(Shelf.ItemContainerGenerator.ContainerFromIndex(0) is FrameworkElement item)Motion.Enter(item,8,340);
    }
    internal bool WelcomeExampleShelfHasFile=>files.Any(x=>x.Name=="Пример.txt"&&File.Exists(x.Path));
    internal bool WelcomeExamplePinned=>Pin.IsChecked==true;
    internal bool WelcomeExampleExpanded=>expanded;
    internal void WelcomeExampleFont(string name) { settings.InterfaceFont = name; ApplyShellAppearance(); }
    internal void WelcomeExampleNotice(string source)
    {
        if (!demonstration) return;
        telegramNoticeActive = false; telegramQueue.Clear(); telegramNoticeTimer.Stop();
        notificationHistory.Clear();RefreshNotificationFilter();SetExpanded(false);
        var item = NotificationSources.Find(source) ?? NotificationSources.All[0];
        ReceiveTelegramNotification(new TelegramMessage((uint)(Environment.TickCount64 & int.MaxValue), "Знакомство с OSTROVOK", "Так выглядит уведомление " + item.Name, DateTimeOffset.Now) { SourceId = item.Id, AppName = item.Name });
    }
    internal void WelcomeExampleTranslation()
    {
        if (!demonstration) return;
        var entry = new ClipboardEntry { Text = "Хорошего дня", Translation = "Have a nice day" };
        if (clipboard.Count == 0) clipboard.Add(entry);
        SetExpanded(false); ShowClipboardNotice(entry, "Перевод готов", entry.Translation, 5);
    }
    internal void WelcomeExampleTick()
    {
        if (!demonstration || closing) return;
        double position = media.Position;
        if (!seeking) { Timeline.Value = Math.Min(Timeline.Maximum, position); Elapsed.Text = FormatTime(position); }
        UpdateLyricPosition(position);
    }
    internal Rect WelcomeExampleBounds(string name)
    {
        FrameworkElement? element = name=="shelf-item"?Shelf.ItemContainerGenerator.ContainerFromIndex(0) as FrameworkElement:name == "pin" ? TopNavigation.Children.OfType<Button>().FirstOrDefault(x => System.Windows.Automation.AutomationProperties.GetAutomationId(x)=="PinExpanded") : name.StartsWith("tab:") && int.TryParse(name.AsSpan(4), out int id) && toolbar.TryGetValue(id, out var tab) ? tab.Button : FindName(name) as FrameworkElement;
        if (element == null || !element.IsVisible || element.ActualWidth < 1) return Rect.Empty;
        return element.TransformToAncestor(WelcomeExampleVisual).TransformBounds(new Rect(element.RenderSize));
    }
    internal void WelcomeExampleInvoke(string name, double fraction = .5)
    {
        if (!demonstration) return;
        if (name.StartsWith("tab:") && int.TryParse(name.AsSpan(4), out int tab)) { if(TabEnabled(tab))Navigation.SelectedIndex = tab; return; }
        if (name == "pin") { TopNavigation.Children.OfType<Button>().FirstOrDefault(x => System.Windows.Automation.AutomationProperties.GetAutomationId(x)=="PinExpanded")?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); return; }
        if (name == "Timeline") { WelcomeExampleCommand("seek", fraction * media.Duration); return; }
        if (name == "Volume") { Volume.Value = fraction * 100; return; }
        if (name == "Header") { SetExpanded(!expanded); return; }
        if(name=="shelf-item"){Shelf.SelectedIndex=0;return;}
        if (name == "CompactCardAction") { WelcomeExampleSelect(11); return; }
        if (name is "PlayButton" or "MuteButton" or "YandexLikeButton" or "YandexDislikeButton" or "PreviousButton" or "NextButton" or "ClearNotificationHistoryButton")
            (FindName(name) as Button)?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    internal void WelcomeExampleReadAlong(bool value) { settings.ReadAlong = value; foreach (var line in lyricFills) line.ReadAlong = value; }
    internal void WelcomeExampleUpdateProgress(int percent)
    {
        availableRelease=new(new Version(99,0,1),new Uri("https://example.test/preview.zip"),1024,"",new Uri("https://example.test/preview.sha256"));
        installingUpdate=true;updateDownloadPercent=percent;updateDetail="Скачивание: "+percent+"%";SetExpanded(false);UpdateCompactNotification(true);
    }
    internal void WelcomeExampleMute(bool muted){AudioIconMorph.Set(VolumeGlyph,muted);}
    internal void WelcomeExampleLoading(bool loading)
    {
        SetExpanded(true);HomePanel.Visibility=Visibility.Collapsed;MediaPanel.Visibility=Visibility.Visible;
        if(loading)ShowLyrics(null,"Загружаем текст…",true);else ShowLyrics(new LyricsResult("Проверочные строки",[new(0,"Текст загружен"),new(4,"Подсветка следует времени плеера")]),"Проверочные строки");
        RefreshLoadingShapes();
    }
}
