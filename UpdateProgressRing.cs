using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DesktopIsland;

public sealed class UpdateProgressRing : FrameworkElement
{
    private double target=-1;
    public static readonly DependencyProperty ProgressProperty=DependencyProperty.Register(nameof(Progress),typeof(double),typeof(UpdateProgressRing),new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
    public double Progress {get=>(double)GetValue(ProgressProperty);set=>SetValue(ProgressProperty,value);}
    internal void SetProgress(double value)
    {
        value=Math.Clamp(value,0,100);if(value==target)return;target=value;Motion.Tween(this,ProgressProperty,value,800,easingOverride:new CubicEase{EasingMode=EasingMode.EaseOut});
        System.Windows.Automation.AutomationProperties.SetName(this,"Скачивание обновления: "+value.ToString("0")+"%");
    }
    public UpdateProgressRing(){IsHitTestVisible=false;Unloaded+=(_,_)=>Settle();IsVisibleChanged+=(_,_)=>{if(!IsVisible)Settle();};}
    private void Settle(){double p=target>=0?target:Progress;BeginAnimation(ProgressProperty,null);Progress=p;}
    protected override void OnRender(DrawingContext d)
    {
        double radius=Math.Min(ActualWidth,ActualHeight)/2-2;if(radius<=0)return;
        var center=new Point(ActualWidth/2,ActualHeight/2);
        var ink=TryFindResource("Ink") as Brush??Brushes.White;var track=TryFindResource("Line") as Brush??Brushes.DimGray;
        d.DrawEllipse(null,new Pen(track,2.4),center,radius,radius);
        double fraction=Math.Clamp(Progress/100,0,1);if(fraction<=0)return;
        var pen=new Pen(ink,2.4){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
        if(fraction>=.999){d.DrawEllipse(null,pen,center,radius,radius);return;}
        double angle=fraction*2*Math.PI-Math.PI/2;
        var arc=new StreamGeometry();using(var c=arc.Open()){c.BeginFigure(new Point(center.X,center.Y-radius),false,false);c.ArcTo(new Point(center.X+Math.Cos(angle)*radius,center.Y+Math.Sin(angle)*radius),new Size(radius,radius),0,fraction>.5,SweepDirection.Clockwise,true,false);}d.DrawGeometry(null,pen,arc);
    }
}
