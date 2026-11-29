using System.Windows.Media.Animation;

namespace DesktopIsland;

internal sealed class CubicBezierEase(double x1,double y1,double x2,double y2):IEasingFunction
{
    private static double Curve(double t,double a,double b)=>3*(1-t)*(1-t)*t*a+3*(1-t)*t*t*b+t*t*t;
    public double Ease(double time)
    {
        time=Math.Clamp(time,0,1);double lo=0,hi=1;
        for(int i=0;i<18;i++){double mid=(lo+hi)/2;if(Curve(mid,x1,x2)<time)lo=mid;else hi=mid;}
        return Curve((lo+hi)/2,y1,y2);
    }
}
