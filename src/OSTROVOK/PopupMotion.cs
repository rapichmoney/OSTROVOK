using System.Runtime.CompilerServices;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DesktopIsland;

internal static class PopupMotion
{
    internal static readonly string[] ColorKeys=["PopupSurface","PopupBorder","ControlSurface","SelectionSurface","HoverSurface","InputSurface","Line","Accent","Ink","Secondary","Muted"];
    public static readonly DependencyProperty EnabledProperty=DependencyProperty.RegisterAttached("Enabled",typeof(bool),typeof(PopupMotion),new PropertyMetadata(false,Enable));
    public static bool GetEnabled(DependencyObject target)=>(bool)target.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject target,bool value)=>target.SetValue(EnabledProperty,value);
    private static readonly ConditionalWeakTable<FrameworkElement,State> states=new();
    private sealed class State{internal FrameworkElement? Surface;internal Point Position;internal DpiScale Dpi=new(1,1);internal bool Positioned;internal Window? Exit;}
    private static void Enable(DependencyObject target,DependencyPropertyChangedEventArgs e)
    {if(e.NewValue is true&&target is FrameworkElement element)Attach(element);}
    internal static void Bind(FrameworkElement popup,FrameworkElement anchor)
    {
        foreach(string key in ColorKeys)if(anchor.TryFindResource(key) is object value)popup.Resources[key]=value;
        popup.SetValue(TextElement.FontFamilyProperty,anchor.GetValue(TextElement.FontFamilyProperty));
    }
    internal static void Attach(FrameworkElement element)
    {
        if(states.TryGetValue(element,out _))return;
        var state=new State();states.Add(element,state);
        if(element is ContextMenu menu)
        {
            menu.Opened+=(_,_)=>{if(menu.PlacementTarget is FrameworkElement target)Bind(menu,target);menu.ApplyTemplate();Open(state,menu.Template.FindName("PopupSurface",menu) as FrameworkElement);};
            menu.Closed+=(_,_)=>Close(state);
        }
        else if(element is ComboBox combo)
        {
            combo.DropDownOpened+=(_,_)=>{combo.ApplyTemplate();var surface=combo.Template.FindName("DropDownSurface",combo) as FrameworkElement;if(surface!=null)Bind(surface,combo);Open(state,surface);};
            combo.DropDownClosed+=(_,_)=>Close(state);
        }
        else if(element is ToolTip tip)
        {
            tip.Opened+=(_,_)=>{if(tip.PlacementTarget is FrameworkElement target)Bind(tip,target);tip.ApplyTemplate();Open(state,tip.Template.FindName("PopupSurface",tip) as FrameworkElement);};
            tip.Closed+=(_,_)=>Close(state);
        }
        else if(element is MenuItem item)
        {
            item.SubmenuOpened+=(_,e)=>{if(!ReferenceEquals(e.Source,item))return;item.ApplyTemplate();var surface=item.Template.FindName("SubmenuSurface",item) as FrameworkElement;if(surface!=null)Bind(surface,item);Open(state,surface);};
            item.SubmenuClosed+=(_,e)=>{if(ReferenceEquals(e.Source,item))Close(state);};
        }
        if(element is ComboBox)element.Unloaded+=(_,_)=>{state.Exit?.Close();state.Exit=null;};
    }
    private static void Open(State state,FrameworkElement? surface)
    {
        state.Exit?.Close();state.Exit=null;state.Surface=surface;state.Positioned=false;
        if(surface==null)return;
        Motion.ClearContentMotion(surface);surface.RenderTransformOrigin=new Point(.5,0);
        var shift=new TranslateTransform(0,Motion.Enabled?4:0);surface.RenderTransform=shift;surface.Opacity=Motion.Enabled?0:1;
        surface.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(()=>
        {
            if(!surface.IsVisible||!ReferenceEquals(state.Surface,surface))return;
            state.Position=surface.PointToScreen(new Point(0,-shift.Y));state.Dpi=VisualTreeHelper.GetDpi(surface);state.Positioned=true;
        }));
        Motion.Tween(surface,UIElement.OpacityProperty,1,160);
        Motion.Tween(shift,TranslateTransform.YProperty,0,180,easingOverride:new System.Windows.Media.Animation.CubicEase{EasingMode=System.Windows.Media.Animation.EasingMode.EaseOut});
    }
    private static void Close(State state)
    {
        var surface=state.Surface;state.Surface=null;
        if(surface==null)return;
        try
        {
            if(!Motion.Enabled||!state.Positioned||surface.Opacity<.05||surface.ActualWidth<1||surface.ActualHeight<1)return;
            double opacity=surface.Opacity;var transform=surface.RenderTransform;double shift=(transform as TranslateTransform)?.Y??0;
            Motion.ClearContentMotion(surface);surface.RenderTransform=Transform.Identity;surface.Opacity=1;
            var dpi=state.Dpi;var bitmap=new RenderTargetBitmap((int)Math.Ceiling(surface.ActualWidth*dpi.DpiScaleX),(int)Math.Ceiling(surface.ActualHeight*dpi.DpiScaleY),dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
            bitmap.Render(surface);bitmap.Freeze();
            var ghost=new Window{Width=surface.ActualWidth,Height=surface.ActualHeight,Left=state.Position.X/dpi.DpiScaleX,Top=(state.Position.Y+shift*dpi.DpiScaleY)/dpi.DpiScaleY,
                WindowStyle=WindowStyle.None,AllowsTransparency=true,Background=Brushes.Transparent,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,ShowActivated=false,Focusable=false,IsHitTestVisible=false,Topmost=true,Opacity=opacity,Content=new Image{Source=bitmap}};
            ghost.SourceInitialized+=(_,_)=>{var handle=new WindowInteropHelper(ghost).Handle;Services.WindowInterop.HideFromAltTab(handle);MakeClickThrough(handle);};
            state.Exit=ghost;ghost.Show();Motion.Tween(ghost,UIElement.OpacityProperty,0,130,completed:()=>{ghost.Close();if(ReferenceEquals(state.Exit,ghost))state.Exit=null;});
        }
        catch(InvalidOperationException){}
        finally{Motion.ClearContentMotion(surface);}
    }
    internal static void MakeClickThrough(IntPtr handle)=>SetWindowLong(handle,-20,GetWindowLong(handle,-20)|0x08000020);
    [System.Runtime.InteropServices.DllImport("user32.dll",EntryPoint="GetWindowLongW")]private static extern int GetWindowLong(IntPtr handle,int index);
    [System.Runtime.InteropServices.DllImport("user32.dll",EntryPoint="SetWindowLongW")]private static extern int SetWindowLong(IntPtr handle,int index,int value);
}
