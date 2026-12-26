using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using OSTROVOK.Services;

namespace OSTROVOK;

public partial class MainWindow
{
    private readonly EndpointVolumeMonitor endpointVolumeMonitor = new();
    private double? volumeNotice;
    private bool volumeNoticeMuted;

    private void FollowVolumeEndpoint()
    {
        if (IsolatedMode || closing) return;
        endpointVolumeMonitor.FollowDefault(data => Dispatcher.BeginInvoke(DispatcherPriority.Background,
            new Action(() => ShowVolumeNotice(data.MasterVolume, data.Muted))));
    }

    private void ShowVolumeNotice(double level, bool muted)
    {
        if (closing || !PlaybackSurfaceVisible || clipMode || draggingWindow ||
            openIslandMenus.Count != 0 || UpdateNoticeActive || telegramNoticeActive || clipboardNoticeActive ||
            (deviceNoticeActive && volumeNotice == null)) return;

        volumeNotice = Math.Clamp(level, 0, 1);
        volumeNoticeMuted = muted;
        deviceNoticeVpn = false;
        playerBanner = "";
        deviceNoticeActive = true;
        deviceNoticeTimer.Stop();
        deviceNoticeTimer.Interval = TimeSpan.FromSeconds(2);
        deviceNoticeTimer.Start();
        UpdateClipboardNoticeVisibility();
        if (DeviceNoticeVisible && !expanded)
        {
            NoticeLifetime.Visibility = Visibility.Visible;
            NoticeLifetime.Opacity = 1;
            double fill = muted ? 0 : volumeNotice.Value;
            if (Motion.Enabled) Motion.Tween(NoticeLifetimeScale, ScaleTransform.ScaleXProperty, fill, 140);
            else NoticeLifetimeScale.ScaleX = fill;
        }
    }

    private void RenderVolumeNotice()
    {
        CompactCardTitle.Text = "Громкость";
        CompactCardText.Text = volumeNoticeMuted ? $"Без звука · {volumeNotice * 100:0}%" : $"{volumeNotice * 100:0}%";
        CompactCardIcon.Data = Geometry.Parse(volumeNoticeMuted
            ? "M 3,9 L 8,9 L 13,5 L 13,19 L 8,15 L 3,15 Z M 17,9 L 22,15 M 22,9 L 17,15"
            : "M 3,9 L 8,9 L 13,5 L 13,19 L 8,15 L 3,15 Z M 16,8 Q 20,12 16,16 M 19,5 Q 25,12 19,19");
    }
}
