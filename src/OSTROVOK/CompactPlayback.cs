using System.Windows.Media;
using System.Globalization;

namespace OSTROVOK;

public partial class MainWindow
{
    private readonly Services.LoopbackAudio surfaceAudio=new();
    private long audioVisualAt;
    private void UpdateAudioVisualization()
    {
        long now=Environment.TickCount64;double dt=Math.Clamp((now-audioVisualAt)/1000d,0,.05);audioVisualAt=now;
        bool active=Motion.Enabled&&PlaybackSurfaceVisible&&!draggingWindow&&!expanded&&Header.IsVisible&&compactPlaybackPlaying&&LivePlaybackEnabled;
        surfaceAudio.SetActive(active);
        if(active&&surfaceAudio.Ready)UpdateMeasuredEqualizer(surfaceAudio,dt);
    }
    private string measuredCompactLine = "";
    private double measuredCompactLineWidth, measuredCompactDpi;
    private readonly RectangleGeometry compactLyricClip = new();
    private bool compactPlaybackPlaying, equalizerAnimating;
    private Color? equalizerTint;
    private readonly SolidColorBrush playbackAccent = new(Color.FromRgb(224,228,233));
    private bool equalizerMeasured;
    private string CompactTrackCaption => string.IsNullOrWhiteSpace(media.Artist) ? media.Title : media.Title + " · " + media.Artist;
    private bool HasTimedCompactLyrics => !IsTrackIntroduction && settings.LyricsOnCompact && !settings.MiniMode && lyricsResult?.Synced == true && currentLyricIndex >= 0 && currentLyricIndex < lyricsResult.Lines.Length && !string.IsNullOrWhiteSpace(lyricsResult.Lines[currentLyricIndex].Text);

