using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace DesktopIsland;

public partial class MainWindow
{
    private readonly Dictionary<Border,(bool Visible,double Height,int Revision)> expandedNotices=[];
    private void SetExpandedNoticeVisible(Border notice,bool visible)
    {
        expandedNotices.TryGetValue(notice,out var previous);
        if(!visible&&!previous.Visible)return;
        double target=0;
        if(visible)
        {
            double width=Math.Max(1,Body.ActualWidth-8-notice.Padding.Left-notice.Padding.Right-2);
            notice.Child?.Measure(new Size(width,double.PositiveInfinity));
            target=(notice.Child?.DesiredSize.Height??0)+notice.Padding.Top+notice.Padding.Bottom+2;
            if(previous.Visible&&Math.Abs(previous.Height-target)<.5)return;
        }
        int revision=previous.Revision+1;expandedNotices[notice]=(visible,target,revision);
        bool wasVisible=notice.Visibility==Visibility.Visible;
        double from=wasVisible?notice.ActualHeight:0;
        var oldMargin=wasVisible?notice.Margin:new Thickness(4,0,4,0);
        notice.BeginAnimation(HeightProperty,null);notice.BeginAnimation(MarginProperty,null);
        notice.Visibility=Visibility.Visible;notice.ClipToBounds=true;
        notice.Height=target;notice.Margin=new Thickness(4,visible?8:0,4,0);
        void Complete()
        {
            if(expandedNotices[notice].Revision!=revision)return;
            notice.BeginAnimation(HeightProperty,null);notice.BeginAnimation(MarginProperty,null);
            notice.Height=double.NaN;notice.Margin=new Thickness(4,8,4,0);
            notice.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
            notice.BeginAnimation(OpacityProperty,null);notice.Opacity=1;
        }
        if(!Motion.Enabled||!expanded||!IsLoaded){Complete();return;}
        var ease=new CubicBezierEase(.22,1,.36,1);
        var height=new DoubleAnimation(from,target,TimeSpan.FromMilliseconds(420)){EasingFunction=ease,FillBehavior=FillBehavior.HoldEnd};
        height.Completed+=(_,_)=>Complete();
        notice.BeginAnimation(HeightProperty,height);
        notice.BeginAnimation(MarginProperty,new ThicknessAnimation(oldMargin,notice.Margin,TimeSpan.FromMilliseconds(420)){EasingFunction=ease});
        if(!wasVisible)Motion.Enter(notice,-6,320);
        else if(!visible)Motion.Tween(notice,OpacityProperty,0,240);
    }
}
