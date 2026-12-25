using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OSTROVOK.Services;

// Read the visible YouTube window and its address bar. Match only the last playing tab by name when it loses focus.
internal sealed class YouTubeWindowProbe
{
    internal sealed record Video(string Title, bool Playing,string Id="",string Artist="YouTube",bool Music=false, bool CanToggle=false);
    internal sealed record BrowserWindow(IntPtr Handle,string Caption,string ProcessName);
    private readonly Func<IEnumerable<BrowserWindow>> enumerate;
    private readonly Func<IntPtr,bool> playing;
    private readonly Func<IntPtr,string?> address;
    private readonly Func<string,Task<string?>> author;
    private readonly Dictionary<string,(Task<string?> Task,long Started)> metadata=[];
    private static readonly HttpClient http=new(){Timeout=TimeSpan.FromSeconds(5),MaxResponseContentBufferSize=65536};
    internal YouTubeWindowProbe(Func<IEnumerable<BrowserWindow>>? enumerate=null,Func<IntPtr,bool>? playing=null,Func<IntPtr,string?>? address=null,Func<string,Task<string?>>? author=null)
    {this.enumerate=enumerate??EnumerateWindows;this.playing=playing??HasPauseButton;this.address=address??(enumerate==null?ReadAddress:_=>null);this.author=author??ReadAuthorAsync;}
    internal static string? VideoId(string value)
    {
        if(value.Length>4096||!Uri.TryCreate(value.Contains("://")?value:"https://"+value,UriKind.Absolute,out var uri)||uri.Scheme!="https"||uri.Port!=443||uri.UserInfo.Length!=0)return null;
        string? id=null;
        if(uri.Host.Equals("youtu.be",StringComparison.OrdinalIgnoreCase))id=uri.AbsolutePath.Trim('/');
        else if(new[]{"youtube.com","www.youtube.com","m.youtube.com"}.Contains(uri.Host.ToLowerInvariant()))
        {
            if(uri.AbsolutePath=="/watch")id=uri.Query.TrimStart('?').Split('&').FirstOrDefault(part=>part.StartsWith("v=",StringComparison.Ordinal))?[2..];
            else if(uri.AbsolutePath.StartsWith("/shorts/",StringComparison.Ordinal))id=uri.AbsolutePath[8..].Trim('/');
        }
        return id!=null&&Regex.IsMatch(id,"^[a-zA-Z0-9_-]{11}$")?id:null;
    }
    private static string? ReadAddress(IntPtr handle)
    {
        var document = AutomationElement.FromHandle(handle).FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
        if (document?.TryGetCurrentPattern(ValuePattern.Pattern, out var value) == true &&
            value is ValuePattern pattern && VideoId(pattern.Current.Value) is string id) return id;
        return ReadLocation(handle, false);
    }
    private static string? ReadLocation(IntPtr handle,bool music)
    {
        var edits=AutomationElement.FromHandle(handle).FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Edit));
        foreach(AutomationElement edit in edits)
        {
            var parent=TreeWalker.ControlViewWalker.GetParent(edit);bool webContent=false;
            for(int depth=0;parent!=null&&depth<32;depth++,parent=TreeWalker.ControlViewWalker.GetParent(parent))
            {if(parent.Current.ControlType==ControlType.Document){webContent=true;break;}if(parent.Current.ControlType==ControlType.Window)break;}
            if(!webContent&&edit.TryGetCurrentPattern(ValuePattern.Pattern,out var value)&&value is ValuePattern pattern&& (music ? MusicHost(pattern.Current.Value) : VideoId(pattern.Current.Value)) is string id)return id;
        }
        return null;
    }
    private static async Task<string?> ReadAuthorAsync(string id)
    {
        try
        {
            var raw=await http.GetStringAsync("https://www.youtube.com/oembed?url="+Uri.EscapeDataString("https://www.youtube.com/watch?v="+id)+"&format=json");
            if(raw.Length>32768)return null;
            using var json=JsonDocument.Parse(raw);
            return json.RootElement.TryGetProperty("author_name",out var name)&&name.GetString() is string text&&text.Length is >0 and <=300?text:null;
        }
        catch(Exception error)when(error is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException){return null;}
    }
    private string CachedAuthor(string id)
    {
        if(!metadata.TryGetValue(id,out var entry)||Environment.TickCount64-entry.Started>(entry.Task.IsCompletedSuccessfully&&entry.Task.Result!=null?600000:30000))
        {
            if(metadata.Count>=64)metadata.Clear();
            metadata[id]=entry=(author(id),Environment.TickCount64);
        }
        return entry.Task.IsCompletedSuccessfully?entry.Task.Result??"YouTube":"YouTube";
    }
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
            pending = Task.Run(() => ReadVisibleVideo());
        if (pending != null)
        {
            try { cached = await pending.WaitAsync(TimeSpan.FromMilliseconds(350)); pending = null; sampledAt = Environment.TickCount64; }
            catch (TimeoutException) { return Environment.TickCount64 - sampledAt < 4000 ? cached : null; }
        }
        return cached;
    }
    internal static string? MusicHost(string value)
    {
        if(!Uri.TryCreate(value.Contains("://")?value:"https://"+value,UriKind.Absolute,out var uri)
            || uri.Scheme!="https" || uri.UserInfo.Length!=0 || !uri.IsDefaultPort) return null;
        return uri.Host is "music.yandex.ru" or "music.yandex.com" or "music.yandex.kz" or "music.yandex.by" ? uri.Host : null;
    }
    internal static string? MusicTitle(string caption)
    {
        var match=Regex.Match(caption,@"^(.+?)\s+[-—–]\s+(?:слушать онлайн|Яндекс Музыка|Yandex Music)",RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value.Trim() : null;
    }
    private static bool MusicPlaying(IntPtr handle)
    {
        if(ReadLocation(handle,true)==null)return false;
        var document=AutomationElement.FromHandle(handle).FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Document));
        if(document==null)return false;
        var pause=new OrCondition(new[]{"Пауза","Поставить на паузу","Приостановить","Pause"}
            .Select(name=>(System.Windows.Automation.Condition)new PropertyCondition(AutomationElement.NameProperty,name)).ToArray());
        return document.FindFirst(TreeScope.Descendants,new AndCondition(pause,
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button)))!=null;
    }
    private IntPtr lastWindow;
    private Video? lastVideo;

    private static bool HasTab(IntPtr handle, string title)
    {
        var match = new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem),
            new PropertyCondition(AutomationElement.NameProperty, title + " - YouTube"));
        return AutomationElement.FromHandle(handle).FindFirst(TreeScope.Descendants, match) != null;
    }

    internal Video? ReadVisibleVideo(Func<IntPtr,string,bool>? hasTab = null)
    {
        Status = "No YouTube window";
        Video? held = null;
        foreach (var candidate in enumerate())
        {
            try
            {
                if(candidate.Handle==IntPtr.Zero||!IsBrowser(candidate.ProcessName))continue;
                var visible = VideoTitle(candidate.Caption);
                if (candidate.Handle == lastWindow && lastVideo is { } previous &&
                    (visible == previous.Title || (hasTab ?? HasTab)(candidate.Handle, previous.Title)))
                    held = previous with { Playing = false, CanToggle = visible == previous.Title };
                if(visible is not string title)
                {
                    if(MusicTitle(candidate.Caption) is string song && MusicPlaying(candidate.Handle))
                    {
                        lastVideo = null;
                        return new Video(song,true,"","Яндекс Музыка",true);
                    }
                    continue;
                }
                Status = "YouTube window; playback control unavailable";
                if (playing(candidate.Handle))
                {
                    string id="";
                    try{id=address(candidate.Handle)??"";}
                    catch(Exception error)when(error is InvalidOperationException or System.ComponentModel.Win32Exception or COMException or ElementNotAvailableException){ }
                    if(id.Length>0&&!Regex.IsMatch(id,"^[a-zA-Z0-9_-]{11}$"))id="";
                    lastWindow = candidate.Handle;
                    Status = "Playing"; return lastVideo = new Video(title,true,id,id.Length>0?CachedAuthor(id):"YouTube", CanToggle: true);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException or ElementNotAvailableException) { Status = ex.GetType().Name; }
        }
        if (held != null) Status = "Last video";
        return lastVideo = held;
    }
    internal static bool IsBrowser(string processName)=>processName.Equals("browser",StringComparison.OrdinalIgnoreCase)||processName.Equals("chrome",StringComparison.OrdinalIgnoreCase)||processName.Equals("msedge",StringComparison.OrdinalIgnoreCase)||processName.Equals("firefox",StringComparison.OrdinalIgnoreCase);
    private static bool HasPauseButton(IntPtr handle) => FindPlaybackButton(handle, true) != null;

    private static AutomationElement? FindPlaybackButton(IntPtr handle, bool pause)
    {
        string[] labels = pause ? ["Пауза (k)", "Pause (k)", "Пауза (л)"]
            : ["Воспроизвести (k)", "Смотреть (k)", "Play (k)", "Воспроизвести (л)"];
        var names = labels.Select(label => (System.Windows.Automation.Condition)
            new PropertyCondition(AutomationElement.NameProperty, label)).ToArray();
        return AutomationElement.FromHandle(handle).FindFirst(TreeScope.Descendants,
            new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new OrCondition(names)));
    }

    internal async Task<bool> ToggleAsync(string title, string id, bool wasPlaying)
    {
        var handle = lastWindow;
        if (handle == IntPtr.Zero || cached is not { CanToggle:true } current ||
            current.Title != title || current.Id != id || current.Playing != wasPlaying) return false;
        bool invoked = await Task.Run(() =>
        {
            try
            {
                bool StillSelected() => enumerate().Any(w => w.Handle == handle && IsBrowser(w.ProcessName)
                    && VideoTitle(w.Caption) == title) && (id.Length == 0 || address(handle) == id);
                if (!StillSelected()) return false;
                var button = FindPlaybackButton(handle, wasPlaying);
                if (button == null || !button.Current.IsEnabled ||
                    !button.TryGetCurrentPattern(InvokePattern.Pattern, out var action) ||
                    action is not InvokePattern invoke || !StillSelected()) return false;
                invoke.Invoke();
                return true;
            }
            catch (Exception ex) when (ex is InvalidOperationException or COMException or ElementNotAvailableException
                or ElementNotEnabledException or System.ComponentModel.Win32Exception or UnauthorizedAccessException) { return false; }
        });
        if (invoked) await Task.Delay(150);
        sampledAt = Environment.TickCount64 - 2001;
        return invoked;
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
            if(VideoTitle(text)==null && MusicTitle(text)==null)return true;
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
