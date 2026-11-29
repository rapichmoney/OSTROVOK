using System.Net.Http;
using System.Threading;
using DesktopIsland.Services;

namespace DesktopIsland;

public partial class MainWindow
{
    private async Task InitializeDeviceIdentityAsync()
    {
        try
        {
            await Task.Run(async()=>
            {
                DeviceAuthorization.Identity(store.Root);
                var connection=store.Load("word-timing-server.json",()=>new WordTimingConnection());
                if(connection.Enabled&&Uri.TryCreate(connection.Endpoint,UriKind.Absolute,out var endpoint)&&WordTimingClient.ValidEndpoint(endpoint)&&string.IsNullOrEmpty(endpoint.UserInfo))
                    await DeviceAuthorization.RegisterAsync(endpoint.IsLoopback?localTimingHttp:timingHttp,endpoint,store.Root,CancellationToken.None);
            });
        }
        catch(Exception error)when(error is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException or System.Security.SecurityException or HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException){/* Local music remains available when identity storage or the service is unavailable. */}
    }
    private static readonly HttpClient timingHttp=new(){Timeout=TimeSpan.FromSeconds(15)};
    private static readonly HttpClient localTimingHttp=new(new SocketsHttpHandler{UseProxy=false}){Timeout=TimeSpan.FromSeconds(15)};
    private readonly PendingWordTimings pendingWordTimings=new();
    private string remoteTimingRequest="";
    private LyricsResult? remoteTimingResult;
    private bool applyingRemoteTiming;
    private string RemoteTimingKey=>media.Source+"\n"+media.TrackPageUrl+"\n"+media.Title+"\n"+media.Artist+"\n"+media.Duration.ToString("R",System.Globalization.CultureInfo.InvariantCulture);
    private void RequestRemoteWordTimings()
    {
        if(IsolatedMode||closing||applyingRemoteTiming||localLyrics||!settings.LyricsEnabled||media.Source!="ru.yandex.desktop.music"||!media.Available)return;
        string key=RemoteTimingKey;
        if(remoteTimingRequest==key)
        {
            if(remoteTimingResult!=null&&lyricsResult?.Status!=remoteTimingResult.Status)pendingWordTimings.Stage(key,lyricsResult,remoteTimingResult,media.Position);
            return;
        }
        var connection=store.Load("word-timing-server.json",()=>new WordTimingConnection());
        if(!connection.Enabled)return;
        string id=media.TrackPageUrl.Split('/').LastOrDefault()??"";
        if(id.Length==0||!id.All(char.IsAsciiDigit))return;
        remoteTimingRequest=key;remoteTimingResult=null;pendingWordTimings.Clear();
        var track=new LyricTrack(media.Title,media.Artist,media.Album,media.Duration);
        _=ReceiveRemoteWordTimingsAsync(key,id,track,connection,lyricCancellation?.Token??CancellationToken.None);
    }
    private async Task ReceiveRemoteWordTimingsAsync(string key,string id,LyricTrack track,WordTimingConnection connection,CancellationToken cancellation)
    {
        try
        {
            var http=Uri.TryCreate(connection.Endpoint,UriKind.Absolute,out var address)&&address.IsLoopback?localTimingHttp:timingHttp;
            var result=await Task.Run(()=>new WordTimingClient(http,store).ResolveAsync(id,track,connection,cancellation),cancellation);
            if(result==null||closing||cancellation.IsCancellationRequested||RemoteTimingKey!=key||localLyrics)return;
            remoteTimingResult=result;
            pendingWordTimings.Stage(key,lyricsResult,result,media.Position);
        }
        catch(Exception error)when(error is OperationCanceledException or HttpRequestException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or System.Security.SecurityException){/* Keep the current local rendering on any server failure. */}
    }
    private void ApplyPendingWordTimings()
    {
        if(IsolatedMode||closing||localLyrics||!pendingWordTimings.HasPending)return;
        var ready=pendingWordTimings.Take(RemoteTimingKey,lyricsResult,media.Position);if(ready==null)return;
        CommitRemoteWordTimings(ready);
    }
    private void CommitRemoteWordTimings(LyricsResult ready)
    {
        if(lyricsResult?.Synced==true)
        {
            // Existing controls, line scroll and active word animation stay intact.
            lyricsResult=ready;
        }
        else
        {
            applyingRemoteTiming=true;
            try{ShowLyrics(ready,ready.Status);}finally{applyingRemoteTiming=false;}
        }
    }
}
