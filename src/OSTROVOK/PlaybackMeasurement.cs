using System.Diagnostics;
using System.Text.Json;
using System.Windows.Media;
using OSTROVOK.Services;

namespace OSTROVOK;

public partial class MainWindow
{
    // Remote verification only. Replay identical fixture positions without capturing desktop audio.
    private async Task MeasurePlaybackWorkAsync(string output,YandexLyricsBridge.PlaybackState track)
    {
        if(!IsolatedMode)return;
        Directory.CreateDirectory(output);
        var results=new List<object>();
        using var process=Process.GetCurrentProcess();
        settings.ReadAlong=true;
        settings.LyricsOnCompact=true;
        settings.MiniMode=false;
        async Task Sample(string mode,bool continuous)
        {
            bool paused=mode=="pause";
            bool hidden=mode=="hidden";
            bool compact=mode=="compact";
            media.UpdateNativePlayback(track with { Playing=!paused });
            UpdateMedia();
            SetExpanded(!compact);
            await AwaitShellAsync();
            Opacity=hidden?0:1;
            await Task.Delay(300);
            media.UpdateNativePlayback(track with { Playing=!paused });
            media.UpdateExternalPosition(track.Position,true,!paused);
            UpdateLyricPosition(track.Position);
            var work=PlaybackWork(!hidden,!paused,compact,!compact,true,true);
            int frames=0,ticks=0;
            long renderBytes=0,renderTicks=0;
            process.Refresh();
            void Frame(object? s,EventArgs e)
            {
                long before=GC.GetAllocatedBytesForCurrentThread(),start=Stopwatch.GetTimestamp();
                RenderCompactLyrics(s,e);
                renderTicks+=Stopwatch.GetTimestamp()-start;
                renderBytes+=GC.GetAllocatedBytesForCurrentThread()-before;
                frames++;
            }
            void Tick(object? s,EventArgs e){ticks++;UpdateLyricPosition(media.Position);}
            var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
            timer.Tick+=Tick;
            if(continuous || work.Frames)CompositionTarget.Rendering+=Frame;
            if(continuous || work.Timer)timer.Start();
            var cpu=process.TotalProcessorTime;
            long bytes=GC.GetTotalAllocatedBytes();
            var watch=Stopwatch.StartNew();
            try{await Task.Delay(1800);}
            finally{timer.Stop();CompositionTarget.Rendering-=Frame;}
            watch.Stop();
            process.Refresh();
            results.Add(new{mode,continuous,frames,ticks,elapsedMs=watch.Elapsed.TotalMilliseconds,
                cpuMs=(process.TotalProcessorTime-cpu).TotalMilliseconds,allocatedBytes=GC.GetTotalAllocatedBytes()-bytes,
                renderBytes,renderMs=renderTicks*1000d/Stopwatch.Frequency,
                workingSet=process.WorkingSet64});
            Opacity=1;
        }
        foreach(string mode in new[]{"compact","expanded","pause","hidden"})
        {
            if(mode is "pause" or "hidden")await Sample(mode,true);
            await Sample(mode,false);
        }
        File.WriteAllText(Path.Combine(output,"playback-work.json"),JsonSerializer.Serialize(results));
    }
}
