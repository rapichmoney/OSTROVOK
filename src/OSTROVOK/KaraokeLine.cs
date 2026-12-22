using System.Globalization;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Text.RegularExpressions;
using OSTROVOK.Services;

namespace OSTROVOK;

internal sealed class KaraokeLine(TextBlock source, bool singleLine = false, Brush? accent = null) : FrameworkElement
{
    internal Brush PlayedBrush { get; } = accent ?? Brushes.White;
    private FormattedText? formatted;
    private FormattedText? mutedText,darkText;
    private DrawingGroup? readDrawing,mutedDrawing,darkDrawing;
    private int progressCharacter=-1;
    private Geometry? progressComplete,progressNext;
    private static readonly Brush upcomingInk=new SolidColorBrush(Color.FromRgb(133,141,150));
    private static readonly Brush markerInk=new SolidColorBrush(Color.FromRgb(20,22,25));
    private Match[] words = [];
    private double measuredWidth, measuredDpi;
    private string measuredText = "";
    private FontFamily? measuredFamily;
    private double measuredFontSize;
    private FontWeight measuredWeight;
    private FontStyle measuredStyle;
    private FontStretch measuredStretch;
    private bool readAlong;
    private int markerStart = -1;
    private int markerRevision;
    private int readTarget=-1;
    private Rect motionFrom=Rect.Empty,motionTo=Rect.Empty;
    private double motionStarted,motionDuration;
    private WordEasing? markerEasing;
    private Rect wrapMarker=Rect.Empty;
    private readonly Dictionary<(int Start,int Length),Geometry> highlights=new();
    private Point highlightOrigin;
    internal int GeometryBuildCount {get;private set;}
    internal int RenderCount {get;private set;}
    internal Rect MarkerBounds => (Rect)GetValue(MarkerProperty);
    internal double MarkerAlpha => (double)GetValue(MarkerAlphaProperty);
    internal Rect MarkerTargetBounds=>motionTo;
    internal double MarkerVelocity
    {
        get
        {
            double elapsed=(System.Diagnostics.Stopwatch.GetTimestamp()-motionStarted)*1000/System.Diagnostics.Stopwatch.Frequency;
            return markerEasing==null||motionFrom.IsEmpty||motionTo.IsEmpty||motionDuration<=0||elapsed>=motionDuration?0:(motionTo.X-motionFrom.X)*markerEasing.Speed(Math.Clamp(elapsed/motionDuration,0,1))/motionDuration;
        }
    }
    internal double ReadInk=>(double)GetValue(ReadInkProperty);
    internal double PlayedInk => Math.Min(ReadInk,TimingFrame is { } frame?Math.Clamp(frame.Active?Math.Min(frame.ReadThrough,frame.Start):frame.ReadThrough,0,source.Text.Length):source.Text.Length);
    private static readonly DependencyProperty ReadInkProperty=DependencyProperty.Register("ReadInk",typeof(double),typeof(KaraokeLine),new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty WrapAlphaProperty=DependencyProperty.Register("WrapAlpha",typeof(double),typeof(KaraokeLine),new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty FrameProperty = DependencyProperty.Register("TimingFrame", typeof(ReadAlongFrame), typeof(KaraokeLine), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    internal ReadAlongFrame? TimingFrame { get => (ReadAlongFrame?)GetValue(FrameProperty); set { if (TimingFrame != value) SetValue(FrameProperty, value); } }
    private static readonly DependencyProperty MarkerAlphaProperty = DependencyProperty.Register("MarkerAlpha", typeof(double), typeof(KaraokeLine), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty MarkerProperty = DependencyProperty.Register("Marker", typeof(Rect), typeof(KaraokeLine), new FrameworkPropertyMetadata(Rect.Empty, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty PanProperty = DependencyProperty.Register("Pan", typeof(double), typeof(KaraokeLine), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty WordPositionProperty = DependencyProperty.Register(nameof(WordPosition), typeof(double?), typeof(KaraokeLine), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public double? WordPosition { get => (double?)GetValue(WordPositionProperty); set { if(WordPosition!=value)SetValue(WordPositionProperty,value); } }
    public bool ReadAlong
    {
        get => readAlong;
        set
        {
            if (readAlong == value) return; readAlong = value;
            if (!singleLine) source.Foreground = new SolidColorBrush(value ? Color.FromRgb(116, 124, 132) : Color.FromRgb(181, 189, 198));
            ResetMarker(); InvalidateVisual();
        }
    }
    private void ResetMarker()
    {
        ++markerRevision; markerStart = -1; BeginAnimation(MarkerProperty, null); SetValue(MarkerProperty, Rect.Empty);
        BeginAnimation(MarkerAlphaProperty, null); SetValue(MarkerAlphaProperty, 0d);
        BeginAnimation(PanProperty, null); SetValue(PanProperty, 0d);
        wrapMarker=Rect.Empty;BeginAnimation(WrapAlphaProperty,null);SetValue(WrapAlphaProperty,0d);
        readTarget=-1;Motion.Tween(this,ReadInkProperty,0,0);
        motionFrom=motionTo=Rect.Empty;markerEasing=null;
    }
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(nameof(Progress), typeof(double), typeof(KaraokeLine), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public double Progress { get => (double)GetValue(ProgressProperty); set => SetValue(ProgressProperty, Math.Clamp(value, 0, 1)); }

    protected override void OnRender(DrawingContext dc)
    {
        RenderCount++;
        base.OnRender(dc);
        if (ActualWidth < 1 || source.Text.Length == 0 || (!ReadAlong && Progress <= 0)) return;
        dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        dc.PushTransform(new TranslateTransform(singleLine ? -(double)GetValue(PanProperty) : 0, 0));
        try { DrawText(dc); } finally { dc.Pop(); dc.Pop(); }
    }
    private void DrawText(DrawingContext dc)
    {
        string text = source.Text;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (formatted == null || measuredWidth != ActualWidth || measuredDpi != dpi || measuredText != text ||
            !Equals(measuredFamily,source.FontFamily)||measuredFontSize!=source.FontSize||measuredWeight!=source.FontWeight||measuredStyle!=source.FontStyle||measuredStretch!=source.FontStretch)
        {
            measuredText=text;measuredFamily=source.FontFamily;measuredFontSize=source.FontSize;measuredWeight=source.FontWeight;measuredStyle=source.FontStyle;measuredStretch=source.FontStretch;
            measuredWidth = ActualWidth; measuredDpi = dpi; ResetMarker();highlights.Clear();readDrawing=mutedDrawing=darkDrawing=null;progressCharacter=-1;
            formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(source.FontFamily, source.FontStyle, source.FontWeight, source.FontStretch), source.FontSize, PlayedBrush, dpi);
            formatted.MaxTextWidth = singleLine ? Math.Max(ActualWidth, formatted.WidthIncludingTrailingWhitespace + 1) : ActualWidth;
            formatted.LineHeight = singleLine ? source.FontSize * 1.5 : 24;
            FormattedText Copy(Brush brush)
            {
                var copy=new FormattedText(text,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,new Typeface(source.FontFamily,source.FontStyle,source.FontWeight,source.FontStretch),source.FontSize,brush,dpi);
                copy.MaxTextWidth=formatted.MaxTextWidth;copy.LineHeight=formatted.LineHeight;return copy;
            }
            mutedText=Copy(upcomingInk);darkText=Copy(markerInk);
            words = Regex.Matches(text, @"\S+").Cast<Match>().ToArray();
        }
        double characters = ReadAlong && WordPosition is double timed ? timed : Progress * text.Length;
        double rows = singleLine ? 1 : Math.Max(1, Math.Round(source.ActualHeight / source.LineHeight));
        double firstBaseline = source.BaselineOffset - (rows - 1) * (singleLine ? 0 : source.LineHeight);
        var origin = new Point(0, firstBaseline - formatted.Baseline + (singleLine ? source.TranslatePoint(new Point(), this).Y : 0));
        if(highlightOrigin!=origin){highlightOrigin=origin;highlights.Clear();readDrawing=mutedDrawing=darkDrawing=null;progressCharacter=-1;}
        if (singleLine && ReadAlong)
        {
            dc.DrawDrawing(mutedDrawing??=ShapeText(mutedText!,origin));
        }
        if (ReadAlong)
        {
            var frame = TimingFrame;
            if (words.Length == 0) return;
            var word = characters >= 0 ? words.FirstOrDefault(x => x.Index + x.Length > characters) ?? words[^1] : null;
            int start = frame?.Start ?? word?.Index ?? -1, length = frame?.Length ?? word?.Length ?? 0;
            int read = frame?.ReadThrough ?? Math.Max(0, start);
            UpdateReadInk(Math.Clamp(read,0,text.Length));DrawReadInk(dc,origin);
            if (start < 0 || length <= 0)
            {
                if (markerStart >= 0) { markerStart = -1; Motion.Tween(this, MarkerAlphaProperty, 0, 150,100,easingOverride:new SineEase{EasingMode=EasingMode.EaseInOut}); }
                DrawMarker(dc, origin); return;
            }
            if (start > text.Length - length || Highlight(origin, start, length) is not Geometry geometry) return;
            var target = geometry.Bounds;
            double height=Math.Min(target.Height,source.FontSize*1.25);
            target=new Rect(target.X-.5,target.Y+(target.Height-height)/2,target.Width+1,height);
            if (markerStart != start || ((Rect)GetValue(MarkerProperty)).IsEmpty)
            {
                bool rewind=markerStart>=0&&start<markerStart;
                markerStart = start; var from = (Rect)GetValue(MarkerProperty);
                double travel = frame != null ? Math.Clamp(frame.Duration * 450, 140, 240) : 200;
                double velocity=MarkerVelocity;
                int revision = ++markerRevision;
                BeginAnimation(MarkerProperty, null);
                if (Motion.Enabled && !rewind && !from.IsEmpty && Math.Abs(from.Y - target.Y) < 12)
                {
                    SetValue(MarkerProperty, from);
                    double slope=Math.Abs(target.X-from.X)>1?Math.Clamp(velocity*travel/(target.X-from.X),0,2):0;
                    markerEasing=new WordEasing(slope);motionFrom=from;motionTo=target;motionDuration=travel;motionStarted=System.Diagnostics.Stopwatch.GetTimestamp();
                    var motion = new RectAnimation(from, target, TimeSpan.FromMilliseconds(travel)) { EasingFunction = markerEasing, FillBehavior = FillBehavior.HoldEnd };
                    System.Windows.Media.Animation.Timeline.SetDesiredFrameRate(motion,120);
                    motion.Completed += (_, _) => { if (revision == markerRevision) { SetValue(MarkerProperty, target); BeginAnimation(MarkerProperty, null); } };
                    BeginAnimation(MarkerProperty, motion);
                }
                else
                {
                    motionFrom=motionTo=target;markerEasing=null;
                    if(Motion.Enabled&&!rewind&&!from.IsEmpty)
                    {
                        wrapMarker=from;BeginAnimation(WrapAlphaProperty,null);SetValue(WrapAlphaProperty,MarkerAlpha);
                        Motion.Tween(this,WrapAlphaProperty,0,140);
                        BeginAnimation(MarkerAlphaProperty,null);SetValue(MarkerAlphaProperty,0d);
                    }
                    SetValue(MarkerProperty, target);
                }
                Motion.Tween(this, MarkerAlphaProperty, 1, Math.Min(160,travel),easingOverride:new SineEase{EasingMode=EasingMode.EaseInOut});
                if (singleLine)
                {
                    double pan = Math.Clamp(target.X + target.Width / 2 - ActualWidth * .55, 0, Math.Max(0, formatted.WidthIncludingTrailingWhitespace - ActualWidth));
                    Motion.Tween(this, PanProperty, pan, Math.Min(260,Math.Max(150,travel)),easingOverride:new SineEase{EasingMode=EasingMode.EaseInOut});
                }
            }
            if (!Motion.Enabled) { BeginAnimation(MarkerProperty, null); SetValue(MarkerProperty, target); }
            DrawMarker(dc, origin);
            return;
        }
        int complete = Math.Clamp((int)characters, 0, text.Length);
        if(progressCharacter!=complete)
        {
            progressComplete=complete>0?formatted.BuildHighlightGeometry(origin,0,complete):null;
            progressNext=complete<text.Length?formatted.BuildHighlightGeometry(origin,complete,1):null;
            if(progressComplete?.CanFreeze==true)progressComplete.Freeze();
            if(progressNext?.CanFreeze==true)progressNext.Freeze();
            GeometryBuildCount+=(progressComplete!=null?1:0)+(progressNext!=null?1:0);
            progressCharacter=complete;
        }
        var clip = new GeometryGroup();
        if (progressComplete is Geometry filled) clip.Children.Add(filled);
        if (progressNext is Geometry next)
        {
            var bounds = next.Bounds;
            if (!bounds.IsEmpty) clip.Children.Add(new RectangleGeometry(new Rect(bounds.X, bounds.Y, bounds.Width * (characters - complete), bounds.Height)));
        }
        dc.PushClip(clip); dc.DrawDrawing(readDrawing??=ShapeText(formatted,origin)); dc.Pop();
    }
    private DrawingGroup ShapeText(FormattedText text,Point origin)
    {
        var drawing=new DrawingGroup();
        using(var dc=drawing.Open())dc.DrawText(text,origin);
        // Freezing the glyphs also freezes the shared artwork brush.
        if(!ReferenceEquals(text,formatted) && drawing.CanFreeze)drawing.Freeze();
        return drawing;
    }
    private Geometry? Highlight(Point origin,int start,int length)
    {
        if(highlights.TryGetValue((start,length),out var geometry))return geometry;
        geometry=formatted!.BuildHighlightGeometry(origin,start,length);
        if(geometry==null)return null;
        if(geometry.CanFreeze)geometry.Freeze();
        highlights[(start,length)]=geometry;GeometryBuildCount++;return geometry;
    }
    private sealed class WordEasing(double slope):IEasingFunction
    {
        public double Ease(double time)=>((slope-2)*time+3-2*slope)*time*time+slope*time;
        internal double Speed(double time)=>3*(slope-2)*time*time+2*(3-2*slope)*time+slope;
    }
    private void UpdateReadInk(int target)
    {
        if(readTarget==target)return;
        if(readTarget<0||target<readTarget)Motion.Tween(this,ReadInkProperty,target,0);
        else Motion.Tween(this,ReadInkProperty,target,180,easingOverride:new SineEase{EasingMode=EasingMode.EaseInOut});
        readTarget=target;
    }
    private void DrawReadInk(DrawingContext dc,Point origin)
    {
        // A previous animation or seek must never brighten future words.
        double read=PlayedInk;
        var complete=words.LastOrDefault(word=>word.Index+word.Length<=read);
        int through=complete==null?0:complete.Index+complete.Length;
        if(through>0&&Highlight(origin,0,through) is Geometry played){dc.PushClip(played);dc.DrawDrawing(readDrawing??=ShapeText(formatted!,origin));dc.Pop();}
        var current=words.FirstOrDefault(word=>word.Index<read&&word.Index+word.Length>read);
        if(current==null||Highlight(origin,current.Index,current.Length) is not Geometry partial)return;
        var bounds=partial.Bounds;
        dc.PushClip(partial);dc.PushClip(new RectangleGeometry(new Rect(bounds.X,bounds.Y,bounds.Width*(read-current.Index)/current.Length,bounds.Height)));
        dc.DrawDrawing(readDrawing??=ShapeText(formatted!,origin));dc.Pop();dc.Pop();
    }
    private void DrawMarker(DrawingContext dc, Point origin)
    {
        var marker = (Rect)GetValue(MarkerProperty); double alpha = (double)GetValue(MarkerAlphaProperty);
        if(!wrapMarker.IsEmpty)DrawCapsule(dc,origin,wrapMarker,(double)GetValue(WrapAlphaProperty));
        DrawCapsule(dc,origin,marker,alpha);
    }
    private void DrawCapsule(DrawingContext dc,Point origin,Rect marker,double alpha)
    {
        if (marker.IsEmpty || alpha <= 0 || formatted == null) return;
        // Keep intermediate animation frames visible instead of clipping them to the next word.
        dc.PushOpacity(alpha); dc.DrawRoundedRectangle(PlayedBrush, null, marker, 3, 3);
        dc.PushClip(new RectangleGeometry(marker, 3, 3));
        dc.DrawDrawing(darkDrawing??=ShapeText(darkText!,origin));
        dc.Pop(); dc.Pop();
    }
}
