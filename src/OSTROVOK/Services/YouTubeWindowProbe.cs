using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace DesktopIsland.Services;

// Read only the visible YouTube window title and its playback button. No browsing history or other tabs.
internal sealed class YouTubeWindowProbe
{
    internal sealed record Video(string Title, bool Playing);
    internal sealed record BrowserWindow(IntPtr Handle,string Caption,string ProcessName);
    private readonly Func<IEnumerable<BrowserWindow>> enumerate;
    private readonly Func<IntPtr,bool> playing;
    internal YouTubeWindowProbe(Func<IEnumerable<BrowserWindow>>? enumerate=null,Func<IntPtr,bool>? playing=null)
    {this.enumerate=enumerate??EnumerateWindows;this.playing=playing??HasPauseButton;}
    private Task<Video?>? pending;
    private long sampledAt;
    private Video? cached;
    internal string Status { get; private set; } = "Not sampled";
    internal static string? VideoTitle(string caption)
    {
        int end = caption.LastIndexOf(" - YouTube", StringComparison.Ordinal);
        if (end <= 0) return null;
        return caption[..end].Trim();
    }
    internal async Task<Video?> ReadAsync()
    {
        if (pending == null && Environment.TickCount64 - sampledAt >= 2000)
            pending = Task.Run(ReadVisibleVideo);
        if (pending != null)
        {
            try { cached = await pending.WaitAsync(TimeSpan.FromMilliseconds(350)); pending = null; sampledAt = Environment.TickCount64; }
            catch (TimeoutException) { return Environment.TickCount64 - sampledAt < 4000 ? cached : null; }
        }
        return cached;
    }
    private Video? ReadVisibleVideo()
    {
        Status = "No YouTube window";
        foreach (var candidate in enumerate())
        {
            try
            {
                if (candidate.Handle==IntPtr.Zero||!IsBrowser(candidate.ProcessName)||VideoTitle(candidate.Caption) is not string title)continue;
                Status = "YouTube window; playback control unavailable";
                if (playing(candidate.Handle)) { Status = "Playing"; return new Video(title, true); }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException or ElementNotAvailableException) { Status = ex.GetType().Name; }
        }
        return null;
    }
    internal static bool IsBrowser(string processName)=>processName.Equals("browser",StringComparison.OrdinalIgnoreCase)||processName.Equals("chrome",StringComparison.OrdinalIgnoreCase)||processName.Equals("msedge",StringComparison.OrdinalIgnoreCase)||processName.Equals("firefox",StringComparison.OrdinalIgnoreCase);
    private static bool HasPauseButton(IntPtr handle)
    {
        var window=AutomationElement.FromHandle(handle);
        var buttons=new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button),
            new OrCondition(new PropertyCondition(AutomationElement.NameProperty,"Пауза (k)"),new PropertyCondition(AutomationElement.NameProperty,"Pause (k)")));
        return window.FindFirst(TreeScope.Descendants,buttons)!=null;
    }
    private static IEnumerable<BrowserWindow> EnumerateWindows()
    {
        var result=new List<BrowserWindow>();
        EnumWindows((handle,_)=>
        {
            if(!IsWindowVisible(handle)||GetWindow(handle,4)!=IntPtr.Zero)return true;
            int length=GetWindowTextLength(handle);
            if(length<=0||length>32768)return true;
            var caption=new StringBuilder(length+1);GetWindowText(handle,caption,caption.Capacity);
            string text=caption.ToString();
            if(VideoTitle(text)==null)return true;
            try
            {
                GetWindowThreadProcessId(handle,out uint id);
                using var process=Process.GetProcessById((int)id);
                string name=process.ProcessName;
                if(IsBrowser(name))result.Add(new(handle,text,name));
            }
            catch(Exception error)when(error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){/* Window closed during enumeration. */}
            return true;
        },IntPtr.Zero);
        // Preserve the previous browser preference when several videos play.
        return result.Count>1?result.OrderBy(window=>window.ProcessName.Equals("browser",StringComparison.OrdinalIgnoreCase)?0:window.ProcessName.Equals("chrome",StringComparison.OrdinalIgnoreCase)?1:window.ProcessName.Equals("msedge",StringComparison.OrdinalIgnoreCase)?2:3):result;
    }
    private delegate bool WindowCallback(IntPtr handle,IntPtr parameter);
    [DllImport("user32.dll")]private static extern bool EnumWindows(WindowCallback callback,IntPtr parameter);
    [DllImport("user32.dll")]private static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")]private static extern IntPtr GetWindow(IntPtr handle,uint command);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int GetWindowTextLength(IntPtr handle);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int GetWindowText(IntPtr handle,StringBuilder text,int maximum);
    [DllImport("user32.dll")]private static extern uint GetWindowThreadProcessId(IntPtr handle,out uint process);
}
