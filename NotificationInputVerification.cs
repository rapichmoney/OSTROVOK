using System.Text.Json;
using System.Windows.Media;

namespace DesktopIsland;

public partial class MainWindow
{
    private async Task VerifyNotificationInputAsync(string output)
    {
        Directory.CreateDirectory(output);
        var checks=new List<object>();int failures=0;
        void Check(string name,bool pass,string? detail=null){checks.Add(new{name,pass,detail});if(!pass)failures++;}
        try
        {
            timer.Stop();lyricTimer.Stop();leaveTimer.Stop();Motion.VerificationOverride=true;
            settings.TelegramNotificationsEnabled=true;settings.NotificationSources=["telegram"];settings.ExpandOnClick=true;
            settings.HoldNoticesOnHover=false;settings.Pinned=true;Pin.IsChecked=true;SetExpanded(false);await AwaitShellAsync();
            ReceiveTelegramNotification(new Services.TelegramMessage(999,"Проверка нажатий","Тестовое уведомление. Проверяется настоящий ввод мыши.",DateTimeOffset.UtcNow));
            telegramNoticeTimer.Stop();telegramNoticeTimer.Interval=TimeSpan.FromSeconds(20);telegramNoticeTimer.Start();StartNoticeLifetime(TimeSpan.FromSeconds(20));
            await AwaitShellAsync();UpdateLayout();
            var point=CompactCardTitle.PointToScreen(new Point(50,CompactCardTitle.ActualHeight/2));
            var clock=noticeLifetimeClock;int before=notificationOpenRequests;
            var watch=System.Diagnostics.Stopwatch.StartNew();var frames=new List<double>();
            bool opened=false,dragged=false,paused=false;
            EventHandler sample=(_,_)=>{frames.Add(watch.Elapsed.TotalMilliseconds);opened|=expanded;dragged|=nativeMove;paused|=noticeLifetimeClock?.IsPaused==true;};
            CompositionTarget.Rendering+=sample;
            File.WriteAllText(Path.Combine(output,"ready.json"),JsonSerializer.Serialize(new{pid=Environment.ProcessId,x=point.X,y=point.Y}));
            await Task.Delay(6500);CompositionTarget.Rendering-=sample;
            var gaps=frames.Zip(frames.Skip(1)).Select(x=>x.Second-x.First).ToArray();
            Check("physical notification clicks reach the source action",notificationOpenRequests>before,$"requests={notificationOpenRequests-before}");
            Check("physical notification clicks never open playback or start a drag",!opened&&!dragged&&!expanded&&!nativeMove);
            Check("physical notification clicks do not pause or replace the countdown",!paused&&ReferenceEquals(clock,noticeLifetimeClock));
            Check("main window exposes native and class brand icons",WindowBrand.NativeIconsPresent(this)&&WindowBrand.NativeClassIconsPresent(this));
            Check("notification remains responsive throughout repeated clicks",frames.Count>100,$"frames={frames.Count}; maxGapMs={(gaps.Length>0?gaps.Max():0):0.0}");
        }
        catch(Exception ex){Check("notification input verification completes",false,ex.ToString());}
        File.WriteAllText(Path.Combine(output,"input-report.json"),JsonSerializer.Serialize(new{failures,checks},new JsonSerializerOptions{WriteIndented=true}));
        Application.Current.Shutdown(failures==0?0:1);
    }
}
