using System.Net.Http;
using System.Threading;
using System.Windows.Controls;
using OSTROVOK.Services;

namespace OSTROVOK;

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
    private int remoteTimingLyricsRevision=-1;
    private LyricsResult? remoteTimingResult;
    private LyricsResult? pendingRemoteResult,appliedRemoteResult,appliedLogicalResult;
    private bool applyingRemoteTiming;
    private string timingHistoryOwner="";
    private bool timingHistoryKnown,timingHistoryAttempted,timingHistoryPlaybackAttempted;
    private string? CurrentLyricsRecordingId => media.Source == "ru.yandex.desktop.music" && media.AudioSource == null
        ? media.TrackPageUrl.Split('/').LastOrDefault() : null;
    private string RemoteTimingKey=>media.TrackKey+"\n"+media.Duration.ToString("R",System.Globalization.CultureInfo.InvariantCulture)+(media.AudioSource==null?"":"\n"+media.AudioSource.Fingerprint);
    private LyricsResult? AvailableRemoteWordTimings=>clipMode||localLyrics?null:remoteTimingRequest==RemoteTimingKey&&remoteTimingResult?.ServerWordsComplete==true?remoteTimingResult:serverWordTimingsVisible&&lyricsResult?.ServerWordsComplete==true?lyricsResult:null;
    private bool UsesServerWordTimings=>!localLyrics&&(serverWordTimingsVisible||remoteTimingRequest==RemoteTimingKey&&remoteTimingResult!=null);
    private void StageRemoteWordTimings(string key,LyricsResult result)
    {
        if(ReferenceEquals(appliedRemoteResult,result)&&ReferenceEquals(appliedLogicalResult,lyricsResult))return;
        if (!pendingWordTimings.Stage(key,lyricsResult,result,media.Position)) return;
        pendingRemoteResult=result;
        if ((lyricsResult == null && result.ServerWordsComplete) || LyricsIntegrity.CanRepair(lyricsResult,result))
            ApplyPendingWordTimings();
    }
    private void RequestRemoteWordTimings()
    {
        if(IsolatedMode||closing||applyingRemoteTiming||localLyrics||media.AudioPending||!settings.LyricsEnabled||media.Source!="ru.yandex.desktop.music"||!media.Available)return;
        string key=RemoteTimingKey;
        if(remoteTimingRequest==key&&remoteTimingLyricsRevision==lyricsRevision)
        {
            if(remoteTimingResult!=null)StageRemoteWordTimings(key,remoteTimingResult);
            return;
        }
        var connection=store.Load("word-timing-server.json",()=>new WordTimingConnection());
        if(!connection.Enabled)return;
        string id=media.TrackPageUrl.Split('/').LastOrDefault()??"";
        if(id.Length==0||!id.All(char.IsAsciiDigit))return;
        remoteTimingRequest=key;remoteTimingLyricsRevision=lyricsRevision;remoteTimingResult=pendingRemoteResult=appliedRemoteResult=appliedLogicalResult=null;pendingWordTimings.Clear();UpdateWordTimingIndicator();
        var track=new LyricTrack(media.Title,media.Artist,media.Album,media.Duration,media.AudioSource);
        _=ReceiveRemoteWordTimingsAsync(key,id,track,connection,lyricCancellation?.Token??CancellationToken.None);
    }
    private async Task ReceiveRemoteWordTimingsAsync(string key,string id,LyricTrack track,WordTimingConnection connection,CancellationToken cancellation)
    {
        try
        {
            var http=Uri.TryCreate(connection.Endpoint,UriKind.Absolute,out var address)&&address.IsLoopback?localTimingHttp:timingHttp;
            var result=await Task.Run(()=>new WordTimingClient(http,store).ResolveAsync(id,track,connection,cancellation,async partial=>
            {
                await Dispatcher.InvokeAsync(()=>
                {
                    if(closing||cancellation.IsCancellationRequested||RemoteTimingKey!=key||localLyrics)return;
                    remoteTimingResult=partial;
                    UpdateWordTimingIndicator();
                    StageRemoteWordTimings(key,partial);
                });
            },async ()=>await Dispatcher.InvokeAsync(()=>closing||RemoteTimingKey!=key?null:new WordTimingPlayback(media.Position,media.Playing))),cancellation);
            if(result==null||closing||cancellation.IsCancellationRequested||RemoteTimingKey!=key||localLyrics)return;
            remoteTimingResult=result;
            UpdateWordTimingIndicator();
            StageRemoteWordTimings(key,result);
        }
        catch(Exception error)when(error is OperationCanceledException or HttpRequestException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or System.Security.SecurityException){/* Keep the current local rendering on any server failure. */}
    }
    private void ApplyPendingWordTimings()
    {
        if(IsolatedMode||closing||localLyrics||!pendingWordTimings.HasPending)return;
        var ready=pendingWordTimings.Take(RemoteTimingKey,lyricsResult,media.Position);if(ready==null)return;
        CommitRemoteWordTimings(ready);
        appliedRemoteResult=pendingRemoteResult;appliedLogicalResult=ready;pendingRemoteResult=null;
    }
    private void CommitRemoteWordTimings(LyricsResult ready)
    {
        if(!LyricsIntegrity.Accepted(ready,CurrentLyricsRecordingId))return;
        bool repair = LyricsIntegrity.CanRepair(lyricsResult,ready);
        if(lyricsResult?.Synced==true && !repair)
        {
            // Existing controls, line scroll and active word animation stay intact.
            if(lyricsResult.ServerGrowingGrid&&ready.ServerGrowingGrid)
            {
                if(PendingWordTimings.IsPrefix(lyricsResult,ready))foreach(var line in ready.Lines.Skip(lyricViews.Count))AppendLyricRow(line);
                else ReconcileRemoteRows(ready);
            }
            lyricsResult=ready;
        }
        else
        {
            applyingRemoteTiming=true;
            try{ShowLyrics(ready,ready.Status);}finally{applyingRemoteTiming=false;}
        }
        if (repair) UpdateLyricPosition(media.Position);
        serverWordTimingsVisible=true;
        UpdateWordTimingIndicator();
    }
    private void ReconcileRemoteRows(LyricsResult ready)
    {
        var oldLines=lyricsResult!.Lines;
        var views=lyricViews.ToArray();var fills=lyricFills.ToArray();var rows=LyricsLines.Children.Cast<System.Windows.UIElement>().ToArray();
        var used=new HashSet<int>();
        var active=currentLyricIndex>=0&&currentLyricIndex<views.Length?views[currentLyricIndex]:null;
        LyricMotion.Stop(LyricsScroll);lyricSeekHint?.Clear();
        LyricsLines.Children.Clear();lyricViews.Clear();lyricFills.Clear();
        foreach(var line in ready.Lines)
        {
            int match=Array.FindIndex(oldLines,old=>Math.Abs(old.Seconds-line.Seconds)<=.02&&old.Text==line.Text);
            if(match>=0&&match<rows.Length&&used.Add(match))
            {
                System.Windows.Automation.AutomationProperties.SetAutomationId(views[match],"LyricLine-"+lyricViews.Count);
                lyricViews.Add(views[match]);lyricFills.Add(fills[match]);LyricsLines.Children.Add(rows[match]);
            }
            else AppendLyricRow(line);
        }
        currentLyricIndex=active==null?-1:lyricViews.IndexOf(active);
    }
    private void UpdateWordTimingIndicator()
    {
        var available=AvailableRemoteWordTimings;
        bool ready=available!=null&&!media.IsVideo;
        int total=0, measured=0, mixed=0;
        if(ready)
        {
            var lines=available!.Lines;
            for(int i=0;i<lines.Length;i++)
            {
                var line=lines[i];
                if(!line.Text.Any(char.IsLetterOrDigit))continue;
                total++;
                if(line.Words?.Any(word=>!word.Estimated)!=true)continue;
                measured++;
                double end=line.EndSeconds??(i+1<lines.Length?lines[i+1].Seconds:line.Words[^1].EndSeconds??line.Seconds);
                if(ReadAlongTiming.ExportWords(line,end).Any(word=>word.Estimated))mixed++;
            }
        }
        if(timingHistoryOwner!=RemoteTimingKey){timingHistoryOwner=RemoteTimingKey;timingHistoryKnown=timingHistoryAttempted=timingHistoryPlaybackAttempted=false;}
        if(ready&&!IsolatedMode&&(!timingHistoryAttempted||!timingHistoryPlaybackAttempted&&media.Playing))
        {
            timingHistoryAttempted=true;
            timingHistoryPlaybackAttempted|=media.Playing;
            try{timingHistoryKnown=WordTimingHistory.Remember(store,RemoteTimingKey,media.Playing);}
            catch(Exception error)when(error is IOException or UnauthorizedAccessException){timingHistoryKnown=false;}
        }
        foreach(var mark in new[]{WordTimingMark,CompactWordTimingMark})
        {
            bool showing=mark.Visibility==Visibility.Visible;
            var content=new StackPanel{MaxWidth=250};
            content.Children.Add(new TextBlock{Text="Синхронизация по словам",FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap});
            bool applied=serverWordTimingsVisible&&lyricsResult?.ServerWordsComplete==true;
            string stage=applied?"Метки применены.":"Метки появятся со следующей строки.";
            content.Children.Add(new TextBlock{Text=$"{stage}\nСтрок с метками модели: {measured} из {total}.",Margin=new Thickness(0,5,0,0),TextWrapping=TextWrapping.Wrap});
            if(mixed>0)content.Children.Add(new TextBlock{Text=$"В {mixed} из них время части слов рассчитано приблизительно.",Margin=new Thickness(0,5,0,0),TextWrapping=TextWrapping.Wrap});
            if(total>measured)content.Children.Add(new TextBlock{Text=$"Строк без меток модели: {total-measured}. Время слов рассчитывается по длительности строки.",Margin=new Thickness(0,5,0,0),TextWrapping=TextWrapping.Wrap});
            content.Children.Add(new TextBlock{Text=timingHistoryKnown?"Трек уже включался в OSTROVOK.":"Результат сохранён в кэше OSTROVOK.",Margin=new Thickness(0,5,0,0),TextWrapping=TextWrapping.Wrap,Foreground=(System.Windows.Media.Brush)FindResource("Secondary")});
            mark.ToolTip=new ToolTip{Content=content,FontFamily=FontFamily,FontSize=12};
            ToolTipService.SetInitialShowDelay(mark,180);
            ToolTipService.SetShowDuration(mark,12000);
            mark.Visibility=ready?Visibility.Visible:Visibility.Collapsed;
            if(ready&&!showing){mark.Opacity=0;Motion.Tween(mark,OpacityProperty,1,220);}
        }
    }
}
