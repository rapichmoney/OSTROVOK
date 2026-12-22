using System.Diagnostics;
using System.Globalization;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;

namespace OSTROVOK;

internal sealed class WelcomeScene : FrameworkElement, IDisposable
{
    private readonly Stopwatch clock = new(), pulse = new();
    private MainWindow? example, owner;
    private VisualBrush? live;
    private bool active = true, rendering, disposed, initialized, readAlong, drawnCursor;
    private bool refreshing, customTrack;
    private bool followLive = true;
    private long nextLiveSample;
    private string feature = "";
    private string paletteKey = "";
    private double demonstrationOffset;
    private bool visualDrag;
    private bool carryingFile;
    private bool externalPointer;
    private readonly HashSet<int> demonstratedTools=[];
    private string externalTrackKey = "";
    private double phaseBefore = -1, manualUntil, scale = 1;
    private int cycleBefore = -1, step;
    private string? hovered;
    private string? dragging;
    private int[] configuredTools = MainWindow.CustomTabs.Select(x=>x.Id).ToArray();
    private Point pointer = new(-100, -100), pulsePoint;
    private Rect viewport;
    private readonly Dictionary<string, Rect> remembered = [];
    private static readonly string[] Controls = ["PlayButton", "MuteButton", "PreviousButton", "NextButton", "YandexLikeButton", "YandexDislikeButton", "Timeline", "Volume", "CompactCardAction", "ClearNotificationHistoryButton", "pin", "tab:0", "tab:1", "tab:2", "tab:3", "tab:5", "tab:10", "tab:7", "tab:8", "Header"];
    private sealed record Cue(double At, string Target, bool Click = false, string? Command = null, double Fraction = .5);
    private static readonly Cue[][] Scripts =
    [
        [new(0,"outside"),new(1,"Header"),new(1.2,"Header",Command:"expand"),new(2.7,"pin"),new(3.1,"pin",true),new(4.2,"outside"),new(5.3,"pin"),new(5.8,"pin",true),new(6.8,"outside",Command:"collapse")],
        [new(0,"outside"),new(1.1,"PlayButton"),new(1.6,"PlayButton",true),new(2.5,"PlayButton",true),new(3.4,"YandexLikeButton"),new(3.9,"YandexLikeButton",true),new(5.0,"NextButton"),new(5.5,"NextButton",true),new(6.5,"Volume",Fraction:.4),new(7,"Volume",true,Fraction:.4),new(8.2,"outside")],
        [new(0,"outside"),new(1.1,"Header"),new(1.5,"Header",true,"notice"),new(3.1,"CompactCardAction"),new(3.7,"CompactCardAction",true),new(5.2,"ClearNotificationHistoryButton"),new(5.8,"ClearNotificationHistoryButton",true),new(7.2,"outside")],
        [new(0,"outside"),new(1.1,"tab:2"),new(1.6,"tab:2",true),new(2.2,"ClipboardList",true,"translate"),new(3.3,"CompactCardAction"),new(3.8,"CompactCardAction",true,"clipboard"),new(5.2,"file-source",Command:"shelf-prepare"),new(6.2,"file-source",true,"file-grab"),new(7.4,"tab:1",Command:"shelf-open"),new(8.8,"Shelf"),new(9.4,"Shelf",true,"file-drop"),new(10.8,"shelf-item",true),new(11.8,"outside")],
        [new(0,"outside"),new(1,"tool-toggle:1"),new(1.5,"tool-toggle:1",true,"tool-off:1"),new(2.6,"tool-toggle:1",true,"tool-on:1"),new(3.7,"tab:1"),new(4.2,"tab:1",true),new(5.4,"tool-toggle:3"),new(5.9,"tool-toggle:3",true,"tool-off:3"),new(6.8,"tool-toggle:3",true,"tool-on:3"),new(7.9,"tab:3"),new(8.4,"tab:3",true),new(9.7,"tool-toggle:1",true,"tool-restore:1"),new(10.7,"tool-toggle:3",true,"tool-restore:3"),new(11.8,"outside")]
    ];
    private static readonly Cue[] ShelfScript=[new(0,"file-source",Command:"shelf-prepare"),new(1,"file-source",true,"file-grab"),new(2.7,"tab:1",Command:"shelf-open"),new(4,"Shelf",true,"file-drop"),new(5.6,"shelf-item",true),new(6.8,"outside")];
    private static readonly Cue[] ResizeScript=[new(0,"outside"),new(1,"Header"),new(1.5,"Header",true,"move"),new(3,"Header",Command:"widen"),new(5,"Header",Command:"narrow"),new(6.5,"Header",Command:"center"),new(8,"outside")];
    private static readonly Cue[] ReadAlongScript=[new(0,"outside"),new(1.2,"ReadAlongToggle"),new(1.7,"ReadAlongToggle",true,"read-off"),new(3,"LyricsScroll"),new(4.5,"ReadAlongToggle"),new(5,"ReadAlongToggle",true,"read-on"),new(6.5,"LyricsScroll"),new(8,"outside")];
    private static readonly Cue[] VolumeScript=[new(0,"outside"),new(1,"Volume",Fraction:.2),new(1.5,"Volume",true,Fraction:.2),new(3.5,"Volume",Fraction:.85),new(4,"Volume",true,Fraction:.85),new(6,"Volume",Fraction:.3),new(7,"outside")];
    private static readonly SolidColorBrush Ink = Paint(240,242,244), Muted = Paint(166,174,182), Accent = Paint(113,200,229);
    private static readonly Geometry Arrow = Geometry.Parse("M 0,0 L 0,21 L 5.5,16.5 L 10,26 L 14,24 L 9.5,14.5 L 18,14 Z");
    private static SolidColorBrush Paint(byte r, byte g, byte b) { var brush = new SolidColorBrush(Color.FromRgb(r,g,b)); brush.Freeze(); return brush; }
    internal event Action<string>? Practiced;
    internal event Action<bool>? MediaAvailabilityChanged;
    internal event Action<bool>? ReadAlongDemonstrated;
    internal event Action<int,bool>? ToolDemonstrated;
    internal event Action<(Color Top,Color Middle,Color Bottom,Color Rim)>? PaletteChanged;
    internal Action<Point,bool,Point,double,bool>? PointerFrame;
    internal Func<string,Rect?>? ExternalBounds;
    internal bool PointerMayLeaveScene=>externalPointer;
    internal int InvalidScriptClicks {get;private set;}
    internal bool HasCustomMedia => customTrack;
    internal void PlayFeature(string name) { feature=name;clock.Restart();phaseBefore=-1;cycleBefore=-1;manualUntil=0;carryingFile=false;if(name=="volume"){LiveMode=false;example?.WelcomeExampleExpand(true);}if(name=="resize"){example?.WelcomeExampleUnpin();example?.WelcomeExampleExpand(false);}if(name=="readalong")example?.WelcomeExampleExpand(true);if(name=="shelf")example?.WelcomeExamplePrepareShelf(); }
    internal event Action<bool>? LiveModeChanged;
    internal bool LiveMode { get => followLive; set { if(followLive==value)return;followLive=value;LiveModeChanged?.Invoke(value);if(value)SourceChanged(); } }
    private bool Following => followLive && customTrack;
    internal bool Active { get => active; set { active = value; Sync(); } }
    internal bool AnimationRunning => rendering;
    internal int Step => step;
    internal int ScriptClicks { get; private set; }
    internal bool ReadAlong { get => readAlong; set { readAlong = value; example?.WelcomeExampleReadAlong(value); } }
    internal void SetTools(IEnumerable<int> ids) { configuredTools = ids.ToArray(); example?.WelcomeExampleTabs(configuredTools); }
    internal void SetMaterial(bool glass) => example?.PreviewMaterial(glass,!SystemParameters.HighContrast);
    internal void SetFont(string name) => example?.WelcomeExampleFont(name);
    internal bool HasRealIsland => example?.WelcomeExampleVisual != null && live?.Visual == example.WelcomeExampleVisual;
    internal bool Sandboxed => example?.WelcomeExampleIsIsolated == true;
    internal string CurrentTrackTitle => example?.WelcomeExampleTitle ?? "";
    internal double CurrentPosition => example?.WelcomeExamplePosition ?? 0;
    internal int CurrentLyricIndex => example?.WelcomeExampleLyricIndex ?? -1;
    internal object? CurrentLyricVisual => example?.WelcomeExampleLyricVisual;
    internal MainWindow? ExampleForVerification => example;
    internal void SynchronizeForVerification(WelcomeTrack track) { if(App.VerificationMode)example?.WelcomeExampleSynchronize(track); }
    internal void Press(string control) => example?.WelcomeExampleInvoke(control);
    internal void ShowTransition() { LiveMode=false;if(owner!=null)example?.WelcomeExampleLoadTrack(MainWindow.WelcomeBuiltInTrack("gta-vi",owner.WelcomePresentation));SetStep(1);feature="transition"; }
    internal void Attach(MainWindow island) { owner = island; owner.WelcomeMediaUpdated += SourceChanged; if (IsLoaded) _ = InitializeAsync(); }
    private static string Key(WelcomeTrack track) => track.Custom+"\n"+track.Title+"\n"+track.Artist;
    private async void SourceChanged()
    {
        if(disposed||refreshing||example==null||owner==null)return;
        refreshing=true;
        try { var track=await owner.WelcomeCurrentTrackAsync(); if(disposed||example==null)return; bool changed=Key(track)!=externalTrackKey;externalTrackKey=Key(track);bool availabilityChanged=customTrack!=track.Custom;customTrack=track.Custom;if(availabilityChanged){MediaAvailabilityChanged?.Invoke(customTrack);if(customTrack)followLive=true;}if(Following){if(changed)example.WelcomeExampleLoadTrack(track);else example.WelcomeExampleSynchronize(track);}InvalidateVisual(); }
        catch(Exception ex) when(ex is InvalidOperationException or System.Runtime.InteropServices.ExternalException or IOException) { }
        finally {refreshing=false;}
    }
    internal WelcomeScene()
    {
        Focusable = true; ClipToBounds = true;
        System.Windows.Automation.AutomationProperties.SetName(this,"Интерактивный предпросмотр острова");
        Loaded += async (_,_) => { await InitializeAsync(); Sync(); }; Unloaded += (_,_) => Stop();
        IsVisibleChanged += (_,_) => Sync();
        MouseMove += (_,e) => { pointer = e.GetPosition(this); manualUntil = clock.Elapsed.TotalSeconds + 8; drawnCursor = false; UpdateHover(); if (dragging != null && IsMouseCaptured) Invoke(dragging,Fraction(dragging,pointer)); InvalidateVisual(); };
        MouseLeave += (_,_) => { pointer = new(-100,-100); UpdateHover(); if (step == 0) example?.WelcomeExampleExpand(false); };
        MouseLeftButtonDown += (_,e) => { string? hit = Hit(pointer); if (hit == null) return;if(Following&&(hit is "PlayButton" or "NextButton" or "PreviousButton" or "YandexLikeButton" or "YandexDislikeButton" or "Timeline" or "Volume"))LiveMode=false; Pulse(pointer); Invoke(hit, Fraction(hit,pointer)); Practiced?.Invoke(hit); if (hit is "Timeline" or "Volume") { dragging = hit; CaptureMouse(); } e.Handled = true; };
        MouseLeftButtonUp += (_,_) => { dragging = null; if (IsMouseCaptured) ReleaseMouseCapture(); };
        LostMouseCapture += (_,_) => dragging = null;
    }
    private async Task InitializeAsync()
    {
        if (initialized || disposed || owner == null) return; initialized = true;
        try
        {
            var track = await owner.WelcomeCurrentTrackAsync(); if (disposed) return;
            customTrack=track.Custom;externalTrackKey=Key(track);
            MediaAvailabilityChanged?.Invoke(customTrack);
            string? export = Environment.GetCommandLineArgs().SkipWhile(x=>x!="--export-welcome-track").Skip(1).FirstOrDefault();
            if(export!=null&&track.Artwork!=null)
            {
                Directory.CreateDirectory(export);var png=new System.Windows.Media.Imaging.PngBitmapEncoder();png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(track.Artwork));using(var output=File.Create(Path.Combine(export,"cover.png")))png.Save(output);
                File.WriteAllText(Path.Combine(export,"track.json"),System.Text.Json.JsonSerializer.Serialize(new{track.Title,track.Artist,track.Duration,Cover="cover.png"}));
            }
            example = new MainWindow(true) { Opacity = 0, IsHitTestVisible = false, ShowActivated = false, ShowInTaskbar = false, Topmost = false, Owner = Window.GetWindow(this) };
            example.Show(); example.WelcomeExampleInitialize(track); SetMaterial(owner?.WelcomePresentation.AdaptiveGlass == true); example.WelcomeExampleFont(InterfaceFonts.Aminahs);example.WelcomeExampleReadAlong(ReadAlong);
            live = new VisualBrush(example.WelcomeExampleVisual) { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top };
            example.WelcomeExampleTabs(configuredTools); example.WelcomeExampleStep(step); clock.Restart(); Sync();
            System.Windows.Automation.AutomationProperties.SetItemStatus(this,"Готово");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.ExternalException) { initialized = false; }
    }
    internal void SetStep(int value) { RestoreTools();step = Math.Clamp(value,0,4);feature="";demonstrationOffset=0;carryingFile=false;example?.WelcomeExampleTabs(configuredTools); example?.WelcomeExampleStep(step); remembered.Clear(); hovered = null; clock.Restart(); phaseBefore = -1; cycleBefore = -1; manualUntil = 0; Sync(); InvalidateVisual(); }
    private void RestoreTools(){foreach(int id in demonstratedTools){example?.WelcomeExampleTemporaryTab(id,configuredTools.Contains(id));ToolDemonstrated?.Invoke(id,configuredTools.Contains(id));}demonstratedTools.Clear();}
    internal void SetNotificationSource(string id) { example?.WelcomeExampleNotice(id); Pulse(new Point(ActualWidth/2,80)); }
    internal void PlayTranslation() { example?.WelcomeExampleTranslation(); }
    internal void Replay() => SetStep(step);
    internal void RefreshMotion() { Sync(); InvalidateVisual(); }
    private void Sync()
    {
        bool run = initialized && example != null && !disposed && active && IsVisible && IsLoaded && Motion.Enabled;
        if (run && !rendering) { clock.Start(); CompositionTarget.Rendering += Frame; rendering = true; }
        else if (!run) Stop();
    }
    private void Stop() { if (rendering) CompositionTarget.Rendering -= Frame; rendering = false; clock.Stop(); }
    private static double Ease(double t) { t = Math.Clamp(t,0,1); return t*t*(3-2*t); }
    private Rect Bounds(string name, bool remember = true)
    {
        var outside=ExternalBounds?.Invoke(name);if(outside.HasValue)return outside.Value;
        if(name.StartsWith("tool-toggle:")||name=="ReadAlongToggle")return Rect.Empty;
        if(name=="file-source")return new Rect(38,Math.Max(300,ActualHeight-150),112,58);
        if (example == null) return Rect.Empty;
        var b = example.WelcomeExampleBounds(name);
        if (!b.IsEmpty) { var result = new Rect(viewport.X+b.X*scale,viewport.Y+b.Y*scale,b.Width*scale,b.Height*scale); remembered[name] = result; return result; }
        return Rect.Empty;
    }
    private Point Position(Cue cue)
    {
        if (cue.Target == "outside") return new Point(ActualWidth+32,ActualHeight-50);
        var b = Bounds(cue.Target); return b.IsEmpty ? new Point(ActualWidth/2,80) : new Point(b.X+b.Width*cue.Fraction,b.Y+b.Height/2);
    }
    private void Frame(object? sender,EventArgs e)
    {
        if (example == null) return;
        double now = clock.Elapsed.TotalSeconds; example.WelcomeExampleTick();
        if(step==4)foreach(var tool in MainWindow.CustomTabs)ToolDemonstrated?.Invoke(tool.Id,example.WelcomeExampleTabEnabled(tool.Id));
        var palette=example.SettingsPalette;if(palette.ToString()!=paletteKey){paletteKey=palette.ToString();PaletteChanged?.Invoke(palette);}
        if(Following&&Environment.TickCount64>=nextLiveSample){nextLiveSample=Environment.TickCount64+500;SourceChanged();}
        if (now >= manualUntil)
        {
            var cues = feature=="shelf"?ShelfScript:feature=="resize"?ResizeScript:feature=="volume"?VolumeScript:feature=="transition"?Scripts[1]:step==1?ReadAlongScript:Scripts[step];
            double duration=Math.Max(10,cues[^1].At+2),phase=now%duration;int cycle=(int)(now/duration);
            if(cycle!=cycleBefore){RestoreTools();phaseBefore=-1;cycleBefore=cycle;carryingFile=false;if(step==1&&cycle>0&&!Following)example.WelcomeExampleRestoreOriginal();if(step==1){example.WelcomeExampleReadAlong(ReadAlong);ReadAlongDemonstrated?.Invoke(ReadAlong);}}
            var from = cues[0]; var to = cues[^1];
            for (int i=1;i<cues.Length;i++) if (phase<=cues[i].At) { from=cues[i-1];to=cues[i];break; }
            var a=Position(from);var b=Position(to);double t=Ease((phase-from.At)/Math.Max(.001,to.At-from.At)); pointer=new Point(a.X+(b.X-a.X)*t,a.Y+(b.Y-a.Y)*t);drawnCursor=phase<cues[^1].At&&(from.Target!="outside"||to.Target!="outside");externalPointer=from.Target=="ReadAlongToggle"||to.Target=="ReadAlongToggle"||from.Target.StartsWith("tool-toggle:")||to.Target.StartsWith("tool-toggle:");UpdateHover();
            visualDrag=from.Target=="Volume"&&to.Target=="Volume"&&from.Click;
            if(visualDrag)Invoke("Volume",from.Fraction+(to.Fraction-from.Fraction)*t);
            foreach(var cue in cues.Where(x=>x.At>phaseBefore&&x.At<=phase&&(x.Click||x.Command!=null)))
            {
                if(cue.Click&&Bounds(cue.Target,false).IsEmpty){InvalidScriptClicks++;continue;}
                if(cue.Command?.StartsWith("tool-off:")==true&&int.TryParse(cue.Command.AsSpan(9),out int offId)&&!example.WelcomeExampleTabEnabled(offId))continue;
                if(cue.Click){Pulse(Position(cue));ScriptClicks++;}
                if(cue.Command=="expand")example.WelcomeExampleExpand(true);
                else if(cue.Command=="collapse")example.WelcomeExampleExpand(false);
                else if(cue.Command=="notice")example.WelcomeExampleNotice("telegram");
                else if(cue.Command=="translate")example.WelcomeExampleTranslation();
                else if(cue.Command=="clipboard")example.WelcomeExampleSelect(2);
                else if(cue.Command=="read-off"){example.WelcomeExampleReadAlong(false);ReadAlongDemonstrated?.Invoke(false);}
                else if(cue.Command=="read-on"){example.WelcomeExampleReadAlong(true);ReadAlongDemonstrated?.Invoke(true);}
                else if(cue.Command=="move")demonstrationOffset=65;
                else if(cue.Command=="center")demonstrationOffset=0;
                else if(cue.Command=="widen")example.WelcomeExampleResize(540);
                else if(cue.Command=="narrow")example.WelcomeExampleResize(380);
                else if(cue.Command=="shelf-prepare")example.WelcomeExamplePrepareShelf();
                else if(cue.Command=="file-grab")carryingFile=true;
                else if(cue.Command=="shelf-open"){example.WelcomeExampleTemporaryTab(1,true);example.WelcomeExampleSelect(1);}
                else if(cue.Command=="file-drop"){carryingFile=false;example.WelcomeExampleDropFile();}
                else if(cue.Command?.StartsWith("tool-")==true)
                {
                    int colon=cue.Command.IndexOf(':');if(colon>0&&int.TryParse(cue.Command.AsSpan(colon+1),out int id)){bool enabled=cue.Command.StartsWith("tool-on:")||cue.Command.StartsWith("tool-restore:")&&configuredTools.Contains(id);demonstratedTools.Add(id);example.WelcomeExampleTemporaryTab(id,enabled);ToolDemonstrated?.Invoke(id,enabled);}
                }
                else Invoke(cue.Target,cue.Fraction);
            }
            phaseBefore=phase;
        }
        else {double duration=Math.Max(10,(feature=="shelf"?ShelfScript:Scripts[step])[^1].At+2);phaseBefore=now%duration;cycleBefore=(int)(now/duration);}
        InvalidateVisual();
    }
    private void Pulse(Point point){pulsePoint=point;pulse.Restart();}
    private string? Hit(Point point) => Controls.FirstOrDefault(x=>!Bounds(x,false).IsEmpty&&Bounds(x,false).Contains(point));
    private double Fraction(string name,Point point){var b=Bounds(name);return b.IsEmpty ? .5 : Math.Clamp((point.X-b.X)/b.Width,0,1);}
    private void Invoke(string name,double fraction)=>example?.WelcomeExampleInvoke(name,fraction);
    private void UpdateHover(){hovered=Hit(pointer);Cursor=hovered==null?Cursors.Arrow:Cursors.Hand;}
    protected override void OnRender(DrawingContext d)
    {
        base.OnRender(d); if(ActualWidth<1||ActualHeight<1)return;
        if(example==null||live==null){Text(d,"Загружаем пример из приложения…",new Point(28,90),14,Ink);return;}
        double w=Math.Max(1,example.WelcomeExampleVisual.ActualWidth),h=Math.Max(1,example.WelcomeExampleVisual.ActualHeight);
        var extent = example.WelcomeExampleExtent;
        scale=Math.Max(.2,Math.Min(1,Math.Min((ActualWidth-40)/extent.Width,(ActualHeight-100)/extent.Height)));
        viewport=new Rect((ActualWidth-w*scale)/2+demonstrationOffset,48,w*scale,h*scale);live.Viewbox=new Rect(0,0,w,h);
        if(step==4)
        {
            var sample=viewport;
            sample.Inflate(12,12);
            MaterialSamples.DrawSample(d,sample,viewport,example.ShowingGlass);
        }
        d.DrawRectangle(live,null,viewport);
        double phase=clock.Elapsed.TotalSeconds%Math.Max(10,(feature=="shelf"?ShelfScript:Scripts[step])[^1].At+2);
        if(feature=="shelf"||step==3&&phase>=5.2&&phase<10.8)DrawFile(d,carryingFile?new Point(pointer.X+14,pointer.Y+10):Bounds("file-source").TopLeft);
        double p=pulse.IsRunning?pulse.Elapsed.TotalSeconds/.42:1;if(PointerFrame==null&&pulse.IsRunning&&p<1&&Motion.Enabled){d.PushOpacity((1-p)*.7);d.DrawEllipse(null,new Pen(Accent,1.5),pulsePoint,5+28*Ease(p),5+28*Ease(p));d.Pop();}
        PointerFrame?.Invoke(pointer,drawnCursor,pulsePoint,p,visualDrag||pulse.IsRunning&&pulse.Elapsed.TotalSeconds<.15);
        if(PointerFrame==null&&drawnCursor&&Motion.Enabled)
        {
            d.PushTransform(new TranslateTransform(pointer.X,pointer.Y));double press=pulse.IsRunning?1-.12*(1-Ease(pulse.Elapsed.TotalSeconds/.2)):1;d.PushTransform(new ScaleTransform(press,press));
            d.DrawGeometry(Ink,new Pen(Brushes.Black,1.2),Arrow);d.Pop();d.Pop();
        }
        if(!customTrack&&step==1)Text(d,"Включите свою песню — она появится прямо здесь",new Point(28,ActualHeight-29),11,Accent);
    }
    private void DrawFile(DrawingContext d,Point at)
    {
        d.PushTransform(new TranslateTransform(at.X,at.Y));d.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(37,40,44)),new Pen(Muted,1),new Rect(0,0,112,54),5,5);
        var shape=Geometry.Parse("M 10,9 L 25,9 L 33,17 L 33,41 L 10,41 Z M 25,9 L 25,17 L 33,17");d.DrawGeometry(null,new Pen(Ink,1.4),shape);Text(d,"Пример.txt",new Point(42,18),11,Ink);d.Pop();
    }
    private void Text(DrawingContext d,string text,Point position,double size,Brush ink){var label=new FormattedText(text,CultureInfo.GetCultureInfo("ru-RU"),FlowDirection.LeftToRight,new Typeface(InterfaceFonts.Resolve(InterfaceFonts.Aminahs),FontStyles.Normal,FontWeights.Normal,FontStretches.Normal),size,ink,VisualTreeHelper.GetDpi(this).PixelsPerDip){MaxTextWidth=Math.Max(1,ActualWidth-56)};d.DrawText(label,position);}
    protected override AutomationPeer OnCreateAutomationPeer()=>new FrameworkElementAutomationPeer(this);
    public void Dispose(){if(disposed)return;disposed=true;Stop();if(owner!=null)owner.WelcomeMediaUpdated-=SourceChanged;if(live!=null)live.Visual=null;example?.Close();example=null;}
}
