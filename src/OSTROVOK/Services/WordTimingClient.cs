using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace OSTROVOK.Services;

internal sealed record WordTimingConnection(string Endpoint="",bool Enabled=false);
internal sealed record WordTimingPlayback(double Position,bool Playing);
internal sealed class WordTimingClient(HttpClient http,LocalStore store,Func<TimeSpan,CancellationToken,Task>? wait=null)
{
    private const int LongPollSeconds=8;
    internal static bool ValidEndpoint(Uri endpoint)=>endpoint.Scheme=="https"||endpoint.Scheme=="http"&&endpoint.IsLoopback;
    internal static string RequestJson(string id,LyricTrack track,WordTimingPlayback? playback=null)
    {
        var metadata=new Dictionary<string,object>{{"provider","yandex"},{"id",id},{"title",track.Title},{"artist",track.Artist},{"duration",track.Duration}};
        if(track.AudioSource is {} source)metadata["source"]=new{provider=source.Provider,id=source.Id,sha256=source.Sha256};
        return playback!=null&&double.IsFinite(playback.Position)&&playback.Position>=0&&playback.Position<=track.Duration
            ?JsonSerializer.Serialize(new{track=metadata,playback=new{position=playback.Position,playing=playback.Playing}})
            :JsonSerializer.Serialize(new{track=metadata});
    }
    private sealed record RecordingIndex(double Duration,string Hash);
    private static string Digest(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string IndexPath(Uri endpoint,string id,LyricTrack track)=>
        "word-timings/index/"+Digest(endpoint.AbsoluteUri+"\nyandex\n"+id+"\n"+track.AudioSource?.Fingerprint)+".json";

    private void RememberRecording(Uri endpoint,string id,LyricTrack track,string cache)
    {
        try
        {
            Directory.CreateDirectory(Path.Combine(store.Root,"word-timings","index"));
            store.Save(IndexPath(endpoint,id,track),new RecordingIndex(track.Duration,Path.GetFileNameWithoutExtension(cache)));
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {
            App.Diagnostics?.Error(DiagnosticArea.Storage,ex);
        }
    }

    private LyricsResult? ReadWords(string path, string id)
    {
        var result=store.Load<LyricsResult?>(path,()=>null);
        if(result?.Lines is not {Length:>0} || result.PlainText==null ||
           result.Lines.Any(line=>line?.Text==null || line.Words?.Any(w=>w==null)==true) ||
           !result.Lines.Any(line=>line.Words is {Length:>0}) || !LyricsIntegrity.Accepted(result,id))return null;
        return result with{ServerWordsComplete=true};
    }

    internal async Task<LyricsResult?> ResolveAsync(string id,LyricTrack track,WordTimingConnection connection,CancellationToken cancellation,Func<LyricsResult,Task>? onUpdate=null,Func<Task<WordTimingPlayback?>>? playback=null)
    {
        if(!connection.Enabled||!Uri.TryCreate(connection.Endpoint,UriKind.Absolute,out var endpoint)||!ValidEndpoint(endpoint)||!string.IsNullOrEmpty(endpoint.UserInfo)||id.Length==0||!id.All(char.IsAsciiDigit))return null;
        string request=RequestJson(id,track);
        string cache="word-timings/"+Digest(endpoint.AbsoluteUri+"\n"+request)+".json";
        var index=store.Load<RecordingIndex?>(IndexPath(endpoint,id,track),()=>null);
        LyricsResult? cached=null;
        if(index?.Hash is {Length:64} hash && hash.All(char.IsAsciiHexDigit) &&
           Math.Abs(index.Duration-track.Duration)<=.05)
            cached=ReadWords("word-timings/"+hash+".json",id);
        if(cached==null)
        {
            cached=ReadWords(cache,id);
            if(cached!=null)RememberRecording(endpoint,id,track,cache);
        }
        cancellation.ThrowIfCancellationRequested();
        if(cached!=null&&onUpdate!=null)await onUpdate(cached);
        try{return await ResolveOnlineAsync(id,track,endpoint,request,cache,cached!=null,cancellation,onUpdate,playback);}
        catch(HttpRequestException)when(cached!=null){return cached;}
        catch(OperationCanceledException)when(!cancellation.IsCancellationRequested&&cached!=null){return cached;}
    }
    private Task PauseAsync(TimeSpan duration,CancellationToken cancellation)=>(wait??Task.Delay)(duration,cancellation);
    private async Task<byte[]?> ReadReplyAsync(HttpRequestMessage message,CancellationToken cancellation)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        if(http.Timeout>TimeSpan.Zero)deadline.CancelAfter(http.Timeout);
        var token=deadline.Token;
        using var response=await http.SendAsync(message,HttpCompletionOption.ResponseHeadersRead,token);
        if((int)response.StatusCode is 408 or 429 or >=500)
            throw new HttpRequestException("Temporary timing service response",null,response.StatusCode);
        if(!response.IsSuccessStatusCode||response.Content.Headers.ContentLength>2_000_000)return null;
        using var stream=await response.Content.ReadAsStreamAsync(token);
        using var buffer=new MemoryStream();byte[] part=new byte[8192];int count;
        while((count=await stream.ReadAsync(part,token))>0){if(buffer.Length+count>2_000_000)return null;await buffer.WriteAsync(part.AsMemory(0,count),token);}
        return buffer.ToArray();
    }
    private async Task<LyricsResult?> ResolveOnlineAsync(string id,LyricTrack track,Uri endpoint,string request,string cache,bool hasCached,CancellationToken cancellation,Func<LyricsResult,Task>? onUpdate,Func<Task<WordTimingPlayback?>>? playback)
    {
        DeviceIdentity? identity=null;string revision="";string delivered="";int failures=0;
        var elapsed=System.Diagnostics.Stopwatch.StartNew();
        for(int attempt=0;attempt<400&&elapsed.Elapsed<TimeSpan.FromMinutes(10);attempt++)
        {
            var started=System.Diagnostics.Stopwatch.StartNew();
            string path="v1/resolve"+(revision.Length==16?"?after="+revision+"&wait="+LongPollSeconds:"");
            var position=playback==null?null:await playback();
            byte[]? reply;
            try
            {
                identity??=await DeviceAuthorization.RegisterAsync(http,endpoint,store.Root,cancellation);if(identity==null)return null;
                using var message=DeviceAuthorization.SignedRequest(identity,endpoint,path,position==null?request:RequestJson(id,track,position));
                reply=await ReadReplyAsync(message,cancellation);failures=0;
            }
            catch(Exception error)when(!cancellation.IsCancellationRequested&&(error is HttpRequestException or OperationCanceledException))
            {
                if(hasCached&&onUpdate==null&&delivered.Length==0)throw;
                failures=Math.Min(5,failures+1);
                await PauseAsync(TimeSpan.FromMilliseconds(Math.Min(20_000,3000*(1<<Math.Min(3,failures-1)))),cancellation);
                continue;
            }
            if(reply==null)return null;
            using var document=JsonDocument.Parse(reply);
            var root=document.RootElement;string? status=root.GetProperty("status").GetString();
            string nextRevision=root.TryGetProperty("revision",out var version)?version.GetString()??"":"";
            if(nextRevision.Length==16&&nextRevision.All(x=>x is >= '0' and <= '9' or >= 'a' and <= 'f'))revision=nextRevision;
            if(status=="running"&&!hasCached&&onUpdate!=null&&root.TryGetProperty("result",out var partial)&&partial.ValueKind==JsonValueKind.Object)
            {
                string content=partial.GetRawText();
                if(content!=delivered)
                {
                    var update=ParseResult(partial,id,track.Duration,complete:false,source:track.AudioSource);
                    if(update!=null){await onUpdate(update);delivered=content;}
                }
            }
            bool refreshing=status=="ready"&&root.TryGetProperty("refreshing",out var upgrade)&&upgrade.ValueKind==JsonValueKind.True;
            if(status=="ready")
            {
                var result=ParseResult(root.GetProperty("result"),id,track.Duration,source:track.AudioSource);
                if(result==null)return null;
                string content=root.GetProperty("result").GetRawText();
                if(!refreshing||content!=delivered){Directory.CreateDirectory(Path.Combine(store.Root,"word-timings"));if(store.Save(cache,result))RememberRecording(endpoint,id,track,cache);}
                if(!refreshing)return result;
                if(onUpdate!=null&&content!=delivered)await onUpdate(result);
                delivered=content;
            }
            if(status is not ("queued" or "running")&&!refreshing)return null;
            // Long polling returns as soon as the server publishes a fragment.
            // Limit immediate retries as well, staying below the device request quota.
            // Only accelerate the first two revision-aware long polls. Empty polling keeps its normal limit.
            int minimumMs=attempt<2 && revision.Length==16 && position?.Playing==true && !hasCached ? 350 : 1500;
            var remaining=TimeSpan.FromMilliseconds(minimumMs)-started.Elapsed;
            if(remaining>TimeSpan.Zero)await PauseAsync(remaining,cancellation);
        }
        return null;
    }
    internal static LyricsResult? ParseResult(JsonElement result,string id,double duration,bool complete=true,ExternalAudioSource? source=null)
    {
        if(result.TryGetProperty("sourceTextSHA256",out var sourceHash)&&sourceHash.ValueKind==JsonValueKind.String&&sourceHash.GetString()=="09f552d989eb5506e7c0ba1b38b6b20e150dd3157b3c832f3511a7eac8b8ce99")return null;
        var owner=result.GetProperty("track");
        if(owner.GetProperty("provider").GetString()!="yandex"||owner.GetProperty("id").GetString()!=id||Math.Abs(owner.GetProperty("duration").GetDouble()-duration)>.05)return null;
        var actualSource=owner.TryGetProperty("source",out var audioSource)?ExternalAudioSource.Parse(audioSource):null;
        if(owner.TryGetProperty("source",out _)&&actualSource==null)return null;
        if(source?.Fingerprint!=actualSource?.Fingerprint)return null;
        var lines=new List<LyricLine>();double previous=-1;
        foreach(var line in result.GetProperty("lines").EnumerateArray())
        {
            double start=line.GetProperty("start").GetDouble(),end=line.GetProperty("end").GetDouble();string text=line.GetProperty("text").GetString()??"";
            if(!double.IsFinite(start+end)||start<previous||start<0||end<=start||end>duration+.5||text.Length>1000)return null;
            var words=new List<LyricWord>();double previousWord=start-.15;int previousCharacter=0;
            foreach(var word in line.GetProperty("words").EnumerateArray())
            {
                double when=word.GetProperty("seconds").GetDouble(),until=word.GetProperty("endSeconds").GetDouble();int offset=word.GetProperty("start").GetInt32(),length=word.GetProperty("length").GetInt32();
                if(!double.IsFinite(when+until)||when<previousWord-.02||until<=when||when<start-.15||until>end+.15||offset<previousCharacter||length<=0||offset>text.Length-length)return null;
                bool estimated=false;
                if(word.TryGetProperty("estimated",out var approximation))
                {
                    if(approximation.ValueKind is not (JsonValueKind.True or JsonValueKind.False))return null;
                    estimated=approximation.GetBoolean();
                }
                words.Add(new(when,offset,length,until,estimated));previousWord=until;previousCharacter=offset+length;
            }
            lines.Add(new(start,text,end,words.ToArray()));previous=start;
            if(lines.Count>500)return null;
        }
        bool growing=result.TryGetProperty("growingGrid",out var grid)&&grid.ValueKind==JsonValueKind.True;
        var parsed=new LyricsResult("Сервер · метки слов",lines.ToArray(),ServerWordsComplete:complete,ServerGrowingGrid:growing);
        if (complete && result.TryGetProperty("vocalAudit",out var audit) && audit.ValueKind==JsonValueKind.Object &&
            audit.TryGetProperty("status",out var state) && state.ValueEquals("replace") &&
            audit.TryGetProperty("before",out var before) && before.ValueKind==JsonValueKind.String &&
            audit.TryGetProperty("after",out var after) && after.ValueKind==JsonValueKind.String &&
            after.GetString()==LyricsIntegrity.Edition(parsed))
            parsed=parsed with { ReplacedEdition=before.GetString(), VerifiedEdition=after.GetString() };
        return lines.Count==0||!lines.Any(line=>line.Words?.Length>0)||!LyricsIntegrity.Accepted(parsed,id)?null:parsed;
    }
}
