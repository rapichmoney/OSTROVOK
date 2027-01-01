using System.Threading;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OSTROVOK.Services;
using Microsoft.Win32;

namespace OSTROVOK;

public partial class MainWindow
{
    private readonly LyricsService lyricsService = new();
    private readonly YandexLyricsBridge yandexLyrics = new();
    private readonly DispatcherTimer lyricTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private CancellationTokenSource? lyricCancellation;
    private string requestedLyricsKey = "";
    private int lyricsRevision;
    private LyricsResult? lyricsResult;
    private int currentLyricIndex = -1;
    private readonly List<TextBlock> lyricViews = [];
    private readonly List<KaraokeLine> lyricFills = [];
    private KaraokeLine? compactReadAlong;
    private LyricSeekHint? lyricSeekHint;
    private bool localLyrics;
    private bool serverWordTimingsVisible;
    private bool lyricScrollPending;
    private bool lyricScrollImmediate;
    private bool lyricsLoading, lyricsPendingHadContent;
    private double LyricPositionAdjustment => settings.LyricsAdjustment + (settings.ReadAlong ? settings.ReadAlongAdjustment : 0);
    private double lyricsPendingWidth;

    private void InitializeLyrics()
    {
        lyricSeekHint=new LyricSeekHint(LyricsScroll,view=>TryGetLyricSeekTarget(view,out double when)?"Перейти к "+FormatTime(when)+" · Выделите текст или нажмите ПКМ":"Выделите текст или нажмите ПКМ");
        Closed+=(_,_)=>lyricSeekHint?.Dispose();
        CompactLyricFill.Foreground = playbackAccent;
        compactReadAlong = new KaraokeLine(CompactTrack, singleLine: true, accent: playbackAccent) { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        CompactTextContent.Children.Add(compactReadAlong);
        lyricTimer.Tick += (_, _) =>
        {
            if (!media.Playing || !PlaybackSurfaceVisible || clipMode) return;
            ApplyPendingWordTimings();
            UpdateLyricPosition(media.Position);
        };
        if (LivePlaybackEnabled)
        {
            IsVisibleChanged += (_, _) => RefreshPlaybackWork();
            Header.IsVisibleChanged += (_, _) => RefreshPlaybackWork();
            Timeline.IsVisibleChanged += (_, _) =>
            {
                RefreshPlaybackWork();
                if(Timeline.IsVisible && media.Available && !closing)UpdateLyricPosition(media.Position);
            };
            LyricsScroll.IsVisibleChanged += (_, _) => RefreshPlaybackWork();
        }
        Header.IsVisibleChanged += (_, _) => UpdateCompactEqualizer();
        LyricsScroll.IsVisibleChanged += (_, _) => {QueueCurrentLyricScroll();RefreshLoadingShapes();};
        LyricsScroll.SizeChanged += (_, _) => QueueCurrentLyricScroll();
        InitializeLyricsInteraction();
    }
    private void RefreshTrackLyrics(bool force = false)
    {
        if (!LivePlaybackEnabled && !force) return;
        if (media.IsVideo)
        {
            requestedLyricsKey = ""; ++lyricsRevision; lyricCancellation?.Cancel();
            ShowLyrics(null, ""); return;
        }
        if (!settings.LyricsEnabled || !media.Available)
        {
            requestedLyricsKey = ""; ++lyricsRevision; lyricCancellation?.Cancel();
            ShowLyrics(null, settings.LyricsEnabled ? "Текст песни появится при воспроизведении" : "Поиск текста выключен в настройках"); return;
        }
        if (media.AudioPending)
        {
            requestedLyricsKey = ""; ++lyricsRevision; lyricCancellation?.Cancel();
            ShowLyrics(null, "Подключаем внешнюю запись…", loading: true); return;
        }
        var track = new LyricTrack(media.Title, media.Artist, media.Album, media.Duration, media.AudioSource);
        string yandexTrackId = media.YandexTrackId;
        string requestKey = media.Source + "\n" + media.TrackPageUrl + "\n" + track.Key + "\n" + settings.YandexLyricsEnabled;
        if (!force && requestedLyricsKey == requestKey) return;
        App.Diagnostics?.Event(DiagnosticEvent.LyricsRequested, DiagnosticArea.Lyrics);
        requestedLyricsKey = requestKey; localLyrics = false;
        int revision = ++lyricsRevision;
        lyricCancellation?.Cancel(); lyricCancellation?.Dispose(); lyricCancellation = new CancellationTokenSource();
        var token = lyricCancellation.Token;
        if (!force && settings.YandexLyricsEnabled && yandexLyrics.TryGetCached(track, yandexTrackId) is LyricsResult cached)
        {
            ShowLyrics(cached, cached.Status); UpdateLyricPosition(media.Position); return;
        }
        BeginLyricsLoading();
        RequestRemoteWordTimings();
        _ = FindTrackLyricsAsync(track, yandexTrackId, revision, token, force);
    }
    private async Task FindTrackLyricsAsync(LyricTrack track, string yandexTrackId, int revision, CancellationToken token, bool force)
    {
        try
        {
            LyricsResult? result = null;
            if (settings.YandexLyricsEnabled && media.Source == "ru.yandex.desktop.music")
            {
                LyricsStatus.Text = "Получаем текст из Яндекс Музыки…";
                result = await yandexLyrics.FindAsync(track, token, bypassCache: force, expectedTrackId: yandexTrackId);
            }
            if (result == null) { if (revision == lyricsRevision) LyricsStatus.Text = "Ищем текст во внешних источниках…"; result = await lyricsService.FindAsync(track, token, force); }
            if (closing || token.IsCancellationRequested || revision != lyricsRevision || localLyrics) return;
            if(serverWordTimingsVisible)return;
            ShowLyrics(result, result.Status); UpdateLyricPosition(media.Position);
            if (!result.Synced && settings.YandexLyricsEnabled && media.Source == "ru.yandex.desktop.music")
                _ = UpgradeYandexLyricsAsync(track, yandexTrackId, revision, token);
        }
        catch (OperationCanceledException) { if (!token.IsCancellationRequested && revision == lyricsRevision && !closing&&!serverWordTimingsVisible) ShowLyrics(null, "Сервис текста не ответил. Повторите поиск в настройках музыки."); }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException)
        {
            App.Diagnostics?.Error(DiagnosticArea.Lyrics, ex);
            if (revision == lyricsRevision && !closing && !token.IsCancellationRequested&&!serverWordTimingsVisible) ShowLyrics(null, "Не удалось получить текст. Повторите поиск в настройках музыки.");
        }
    }
    private async Task UpgradeYandexLyricsAsync(LyricTrack track, string yandexTrackId, int revision, CancellationToken token)
    {
        try
        {
            for (int attempt = 0; attempt < 12; attempt++)
            {
                if (attempt >= 3 && !yandexLyrics.HasSyncedLyricsHint) return;
                int delay = attempt < 3 ? 1200 << attempt : 15000;
                await Task.Delay(delay, token);
                if (closing || revision != lyricsRevision || localLyrics || lyricsResult?.Synced == true) return;
                var timed = await yandexLyrics.FindAsync(track, token, expectedTrackId: yandexTrackId);
                if (closing || revision != lyricsRevision || localLyrics || token.IsCancellationRequested) return;
                if (timed?.Synced == true) { ShowLyrics(timed, timed.Status); UpdateLyricPosition(media.Position); return; }
            }
        }
        catch (OperationCanceledException) { }
    }
    private void BeginLyricsLoading()
    {
        lyricsPendingHadContent = PlayerHasLyrics;
        lyricsPendingWidth = (!expanded && !HasCompactNotification ? Width : StandbyCompactWidth) / (Math.Clamp(settings.CompactScale, 75, 150) / 100);
        ShowLyrics(null, "Ищем текст песни…", loading: true);
        RefreshIdleContent();
    }
    private void ShowLyrics(LyricsResult? result, string status, bool loading = false)
    {
        if(result!=null&&!LyricsIntegrity.Accepted(result, localLyrics ? null : CurrentLyricsRecordingId))
        {result=null;status="Текст источника не совпадает с записью";loading=false;}
        // A previously cached placeholder cannot own a timed source grid and
        // prevent the completed server rows from being applied.
        if(result?.Synced==true&&!result.Lines.Any(line=>LyricsService.HasWords(line.Text)))result=result with{Lines=[]};
        if(!applyingRemoteTiming)serverWordTimingsVisible=false;
        PrepareLyricsScrollForTrack();
        lyricsLoading = loading;
        if(!loading)SkeletonLoading.Set(LyricsScroll,false,"lyrics");
        if (!loading) lyricsReadyVisualKey = CurrentVisualKey;
        LyricMotion.Stop(LyricsScroll);
        lyricSeekHint?.Clear();
        ClearLineSelection();
        lyricsResult = result; RefreshPlaybackWork(); currentLyricIndex = -1; lyricViews.Clear(); lyricFills.Clear(); LyricsLines.Children.Clear();
        if (!loading) App.Diagnostics?.Event(result?.Synced == true || !string.IsNullOrWhiteSpace(result?.PlainText) ? DiagnosticEvent.LyricsReady : DiagnosticEvent.LyricsMissing, DiagnosticArea.Lyrics, result?.Lines.Length ?? 0);
        LyricsStatus.Text = result?.Synced == true ? "Текст песни" : !string.IsNullOrWhiteSpace(result?.PlainText) ? "Текст без таймкодов" : result != null ? "Текст песни не найден" : status.StartsWith("Не удалось", StringComparison.Ordinal) ? "Текст песни недоступен" : status;
        LyricsStatus.Visibility = PlayerHasLyrics ? Visibility.Collapsed : Visibility.Visible;
        LyricsStatus.ToolTip = status;
        if (result?.Synced == true)
        {
            foreach (var line in result.Lines)
            {
                AppendLyricRow(line);
            }
        }
        else if (!string.IsNullOrWhiteSpace(result?.PlainText)) LyricsLines.Children.Add(PlainLyrics(result.PlainText));
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(RefreshLoadingShapes));
        if (!manualLyricsScroll) LyricsScroll.ScrollToHome();
        if (!loading) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(TryCommitTrackVisual));
        if (LivePlaybackEnabled && IsLoaded && expanded && Navigation.SelectedIndex == 0 && media.Available && !applyingRemoteTiming) AnimateExpansion(true);
        if(!loading)RequestRemoteWordTimings();
        UpdateWordTimingIndicator();
        RefreshVideoPresentation();
    }
    private StackPanel PlainLyrics(string text)
    {
        var panel = new StackPanel();
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var view = new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, FontSize = 14, Foreground = new SolidColorBrush(Color.FromRgb(188, 188, 188)), LineHeight = 22, MinHeight = 22 };
            EnableLineCopy(view, line);
            panel.Children.Add(view);
        }
        return panel;
    }

    private void EnableLineCopy(FrameworkElement row, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (row is TextBlock) row.ToolTip = "Выделите текст или нажмите ПКМ";
        row.MouseRightButtonDown += (_, e) =>
        {
            e.Handled = true;
            CopyTextEntry(new ClipboardEntry { Text = selectedLyrics.Length > 0 ? selectedLyrics : text });
        };
    }

    private void AppendLyricRow(LyricLine line)
    {
                var view = new TextBlock { Text = line.Text.Length == 0 ? " " : line.Text, FontSize = 16, FontWeight=FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(181, 189, 198)), Margin = new Thickness(0, 8, 0, 8), LineHeight = 24 };
                view.CacheMode=new BitmapCache(Math.Max(1,ExpandedUiScale)){EnableClearType=false,SnapsToDevicePixels=false};
                System.Windows.Automation.AutomationProperties.SetAutomationId(view, "LyricLine-" + lyricViews.Count);
                System.Windows.Automation.AutomationProperties.SetHelpText(view, line.Seconds.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture));
                view.Cursor = CanSeekSelectedPlayer ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow;
                view.Focusable = true;
                view.MouseLeftButtonUp += async (_, e) => { e.Handled = true; await SeekLyricAsync(view); };
                view.KeyDown += async (_, e) => { if (e.Key is System.Windows.Input.Key.Enter or System.Windows.Input.Key.Space) { e.Handled = true; await SeekLyricAsync(view); } };
                var row = new Grid{Background=Brushes.Transparent,Tag=view};
                EnableLineCopy(row, line.Text);
                var fill = new KaraokeLine(view, accent: playbackAccent) { Margin = new Thickness(0, 8, 0, 8), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
                row.Children.Add(view); row.Children.Add(fill);
                lyricViews.Add(view); lyricFills.Add(fill); LyricsLines.Children.Add(row);
    }
    private bool renderingPlayback, hiddenByFullscreen;
    private bool PlaybackSurfaceVisible => IsVisible && !hiddenByFullscreen && !hiding && !closing;
    internal static (bool Frames,bool Timer) PlaybackWork(bool visible,bool playing,bool compact,bool timeline,bool lyrics,bool motion)
    {
        if(!visible || !playing)return (false,false);
        return (lyrics || compact && motion,compact || timeline || lyrics);
    }

    private void RefreshPlaybackWork()
    {
        if(!LivePlaybackEnabled || closing)return;
        bool compact=!expanded && Header.IsVisible && compactMusicActive && !settings.MiniMode;
        bool lyrics=lyricsResult?.Synced==true && (compact && settings.LyricsOnCompact || expanded && LyricsScroll.IsVisible);
        var work=PlaybackWork(PlaybackSurfaceVisible && !clipMode,media.Playing,compact,
            expanded && Timeline.IsVisible,lyrics,Motion.Enabled);
        if(renderingPlayback!=work.Frames)
        {
            renderingPlayback=work.Frames;
            if(renderingPlayback)CompositionTarget.Rendering+=RenderCompactLyrics;
            else CompositionTarget.Rendering-=RenderCompactLyrics;
        }
        if(!work.Frames || !compact)surfaceAudio.SetActive(false);
        if(work.Timer!=lyricTimer.IsEnabled)
        {
            if(work.Timer)lyricTimer.Start();
            else lyricTimer.Stop();
        }
        UpdateCompactEqualizer();
    }

    private int elapsedSecond=-1;
    private string? elapsedText;
    private void UpdateLyricPosition(double position)
    {
        if(clipMode)return;
        if(draggingWindow && (!moveGesture || expanded))return;
        UpdateTrackIntroduction();
        if (closing) return;
        if (media.Available && !seeking && (Timeline.IsVisible || IsolatedMode))
        {
            if(Timeline.HasAnimatedProperties)Timeline.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty, null);
            Timeline.Value = Math.Min(Timeline.Maximum, position);
            if(elapsedSecond!=(int)position || !ReferenceEquals(Elapsed.Text,elapsedText))
            {
                elapsedSecond=(int)position;
                Elapsed.Text=elapsedText=FormatTime(position);
            }
        }
        if (lyricsResult?.Synced != true) return;
        int index = LyricsService.DisplayLineAt(lyricsResult.Lines, position, LyricPositionAdjustment);
        if (index == currentLyricIndex) { UpdateCompactLyricProgress(position, index); UpdateExpandedLyricProgress(position); return; }
        if (currentLyricIndex >= 0 && currentLyricIndex < lyricViews.Count)
        {
            lyricViews[currentLyricIndex].Foreground = new SolidColorBrush(Color.FromRgb(181, 189, 198));
            System.Windows.Automation.AutomationProperties.SetItemStatus(lyricViews[currentLyricIndex], "");
            var previousFill = lyricFills[currentLyricIndex];
            if (settings.ReadAlong)
            {
                bool finished=index>currentLyricIndex||index<0&&position+LyricPositionAdjustment>=LyricOutro.End(lyricsResult.Lines,currentLyricIndex,media.Duration);
                int read = finished ? lyricsResult.Lines[currentLyricIndex].Text.Length : 0;
                previousFill.TimingFrame = new ReadAlongFrame(-1, 0, read, 0, previousFill.TimingFrame?.FromSource == true);
                previousFill.WordPosition = -1;
            }
            Motion.Tween(previousFill, OpacityProperty, 0, 620, completed: () => { if (lyricFills.IndexOf(previousFill) != currentLyricIndex) previousFill.Visibility = Visibility.Collapsed; });
        }
        currentLyricIndex = index;
        if (index >= 0 && index < lyricViews.Count)
        {
            var current = lyricViews[index]; current.Foreground = new SolidColorBrush(settings.ReadAlong ? Color.FromRgb(116, 124, 132) : Color.FromRgb(181, 189, 198));
            lyricFills[index].Visibility = Visibility.Visible;
            Motion.Tween(lyricFills[index], OpacityProperty, 1, 260);
            System.Windows.Automation.AutomationProperties.SetItemStatus(current, "Текущая строка");
            QueueCurrentLyricScroll();
        }
        string compactText=compactMusicActive&&settings.LyricsOnCompact&&HasTimedCompactLyrics&&!settings.MiniMode?lyricsResult!.Lines[currentLyricIndex].Text:compactMusicActive&&!settings.MiniMode?CompactTrackCaption:"";
        UpdateCompactText(compactText,compactMusicActive&&!settings.MiniMode&&!HasTimedCompactLyrics);
        UpdateCompactLyricProgress(position, index);
        UpdateExpandedLyricProgress(position);
    }
    private string? tooltipStatus,tooltipText;
    private bool tooltipWords;
    private void UpdateExpandedLyricProgress(double position)
    {
        if (!expanded || Navigation.SelectedIndex != 0 || lyricsResult?.Synced != true || currentLyricIndex < 0 || currentLyricIndex >= lyricFills.Count) return;
        var line = lyricsResult.Lines[currentLyricIndex];
        double end = LyricOutro.End(lyricsResult.Lines,currentLyricIndex,media.Duration);
        lyricFills[currentLyricIndex].ReadAlong = settings.ReadAlong;
        double time = position + settings.LyricsAdjustment + (settings.ReadAlong ? settings.ReadAlongAdjustment : 0);
        var frame = ReadAlongTiming.At(line, end, time);
        lyricFills[currentLyricIndex].TimingFrame = frame;
        lyricFills[currentLyricIndex].WordPosition = frame.Position;
        if(!settings.ReadAlong)lyricFills[currentLyricIndex].Progress = end > line.Seconds ? (time - line.Seconds) / (end - line.Seconds) : 1;
        bool hasWords=line.Words?.Length>0;
        if(settings.ReadAlong && (tooltipStatus!=lyricsResult.Status || tooltipWords!=hasWords || !ReferenceEquals(LyricsStatus.ToolTip,tooltipText)))
        {
            tooltipStatus=lyricsResult.Status;
            tooltipWords=hasWords;
            tooltipText=tooltipStatus+(hasWords?"\nRead Along: метки слов из источника":"\nRead Along: приблизительно по таймкодам строки");
            LyricsStatus.ToolTip=tooltipText;
        }
    }
    private void QueueCurrentLyricScroll(bool immediate = false)
    {
        if (manualLyricsScroll) return;
        lyricScrollImmediate |= immediate;
        if (lyricScrollPending || closing || !expanded || Navigation.SelectedIndex != 0) return;
        lyricScrollPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            lyricScrollPending = false;
            bool snap = lyricScrollImmediate; lyricScrollImmediate = false;
            if (manualLyricsScroll || closing || !expanded || Navigation.SelectedIndex != 0 || !LyricsScroll.IsVisible || currentLyricIndex < 0 || currentLyricIndex >= lyricViews.Count) return;
            LyricsLines.UpdateLayout();
            double y = lyricViews[currentLyricIndex].TranslatePoint(new Point(0, 0), LyricsLines).Y;
            LyricMotion.ScrollTo(LyricsScroll, Math.Max(0, y - LyricsScroll.ViewportHeight * .35), snap);
        }));
    }
    private void RetryLyrics(object sender, RoutedEventArgs e) => RefreshTrackLyrics(true);
    private bool TryGetLyricSeekTarget(TextBlock view,out double position)
    {
        position=0;
        var current=lyricsResult;
        int index=lyricViews.IndexOf(view);
        if(current?.Synced!=true||index<0||index>=current.Lines.Length||!CanSeekSelectedPlayer)return false;
        var line=current.Lines[index];
        if(view.Text!=(line.Text.Length==0?" ":line.Text))return false;
        position=LyricSeekPosition(line,LyricPositionAdjustment,media.Duration);
        return true;
    }
    internal static double LyricSeekPosition(LyricLine line,double adjustment,double duration)
    {
        double onset=line.Seconds;
        if(line.Words is {Length:>0})onset=Math.Min(onset,line.Words.Min(w=>w.Seconds));
        return Math.Clamp(onset-adjustment-.35,0,Math.Max(0,duration));
    }
    private async Task SeekLyricAsync(TextBlock view)
    {
        if(!TryGetLyricSeekTarget(view,out double position))return;
        string owner=CurrentVisualKey;
        manualLyricsScroll = false; FollowLyricsButton.Visibility = Visibility.Collapsed;
        if (await SeekSelectedPlayerAsync(position))
        {
            if(closing||CurrentVisualKey!=owner||!lyricViews.Contains(view))return;
            await media.RefreshAsync();
            if(closing||CurrentVisualKey!=owner||!lyricViews.Contains(view))return;
            UpdateLyricPosition(media.Position);
            QueueCurrentLyricScroll(true);
        }
        else if(!closing&&CurrentVisualKey==owner&&lyricViews.Contains(view))LyricsStatus.Text = "Плеер не выполнил перемотку. Повторите нажатие.";
    }
    private void OpenLyricsSettings(object sender, RoutedEventArgs e) => OpenPreferences(5);
    private void OpenLyricsFile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Открыть текст с таймкодами для текущего трека", Filter = "Текст LRC (*.lrc)|*.lrc", Multiselect = false };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            if (new FileInfo(dialog.FileName).Length > 2_000_000) { LyricsStatus.Text = "Файл слишком большой (предел — 2 МБ)"; return; }
            var lines = LyricsService.ParseLrc(File.ReadAllText(dialog.FileName));
            if (lines.Length == 0) { LyricsStatus.Text = "В файле не найдены таймкоды LRC"; return; }
            lyricCancellation?.Cancel(); ++lyricsRevision; localLyrics = true;
            ShowLyrics(new LyricsResult("Локальный LRC · синхронизация по времени плеера", lines), "Локальный LRC · синхронизация по времени плеера"); UpdateLyricPosition(media.Position);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { LyricsStatus.Text = "Не удалось прочитать LRC: " + ex.Message; }
    }
    private void StopLyrics()
    {
        CompositionTarget.Rendering -= RenderCompactLyrics;
        LyricMotion.Stop(LyricsScroll);
        compactPlaybackPlaying = false; UpdateCompactEqualizer();
        lyricTimer.Stop(); ++lyricsRevision; lyricCancellation?.Cancel(); lyricCancellation?.Dispose();
    }
    internal async Task<string> ConnectYandexAsync()
    {
        settings.YandexLyricsEnabled = true; SaveSettings();
        string status = await yandexLyrics.ConnectPlayerAsync();
        await media.InitializeAsync(); await media.RefreshAsync();
        yandexPlayback = await yandexLyrics.PlaybackAsync();
        if (yandexPlayback != null) { yandexStateAt = Environment.TickCount64; media.UpdateNativePlayback(yandexPlayback); UpdateMedia(); }
        RefreshVolume(); UpdateYandexRating(); RefreshTrackLyrics(true);
        if (yandexPlayback == null) return status + " Ожидаем доступ к управлению; повторные проверки выполняются автоматически.";
        if (!IsYandexSelected) return "Яндекс Музыка отвечает, но активный трек Windows не совпадает с плеером.";
        return yandexPlayback.CanLike && yandexPlayback.CanDislike ? "Подключено: звук, перемотка, лайк и дизлайк доступны." : "Плеер подключён. Кнопки оценки пока недоступны: включите обычный трек и откройте панель управления Яндекс Музыки.";
    }
}
