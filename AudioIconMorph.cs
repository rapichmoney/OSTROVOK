using System.Windows.Media;
using System.Windows.Media.Animation;
using Path=System.Windows.Shapes.Path;

namespace DesktopIsland;

internal static class AudioIconMorph
{
    private static readonly DependencyProperty MutedProgressProperty=DependencyProperty.RegisterAttached("MutedProgress",typeof(double),typeof(AudioIconMorph),new PropertyMetadata(0d,Changed));
    private static readonly DependencyProperty InitializedProperty=DependencyProperty.RegisterAttached("Initialized",typeof(bool),typeof(AudioIconMorph),new PropertyMetadata(false));
    internal static void Set(Path icon,bool muted)
    {
        double value=muted?1:0;
        if(!(bool)icon.GetValue(InitializedProperty)){icon.SetValue(InitializedProperty,true);icon.Unloaded+=(_,_)=>{var p=icon.GetValue(MutedProgressProperty);icon.BeginAnimation(MutedProgressProperty,null);icon.SetValue(MutedProgressProperty,p);};icon.SetValue(MutedProgressProperty,value);Draw(icon,value);}
        else if(Math.Abs((double)icon.GetValue(MutedProgressProperty)-value)>.001)Motion.Tween(icon,MutedProgressProperty,value,280,easingOverride:new CubicEase{EasingMode=EasingMode.EaseInOut});
    }
    private static void Changed(DependencyObject sender,DependencyPropertyChangedEventArgs args){if(sender is Path path)Draw(path,(double)args.NewValue);}
    private static Point Mix(Point a,Point b,double t)=>new(a.X+(b.X-a.X)*t,a.Y+(b.Y-a.Y)*t);
    private static void Draw(Path icon,double t)
    {
        t=Math.Clamp(t,0,1);var result=new StreamGeometry();
        using(var c=result.Open())
        {
            c.BeginFigure(new Point(2,8),false,true);foreach(var point in new[]{new Point(7,8),new Point(13,3),new Point(13,21),new Point(7,16),new Point(2,16)})c.LineTo(point,true,false);
            c.BeginFigure(Mix(new(17,7),new(17,8),t),false,false);c.BezierTo(Mix(new(21,10),new(19,10.667),t),Mix(new(21,14),new(21,13.333),t),Mix(new(17,17),new(23,16),t),true,false);
            c.BeginFigure(Mix(new(19,12),new(23,8),t),false,false);c.LineTo(Mix(new(19,12),new(17,16),t),true,false);
        }
        result.Freeze();icon.Data=result;
    }
}
