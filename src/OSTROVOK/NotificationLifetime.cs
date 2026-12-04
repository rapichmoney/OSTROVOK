using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DesktopIsland;

public partial class MainWindow
{
    private AnimationClock? noticeLifetimeClock;
    private AnimationClock? noticeLifetimeFadeClock;
    private long noticeLifetimeGeneration;
    private void UpdateNotificationQueue()
    {
        bool queued = telegramNoticeActive && telegramQueue.Count > 0;
        NoticeQueueCount.Text = queued ? "ещё " + telegramQueue.Count : "";
        CompactCardAction.VerticalAlignment = queued ? VerticalAlignment.Top : VerticalAlignment.Center;
        CompactCardAction.Margin = new Thickness(0);
    }
    private void StartNoticeLifetime(TimeSpan duration)
    {
        NoticeLifetimeScale.ApplyAnimationClock(ScaleTransform.ScaleXProperty, null);
        NoticeLifetimeScale.ScaleX = 1;
        noticeLifetimeClock = null;
        NoticeLifetime.BeginAnimation(OpacityProperty,null);NoticeLifetime.Opacity=1;
        noticeLifetimeFadeClock=null;
        NoticeLifetime.Visibility = Motion.Enabled && !expanded ? Visibility.Visible : Visibility.Collapsed;
        if (!Motion.Enabled) return;
        var animation=new DoubleAnimation(1,0,duration){FillBehavior=FillBehavior.HoldEnd};
        System.Windows.Media.Animation.Timeline.SetDesiredFrameRate(animation,120);
        noticeLifetimeClock = animation.CreateClock();
        NoticeLifetimeScale.ApplyAnimationClock(ScaleTransform.ScaleXProperty, noticeLifetimeClock);
        var fade=new DoubleAnimationUsingKeyFrames{Duration=duration,FillBehavior=FillBehavior.HoldEnd};
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1,KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(Math.Max(0,duration.TotalMilliseconds-300)))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0,KeyTime.FromTimeSpan(duration)));
        System.Windows.Media.Animation.Timeline.SetDesiredFrameRate(fade,120);
        noticeLifetimeFadeClock=fade.CreateClock();NoticeLifetime.ApplyAnimationClock(OpacityProperty,noticeLifetimeFadeClock);
    }
}
