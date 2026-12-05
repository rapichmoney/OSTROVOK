using System.Text.Json;
using System.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using DesktopIsland.Services;

namespace DesktopIsland;

internal sealed class ClipVideoView : WebView2CompositionControl,IDisposable
{
    private readonly TaskCompletionSource ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource navigated=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool disposed;
    private readonly CancellationTokenSource lifetime=new();
    internal event Action<double,double,bool,double>? StateChanged;
    internal event Action? ToggleRequested;
    internal event Action? PlaybackFailed;
    internal event Action<bool>? FullscreenRequested;
    internal async Task LoadAsync(YandexClip clip,string folder,double volume)
    {
        var env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(folder,"clip-webview"));
        if(disposed)throw new OperationCanceledException();
        await EnsureCoreWebView2Async(env);
        if(disposed)throw new OperationCanceledException();
        var core=CoreWebView2;
        string session=Guid.NewGuid().ToString("N");
        string html=YandexLyricsBridge.ReadClipResource("ClipPlayer.html").Replace("CLIP_SESSION",session).Replace("/*HLS_LIBRARY*/",YandexLyricsBridge.ReadClipResource("hls.min.js"));
        string documentUri="data:text/html;charset=utf-8;base64,"+Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(html));
        core.Settings.AreDefaultContextMenusEnabled=false;core.Settings.AreDevToolsEnabled=false;
        core.Settings.AreBrowserAcceleratorKeysEnabled=false;core.Settings.IsStatusBarEnabled=false;
        core.IsMuted=false;
        ulong navigation=0;
        core.NavigationStarting+=(_,e)=>{if(e.Uri!=documentUri&&e.Uri!="about:blank")e.Cancel=true;else navigation=e.NavigationId;};
        core.NewWindowRequested+=(_,e)=>e.Handled=true;
        core.ProcessFailed+=(_,_)=>{if(disposed)return;ready.TrySetException(new InvalidOperationException("Clip renderer stopped"));PlaybackFailed?.Invoke();};
        core.PermissionRequested+=(_,e)=>e.State=e.PermissionKind==CoreWebView2PermissionKind.Autoplay?CoreWebView2PermissionState.Allow:CoreWebView2PermissionState.Deny;
        core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
        core.WebResourceRequested+=async (_,e)=>
        {
            if(Uri.TryCreate(e.Request.Uri,UriKind.Absolute,out var uri))
            {
                if(uri.Scheme is "about" or "data" or "blob")return;
                if(ClipMediaResource.Allowed(uri)&&e.Request.Method=="GET")
                {
                    var deferral=e.GetDeferral();
                    try
                    {
                        var result=await ClipMediaResource.ReadAsync(uri,e.Request.Headers.Contains("Range")?e.Request.Headers.GetHeader("Range"):null,lifetime.Token);
                        if(!disposed)e.Response=core.Environment.CreateWebResourceResponse(new MemoryStream(result.Body),result.Status,"Media",result.Headers);
                    }
                    catch(Exception error)when(error is System.Net.Http.HttpRequestException or OperationCanceledException or InvalidOperationException or IOException or System.Runtime.InteropServices.COMException)
                    { if(!disposed)e.Response=core.Environment.CreateWebResourceResponse(new MemoryStream(),502,"Media unavailable","Access-Control-Allow-Origin: *\r\n"); }
                    finally { try{deferral.Complete();}catch(Exception error)when(error is InvalidOperationException or System.Runtime.InteropServices.COMException){ } }
                    return;
                }
            }
            e.Response=core.Environment.CreateWebResourceResponse(new MemoryStream(),403,"Blocked","");
        };
        core.WebMessageReceived+=(_,e)=>
        {
            if(disposed)return;
            try
            {
                using var doc=JsonDocument.Parse(e.WebMessageAsJson);var r=doc.RootElement;
                if(!r.TryGetProperty("session",out var owner)||owner.GetString()!=session)return;
                switch(r.GetProperty("kind").GetString())
                {
                    case "ready":ready.TrySetResult();break;
                    case "toggle":ToggleRequested?.Invoke();break;
                    case "fullscreen":FullscreenRequested?.Invoke(true);break;
                    case "exitFullscreen":FullscreenRequested?.Invoke(false);break;
                    case "error":ready.TrySetException(new InvalidOperationException("Video stream unavailable: "+r.GetProperty("code").GetString()));PlaybackFailed?.Invoke();break;
                    case "state":
                        double position=r.GetProperty("position").GetDouble(),duration=r.GetProperty("duration").GetDouble(),level=r.GetProperty("volume").GetDouble();
                        if(double.IsFinite(position+duration+level)&&position>=0&&duration>=0&&duration<=14400&&level is >=0 and <=1)StateChanged?.Invoke(position,duration,r.GetProperty("playing").GetBoolean(),level);
                        break;
                }
            }
            catch(JsonException){ }
        };
        core.NavigationCompleted+=(_,e)=>{if(e.NavigationId!=navigation||e.WebErrorStatus==CoreWebView2WebErrorStatus.OperationCanceled)return;if(e.IsSuccess)navigated.TrySetResult();else navigated.TrySetException(new InvalidOperationException("Video view unavailable: "+e.WebErrorStatus));};
        core.Navigate(documentUri);
        try{await navigated.Task.WaitAsync(TimeSpan.FromSeconds(15));}catch(TimeoutException){throw new InvalidOperationException("Clip document timeout");}
        if(disposed)throw new OperationCanceledException();
        await core.ExecuteScriptAsync("window.openClip("+JsonSerializer.Serialize(clip.Stream.AbsoluteUri)+","+volume.ToString("R",System.Globalization.CultureInfo.InvariantCulture)+")");
        try{await ready.Task.WaitAsync(TimeSpan.FromSeconds(30));}catch(TimeoutException)
        {
            string info=await core.ExecuteScriptAsync("JSON.stringify({boot:typeof window.openClip,ready:document.querySelector('video')?.readyState,error:document.querySelector('video')?.error?.code})");
            throw new InvalidOperationException("Clip frame timeout "+info);
        }
    }
    internal async Task CommandAsync(string command,double value=0)
    {
        if(disposed||CoreWebView2==null)return;
        try{await CoreWebView2.ExecuteScriptAsync("window.clipCommand("+JsonSerializer.Serialize(command)+","+value.ToString("R",System.Globalization.CultureInfo.InvariantCulture)+")");}
        catch(Exception error)when(error is InvalidOperationException or System.Runtime.InteropServices.COMException){if(!disposed)PlaybackFailed?.Invoke();}
    }
    public new void Dispose(){if(disposed)return;disposed=true;lifetime.Cancel();ready.TrySetCanceled();navigated.TrySetCanceled();base.Dispose();}
}
