using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace DesktopIsland;

public partial class MainWindow
{
    private readonly Dictionary<FrameworkElement,(bool Visible,double Height,int Revision)> expandedNotices=[];
    private void SetExpandedNoticeVisible(FrameworkElement notice,bool visible)
    {
        expandedNotices.TryGetValue(notice,out var previous);
        if(!visible&&!previous.Visible)return;
        double target=0;
        if(visible)
        {
            var padding=notice is Border border?border.Padding:new Thickness();
            double width=Math.Max(1,Body.ActualWidth-8-padding.Left-padding.Right-2);
            if(notice is Border frame){frame.Child?.Measure(new Size(width,double.PositiveInfinity));target=(frame.Child?.DesiredSize.Height??0)+padding.Top+padding.Bottom+2;}
            else if(notice is Panel panel){foreach(UIElement child in panel.Children)child.Measure(new Size(width,double.PositiveInfinity));target=Math.Max(56,panel.Children.OfType<UIElement>().Select(x=>x.DesiredSize.Height).DefaultIfEmpty(0).Max());}
            if(previous.Visible&&Math.Abs(previous.Height-target)<.5)return;
        }
        int revision=previous.Revision+1;expandedNotices[notice]=(visible,target,revision);
        bool wasVisible=notice.Visibility==Visibility.Visible;
        double from=wasVisible?notice.ActualHeight:0;
        var oldMargin=wasVisible?notice.Margin:new Thickness(4,0,4,0);
        notice.BeginAnimation(HeightProperty,null);notice.BeginAnimation(MarginProperty,null);
        notice.Visibility=Visibility.Visible;notice.ClipToBounds=true;
        notice.Height=from;notice.Margin=oldMargin;
        void Complete()
        {
            if(expandedNotices[notice].Revision!=revision)return;
            notice.BeginAnimation(HeightProperty,null);notice.BeginAnimation(MarginProperty,null);
            notice.Height=visible&&notice is Panel?target:double.NaN;notice.Margin=new Thickness(4,8,4,0);
            notice.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
            notice.BeginAnimation(OpacityProperty,null);notice.Opacity=1;
        }
        if(!Motion.Enabled||!expanded||!IsLoaded){Complete();return;}
        var ease=new CubicBezierEase(.22,1,.36,1);
        var height=new DoubleAnimation(from,target,TimeSpan.FromMilliseconds(420)){EasingFunction=ease,FillBehavior=FillBehavior.HoldEnd};
        height.Completed+=(_,_)=>Complete();
        notice.BeginAnimation(HeightProperty,height);
        notice.BeginAnimation(MarginProperty,new ThicknessAnimation(oldMargin,new Thickness(4,visible?8:0,4,0),TimeSpan.FromMilliseconds(420)){EasingFunction=ease});
        if(!wasVisible)Motion.Enter(notice,-6,320);
        else if(!visible)Motion.Tween(notice,OpacityProperty,0,240);
    }
}
