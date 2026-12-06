using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace DesktopIsland;

internal static class PolishedMotion
{
    // Take the current rendered value when interrupting a transition.
    internal static void Color(SolidColorBrush brush, Color target, double duration = 280)
    {
        var from = brush.Color;
        brush.BeginAnimation(SolidColorBrush.ColorProperty, null); brush.Color = target;
        if (Motion.Enabled) brush.BeginAnimation(SolidColorBrush.ColorProperty,
            new ColorAnimation(from, target, TimeSpan.FromMilliseconds(duration)) { FillBehavior = FillBehavior.Stop });
    }

    internal static void Swap(FrameworkElement element, Action change, double duration = 280, double distance = 6)
    {
        if (snapshots.TryGetValue(element, out var previous)) previous.Dispose();
        if (!Motion.Enabled || !element.IsVisible || element.ActualWidth < 1 || element.ActualHeight < 1)
        { change(); return; }
        var layer = AdornerLayer.GetAdornerLayer(element);
        if (layer != null)
        {
            var dpi = VisualTreeHelper.GetDpi(element);
            var bitmap = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(element.ActualWidth * dpi.DpiScaleX)),
                Math.Max(1, (int)Math.Ceiling(element.ActualHeight * dpi.DpiScaleY)), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            bitmap.Render(element); bitmap.Freeze();
            var lease = new SnapshotLease(element, layer, bitmap); snapshots.Add(element, lease);
            Motion.Tween(lease.Snapshot, UIElement.OpacityProperty, 0, duration >= 300 ? 120 : Math.Min(180, duration), completed: lease.Dispose);
        }
        change(); Motion.Enter(element, distance, duration);
        if (duration >= 300) Motion.Tween(element, UIElement.OpacityProperty, 1, duration - 120, 120);
    }
    internal static void FillFromBottom(FrameworkElement element, Action change)
    {
        Swap(element, change, 300, 0);
        if (!Motion.Enabled || element.ActualWidth < 1 || element.ActualHeight < 1) return;
        var clip = new RectangleGeometry(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        element.Clip = clip;
        var reveal = new RectAnimation(new Rect(0, element.ActualHeight, element.ActualWidth, 0), clip.Rect, TimeSpan.FromMilliseconds(300))
        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop };
        reveal.Completed += (_, _) => { if (ReferenceEquals(element.Clip, clip)) element.Clip = null; };
        clip.BeginAnimation(RectangleGeometry.RectProperty, reveal);
    }
    internal static void SlideTrack(FrameworkElement element,Action change,int direction)
    {
        if(snapshots.TryGetValue(element,out var previous))previous.Dispose();
        var viewport=VisualTreeHelper.GetParent(element) as FrameworkElement??element;
        var layer=AdornerLayer.GetAdornerLayer(viewport);
        if(!Motion.Enabled||!element.IsVisible||layer==null||element.ActualWidth<1||element.ActualHeight<1){change();return;}
        var dpi=VisualTreeHelper.GetDpi(element);
        var bitmap=new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth*dpi.DpiScaleX),(int)Math.Ceiling(element.ActualHeight*dpi.DpiScaleY),dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
        bitmap.Render(element);bitmap.Freeze();
        var offset=element.TranslatePoint(new Point(),viewport);
        var lease=new SnapshotLease(element,layer,bitmap,viewport,offset);snapshots.Add(element,lease);
        double x=direction==0?0:direction*(element.ActualWidth+20),y=direction==0?-(element.ActualHeight+20):0;
        change();
        Motion.Tween(element,UIElement.OpacityProperty,1,120);
        var incoming=new TranslateTransform(-x,-y);element.RenderTransform=incoming;
        var easing=new SineEase{EasingMode=EasingMode.EaseInOut};
        Motion.Tween(lease.Snapshot.Shift,TranslateTransform.XProperty,x,660,easingOverride:easing);
        Motion.Tween(lease.Snapshot.Shift,TranslateTransform.YProperty,y,660,completed:lease.Dispose,easingOverride:easing);
        Motion.Tween(incoming,TranslateTransform.XProperty,0,660,easingOverride:easing);
        Motion.Tween(incoming,TranslateTransform.YProperty,0,660,easingOverride:easing);
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, SnapshotLease> snapshots = new();
    internal static void CancelSwap(FrameworkElement element)
    {
        if (snapshots.TryGetValue(element, out var previous)) previous.Dispose();
        Motion.ClearContentMotion(element);
    }
    internal static int SnapshotCount(FrameworkElement element) => snapshots.TryGetValue(element, out _) ? 1 : 0;
    internal static bool IsTrackSliding(FrameworkElement element)=>snapshots.TryGetValue(element,out var lease)&&lease.Sliding;
    internal static Point? TrackSlideOffset(FrameworkElement element)=>snapshots.TryGetValue(element,out var lease)&&lease.Sliding?new Point(lease.Snapshot.Shift.X,lease.Snapshot.Shift.Y):null;
    private sealed class SnapshotLease
    {
        private readonly FrameworkElement element;
        private readonly AdornerLayer layer;
        internal readonly Snapshot Snapshot;
        private bool disposed;
        internal bool Sliding{get;}
        internal SnapshotLease(FrameworkElement element, AdornerLayer layer, ImageSource bitmap,FrameworkElement? viewport=null,Point offset=default)
        {
            this.element = element; this.layer = layer;
            Sliding=viewport!=null;
            Snapshot = new Snapshot(viewport??element,bitmap,element.RenderSize,offset); layer.Add(Snapshot);
            element.Unloaded += Unload; element.IsVisibleChanged += Visibility;
        }
        private void Unload(object sender, RoutedEventArgs e) => Dispose();
        private void Visibility(object sender, DependencyPropertyChangedEventArgs e) { if (!element.IsVisible) Dispose(); }
        internal void Dispose()
        {
            if (disposed) return; disposed = true;
            Snapshot.BeginAnimation(UIElement.OpacityProperty, null); layer.Remove(Snapshot);
            element.Unloaded -= Unload; element.IsVisibleChanged -= Visibility;
            if (snapshots.TryGetValue(element, out var current) && ReferenceEquals(current, this)) snapshots.Remove(element);
        }
    }
    private sealed class Snapshot : Adorner
    {
        internal readonly TranslateTransform Shift=new();
        private readonly ImageSource bitmap;
        private readonly Size capturedSize;
        private readonly Point offset;
        internal Snapshot(UIElement element,ImageSource bitmap,Size size,Point offset) : base(element)
        {this.bitmap=bitmap;capturedSize=size;this.offset=offset;IsHitTestVisible=false;Shift.Changed+=(_,_)=>InvalidateVisual();}
        protected override void OnRender(DrawingContext drawing)
        {
            drawing.PushClip(new RectangleGeometry(new Rect(AdornedElement.RenderSize)));
            drawing.PushTransform(Shift);drawing.DrawImage(bitmap,new Rect(offset,capturedSize));drawing.Pop();drawing.Pop();
        }
    }

    internal static void Menu(ContextMenu menu) => PopupMotion.Attach(menu);
}
