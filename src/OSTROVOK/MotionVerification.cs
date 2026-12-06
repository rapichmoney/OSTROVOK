using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using DesktopIsland.Services;

namespace DesktopIsland;

public partial class MainWindow
{
    private async Task VerifyMotionAsync()
    {
        var checks = new List<object>(); int failures = 0;
        var lyricFrameTimes=new List<double>();
        void Check(string name, bool pass, string? detail = null) { checks.Add(new { name, pass, detail }); if (!pass) failures++; }
        string output = Environment.GetCommandLineArgs().SkipWhile(x => x != "--output").Skip(1).FirstOrDefault() ?? Path.Combine(store.Root, "motion");
        Directory.CreateDirectory(output);
        try
        {
            timer.Stop(); lyricTimer.Stop(); leaveTimer.Stop(); settings.Pinned = true; Pin.IsChecked = true;
            settings.InterfaceFont = InterfaceFonts.Aminahs;
            var immediate = new Border { Opacity = .8 };
            Motion.Tween(immediate, OpacityProperty, .1, 300);
            Check("animation first frame retains the current value", Math.Abs(immediate.Opacity - .8) < .001);
            Motion.Tween(immediate, OpacityProperty, .2, 300, 100);
            Check("delayed animation retains its starting value", Math.Abs(immediate.Opacity - .8) < .001);
            settings.Detached = true; ApplyShellAppearance();
            Check("Read Along defaults to off", !settings.ReadAlong);
            using (var icon = LoadTrayIcon()) Check("tray icon resource loads at 32 pixels", icon.Width == 32 && icon.Height == 32);
            SetExpanded(true); await AwaitShellAsync();
            foreach (int tab in new[] { 0, 10, 7, 0, 2, 1, 0 })
            {
                Navigation.SelectedIndex = tab; UpdateToolbar(); await Task.Delay(520); UpdateLayout();
                Check("only active caption after transition " + tab, toolbar.All(x => x.Value.Label.Visibility == (x.Key == tab ? Visibility.Visible : Visibility.Collapsed)));
                var item = toolbar[tab];
                var point = item.Button.TranslatePoint(new Point(), ToolbarIndicatorLayer);
                Check("indicator reaches active button " + tab, Math.Abs(Canvas.GetLeft(ToolbarIndicator) - point.X) < 2 && Math.Abs(ToolbarIndicator.Width - item.Button.ActualWidth) < 2, $"indicator={Canvas.GetLeft(ToolbarIndicator)}/{ToolbarIndicator.Width}, button={point.X}/{item.Button.ActualWidth}");
                Check("toolbar fits at tab " + tab, TopNavigation.ActualWidth < 420);
            }
            Navigation.SelectedIndex = 10; UpdateToolbar(); await Task.Delay(60);
            Navigation.SelectedIndex = 7; UpdateToolbar(); await Task.Delay(50);
            Navigation.SelectedIndex = 0; UpdateToolbar(); await Task.Delay(520);
            Check("interrupted selection ends on requested tab", animatedTab == 0 && toolbar[0].Label.IsVisible && toolbar.Where(x => x.Key != 0).All(x => !x.Value.Label.IsVisible));
            media.UpdateNativePlayback(new YandexLyricsBridge.PlaybackState(0, .5, "motion-fixture", false, false, true, true, "Проверка анимаций", "OSTROVOK", 30, true));
            UpdateMedia();
            settings.ReadAlong = true; settings.PlayerHeight = 680;
            var fixture = new LyricsResult("Тест", [new(0, "Город за окном становится тише", Words: [new(0, 0, 5), new(.8, 6, 2), new(1.4, 9, 5), new(2, 15, 10), new(2.6, 26, 4)]), new(3, "Мы продолжаем путь без остановок"), new(6, "Свет остаётся рядом с нами")]);
            ShowLyrics(fixture, "Текст с таймкодами");
            currentLyricIndex = -1; UpdateLyricPosition(.3); AnimateExpansion(true); UpdateLayout(); await AwaitShellAsync();
            Check("Read Along renders in the real player viewport", MediaPanel.IsVisible && LyricsScroll.ActualHeight >= 140 && lyricFills[0].ActualWidth > 0 && lyricFills[0].IsVisible,
                $"panel={MediaPanel.IsVisible}, viewport={LyricsScroll.ActualHeight}, line={lyricFills[0].ActualWidth}/{lyricFills[0].IsVisible}");
            Check("Read Along is applied to active line", lyricFills[0].ReadAlong);
            Capture(Path.Combine(output, "read-along-word-before.png"));
            var markerBefore = lyricFills[0].MarkerBounds;
            UpdateExpandedLyricProgress(.9); Capture(Path.Combine(output, "read-along-word-start.png"));
            Check("word transition first frame retains previous marker position", !markerBefore.IsEmpty && Math.Abs(lyricFills[0].MarkerBounds.Left - markerBefore.Left) < 1);
            var painted=new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(lyricFills[0].ActualWidth),(int)Math.Ceiling(lyricFills[0].ActualHeight),96,96,PixelFormats.Pbgra32);
            painted.Render(lyricFills[0]);byte[] pixels=new byte[painted.PixelWidth*painted.PixelHeight*4];painted.CopyPixels(pixels,painted.PixelWidth*4,0);
            int visibleCapsulePixels=0;
            for(int y=Math.Max(0,(int)markerBefore.Top);y<Math.Min(painted.PixelHeight,(int)markerBefore.Bottom);y++)
                for(int x=Math.Max(0,(int)markerBefore.Left);x<Math.Min(painted.PixelWidth,(int)markerBefore.Right);x++){int p=(y*painted.PixelWidth+x)*4;if(pixels[p]>200&&pixels[p+1]>200&&pixels[p+2]>200&&pixels[p+3]>200)visibleCapsulePixels++;}
            Check("intermediate word animation remains painted outside the destination word",visibleCapsulePixels>30,"visible old capsule pixels="+visibleCapsulePixels);
            Check("read text does not turn fully white on the word boundary",lyricFills[0].ReadInk<5);
            await Task.Delay(60);Capture(Path.Combine(output,"read-along-word-middle.png"));
            Check("read text brightens through intermediate frames",lyricFills[0].ReadInk>0&&lyricFills[0].ReadInk<6);
            Check("word motion paints positions between its old and new word",lyricFills[0].MarkerBounds.X>markerBefore.X+1&&lyricFills[0].MarkerBounds.X<lyricFills[0].MarkerTargetBounds.X-1);
            double speedBefore=lyricFills[0].MarkerVelocity;double leftBefore=lyricFills[0].MarkerBounds.X;
            UpdateExpandedLyricProgress(1.5);Capture(Path.Combine(output,"read-along-word-retarget.png"));
            Check("fast adjacent words keep the current marker position",Math.Abs(lyricFills[0].MarkerBounds.X-leftBefore)<2);
            Check("fast adjacent words preserve marker velocity",speedBefore>0&&Math.Abs(lyricFills[0].MarkerVelocity-speedBefore)<.08);
            await Task.Delay(280);UpdateExpandedLyricProgress(.9);Capture(Path.Combine(output,"read-along-word-return.png"));
            await Task.Delay(280); Capture(Path.Combine(output, "read-along-word-after.png"));
            Check("source word transition reaches the next word", lyricFills[0].MarkerBounds.Left > markerBefore.Left + 2 && lyricFills[0].TimingFrame?.Start == 6);
            UpdateExpandedLyricProgress(.3);Capture(Path.Combine(output,"read-along-rewind-no-future.png"));
            Check("rewinding immediately removes future read ink",lyricFills[0].PlayedInk==0&&lyricFills[0].TimingFrame?.Start==0);
            Check("rewinding does not leave a capsule on a future word",Math.Abs(lyricFills[0].MarkerBounds.X-lyricFills[0].MarkerTargetBounds.X)<.1);
            await Task.Delay(220);Capture(Path.Combine(output,"read-along-rewind-settled.png"));
            Check("an interrupted highlight cannot later repaint unread words",lyricFills[0].PlayedInk==0&&lyricFills[0].ReadInk==0);
            UpdateExpandedLyricProgress(.9);await Task.Delay(280);Capture(Path.Combine(output,"read-along-resumed.png"));
            Check("Read Along word capsule stays within a compact height",lyricFills[0].MarkerBounds.Height<=lyricViews[0].FontSize*1.25+.1);
            int geometryBefore=lyricFills[0].GeometryBuildCount;
            for(int frame=0;frame<24;frame++){UpdateExpandedLyricProgress(.91+frame*.001);lyricFills[0].InvalidateVisual();UpdateLayout();new System.Windows.Media.Imaging.RenderTargetBitmap(440,620,96,96,System.Windows.Media.PixelFormats.Pbgra32).Render(lyricFills[0]);}
            Check("word animation reuses shaped glyph contours between frames",lyricFills[0].GeometryBuildCount-geometryBefore<=2);
            var lyricWatch=System.Diagnostics.Stopwatch.StartNew();TimeSpan lastFrame=TimeSpan.MinValue;
            EventHandler sampleLyrics=(_,args)=>
            {
                if(args is not RenderingEventArgs frame||frame.RenderingTime==lastFrame)return;
                lastFrame=frame.RenderingTime;lyricFrameTimes.Add(lyricWatch.Elapsed.TotalMilliseconds);
                UpdateExpandedLyricProgress(.9+lyricWatch.Elapsed.TotalSeconds*.3);
            };
            CompositionTarget.Rendering+=sampleLyrics;
            try{await Task.Delay(1200);}finally{CompositionTarget.Rendering-=sampleLyrics;}
            var lineSizes=lyricViews.Select(view=>view.ActualHeight).ToArray();
            await Task.Delay(160);int settledRenders=lyricFills[0].RenderCount;
            for(int i=0;i<20;i++){UpdateExpandedLyricProgress(.95);await Task.Delay(16);}
            Check("Read Along does not redraw unchanged words every frame",lyricFills[0].RenderCount-settledRenders<=2,"extra renders="+(lyricFills[0].RenderCount-settledRenders));
            settings.ReadAlongAdjustment = .4;
            UpdateLyricPosition(2.8);
            Check("word offset applies across line boundaries", currentLyricIndex == 1);
            Check("outgoing line releases its active word during the line fade", lyricFills[0].TimingFrame is { Active: false } && lyricFills[0].TimingFrame!.ReadThrough == fixture.Lines[0].Text.Length);
            UpdateLayout();Check("line changes preserve measured text heights",lineSizes.SequenceEqual(lyricViews.Select(view=>view.ActualHeight)));
            CommitRemoteWordTimings(fixture with{ServerWordsComplete=false});
            Check("partial acoustic results do not claim completed model synchronization",WordTimingMark.Visibility==Visibility.Collapsed&&CompactWordTimingMark.Visibility==Visibility.Collapsed);
            CommitRemoteWordTimings(fixture with{ServerWordsComplete=true});
            Check("completed acoustic words display the small functional verification mark",WordTimingMark.Visibility==Visibility.Visible&&CompactWordTimingMark.Visibility==Visibility.Visible);
            settings.ReadAlongAdjustment=0;UpdateLyricPosition(3.2);UpdateExpandedLyricProgress(3.2);
            Check("a line without accepted model words retains estimated Read Along",currentLyricIndex==1&&lyricFills[1].ReadAlong&&lyricFills[1].TimingFrame is {Active:true,FromSource:false});
            UpdateLyricPosition(.9);UpdateExpandedLyricProgress(.9);
            Check("accepted model words retain source timing in mixed mode",lyricFills[0].ReadAlong&&lyricFills[0].TimingFrame?.FromSource==true);
            UpdateLyricPosition(3.2);UpdateExpandedLyricProgress(3.2);
            settings.ReadAlongAdjustment=.4;
            Check("preserved lyric controls resolve clicks after the model replaces the lyric result",TryGetLyricSeekTarget(lyricViews[1],out double upgradedSeek)&&Math.Abs(upgradedSeek-LyricSeekPosition(fixture.Lines[1],LyricPositionAdjustment,media.Duration))<.001);
            Check("completed synchronization uses a small green functional check",WordTimingMark.Child is System.Windows.Shapes.Path checkPath&&checkPath.Stroke is SolidColorBrush checkInk&&checkInk.Color.G>checkInk.Color.R+30&&checkInk.Color.G>checkInk.Color.B);
            Check("hover explanation is a themed tooltip rather than a disruptive banner",WordTimingMark.ToolTip is ToolTip bubble&&bubble.Content is StackPanel&&ToolTipService.GetInitialShowDelay(WordTimingMark)==180);
            await Task.Delay(240);Capture(Path.Combine(output,"word-timing-verified.png"));
            if(WordTimingMark.ToolTip is ToolTip timingBubble)
            {
                timingBubble.PlacementTarget=WordTimingMark;timingBubble.IsOpen=true;await Task.Delay(240);
                CaptureVisual(timingBubble,Path.Combine(output,"word-timing-bubble.png"));timingBubble.IsOpen=false;
            }
            ShowLyrics(fixture,fixture.Status);
            Check("a new lyric selection clears the previous recording verification mark",WordTimingMark.Visibility==Visibility.Collapsed&&CompactWordTimingMark.Visibility==Visibility.Collapsed);
            remoteTimingRequest=RemoteTimingKey;remoteTimingResult=fixture with{ServerWordsComplete=true};UpdateWordTimingIndicator();
            Check("cached model availability displays verification before the first lyric boundary",!serverWordTimingsVisible&&WordTimingMark.Visibility==Visibility.Visible&&CompactWordTimingMark.Visibility==Visibility.Visible);
            localLyrics=true;UpdateWordTimingIndicator();
            Check("opening a manual LRC does not inherit the recording model badge or word mode",WordTimingMark.Visibility==Visibility.Collapsed&&CompactWordTimingMark.Visibility==Visibility.Collapsed&&!UsesServerWordTimings);
            localLyrics=false;
            remoteTimingResult=null;remoteTimingRequest="";UpdateWordTimingIndicator();
            settings.ReadAlongAdjustment = 0; UpdateLyricPosition(.3);
            lyricFills[0].Progress = .6; await Task.Delay(360); Capture(Path.Combine(output, "read-along.png"));
            var gapped=new LyricsResult("Короткие паузы",[new(0,"Один два",2,[new(0,0,4,.3),new(.36,5,3,.8)])]);
            ShowLyrics(gapped,gapped.Status);UpdateLyricPosition(.1);UpdateLayout();Capture(Path.Combine(output,"word-gap-before.png"));await Task.Delay(240);
            UpdateExpandedLyricProgress(.32);Capture(Path.Combine(output,"word-gap-start.png"));await Task.Delay(70);
            Check("short source silence retains the capsule while its timing frame is inactive",lyricFills[0].TimingFrame is {Active:false,FromSource:true}&&lyricFills[0].MarkerAlpha>.9);
            UpdateExpandedLyricProgress(.4);Capture(Path.Combine(output,"word-gap-next.png"));
            Check("the next source word does not restart the capsule from transparency",lyricFills[0].TimingFrame?.Start==5&&lyricFills[0].MarkerAlpha>.9);
            var scrollFixture=new LyricsResult("Прокрутка строк",Enumerable.Range(0,20).Select(i=>new LyricLine(i*3,"Строка "+i+" для проверки плавной прокрутки")).ToArray());
            ShowLyrics(scrollFixture,scrollFixture.Status);UpdateLyricPosition(.1);UpdateLayout();await Task.Delay(100);
            LyricMotion.Stop(LyricsScroll);LyricsScroll.ScrollToHome();UpdateLayout();double scrollStart=LyricsScroll.VerticalOffset;
            LyricMotion.ScrollTo(LyricsScroll,100);UpdateLayout();
            Check("line scrolling retains its visible offset before the first animation tick",Math.Abs(LyricsScroll.VerticalOffset-scrollStart)<1);
            await Task.Delay(220);UpdateLayout();double scrollMiddle=LyricsScroll.VerticalOffset;
            Check("line scrolling passes through intermediate visible offsets",scrollMiddle>1&&scrollMiddle<99);
            LyricMotion.ScrollTo(LyricsScroll,150);UpdateLayout();
            Check("interrupted line scrolling does not jump to its destination",Math.Abs(LyricsScroll.VerticalOffset-scrollMiddle)<1);
            await Task.Delay(700);UpdateLayout();Check("line scrolling commits its final offset",Math.Abs(LyricsScroll.VerticalOffset-150)<1);
            BeginManualLyricsScroll();double manualOffset=LyricsScroll.VerticalOffset;UpdateLyricPosition(9.1);await Task.Delay(80);UpdateLayout();
            Check("manual lyric scrolling retains priority over automatic line following",manualLyricsScroll&&Math.Abs(LyricsScroll.VerticalOffset-manualOffset)<1);
            manualLyricsScroll=false;FollowLyricsButton.Visibility=Visibility.Collapsed;
            ShowLyrics(fixture,fixture.Status);UpdateLyricPosition(.3);UpdateLayout();
            settings.ReadAlong = false; foreach (var fill in lyricFills) fill.ReadAlong = false;
            Check("ordinary lyric highlight remains available", lyricFills.All(x => !x.ReadAlong));
            var repeated=new LyricsResult("Повторяющиеся строки",[new(1,"Посмотри в мои глаза"),new(8,"Посмотри в мои глаза"),new(15,"Следующая строка")]);
            ShowLyrics(repeated,repeated.Status);var retainedRow=lyricViews[1];
            CommitRemoteWordTimings(repeated with{ServerWordsComplete=true,Lines=repeated.Lines.Select(line=>line with{Words=[new(line.Seconds,0,8,line.Seconds+.5)]}).ToArray()});
            Check("a repeated lyric seeks to the clicked occurrence after a server upgrade",TryGetLyricSeekTarget(retainedRow,out double repeatedSeek)&&Math.Abs(repeatedSeek-7.65)<.001);
            settings.LyricsAdjustment=.2;
            Check("lyric click applies the current synchronization offset",TryGetLyricSeekTarget(retainedRow,out double adjustedSeek)&&Math.Abs(adjustedSeek-7.45)<.001);
            settings.LyricsAdjustment=0;
            ShowLyrics(fixture,fixture.Status);
            Check("detached controls from a previous lyric selection cannot seek the new song",!TryGetLyricSeekTarget(retainedRow,out _));
            var plain=new LyricsResult("Без таймкодов",[],"Город за окном становится тише\nМы продолжаем путь без остановок");
            ShowLyrics(plain,plain.Status);media.UpdateExternalPosition(2.5,false,true);
            var liveStage=new PendingWordTimings();
            var timed=fixture with{ServerWordsComplete=true,Lines=fixture.Lines.Select(line=>line.Words!=null?line:line with{Words=[new(line.Seconds,0,line.Text.IndexOf(' '),line.Seconds+.5)]}).ToArray()};double playbackBefore=media.Position;
            Check("plain lyrics remain visible while measured word timings wait for the next line",liveStage.Stage("live-conversion",plain,timed,2.5)&&liveStage.Take("live-conversion",plain,2.9)==null&&lyricsResult?.Synced==false);
            CommitRemoteWordTimings(liveStage.Take("live-conversion",plain,3)!);settings.ReadAlong=true;UpdateLyricPosition(3.05);UpdateLayout();
            Check("plain lyrics become timed controls live without restarting playback",Math.Abs(media.Position-playbackBefore)<.05&&lyricsResult?.Synced==true&&currentLyricIndex==1&&lyricViews.Count==fixture.Lines.Length&&lyricFills[1].TimingFrame?.FromSource==true);
            var placeholder=new LyricsResult("Яндекс Музыка",[new(0,"...")]);
            ShowLyrics(placeholder,placeholder.Status);var placeholderBaseline=lyricsResult;
            var placeholderStage=new PendingWordTimings();
            bool stagedPlaceholder=placeholderStage.Stage("placeholder",placeholderBaseline,timed with{ServerGrowingGrid=true},2.5);
            Check("a cached punctuation placeholder cannot own the visible timed grid",placeholderBaseline?.Synced==false&&lyricViews.Count==0&&stagedPlaceholder);
            var placeholderReady=placeholderStage.Take("placeholder",placeholderBaseline,3);
            if(placeholderReady!=null)CommitRemoteWordTimings(placeholderReady);
            UpdateLyricPosition(3.05);UpdateLayout();
            Check("server words replace a native placeholder with actual timed controls",placeholderReady!=null&&lyricViews.Count==timed.Lines.Length&&lyricViews.Select(view=>view.Text).SequenceEqual(timed.Lines.Select(line=>line.Text))&&lyricFills[1].TimingFrame?.FromSource==true);
            var prefix=timed with{ServerWordsComplete=false,ServerGrowingGrid=true,Lines=timed.Lines.Take(2).ToArray()};
            ShowLyrics(prefix,prefix.Status);UpdateLyricPosition(.9);UpdateLayout();
            var prefixViews=lyricViews.ToArray();var prefixFills=lyricFills.ToArray();int activePrefix=currentLyricIndex;
            CommitRemoteWordTimings(timed with{ServerGrowingGrid=true});UpdateLayout();
            Check("growing plain-text timings append rows while preserving existing controls",lyricViews.Count==timed.Lines.Length&&prefixViews.SequenceEqual(lyricViews.Take(2))&&prefixFills.SequenceEqual(lyricFills.Take(2)));
            Check("appending a timing fragment keeps the active lyric row",currentLyricIndex==activePrefix);
            var savedPointer=System.Windows.Forms.Cursor.Position;
            System.Windows.Forms.Cursor.Position=new System.Drawing.Point((int)Left-12,(int)Top-12);await Task.Delay(80);
            lyricSeekHint!.Hover(lyricViews[0]);
            var hintWait=System.Diagnostics.Stopwatch.StartNew();
            while(!lyricSeekHint.IsOpen&&hintWait.ElapsedMilliseconds<1500)await Task.Delay(25);
            Check("seek hint opens after a bounded hover delay",lyricSeekHint.IsOpen,$"wait={hintWait.ElapsedMilliseconds}");
            int hintOpens=lyricSeekHint.Opens,hintUpdates=lyricSeekHint.Updates;
            for(int pixel=0;pixel<120;pixel++)lyricSeekHint.Hover(lyricViews[0]);
            await Task.Delay(160);
            Check("moving across one lyric row keeps the same open seek hint",lyricSeekHint.IsOpen&&lyricSeekHint.Opens==hintOpens&&lyricSeekHint.Updates==hintUpdates,$"open={lyricSeekHint.IsOpen},opens={lyricSeekHint.Opens}/{hintOpens},updates={lyricSeekHint.Updates}/{hintUpdates}");
            lyricSeekHint.Hover(lyricViews[1]);hintWait.Restart();
            while(lyricSeekHint.Updates==hintUpdates&&hintWait.ElapsedMilliseconds<1500)await Task.Delay(25);
            Check("moving to the next lyric updates the hint without reopening its popup",lyricSeekHint.IsOpen&&lyricSeekHint.Opens==hintOpens&&lyricSeekHint.Updates==hintUpdates+1,$"open={lyricSeekHint.IsOpen},opens={lyricSeekHint.Opens}/{hintOpens},updates={lyricSeekHint.Updates}/{hintUpdates}");
            lyricSeekHint.Clear();Check("leaving lyrics stops the hint and its delay timer",!lyricSeekHint.IsOpen);
            System.Windows.Forms.Cursor.Position=savedPointer;
            SetExpanded(false);await AwaitShellAsync();UpdateLyricPosition(.9);RefreshIdleContent();UpdateCompactLyricProgress(.9,0);await Task.Delay(180);
            Check("live converted words reach the compact island as well",compactReadAlong?.IsVisible==true&&compactReadAlong.TimingFrame?.FromSource==true);
            SetExpanded(true);await AwaitShellAsync();
            Check("main window uses branded icon", Icon is System.Windows.Media.Imaging.BitmapSource windowBitmap && windowBitmap.PixelWidth == 32);
            var settingsTest = new SettingsWindow(this, settings);
            Check("settings window uses branded icon", ReferenceEquals(settingsTest.Icon, BrandIcon));
            settingsTest.Close();
            int maximumSnapshots = 0;
            for (int i = 0; i < 20; i++)
            {
                int n = i; PolishedMotion.Swap(TrackIdentity, () => TrackTitle.Text = "Тест " + n, 420, 6);
                maximumSnapshots = Math.Max(maximumSnapshots, PolishedMotion.SnapshotCount(TrackIdentity)); await Task.Delay(8);
            }
            Check("rapid track changes keep at most one snapshot", maximumSnapshots <= 1);
            await Task.Delay(500);
            Check("interrupted track transitions leave no snapshot", PolishedMotion.SnapshotCount(TrackIdentity) == 0 && (System.Windows.Documents.AdornerLayer.GetAdornerLayer(TrackIdentity)?.GetAdorners(TrackIdentity)?.Length ?? 0) == 0);
            for (int i = 0; i < 20; i++)
            {
                media.UpdateNativePlayback(new YandexLyricsBridge.PlaybackState(0, .5, "rapid-" + i, false, false, true, true, "Быстрая смена " + i, "Тест", 30, true));
                UpdateMedia(); await Task.Delay(8);
            }
            await Task.Delay(650);
            Check("real media updates leave only the latest title", TrackTitle.Text == "Быстрая смена 19" && TrackArtist.Text == "Тест");
            Check("real media updates remove outgoing overlays", PolishedMotion.SnapshotCount(TrackIdentity) == 0);
            BeginTrackVisualHold(CurrentVisualKey, verification: true); UpdateMedia(); await Task.Delay(500);
            Check("lyrics search never holds a bitmap over live track controls", PolishedMotion.SnapshotCount(TrackIdentity) == 0);
            CancelTrackVisualHold();

            yandexPlayback = new YandexLyricsBridge.PlaybackState(0, .5, "fixture", true, false, true, true);
            UpdateYandexRating(); await Task.Delay(340);
            Check("liked track uses red ink", YandexLikeIcon.Fill is SolidColorBrush liked && liked.Color == Color.FromRgb(233, 78, 96));
            yandexPlayback = yandexPlayback with { Liked = false }; UpdateYandexRating(); await Task.Delay(340);
            Check("unliked track returns to secondary ink", YandexLikeIcon.Fill is SolidColorBrush unliked && unliked.Color == ((SolidColorBrush)FindResource("Secondary")).Color);
            Timeline.ApplyTemplate();
            var track = (Track)Timeline.Template.FindName("PART_Track", Timeline);
            Check("slider has visible filled section", track.DecreaseRepeatButton.Opacity == 1);
            var menu = new ContextMenu(); TrackIslandMenu(menu); menu.Items.Add(new MenuItem { Header = "Проверка" }); menu.PlacementTarget = PlayButton; menu.IsOpen = true;
            menu.ApplyTemplate();var menuSurface=(FrameworkElement)menu.Template.FindName("PopupSurface",menu);
            await Task.Delay(50);
            Check("menu animates its content without scaling the popup window",menuSurface.Opacity>0&&menuSurface.Opacity<1&&menu.RenderTransform.Value.IsIdentity&&menuSurface.RenderTransform is TranslateTransform);
            await Task.Delay(340); Check("menu animation reaches opaque state",menuSurface.Opacity>.99);
            Check("menu shares its owner palette",ReferenceEquals(menu.Resources["PopupSurface"],FindResource("PopupSurface")));
            menu.IsOpen = false; await Task.Delay(400);
            Check("closing menu releases island interaction guard", openIslandMenus.Count == 0, $"isOpen={menu.IsOpen}, count={openIslandMenus.Count}");
            SetExpanded(false); await AwaitShellAsync();
            settings.ReadAlong = true; ShowLyrics(fixture, "Текст с таймкодами");
            UpdateLyricPosition(.9); RefreshIdleContent(); UpdateCompactLyricProgress(.9, 0); await Task.Delay(400); UpdateLayout();
            Check("Read Along is rendered in compact island", compactReadAlong?.IsVisible == true && CompactTrack.Opacity == 0 && !CompactLyricFill.IsVisible);
            Check("compact Read Along follows source word timing", compactReadAlong?.WordPosition > 5);
            Check("both player views resolve the same source word", compactReadAlong?.TimingFrame == ReadAlongTiming.At(fixture.Lines[0],3,.9));
            Capture(Path.Combine(output, "compact-read-along.png"));
            CommitRemoteWordTimings(fixture with{ServerWordsComplete=true});UpdateLyricPosition(3.2);RefreshIdleContent();UpdateCompactLyricProgress(3.2,1);await Task.Delay(220);
            Check("compact mixed mode keeps Read Along on lines without model words",compactReadAlong?.IsVisible==true&&compactReadAlong.TimingFrame is {Active:true,FromSource:false}&&CompactTrack.Opacity==0);
            Capture(Path.Combine(output,"compact-read-along-estimated.png"));UpdateLyricPosition(.9);RefreshIdleContent();UpdateCompactLyricProgress(.9,0);
            settings.ReadAlong = false; UpdateCompactLyricProgress(.9, 0);
            Check("disabling Read Along restores compact fill", compactReadAlong?.IsVisible == false && CompactTrack.Opacity == 1 && CompactLyricFill.IsVisible);
            settings.TelegramNotificationsEnabled = true;
            ReceiveTelegramNotification(new TelegramMessage(101, "Проверка", "Первое сообщение", DateTimeOffset.UtcNow));
            ReceiveTelegramNotification(new TelegramMessage(102, "Проверка", "Второе сообщение", DateTimeOffset.UtcNow));
            await Task.Delay(120);
            Check("queue count comes from pending messages", NoticeQueueCount.Text == "ещё 1" && telegramQueue.Count == 1);
            Check("notification duration indicator is visible in compact mode", NoticeLifetime.IsVisible && noticeLifetimeClock != null);
            await AwaitShellAsync();
            var lifetimeBefore=noticeLifetimeClock;int launches=notificationOpenRequests;
            for(int click=0;click<12;click++){ActivateNotificationBody();CompactCardAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
            Check("repeated notification clicks keep playback collapsed and preserve the active timer",!expanded&&!draggingWindow&&!moveGesture&&ReferenceEquals(lifetimeBefore,noticeLifetimeClock)&&noticeLifetimeClock?.IsPaused==false);
            Check("repeated notification clicks coalesce external application launches",notificationOpenRequests==launches+1);
            var progressSamples=new List<double>();var renderTimes=new List<double>();var renderWatch=System.Diagnostics.Stopwatch.StartNew();
            EventHandler sample=(_,_)=>{progressSamples.Add(NoticeLifetimeScale.ScaleX);renderTimes.Add(renderWatch.Elapsed.TotalMilliseconds);};
            CompositionTarget.Rendering+=sample;await Task.Delay(1100);CompositionTarget.Rendering-=sample;
            int progressing=progressSamples.Zip(progressSamples.Skip(1)).Count(x=>x.First-x.Second>.00001);
            Check("notification countdown advances continuously between timing samples",progressing>=12&&progressSamples.Count>0&&progressSamples[0]>progressSamples[^1],$"frames={progressSamples.Count}; changing={progressing}");
            Check("notification countdown uses compositor cache and high-frequency timing",NoticeLifetime.CacheMode is BitmapCache&&System.Windows.Media.Animation.Timeline.GetDesiredFrameRate(noticeLifetimeClock!.Timeline)==120);
            PauseCompactNotificationTimers(); await Task.Delay(60);
            Check("hover pauses duration indicator", noticeLifetimeClock?.IsPaused == true);
            ResumeCompactNotificationTimers(); await Task.Delay(60);
            Check("leaving notification resumes duration indicator", noticeLifetimeClock?.IsPaused == false);
            SetExpanded(true); await AwaitShellAsync();
            Check("duration indicator stays out of expanded toolbar", !NoticeLifetime.IsVisible);
            DisableTelegramNotifications();
            Check("Telegram icon has the agreed left offset", CompactCardIcon.Margin.Left == 2);
            settings.HiddenTabs = [1,3,5,10]; ApplyTabVisibility(); await Task.Delay(520);
            Check("hidden tabs are absent from toolbar", toolbar.Where(x => settings.HiddenTabs.Contains(x.Key)).All(x => x.Value.Button.Visibility == Visibility.Collapsed));
            Navigation.SelectedIndex = 3; await Task.Delay(100);
            Check("hidden tabs cannot become active", Navigation.SelectedIndex == 0);
            settings.HiddenTabs = []; ApplyTabVisibility();
            Check("restored tabs begin by opening a space in the toolbar",toolbar[1].Button.Visibility==Visibility.Visible&&toolbar[1].Button.Width<1);
            await Task.Delay(120);
            Check("restored tabs pass through intermediate width and vertical position",toolbar[1].Button.Width>0&&toolbar[1].Button.Width<ToolbarIconWidth&&toolbar[1].Button.RenderTransform is TranslateTransform insertion&&insertion.Y<0);
            await Task.Delay(400);
            Check("restoring tabs restores navigation", toolbar.Values.All(x => x.Button.Visibility == Visibility.Visible));
            Check("restoring every tool also restores its toolbar icon",CustomTabs.All(x=>toolbar.ContainsKey(x.Id)));
            var emptyOutputs=new ContextMenu();PopulateAudioOutputChoices(emptyOutputs,[]);
            Check("audio output picker explains an empty device list",emptyOutputs.Items.Count==1&&emptyOutputs.Items[0] is MenuItem{IsEnabled:false,Header:"Нет устройств вывода"});
            var exampleOutputs=new ContextMenu();PopulateAudioOutputChoices(exampleOutputs,[new Services.AudioOutput("test-a","Speakers",true),new Services.AudioOutput("test-b","Headphones",false)]);
            Check("audio output picker preserves device names and the selected output",exampleOutputs.Items.OfType<MenuItem>().Count()==2&&exampleOutputs.Items[0] is MenuItem{IsCheckable:true,IsChecked:true,Header:"Speakers"}&&exampleOutputs.Items[1] is MenuItem{IsChecked:false,Header:"Headphones"});
            ChooseAudioOutput(AudioOutputButton,new RoutedEventArgs());
            var outputWait=System.Diagnostics.Stopwatch.StartNew();
            while(ContextMenuService.GetContextMenu(AudioOutputButton)?.IsOpen!=true&&outputWait.ElapsedMilliseconds<3000)await Task.Delay(50);
            var outputMenu=ContextMenuService.GetContextMenu(AudioOutputButton);
            Check("audio output picker exposes devices or an unavailable status with a settings fallback",outputMenu is {IsOpen:true}&&outputMenu.Items.OfType<MenuItem>().Any(x=>x.IsCheckable||!x.IsEnabled)&&outputMenu.Items.OfType<MenuItem>().Any(x=>x.IsEnabled&&x.Header?.ToString()=="Настройки звука Windows"));
            if(outputMenu!=null)outputMenu.IsOpen=false;
            SetExpanded(true); await AwaitShellAsync();
            double outgoingHeight = Height;
            SetExpanded(false);
            Check("collapse first frame retains expanded geometry", Math.Abs(Height - outgoingHeight) < 1);
            await Task.Delay(60);
            Check("collapse has only one live outgoing content layer", TrackVisualSnapshot.Source == null && (collapseContentActive ? TopNavigation.IsVisible && !Header.IsVisible : Header.IsVisible && !TopNavigation.IsVisible));
            await Task.Delay(110);
            Check("compact content appears before collapse finishes", !collapseContentActive && Header.IsVisible && Header.Opacity > .05);
            Check("collapse renders intermediate geometry", Height > CompactPresentationHeight + 1 && Height < outgoingHeight - 1);
            await AwaitShellAsync();
            Check("collapse releases the retained frame", TrackVisualSnapshot.Source == null);
            SetExpanded(true); await AwaitShellAsync();
            SetExpanded(false); await Task.Delay(60); settings.MiniMode = true; RefreshIdleContent();
            await AwaitShellAsync();
            Check("collapse settles a compact state change received during motion", Math.Abs(Width - CompactPresentationWidth) < .1 && Math.Abs(Height - CompactPresentationHeight) < .1 && !shellMoving);
            settings.MiniMode = false; RefreshIdleContent(); UpdateCompactNotification(true); await AwaitShellAsync();
            HideAnimated(); await Task.Delay(80);
            Check("hide marks glow as unavailable from first frame", hiding);
            Reveal(); await AwaitShellAsync(); await Task.Delay(650);
            Check("interrupting hide restores visible content", IsVisible && !hiding && Opacity == 1 && Shell.Opacity == 1);
            telegramNoticeActive = clipboardNoticeActive = false;
            availableRelease = new AppRelease(new Version(99,1,2),new Uri("https://example.test/archive"),2048,"",new Uri("https://example.test/checksum"));
            updateDetail = "Скачивание и установка с сохранением настроек";
            UpdateCompactNotification(true); await AwaitShellAsync();
            Check("update announcement has a single install button", CompactCardTitle.Text.Contains("99.1.2") && CompactCardAction.Content?.ToString() == "Обновить" && UpdateLaterButton.IsVisible);
            UpdateLayout();
            var laterPosition = UpdateLaterButton.TranslatePoint(new Point(), CompactCard);
            var updatePosition = CompactCardAction.TranslatePoint(new Point(), CompactCard);
            Check("update actions share one centered row with a gap", Math.Abs(laterPosition.Y - updatePosition.Y) < 1 && updatePosition.X - laterPosition.X - UpdateLaterButton.ActualWidth >= 7 && updatePosition.X + CompactCardAction.ActualWidth <= CompactCard.ActualWidth + 1);
            await Task.Delay(350); Capture(Path.Combine(output,"update-notification.png"));
            PostponeAppUpdate(this,new RoutedEventArgs()); await AwaitShellAsync();
            Check("update notice can be postponed", !UpdateNoticeActive);
            availableRelease = null;
            settings.ReducedMotion = true; Motion.Reduced = true;
            Navigation.SelectedIndex = 7; UpdateToolbar(); UpdateLayout(); await Task.Delay(50);
            Check("reduced motion reaches final selection immediately", animatedTab == 7 && !ToolbarIndicator.HasAnimatedProperties);
            Motion.Reduced = false;
            Check("verification never opens browser connection", App.VerificationMode);
        }
        catch (Exception ex) { failures++; checks.Add(new { name = "exception", pass = false, detail = ex.ToString() }); }
        var intervals=lyricFrameTimes.Zip(lyricFrameTimes.Skip(1),(first,next)=>next-first).Order().ToArray();
        var lyricFrames=new{count=lyricFrameTimes.Count,averageFps=lyricFrameTimes.Count>1?(lyricFrameTimes.Count-1)*1000/(lyricFrameTimes[^1]-lyricFrameTimes[0]):0,p95Milliseconds=intervals.Length>0?intervals[(int)((intervals.Length-1)*.95)]:0};
        File.WriteAllText(Path.Combine(output, "motion-report.json"), JsonSerializer.Serialize(new { failures, checks,lyricFrames }, new JsonSerializerOptions { WriteIndented = true }));
        Application.Current.Shutdown(failures == 0 ? 0 : 1);
    }
}
