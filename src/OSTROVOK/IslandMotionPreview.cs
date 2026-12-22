using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace OSTROVOK;

internal sealed class IslandMotionPreview : FrameworkElement,IDisposable
{
    private readonly MainWindow original;
    private MainWindow? example;
    private VisualBrush? live;
    private readonly DispatcherTimer returnTimer=new(){Interval=TimeSpan.FromMilliseconds(1600)};
    private bool rendering,opened;
    private double lastWidth,lastHeight;
    private TimeSpan lastFrame;
    internal int FrameCount{get;private set;}
    internal int PaintCount{get;private set;}
    internal bool UsesRealInterface=>example?.AppearancePreviewIsolated==true&&live?.Visual==example.Content;
    internal MainWindow? Example=>example;
    internal IslandMotionPreview(MainWindow original)
    {
        this.original=original;Height=216;ClipToBounds=true;
        System.Windows.Automation.AutomationProperties.SetName(this,"Предпросмотр текущего оформления острова");
        Loaded+=(_,_)=>Initialize();Unloaded+=(_,_)=>Dispose();
        MouseEnter+=(_,_)=>{returnTimer.Stop();if(!original.WelcomePresentation.ExpandOnClick)Expand(true);};
        MouseLeave+=(_,_)=>{if(!returnTimer.IsEnabled&&!original.WelcomePresentation.ExpandOnClick)Expand(false);};
        MouseLeftButtonUp+=(_,e)=>{returnTimer.Stop();Expand(!opened);e.Handled=true;};
        returnTimer.Tick+=(_,_)=>{returnTimer.Stop();if(!IsMouseOver)Expand(false);};
    }
    private void Initialize()
    {
        if(example!=null)return;
        example=new MainWindow(true){Owner=Window.GetWindow(this),Opacity=0,IsHitTestVisible=false,ShowActivated=false,ShowInTaskbar=false,Topmost=false};
        example.Show();example.RefreshAppearancePreview(original);
        live=new VisualBrush((Visual)example.Content){Stretch=Stretch.Fill,ViewboxUnits=BrushMappingMode.Absolute};
        CompositionTarget.Rendering+=Render;rendering=true;InvalidateVisual();
    }
    internal void Refresh(){if(IsLoaded&&IsVisible){Initialize();example?.RefreshAppearancePreview(original);InvalidateVisual();}}
    internal void Configure(string style,double corner,double tempo,double spring)=>Refresh();
    internal void Play(){Initialize();Expand(true);returnTimer.Stop();returnTimer.Start();}
    private void Expand(bool value){opened=value;example?.ExpandAppearancePreview(value);InvalidateVisual();}
    private void Render(object? sender,EventArgs e)
    {
        if(example==null||!IsVisible||Window.GetWindow(this)?.WindowState==WindowState.Minimized)return;
        for(DependencyObject? parent=VisualTreeHelper.GetParent(this);parent!=null;parent=VisualTreeHelper.GetParent(parent))
            if(parent is System.Windows.Controls.ScrollContentPresenter viewport&&!TransformToAncestor(viewport).TransformBounds(new Rect(RenderSize)).IntersectsWith(new Rect(viewport.RenderSize)))return;
        if(e is RenderingEventArgs frame){if(frame.RenderingTime-lastFrame<TimeSpan.FromSeconds(1d/120))return;lastFrame=frame.RenderingTime;}
        FrameCount++;example.AdvanceAppearancePreview(original);
        if(lastWidth!=example.Width||lastHeight!=example.Height)
        {lastWidth=example.Width;lastHeight=example.Height;Height=Math.Clamp(example.Height+40,216,580);}
        InvalidateVisual();
    }
    protected override void OnRender(DrawingContext drawing)
    {
        PaintCount++;

        if(example==null||live==null||ActualWidth<1)return;
        double width=example.Width,height=example.Height,scale=Math.Min(1,Math.Min((ActualWidth-24)/width,(ActualHeight-24)/height));
        live.Viewbox=new Rect(0,0,width,height);
        var bounds=new Rect((ActualWidth-width*scale)/2,(ActualHeight-height*scale)/2,width*scale,height*scale);
        MaterialSamples.DrawSample(drawing,new Rect(RenderSize),bounds,example.ShowingGlass);
        drawing.DrawRectangle(live,null,bounds);
    }
    public void Dispose()
    {
        returnTimer.Stop();if(rendering){CompositionTarget.Rendering-=Render;rendering=false;}
        live=null;var closing=example;example=null;closing?.Close();opened=false;lastWidth=lastHeight=0;lastFrame=default;
    }
}
