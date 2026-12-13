using System.Net;
using System.Net.Http;
using System.Text.Json;
using OSTROVOK.Services;

namespace OSTROVOK;
internal static class WordTimingClientTests
{
    internal static async Task RunAsync(string root,Action<string,bool,string> check)
    {
        var track=new LyricTrack("Песня","Исполнитель","",30);
        var audioSource=new ExternalAudioSource("uncensored","123",new string('a',64));
        var externalTrack=track with{AudioSource=audioSource};
        using var externalRequest=JsonDocument.Parse(WordTimingClient.RequestJson("123",externalTrack));
        var externalOwner=externalRequest.RootElement.GetProperty("track");
        check("external timing request contains a fingerprint but no URL or uploaded audio",externalOwner.GetProperty("source").EnumerateObject().Select(x=>x.Name).Order().SequenceEqual(new[]{"id","provider","sha256"})&&externalOwner.GetProperty("source").GetProperty("sha256").GetString()==audioSource.Sha256,"");
        check("official and external lyric caches use different keys",track.Key!=externalTrack.Key,"");
        using var request=JsonDocument.Parse(WordTimingClient.RequestJson("123",track));
        var keys=request.RootElement.GetProperty("track").EnumerateObject().Select(x=>x.Name).Order().ToArray();
        check("timing service request contains metadata only",keys.SequenceEqual(new[]{"artist","duration","id","provider","title"})&&request.RootElement.EnumerateObject().Count()==1,"");
        using var positioned=JsonDocument.Parse(WordTimingClient.RequestJson("123",track,new(12.5,true)));
        check("timing priority sends only current playback position and state",positioned.RootElement.GetProperty("playback").EnumerateObject().Select(x=>x.Name).Order().SequenceEqual(new[]{"playing","position"})&&positioned.RootElement.GetProperty("playback").GetProperty("position").GetDouble()==12.5,"");
        check("invalid playback position is excluded from a timing request",WordTimingClient.RequestJson("123",track,new(double.NaN,true))==WordTimingClient.RequestJson("123",track)&&WordTimingClient.RequestJson("123",track,new(31,true))==WordTimingClient.RequestJson("123",track),"");
        check("remote word timings reject unencrypted public endpoints",!WordTimingClient.ValidEndpoint(new Uri("http://example.com"))&&WordTimingClient.ValidEndpoint(new Uri("http://127.0.0.1:8916"))&&WordTimingClient.ValidEndpoint(new Uri("https://example.com")),"");
        var payload=JsonSerializer.Serialize(new{status="ready",result=new{track=new{provider="yandex",id="123",duration=30},lines=new[]{new{start=0,end=5,text="Первая строка",words=new[]{new{seconds=0,endSeconds=1,start=0,length=6},new{seconds=1,endSeconds=2,start=7,length=6}}},new{start=5,end=10,text="Вторая строка",words=new[]{new{seconds=5,endSeconds=6,start=0,length=6},new{seconds=6,endSeconds=7,start=7,length=6}}}}}});
        using var officialResult=JsonDocument.Parse(payload);
        using(var rejectedSource=JsonDocument.Parse("""{"sourceTextSHA256":"09f552d989eb5506e7c0ba1b38b6b20e150dd3157b3c832f3511a7eac8b8ce99"}"""))
            check("known mismatched source lyrics cannot reappear through a partial timing result",WordTimingClient.ParseResult(rejectedSource.RootElement,"140085076",156.25,complete:false)==null,"");
        check("external playback rejects word timings calculated for the official recording",WordTimingClient.ParseResult(officialResult.RootElement.GetProperty("result"),"123",30,source:audioSource)==null,"");
        using var externalResult=JsonDocument.Parse(payload.Replace("\"duration\":30","\"duration\":30,\"source\":{\"provider\":\"uncensored\",\"id\":\"123\",\"sha256\":\""+audioSource.Sha256+"\"}"));
        check("external playback accepts only the matching audio fingerprint",WordTimingClient.ParseResult(externalResult.RootElement.GetProperty("result"),"123",30,source:audioSource)!=null&&WordTimingClient.ParseResult(externalResult.RootElement.GetProperty("result"),"123",30)==null&&WordTimingClient.ParseResult(externalResult.RootElement.GetProperty("result"),"123",30,source:audioSource with{Sha256=new string('b',64)})==null,"");
        var handler=new Handler(payload);using var http=new HttpClient(handler);var local=new LocalStore(Path.Combine(root,"timing"));var service=new WordTimingClient(http,local);
        var connection=new WordTimingConnection("http://127.0.0.1:8916/",true);
        var result=await service.ResolveAsync("123",track,connection,default);
        check("ready server response supplies validated source word offsets",result?.Lines[1].Words?[1] is {Start:7,Seconds:6,EndSeconds:7},"");
        using var mixedPayload=JsonDocument.Parse(payload.Replace("\"seconds\":1,\"endSeconds\":2","\"estimated\":true,\"seconds\":1,\"endSeconds\":2"));
        var mixed=WordTimingClient.ParseResult(mixedPayload.RootElement.GetProperty("result"),"123",30)!;
        check("a missing word keeps interpolation separate from neighboring model anchors",mixed.Lines[0].Words?[1].Estimated==true&&ReadAlongTiming.At(mixed.Lines[0],5,.5).FromSource&&!ReadAlongTiming.At(mixed.Lines[0],5,1.5).FromSource,"");
        var remapped=new PendingWordTimings();var sourceGrid=mixed with{Lines=mixed.Lines.Select(line=>line with{Words=null}).ToArray()};
        remapped.Stage("mixed",sourceGrid,mixed,.5);
        check("boundary application retains each word's estimate flag",remapped.Take("mixed",sourceGrid,5)?.Lines[0].Words?[1].Estimated==true,"");
        var prefix=mixed with{Lines=[mixed.Lines[0]],ServerWordsComplete=false,ServerGrowingGrid=true};
        var extension=mixed with{ServerGrowingGrid=true};var growing=new PendingWordTimings();
        check("plain lyric fragments can append measured rows without remapping existing occurrences",growing.Stage("growing",prefix,extension,1)&&growing.Take("growing",prefix,5)?.Lines.Length==2,"");
        var rewritten=extension with{Lines=[extension.Lines[0] with{Text="Different"},extension.Lines[1]]};
        check("a growing grid cannot rewrite its already published prefix",!growing.Stage("growing",prefix,rewritten,1),"");
        string mixedCache="mixed-word-roundtrip.json";local.Save(mixedCache,mixed);
        check("local timing cache preserves per-word provenance",local.Load<LyricsResult?>(mixedCache,()=>null)?.Lines[0].Words?[1].Estimated==true,"");
        using var malformedEstimate=JsonDocument.Parse(payload.Replace("\"seconds\":1,\"endSeconds\":2","\"estimated\":\"true\",\"seconds\":1,\"endSeconds\":2"));
        check("malformed provenance cannot silently claim measured timing",WordTimingClient.ParseResult(malformedEstimate.RootElement.GetProperty("result"),"123",30)==null,"");
        handler.Fail=true;var cached=await service.ResolveAsync("123",track,connection,default);
        check("network failure preserves the last complete local timing result",cached?.Lines.Length==2&&handler.Calls==1&&handler.Registrations==1,"");
        string cachedPath=Directory.GetFiles(Path.Combine(local.Root,"word-timings"),"*.json").Single();
        local.Save(Path.GetRelativePath(local.Root,cachedPath),cached! with{ServerWordsComplete=false});
        var migrated=await service.ResolveAsync("123",track,connection,default);
        check("completed caches from earlier versions acquire the synchronization indicator without recalculation",migrated?.ServerWordsComplete==true&&handler.Calls==1,"");
        check("timing requests use a device signature without a shared bearer token",handler.SignedRequests==2,"");
        handler.Fail=false;handler.Responses=new Queue<string>([payload.Replace("\"seconds\":1,\"endSeconds\":2","\"seconds\":1.3,\"endSeconds\":2")]);
        var corrected=await service.ResolveAsync("123",track,connection,default);
        check("a corrected server result replaces a week-old local copy immediately",corrected?.Lines[0].Words?[1].Seconds==1.3&&handler.Calls==2,"");
        handler.Fail=true;var correctedOffline=await service.ResolveAsync("123",track,connection,default);
        check("offline fallback uses the corrected result after it has been downloaded",correctedOffline?.Lines[0].Words?[1].Seconds==1.3,"");
        using var wrong=JsonDocument.Parse(payload.Replace("\"id\":\"123\"","\"id\":\"999\""));
        check("server result must match the exact requested recording",WordTimingClient.ParseResult(wrong.RootElement.GetProperty("result"),"123",30)==null,"");
        using var invalid=JsonDocument.Parse(payload.Replace("\"length\":6","\"length\":900"));
        check("invalid word spans cannot reach the renderer",WordTimingClient.ParseResult(invalid.RootElement.GetProperty("result"),"123",30)==null,"");
        using var reversed=JsonDocument.Parse(payload.Replace("\"start\":7","\"start\":0"));
        check("overlapping word spans cannot make the highlight move backwards",WordTimingClient.ParseResult(reversed.RootElement.GetProperty("result"),"123",30)==null,"");
        using var prepared=JsonDocument.Parse(payload);
        string first=JsonSerializer.Serialize(new{status="running",revision="1111111111111111",result=prepared.RootElement.GetProperty("result")});
        var progressiveHandler=new Handler(payload){Responses=new Queue<string>([first,payload])};
        using var progressiveHttp=new HttpClient(progressiveHandler);
        var partialStore=new LocalStore(Path.Combine(root,"progressive-timing"));
        bool receivedWhileRunning=false;LyricsResult? fragment=null;
        int positionCalls=0;
        var completed=await new WordTimingClient(progressiveHttp,partialStore).ResolveAsync("123",track,connection,default,update=>
        {
            fragment=update;
            receivedWhileRunning=progressiveHandler.Calls==1&&!Directory.Exists(Path.Combine(partialStore.Root,"word-timings"));
            return Task.CompletedTask;
        },()=>Task.FromResult<WordTimingPlayback?>(new(++positionCalls*2,true)));
        check("running words reach the client before completion without poisoning the full cache",receivedWhileRunning&&fragment?.ServerWordsComplete==false&&completed?.ServerWordsComplete==true,"");
        var positions=progressiveHandler.Bodies.Select(body=>{using var value=JsonDocument.Parse(body);return value.RootElement.GetProperty("playback").GetProperty("position").GetDouble();}).ToArray();
        check("long polls refresh playback metadata without changing the word cache identity",positions.SequenceEqual(new[]{2d,4d})&&Directory.GetFiles(Path.Combine(partialStore.Root,"word-timings")).Length==1,"");
        check("next signed request waits for the server revision instead of polling every ten seconds",progressiveHandler.LastQuery=="?after=1111111111111111&wait=8","");
        var refreshHandler=new Handler(payload){Responses=new Queue<string>([payload.Replace("\"status\":\"ready\"","\"status\":\"ready\",\"refreshing\":true,\"revision\":\"2222222222222222\""),payload])};
        using var refreshHttp=new HttpClient(refreshHandler);bool oldReadyDelivered=false;
        var upgraded=await new WordTimingClient(refreshHttp,new LocalStore(Path.Combine(root,"refresh-ready"))).ResolveAsync("123",track,connection,default,update=>{oldReadyDelivered=update.ServerWordsComplete&&refreshHandler.Calls==1;return Task.CompletedTask;});
        check("a background cache upgrade delivers ready words immediately and keeps waiting for the replacement",oldReadyDelivered&&upgraded?.ServerWordsComplete==true&&refreshHandler.Calls==2&&refreshHandler.LastQuery=="?after=2222222222222222&wait=8","");
        using var noWords=JsonDocument.Parse(payload.Replace("\"words\":[{\"seconds\":5,\"endSeconds\":6,\"start\":0,\"length\":6},{\"seconds\":6,\"endSeconds\":7,\"start\":7,\"length\":6}]","\"words\":[]"));
        var grid=WordTimingClient.ParseResult(noWords.RootElement.GetProperty("result"),"123",30,complete:false);
        check("partial results retain the entire line grid while future words remain unprocessed",grid?.Lines.Length==2&&grid.Lines[1].Words?.Length==0&&!grid.ServerWordsComplete,"");
        using var cancellation=new System.Threading.CancellationTokenSource();
        var cancelHandler=new Handler(payload){Responses=new Queue<string>([first,payload])};using var cancelHttp=new HttpClient(cancelHandler);
        bool canceled=false;
        try{await new WordTimingClient(cancelHttp,new LocalStore(Path.Combine(root,"cancel-progressive"))).ResolveAsync("123",track,connection,cancellation.Token,update=>{cancellation.Cancel();return Task.CompletedTask;});}
        catch(OperationCanceledException){canceled=true;}
        check("changing the song cancels a running fragment subscription before the next request",canceled&&cancelHandler.Calls==1,"");
        foreach(bool timeout in new[]{false,true})
        {
            var recovering=new Handler(payload){Responses=new Queue<string>([first,payload]),FailAt=timeout?-1:2,TimeoutAt=timeout?2:-1};
            using var recoveringHttp=new HttpClient(recovering);var delays=new List<double>();int fragments=0;
            var restored=await new WordTimingClient(recoveringHttp,new LocalStore(Path.Combine(root,"recover-timing-"+timeout)),(duration,token)=>{token.ThrowIfCancellationRequested();delays.Add(duration.TotalMilliseconds);return Task.CompletedTask;})
                .ResolveAsync("123",track,connection,default,update=>{fragments++;return Task.CompletedTask;});
            check((timeout?"long-poll timeout":"transient connection loss")+" preserves the revision and resumes the same fragment subscription",restored?.ServerWordsComplete==true&&recovering.Calls==3&&fragments==1&&recovering.LastQuery=="?after=1111111111111111&wait=8"&&delays.Contains(3000),"");
        }
        var busyHandler=new Handler(payload){Statuses=new Queue<HttpStatusCode>([HttpStatusCode.TooManyRequests,HttpStatusCode.ServiceUnavailable,HttpStatusCode.OK])};
        using var busyHttp=new HttpClient(busyHandler);var busyDelays=new List<double>();
        var busyReady=await new WordTimingClient(busyHttp,new LocalStore(Path.Combine(root,"busy-timing")),(duration,token)=>{busyDelays.Add(duration.TotalMilliseconds);return Task.CompletedTask;}).ResolveAsync("123",track,connection,default);
        check("a busy queue retries with backoff and eventually supplies the same recording",busyReady?.ServerWordsComplete==true&&busyHandler.Calls==3&&busyDelays.SequenceEqual(new[]{3000d,6000d}),"");
        var deniedHandler=new Handler(payload){Statuses=new Queue<HttpStatusCode>([HttpStatusCode.Unauthorized])};
        using var deniedHttp=new HttpClient(deniedHandler);int deniedDelays=0;
        var denied=await new WordTimingClient(deniedHttp,new LocalStore(Path.Combine(root,"denied-timing")),(duration,token)=>{deniedDelays++;return Task.CompletedTask;}).ResolveAsync("123",track,connection,default);
        check("denied authorization stops without repeated server requests",denied==null&&deniedHandler.Calls==1&&deniedDelays==0,"");
        var registrationHandler=new Handler(payload){RegistrationBusyOnce=true};using var registrationHttp=new HttpClient(registrationHandler);
        var registrationDelays=new List<double>();
        var registered=await new WordTimingClient(registrationHttp,new LocalStore(Path.Combine(root,"retry-registration")),(duration,token)=>{registrationDelays.Add(duration.TotalMilliseconds);return Task.CompletedTask;}).ResolveAsync("123",track,connection,default);
        check("a temporary registration failure is retried before requesting words",registered?.ServerWordsComplete==true&&registrationHandler.Registrations==2&&registrationHandler.Calls==1&&registrationDelays.SequenceEqual(new[]{3000d}),"");
        using var retryCancellation=new System.Threading.CancellationTokenSource();
        var backoffHandler=new Handler(payload){TimeoutAt=1};using var backoffHttp=new HttpClient(backoffHandler);bool backoffCanceled=false;
        try
        {
            await new WordTimingClient(backoffHttp,new LocalStore(Path.Combine(root,"cancel-backoff")),(duration,token)=>{retryCancellation.Cancel();return Task.FromCanceled(token);}).ResolveAsync("123",track,connection,retryCancellation.Token);
        }
        catch(OperationCanceledException){backoffCanceled=true;}
        check("changing the track cancels recovery backoff without another request",backoffCanceled&&backoffHandler.Calls==1,"");
        File.SetLastWriteTimeUtc(cachedPath,DateTime.UtcNow.AddDays(-90));
        var cachedRecoveryHandler=new Handler(payload){TimeoutAt=1};using var cachedRecoveryHttp=new HttpClient(cachedRecoveryHandler);
        bool cacheBeforeNetwork=false;var cachedRecoveryDelays=new List<double>();
        var afterCachedTimeout=await new WordTimingClient(cachedRecoveryHttp,local,(duration,token)=>{cachedRecoveryDelays.Add(duration.TotalMilliseconds);return Task.CompletedTask;})
            .ResolveAsync("123",track,connection,default,update=>{cacheBeforeNetwork=cachedRecoveryHandler.Calls==0&&update.Lines[0].Words?[1].Seconds==1.3;return Task.CompletedTask;});
        check("a live subscription shows 90-day-old cached words immediately and still recovers from its first timeout",cacheBeforeNetwork&&afterCachedTimeout?.Lines[0].Words?[1].Seconds==1&&cachedRecoveryHandler.Calls==2&&cachedRecoveryDelays.SequenceEqual(new[]{3000d}),"");
        handler.Fail=true;
        var renamed=track with{Title="ПЕСНЯ",Artist="исполнитель",Duration=30.025};
        var offline=new WordTimingClient(cachedRecoveryHttp,local,(delay,token)=>throw new HttpRequestException());
        cachedRecoveryHandler.Fail=true;
        var reused=await offline.ResolveAsync("123",renamed,connection,default);
        check("recording index survives casing and timestamp jitter",reused?.ServerWordsComplete==true,"");
        foreach(var other in new[]{renamed with{Duration=30.09},externalTrack})
        {
            bool leaked=false;
            try{await offline.ResolveAsync("123",other,connection,default,update=>{leaked=true;return Task.CompletedTask;});}
            catch(HttpRequestException){}
            check("recording index rejects different duration or audio source "+other.Duration,!leaked,"");
        }
        var historyStore=new LocalStore(Path.Combine(root,"timing-history"));
        check("a paused track does not create a played-track history entry",!WordTimingHistory.Remember(historyStore,"recording-a",false)&&!Directory.Exists(Path.Combine(historyStore.Root,"timing-played")),"");
        check("actual playback persists the played-track indicator across sessions",WordTimingHistory.Remember(historyStore,"recording-a",true)&&WordTimingHistory.Remember(new LocalStore(historyStore.Root),"recording-a",false),"");
        check("played history for one recording cannot mark another recording",!WordTimingHistory.Remember(historyStore,"recording-b",false),"");
    }
    private sealed class Handler(string response):HttpMessageHandler
    {
        internal int Calls,Registrations,SignedRequests;internal bool Fail;
        internal Queue<string>? Responses;internal string LastQuery="";
        internal int FailAt=-1,TimeoutAt=-1;internal Queue<HttpStatusCode>? Statuses;
        internal bool RegistrationBusyOnce;
        internal List<string> Bodies=[];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,System.Threading.CancellationToken token)
        {
            if(Fail)throw new HttpRequestException("network must not be used for cached results");
            if(request.Headers.Authorization==null&&request.Headers.Contains("X-Ostrovok-Signature"))SignedRequests++;
            if(request.RequestUri!.AbsolutePath=="/v1/devices/register")
            {Registrations++;return new(RegistrationBusyOnce&&Registrations==1?HttpStatusCode.ServiceUnavailable:HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new{deviceId=request.Headers.GetValues("X-Ostrovok-Device").Single(),status="active"}))};}
            Calls++;LastQuery=request.RequestUri.Query;Bodies.Add(await request.Content!.ReadAsStringAsync(token));
            if(Calls==FailAt)throw new HttpRequestException("fixture connection loss");
            if(Calls==TimeoutAt)throw new TaskCanceledException("fixture request timeout");
            var status=Statuses?.Count>0?Statuses.Dequeue():HttpStatusCode.OK;
            return new(status){Content=new StringContent(status==HttpStatusCode.OK&&Responses?.Count>0?Responses.Dequeue():response)};
        }
    }
}
