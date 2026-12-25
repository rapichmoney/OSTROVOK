using OSTROVOK.Services;

namespace OSTROVOK;
internal static class YouTubeWindowProbeTests
{
    internal static async Task RunAsync(Action<string,bool,string> check)
    {
        check("music browser title and exact origin",YouTubeWindowProbe.MusicTitle("folk — слушать онлайн")=="folk" && YouTubeWindowProbe.MusicHost("music.yandex.ru/track/1")!=null && YouTubeWindowProbe.MusicHost("https://music.yandex.ru.example.org")==null,"");
        using var sample=new MediaService(true);
        sample.UpdateNativePlayback(new YandexLyricsBridge.PlaybackState(2,.5,"lost",false,false,true,true,"Song","Artist",30,true));
        sample.FreezeLostPlayback();
        double frozen=sample.Position;
        await Task.Delay(60);
        check("lost source stops lyric clock",!sample.Playing && Math.Abs(sample.Position-frozen)<.01,"");
        var track=new YandexLyricsBridge.PlaybackState(15,.5,"crash",false,false,true,true,"Song","Artist",90,true);
        sample.ApplyNativePlayback(track,10000,true);
        sample.CheckPlaybackHealth(13201);
        check("watchdog stops a missing player without a session event",!sample.Playing && sample.Position==15,"");
        sample.ApplyNativePlayback(track,14000,true);
        check("stale playing flag cannot restart lyrics",!sample.Playing && sample.Position==15,"");
        sample.ApplyNativePlayback(track with {Position=16},15000,true);
        check("progress restores the same song",sample.Playing,"");
        sample.ApplyNativePlayback(track with {Position=16},19000,true);
        check("unchanged timestamps stop the clock even with successful polls",!sample.Playing,"");
        int snapshots=0;var inspected=new List<IntPtr>();
        YouTubeWindowProbe.BrowserWindow[] windows=[new(new(1),"Без видео — Браузер","browser"),new(new(2),"Поддельное видео - YouTube","editor"),
            new(new(3),"Первое видео - YouTube — Браузер","browser"),new(new(4),"Второе видео - YouTube — Chrome","chrome")];
        var probe=new YouTubeWindowProbe(()=>{snapshots++;return windows;},handle=>{inspected.Add(handle);return handle==new IntPtr(4);});
        var result=await probe.ReadAsync();
        check("visible YouTube probing inspects only matching browser windows",result is {Title:"Второе видео",Playing:true}&&inspected.SequenceEqual(new IntPtr[]{new(3),new(4)}),"");
        await probe.ReadAsync();
        check("repeated reads retain one cached window snapshot for two seconds",snapshots==1&&inspected.Count==2,"");
        var closing=new YouTubeWindowProbe(()=>windows.Skip(2),handle=>handle==new IntPtr(3)?throw new System.Windows.Automation.ElementNotAvailableException():true);
        check("a closing browser window does not hide another playing video",await closing.ReadAsync() is {Title:"Второе видео",Playing:true},"");
        bool active = true;
        var caption = "Clip - YouTube";
        var fallback = new YouTubeWindowProbe(() => [new(new(5), caption, "browser")], _ => active);
        check("window confirms playback", fallback.ReadVisibleVideo() is { Playing:true }, "");
        active = false;
        check("pause keeps last clip", fallback.ReadVisibleVideo() is { Title:"Clip", Playing:false }, "");
        caption = "Other tab";
        check("hidden tab keeps a static clip", fallback.ReadVisibleVideo((_, title) => title == "Clip") is { Playing:false }, "");
        check("closing tab releases clip", fallback.ReadVisibleVideo((_, _) => false) == null, "");
        caption = "Next - YouTube";
        active = true;
        check("next playback replaces clip", fallback.ReadVisibleVideo() is { Title:"Next", Playing:true }, "");
        var paused=new YouTubeWindowProbe(()=>windows,_=>false);
        check("a visible paused video never becomes playing media",await paused.ReadAsync()==null,"");
        check("supported browser process names preserve case-insensitive matching",YouTubeWindowProbe.IsBrowser("Browser")&&YouTubeWindowProbe.IsBrowser("CHROME")&&YouTubeWindowProbe.IsBrowser("msedge")&&YouTubeWindowProbe.IsBrowser("firefox")&&!YouTubeWindowProbe.IsBrowser("browser-helper"),"");
        check("visible video URLs accept exact YouTube hosts and reject lookalikes",YouTubeWindowProbe.VideoId("https://www.youtube.com/watch?v=sN6TK-JgPvk&t=12")=="sN6TK-JgPvk"&&YouTubeWindowProbe.VideoId("youtu.be/sN6TK-JgPvk")=="sN6TK-JgPvk"&&YouTubeWindowProbe.VideoId("https://www.youtube.com.evil.invalid/watch?v=sN6TK-JgPvk")==null&&YouTubeWindowProbe.VideoId("https://youtube.com/watch?v=bad")==null,"");
        int authors=0;
        var enriched=new YouTubeWindowProbe(()=>windows.Skip(3),_=>true,_=>"sN6TK-JgPvk",_=>{authors++;return Task.FromResult<string?>("Fixture channel");});
        check("window fallback enriches the visible video with its own ID and channel",await enriched.ReadAsync() is {Id:"sN6TK-JgPvk",Artist:"Fixture channel"}&&authors==1,"");
        check("window controls refuse a different video or stale state",
            !await enriched.ToggleAsync("Other","sN6TK-JgPvk",true) &&
            !await enriched.ToggleAsync("Other","abcdefghijk",false),"");
        await enriched.ReadAsync();
        check("repeated window reads reuse public video metadata",authors==1,"");
        var noAddress=new YouTubeWindowProbe(()=>windows.Skip(3),_=>true,_=>throw new System.Windows.Automation.ElementNotAvailableException());
        check("an inaccessible address bar preserves title-only video playback",await noAddress.ReadAsync() is {Playing:true,Id:"",CanToggle:true},"");
    }
}
