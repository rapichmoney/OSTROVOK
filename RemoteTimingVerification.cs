using System.Text.Json;
using DesktopIsland.Services;

namespace DesktopIsland;
public partial class MainWindow
{
    private async Task VerifyRemoteTimingAsync(string output)
    {
        var checks=new List<object>();int failures=0;
        void Check(string name,bool pass,string? detail=null){checks.Add(new{name,pass,detail});if(!pass)failures++;}
        try
        {
            timer.Stop();lyricTimer.Stop();leaveTimer.Stop();Motion.VerificationOverride=true;
            string path=Environment.GetCommandLineArgs().SkipWhile(x=>x!="--timing-result").Skip(1).First();
            using var document=JsonDocument.Parse(File.ReadAllText(path));
            var root=document.RootElement;var source=root.GetProperty("result");var track=source.GetProperty("track");
            string id=track.GetProperty("id").GetString()!;double duration=track.GetProperty("duration").GetDouble();
            var timed=WordTimingClient.ParseResult(source,id,duration)!;
            Check("real VDS result validates the requested recording and words",timed.Synced&&timed.Lines.Length>0);
            settings.ReadAlong=true;settings.Pinned=true;Pin.IsChecked=true;settings.PlayerHeight=620;
            media.UpdateNativePlayback(new(0,.5,id,false,false,true,true,track.GetProperty("title").GetString()!,track.GetProperty("artist").GetString()!,duration,false));
            UpdateMedia();
            var baseline=timed with{Status="Метки строк",Lines=timed.Lines.Select(x=>x with{Words=null}).ToArray()};
            string? previous=Environment.GetCommandLineArgs().SkipWhile(x=>x!="--timing-previous").Skip(1).FirstOrDefault();
            if(previous!=null)
            {
                using var old=JsonDocument.Parse(File.ReadAllText(previous));
                baseline=WordTimingClient.ParseResult(old.RootElement.GetProperty("result"),id,duration)!;
            }
            ShowLyrics(baseline,baseline.Status);SetExpanded(true);await AwaitShellAsync();
            double position=baseline.Lines[0].Seconds+.1;UpdateLyricPosition(position);
            var oldViews=lyricViews.ToArray();var oldFills=lyricFills.ToArray();double oldWidth=Width,oldHeight=Height;
            var pending=new PendingWordTimings();
            Check("real server data is staged while the current line remains visible",pending.Stage("real-track",baseline,timed,position)&&pending.Take("real-track",baseline,position)==null&&ReferenceEquals(lyricsResult,baseline));
            var boundary=timed.Lines.First(line=>line.Seconds>position+.05).Seconds;
            var ready=pending.Take("real-track",baseline,boundary);CommitRemoteWordTimings(ready!);
            if(previous==null)Check("real server data commits without replacing visible controls",oldViews.SequenceEqual(lyricViews)&&oldFills.SequenceEqual(lyricFills)&&Width==oldWidth&&Height==oldHeight);
            else Check("repaired cache reconciles actual rows without changing island size",lyricViews.Count==timed.Lines.Length&&lyricViews.Select(view=>view.Text).SequenceEqual(timed.Lines.Select(line=>line.Text))&&oldViews.Intersect(lyricViews).Any()&&Width==oldWidth&&Height==oldHeight);
            UpdateLyricPosition(boundary+.1);await Task.Delay(180);UpdateLayout();
            Check("next line renders measured words from the VDS",currentLyricIndex==1&&lyricFills[1].TimingFrame?.FromSource==true);
            Capture(Path.Combine(output,"remote-timing-expanded.png"));
            SetExpanded(false);await AwaitShellAsync();UpdateLyricPosition(boundary+.1);RefreshIdleContent();UpdateCompactLyricProgress(boundary+.1,1);await Task.Delay(250);UpdateLayout();
            Check("compact Read Along receives the same measured word frame",compactReadAlong?.TimingFrame?.FromSource==true);
            Capture(Path.Combine(output,"remote-timing-compact.png"));
        }
        catch(Exception error){Check("live timing verification completes",false,error.ToString());}
        File.WriteAllText(Path.Combine(output,"remote-timing-report.json"),JsonSerializer.Serialize(new{failures,checks},new JsonSerializerOptions{WriteIndented=true}));
        Application.Current.Shutdown(failures==0?0:1);
    }
}
