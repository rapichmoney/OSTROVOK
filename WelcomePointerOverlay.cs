using System.Windows.Media;

namespace DesktopIsland;

internal sealed class WelcomePointerOverlay : FrameworkElement
{
    private Point pointer, pulsePoint;
    private bool visible, pressed;
    private double progress = 1;
    private Rect clip;
    private static readonly Geometry Arrow = Geometry.Parse("M 0,0 L 0,21 L 5.5,16.5 L 10,26 L 14,24 L 9.5,14.5 L 18,14 Z");
    internal WelcomePointerOverlay() { IsHitTestVisible = false; ClipToBounds = true; }
    internal void Update(Point location, bool show, Point click, double pulse, bool down,Rect allowedArea)
    { pointer=location;visible=show;pulsePoint=click;progress=pulse;pressed=down;clip=allowedArea;InvalidateVisual(); }
    protected override void OnRender(DrawingContext d)
    {
        if(clip.IsEmpty||clip.Width<=0||clip.Height<=0)return;
        d.PushClip(new RectangleGeometry(clip));
        if(progress>=0&&progress<1&&Motion.Enabled){d.PushOpacity((1-progress)*.65);d.DrawEllipse(null,new Pen(Brushes.White,1.3),pulsePoint,5+28*progress,5+28*progress);d.Pop();}
        if(!visible||!Motion.Enabled){d.Pop();return;}
        d.PushTransform(new TranslateTransform(pointer.X,pointer.Y));double size=pressed?.9:1;d.PushTransform(new ScaleTransform(size,size));
        d.DrawGeometry(Brushes.White,new Pen(Brushes.Black,1.2),Arrow);d.Pop();d.Pop();d.Pop();
    }
}
