using DesktopIsland.Services;

namespace DesktopIsland;
internal static class YouTubeWindowProbeTests
{
    internal static async Task RunAsync(Action<string,bool,string> check)
    {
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
        var paused=new YouTubeWindowProbe(()=>windows,_=>false);
        check("a visible paused video never becomes playing media",await paused.ReadAsync()==null,"");
        check("supported browser process names preserve case-insensitive matching",YouTubeWindowProbe.IsBrowser("Browser")&&YouTubeWindowProbe.IsBrowser("CHROME")&&YouTubeWindowProbe.IsBrowser("msedge")&&YouTubeWindowProbe.IsBrowser("firefox")&&!YouTubeWindowProbe.IsBrowser("browser-helper"),"");
    }
}
