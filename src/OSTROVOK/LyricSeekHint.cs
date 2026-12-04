using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace DesktopIsland;

// One stable popup for the lyric viewport; pointer pixels never restart it.
internal sealed class LyricSeekHint : IDisposable
{
    private readonly ScrollViewer owner;
    private readonly Func<TextBlock,string?> content;
    private readonly DispatcherTimer delay=new(DispatcherPriority.Input);
    private readonly ToolTip tip=new(){Placement=PlacementMode.Bottom,StaysOpen=true,IsHitTestVisible=false,Focusable=false,VerticalOffset=3};
    private TextBlock? pending,shown;
    internal int Opens{get;private set;}
    internal int Updates{get;private set;}
    internal bool IsOpen=>tip.IsOpen;
    internal object? Content=>tip.Content;
    internal LyricSeekHint(ScrollViewer owner,Func<TextBlock,string?> content)
    {
        this.owner=owner;this.content=content;
        PopupMotion.SetEnabled(tip,false);
        tip.Opened+=(_,_)=>{if(PresentationSource.FromVisual(tip) is System.Windows.Interop.HwndSource source)PopupMotion.MakeClickThrough(source.Handle);};
        delay.Tick+=Apply;
        owner.PreviewMouseMove+=Move;
        owner.MouseLeave+=Leave;
        owner.ScrollChanged+=Scroll;
        owner.Unloaded+=Unload;
    }
    private void Move(object sender,MouseEventArgs e)=>Hover(Find(e.OriginalSource as DependencyObject));
    private void Scroll(object sender,ScrollChangedEventArgs e)
    {
        if(owner.IsMouseOver&&(tip.IsOpen||delay.IsEnabled))Hover(Find(owner.InputHitTest(Mouse.GetPosition(owner)) as DependencyObject));
    }
    private static TextBlock? Find(DependencyObject? element)
    {
        while(element!=null)
        {
            if(element is Grid{Tag:TextBlock view})return view;
            element=element is Visual or System.Windows.Media.Media3D.Visual3D?VisualTreeHelper.GetParent(element):LogicalTreeHelper.GetParent(element);
        }
        return null;
    }
    internal void Hover(TextBlock? view)
    {
        if(ReferenceEquals(pending,view))return;
        pending=view;delay.Stop();
        delay.Interval=TimeSpan.FromMilliseconds(tip.IsOpen?100:350);
        delay.Start();
    }
    private void Apply(object? sender,EventArgs e)
    {
        delay.Stop();
        if(pending==null||!pending.IsVisible||content(pending) is not string text){Clear();return;}
        if(!ReferenceEquals(shown,pending)||!Equals(tip.Content,text))
        {
            tip.Content=text;tip.PlacementTarget=pending;
            PopupMotion.Bind(tip,pending);shown=pending;Updates++;
        }
        if(!tip.IsOpen){Opens++;tip.IsOpen=true;}
    }
    private void Leave(object sender,MouseEventArgs e)=>Clear();
    private void Unload(object sender,RoutedEventArgs e)=>Clear();
    internal void Clear(){delay.Stop();pending=shown=null;tip.IsOpen=false;}
    public void Dispose()
    {
        Clear();delay.Tick-=Apply;owner.PreviewMouseMove-=Move;owner.MouseLeave-=Leave;owner.ScrollChanged-=Scroll;owner.Unloaded-=Unload;
    }
}