    private void ApplyCompactPlayback(bool active, bool playing, ImageSource? artwork)
    {
        compactPlaybackPlaying = active && playing;
        if (!HasTimedCompactLyrics || !settings.ReadAlong)
        { if (compactReadAlong != null) compactReadAlong.Visibility = Visibility.Collapsed; CompactTrack.Opacity = 1; }
        CompactLyricFill.Effect ??= new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.White, ShadowDepth = 0, BlurRadius = 4, Opacity = .6 };
        CompactArtworkFrame.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        UpdateCompactTransport();
        UpdateCompactEqualizer();
        Clock.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        CompactClockGroup.Visibility = Clock.Visibility;
        IdleClockDial.Visibility = Visibility.Collapsed;
        CompactArtwork.Source = artwork;
        UpdateArtworkMaterial(active||clipMode, artwork);
        UpdateEqualizerTint();
        CompactTrack.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        CompactTrack.Foreground = (Brush)FindResource(active && HasTimedCompactLyrics ? "Muted" : active ? "Ink" : "Secondary");
        if (active)
        {
            KeyboardBadge.Visibility = Battery.Visibility = CompactWeatherGroup.Visibility = Visibility.Collapsed;
            IdleDateBadge.Visibility = Visibility.Collapsed;
        }
        if (!active || !settings.LyricsOnCompact || lyricsResult?.Synced != true)
            CompactLyricFill.Visibility = Visibility.Collapsed;
        else UpdateCompactLyricProgress(media.Position, currentLyricIndex);
    }

    private bool compactTransportShown;

    private void UpdateCompactTransport()
    {
        bool active = CompactArtworkFrame.Visibility == Visibility.Visible;
        bool show = active && Header.IsVisible && Shell.IsMouseOver && settings.ExpandOnClick && !draggingWindow;
        if (show != compactTransportShown)
        {
            compactTransportShown = show;
            CompactTransport.IsHitTestVisible = show;
            if (show) CompactTransportViewport.Visibility = Visibility.Visible;
            const double duration = 210;
            Motion.Tween(CompactTransportOffset, TranslateTransform.YProperty, show ? 0 : 14, duration);
            Motion.Tween(CompactTransport, OpacityProperty, show ? 1 : 0, duration);
            Motion.Tween(CompactTransportViewport, WidthProperty, show ? 90 : 0, duration, completed: () =>
            {
                if (!compactTransportShown) CompactTransportViewport.Visibility = Visibility.Collapsed;
            });
        }
        bool showBars = active && compactPlaybackPlaying;
        CompactPlaybackBars.Visibility = showBars ? Visibility.Visible : Visibility.Collapsed;
        double barsOpacity = show ? 0 : 1;
        if (compactBarsOpacity != barsOpacity)
        {
            compactBarsOpacity = barsOpacity;
            Motion.Tween(CompactPlaybackBars, OpacityProperty, barsOpacity, 160);
        }
        string label = compactPlaybackPlaying ? "Пауза" : "Продолжить";
        if (Equals(CompactTogglePlayback.ToolTip, label)) return;
        CompactTogglePlayback.ToolTip = label;
        System.Windows.Automation.AutomationProperties.SetName(CompactTogglePlayback, label);
        CompactToggleGlyph.Data = Geometry.Parse(compactPlaybackPlaying
            ? "M 2,1 H 5 V 13 H 2 Z M 8,1 H 11 V 13 H 8 Z"
            : "M 3,1 L 13,7 L 3,13 Z");
    }

    private double compactBarsOpacity = 1;

    private void UpdateCompactEqualizer()
    {
        if(PlaybackSurfaceVisible&&equalizerMeasured&&surfaceAudio.Ready&&compactPlaybackPlaying&&Header.IsVisible&&!expanded)return;
        equalizerMeasured=false;
        bool animate = PlaybackSurfaceVisible && compactPlaybackPlaying && Header.IsVisible && !expanded && !closing && Motion.Enabled;
        if (animate == equalizerAnimating) return;
        equalizerAnimating = animate;
        double[] speeds = [420, 610, 470, 540];
        int index = 0;
        foreach (var bar in CompactPlaybackBars.Children.OfType<System.Windows.Shapes.Rectangle>())
        {
            var transform = (ScaleTransform)bar.RenderTransform;
            if (transform.IsFrozen) { transform = transform.Clone(); bar.RenderTransform = transform; }
            transform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            transform.ScaleY = index % 2 == 0 ? .5 : .8;
            if (animate) transform.BeginAnimation(ScaleTransform.ScaleYProperty, new System.Windows.Media.Animation.DoubleAnimation(index % 2 == 0 ? .25 : 1, index % 2 == 0 ? 1 : .3, TimeSpan.FromMilliseconds(speeds[index]))
            {
                AutoReverse = true, RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
                EasingFunction = new System.Windows.Media.Animation.SineEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseInOut }
            });
            index++;
        }
    }

    private void UpdateEqualizerTint()
    {
        var target=artworkColor is Color color?Services.ControlContrast.AccentFor(color):Color.FromRgb(224,228,233);
        TrackArtist.Foreground=playbackAccent;
        if(equalizerTint==target)return;equalizerTint=target;
        foreach(var bar in CompactPlaybackBars.Children.OfType<System.Windows.Shapes.Rectangle>())
            bar.Fill=playbackAccent;
        PolishedMotion.Color(playbackAccent,target,650);
    }

    private void UpdateMeasuredEqualizer(Services.LoopbackAudio source,double dt)
    {
        int index=0;
        double blend=1-Math.Exp(-dt*18);
        var bars=CompactPlaybackBars.Children;
        for(int i=0;i<bars.Count;i++)
        {
            if(bars[i] is not System.Windows.Shapes.Rectangle bar)continue;
            var transform=(ScaleTransform)bar.RenderTransform;
            if(!equalizerMeasured){double current=transform.ScaleY;transform.BeginAnimation(ScaleTransform.ScaleYProperty,null);transform.ScaleY=current;}
            double target=.13+source.Band(index++)*.87;
            double currentScale=transform.ScaleY;
            if(Math.Abs(target-currentScale)>.001)transform.ScaleY=currentScale+(target-currentScale)*blend;
        }
        equalizerMeasured=true;equalizerAnimating=false;
    }

    private void RenderCompactLyrics(object? sender, EventArgs e)
    {
        if(clipMode)return;
        ApplyPendingWordTimings();
        UpdateAudioVisualization();
        if(draggingWindow && (!moveGesture || expanded))return;
        UpdateTrackIntroduction();
        if (!expanded && IdleClockDial.IsVisible) UpdateIdleClockHands(DateTime.Now);
        if (!closing && expanded && Navigation.SelectedIndex == 0 && media.Available && lyricsResult?.Synced == true)
        {
            double expandedPosition = media.Position;
            int expandedIndex = Services.LyricsService.DisplayLineAt(lyricsResult.Lines, expandedPosition, LyricPositionAdjustment);
            if (expandedIndex != currentLyricIndex) UpdateLyricPosition(expandedPosition);
            else UpdateExpandedLyricProgress(expandedPosition);
            return;
        }
        if (closing || expanded || !Header.IsVisible || !compactMusicActive || !HasTimedCompactLyrics) return;
        double position = media.Position;
        int index = Services.LyricsService.DisplayLineAt(lyricsResult!.Lines, position, LyricPositionAdjustment);
        if (index != currentLyricIndex) UpdateLyricPosition(position);
        else UpdateCompactLyricProgress(position, index);
    }

    private void HideCompactReadAlong()
    {
        if (compactReadAlong != null) compactReadAlong.Visibility = Visibility.Collapsed;
        CompactTrack.Opacity = 1;
    }
    private void UpdateCompactLyricProgress(double position, int index)
    {
        if (IsTrackIntroduction) { HideCompactReadAlong(); CompactLyricFill.Visibility = Visibility.Collapsed; return; }
        if (!settings.LyricsOnCompact || settings.MiniMode || lyricsResult?.Synced != true || index < 0 || index >= lyricsResult.Lines.Length || CompactArtworkFrame.Visibility != Visibility.Visible)
        { HideCompactReadAlong(); CompactLyricFill.Visibility = Visibility.Collapsed; return; }
        var line = lyricsResult.Lines[index];
        if (string.IsNullOrWhiteSpace(line.Text)) { HideCompactReadAlong(); CompactLyricFill.Visibility = Visibility.Collapsed; return; }
        double end = Services.LyricOutro.End(lyricsResult.Lines,index,media.Duration);
        double fraction = end > line.Seconds ? Math.Clamp((position + settings.LyricsAdjustment - line.Seconds) / (end - line.Seconds), 0, 1) : 1;
        if (settings.ReadAlong && compactReadAlong != null && !expanded)
        {
            double time = position + settings.LyricsAdjustment + settings.ReadAlongAdjustment;
            if(CompactLyricFill.Visibility!=Visibility.Collapsed)CompactLyricFill.Visibility=Visibility.Collapsed;
            if(CompactTrack.Opacity!=0)CompactTrack.Opacity=0;
            var frame = Services.ReadAlongTiming.At(line, end, time);
            compactReadAlong.ReadAlong = true; compactReadAlong.TimingFrame = frame; compactReadAlong.WordPosition = frame.Position;
            string hint = line.Words?.Length > 0 ? "Read Along: метки слов из источника" : "Read Along: приблизительно по таймкодам строки";
            if(!ReferenceEquals(compactReadAlong.ToolTip,hint))compactReadAlong.ToolTip=hint;
            if(compactReadAlong.Visibility!=Visibility.Visible)compactReadAlong.Visibility=Visibility.Visible;
            return;
        }
        HideCompactReadAlong();
        CompactTrack.Foreground = (Brush)FindResource("Muted");
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (line.Text != measuredCompactLine || dpi != measuredCompactDpi)
        {
            measuredCompactLine = line.Text; measuredCompactDpi = dpi;
            var text = new FormattedText(line.Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), 13, Brushes.White, dpi);
            measuredCompactLineWidth = text.WidthIncludingTrailingWhitespace;
            CompactLyricFill.Text = line.Text;
        }
        CompactLyricFill.Visibility = Visibility.Visible;
        CompactLyricFill.ToolTip = "Приблизительное заполнение по таймкодам строк";
        compactLyricClip.Rect = new Rect(0, 0, Math.Max(0, measuredCompactLineWidth * fraction), 32);
        if (!ReferenceEquals(CompactLyricFill.Clip, compactLyricClip)) CompactLyricFill.Clip = compactLyricClip;
    }
}
