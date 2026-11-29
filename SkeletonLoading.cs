using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DesktopIsland;

internal static class SkeletonLoading
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement,LoadingAdorner> active=new();
    internal static void Set(FrameworkElement element,bool loading,string shape)
    {
        if(active.TryGetValue(element,out var old)){if(loading)return;old.Dispose();return;}
        if(!loading||!element.IsVisible||element.ActualWidth<1)return;
        var layer=AdornerLayer.GetAdornerLayer(element);if(layer==null)return;
        var adorner=new LoadingAdorner(element,layer,shape);active.Add(element,adorner);layer.Add(adorner);adorner.Start();
    }
    internal static bool IsActive(FrameworkElement element)=>active.TryGetValue(element,out _);
    private sealed class LoadingAdorner:Adorner,IDisposable
    {
        private readonly FrameworkElement target;private readonly AdornerLayer layer;private readonly string shape;private bool disposed;
        internal LoadingAdorner(FrameworkElement target,AdornerLayer layer,string shape):base(target){this.target=target;this.layer=layer;this.shape=shape;IsHitTestVisible=false;target.Unloaded+=Unload;target.IsVisibleChanged+=Visible;}
        internal void Start()
        {
            Opacity=.55;if(!Motion.Enabled)return;
            BeginAnimation(OpacityProperty,new DoubleAnimation(.4,.8,TimeSpan.FromMilliseconds(600)){AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever,EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut}});
        }
        protected override void OnRender(DrawingContext d)
        {
            double w=target.ActualWidth,h=target.ActualHeight;var brush=target.TryFindResource("Line") as Brush??Brushes.DimGray;
            d.PushClip(new RectangleGeometry(new Rect(0,0,w,h)));
            if(shape=="art")d.DrawRoundedRectangle(brush,null,new Rect(0,0,w,h),6,6);
            else if(shape=="lyrics")for(int i=0;i<Math.Min(5,(int)(h/34));i++)d.DrawRoundedRectangle(brush,null,new Rect(0,8+i*34,w*(i%2==0?.82:.62),12),4,4);
            else d.DrawRoundedRectangle(brush,null,new Rect(0,Math.Max(0,(h-12)/2),w*(shape=="artist"?.55:.82),Math.Min(12,h)),4,4);
            d.Pop();
        }
        private void Unload(object sender,RoutedEventArgs e)=>Dispose();
        private void Visible(object sender,DependencyPropertyChangedEventArgs e){if(!target.IsVisible)Dispose();}
        public void Dispose(){if(disposed)return;disposed=true;BeginAnimation(OpacityProperty,null);layer.Remove(this);target.Unloaded-=Unload;target.IsVisibleChanged-=Visible;active.Remove(target);}
    }
}
