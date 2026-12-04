using System.Net;
using System.Net.Http;
using System.Text.Json;
using DesktopIsland.Services;

namespace DesktopIsland;
internal static class DeviceServiceVerification
{
    internal static async Task<int> RunRefreshAsync(string[] args)
    {
        string Arg(string name)=>args.SkipWhile(value=>value!=name).Skip(1).First();
        var checks=new List<object>();int failures=0;double? repeatedWord=null;
        void Check(string name,bool pass){checks.Add(new{name,pass});if(!pass)failures++;}
        try
        {
            var store=new LocalStore();var connection=store.Load("word-timing-server.json",()=>new WordTimingConnection());
            using var input=JsonDocument.Parse(File.ReadAllText(Arg("--track")));var owner=input.RootElement;
            string id=owner.GetProperty("id").GetString()!;
            var track=new LyricTrack(owner.GetProperty("title").GetString()!,owner.GetProperty("artist").GetString()!,"",owner.GetProperty("duration").GetDouble());
            var endpoint=new Uri(connection.Endpoint);
            using var http=new HttpClient(new SocketsHttpHandler{UseProxy=!endpoint.IsLoopback}){Timeout=TimeSpan.FromSeconds(15),MaxResponseContentBufferSize=2_000_000};
            var identity=await DeviceAuthorization.RegisterAsync(http,endpoint,store.Root,default);
            using var request=DeviceAuthorization.SignedRequest(identity!,endpoint,"v1/resolve",WordTimingClient.RequestJson(id,track));
            using var response=await http.SendAsync(request);response.EnsureSuccessStatusCode();string json=await response.Content.ReadAsStringAsync();
            using var document=JsonDocument.Parse(json);var root=document.RootElement;
            Check("live server has a completed recording",root.GetProperty("status").GetString()=="ready");
            var expected=WordTimingClient.ParseResult(root.GetProperty("result"),id,track.Duration);
            var actual=await new WordTimingClient(http,store).ResolveAsync(id,track,connection,default);
            Check("real client receives the same current words as the live server",actual!=null&&JsonSerializer.Serialize(actual)==JsonSerializer.Serialize(expected));
            Check("downloaded timings remain marked as completed",actual?.ServerWordsComplete==true);
            if(id=="22771")
            {
                repeatedWord=actual?.Lines.FirstOrDefault(line=>Math.Abs(line.Seconds-146.16)<.01)?.Words?.ElementAtOrDefault(3)?.Seconds;
                Check("Du Hast repeats du at the corrected acoustic onset",repeatedWord is >149.8 and <149.95);
                Check("Du Hast server result identifies German phonetic alignment",root.GetProperty("result").GetProperty("language").GetString()=="de"&&root.GetProperty("result").GetProperty("alignment").GetString()=="torchaudio-2.5-voxpopuli-de");
            }
            if(args.Contains("--timing-result"))File.WriteAllText(Arg("--timing-result"),json);
            File.WriteAllText(Arg("--report"),JsonSerializer.Serialize(new{failures,repeatedWord,checks},new JsonSerializerOptions{WriteIndented=true}));
        }
        catch(Exception error){File.WriteAllText(Arg("--report"),JsonSerializer.Serialize(new{failures=++failures,error=error.ToString(),checks},new JsonSerializerOptions{WriteIndented=true}));}
        return failures==0?0:1;
    }
    internal static async Task<int> RunProgressiveAsync(string[] args)
    {
        string Arg(string name)=>args.SkipWhile(value=>value!=name).Skip(1).First();
        var checks=new List<object>();int failures=0,fragments=0,firstLines=0;double first=-1,firstUsable=-1;
        void Check(string name,bool pass){checks.Add(new{name,pass});if(!pass)failures++;}
        try
        {
            var store=new LocalStore();var connection=store.Load("word-timing-server.json",()=>new WordTimingConnection());
            using var trackFile=JsonDocument.Parse(File.ReadAllText(Arg("--track")));var value=trackFile.RootElement;
            string id=value.GetProperty("id").GetString()!;
            var track=new LyricTrack(value.GetProperty("title").GetString()!,value.GetProperty("artist").GetString()!,"",value.GetProperty("duration").GetDouble(),value.TryGetProperty("source",out var audioSource)?ExternalAudioSource.Parse(audioSource):null);
            using var http=new HttpClient(new SocketsHttpHandler{UseProxy=!new Uri(connection.Endpoint).IsLoopback}){Timeout=TimeSpan.FromSeconds(15)};
            var identity=await DeviceAuthorization.RegisterAsync(http,new Uri(connection.Endpoint),store.Root,default);
            using(var probe=DeviceAuthorization.SignedRequest(identity!,new Uri(connection.Endpoint),"v1/resolve",WordTimingClient.RequestJson(id,track)))
            using(var response=await http.SendAsync(probe))
            {
                if(!response.IsSuccessStatusCode)throw new InvalidOperationException("Timing service rejected the live probe: "+(int)response.StatusCode+" "+await response.Content.ReadAsStringAsync());
            }
            var service=new WordTimingClient(http,store);var clock=System.Diagnostics.Stopwatch.StartNew();
            var accepted=new Dictionary<(double,string),LyricWord[]>();bool immutable=true,partialOnly=true;
            var result=await service.ResolveAsync(id,track,connection,default,partial=>
            {
                if(first<0){first=clock.Elapsed.TotalSeconds;firstLines=partial.Lines.Length;}
                if(firstUsable<0&&new PendingWordTimings().Stage("progress-check",null,partial,clock.Elapsed.TotalSeconds))firstUsable=clock.Elapsed.TotalSeconds;
                fragments++;partialOnly&=!partial.ServerWordsComplete;
                foreach(var line in partial.Lines.Where(line=>line.Words?.Length>0))
                {
                    var key=(line.Seconds,line.Text);
                    if(accepted.TryGetValue(key,out var words))immutable&=words.SequenceEqual(line.Words!);
                    accepted[key]=line.Words!;
                }
                return Task.CompletedTask;
            });
            double total=clock.Elapsed.TotalSeconds;
            Check("real recording provides partial words before the complete result",fragments>0&&first<total&&partialOnly);
            Check("an early fragment can be applied at an upcoming playback boundary",firstUsable>=0&&firstUsable<total);
            Check("complete result is explicitly marked for the small synchronization indicator",result?.ServerWordsComplete==true);
            if(result!=null)foreach(var line in result.Lines.Where(line=>line.Words?.Length>0))if(accepted.TryGetValue((line.Seconds,line.Text),out var words))immutable&=words.SequenceEqual(line.Words!);
            Check("previously accepted real word times stay identical across fragments and final result",immutable&&accepted.Count>0);
            clock.Restart();var cached=await service.ResolveAsync(id,track,connection,default);double cacheMs=clock.Elapsed.TotalMilliseconds;
            Check("complete real result is reused from the local cache",cached?.ServerWordsComplete==true&&cacheMs<1000);
            File.WriteAllText(Arg("--report"),JsonSerializer.Serialize(new{failures,firstPartialSeconds=first,firstUsableSeconds=firstUsable,firstLines,totalSeconds=total,fragments,cacheMs,checks},new JsonSerializerOptions{WriteIndented=true}));
            return failures==0?0:1;
        }
        catch(Exception error){File.WriteAllText(Arg("--report"),JsonSerializer.Serialize(new{failures=failures+1,error=error.ToString(),checks},new JsonSerializerOptions{WriteIndented=true}));return 1;}
    }
    internal static async Task<int> RunAsync(string[] args)
    {
        string Arg(string name)=>args.SkipWhile(x=>x!=name).Skip(1).First();
        var checks=new List<object>();int failures=0;
        void Check(string name,bool pass){checks.Add(new{name,pass});if(!pass)failures++;}
        try
        {
            var store=new LocalStore();var connection=store.Load("word-timing-server.json",()=>new WordTimingConnection());
            var endpoint=new Uri(args.Contains("--endpoint")?Arg("--endpoint"):connection.Endpoint);
            if(!WordTimingClient.ValidEndpoint(endpoint))throw new InvalidOperationException("HTTPS or a private loopback endpoint required");
            using var http=new HttpClient(new SocketsHttpHandler{UseProxy=!endpoint.IsLoopback}){Timeout=TimeSpan.FromSeconds(15)};
            var identity=await DeviceAuthorization.RegisterAsync(http,endpoint,store.Root,default);
            Check("VDS registers the actual Windows-protected installation key",identity!=null);
            if(identity==null)throw new InvalidOperationException("Device registration rejected");
            var saved=DeviceIdentity.LoadOrCreate(store.Root);
            using(saved)Check("subsequent Windows identity loads keep the registered device ID",identity.Id==saved.Id);
            string body=JsonSerializer.Serialize(new{track=JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Arg("--track")))});
            using var signed=DeviceAuthorization.SignedRequest(identity,endpoint,"v1/resolve",body);
            using var replay=new HttpRequestMessage(HttpMethod.Post,signed.RequestUri){Content=new StringContent(body,System.Text.Encoding.UTF8,"application/json")};
            foreach(var header in signed.Headers)replay.Headers.TryAddWithoutValidation(header.Key,header.Value);
            using var response=await http.SendAsync(signed);Check("VDS accepts an actual signed app request",response.IsSuccessStatusCode);
            using var rejected=await http.SendAsync(replay);Check("VDS rejects replay of the exact same app request",rejected.StatusCode==HttpStatusCode.Unauthorized);
            using var unsigned=new HttpRequestMessage(HttpMethod.Post,signed.RequestUri){Content=new StringContent(body,System.Text.Encoding.UTF8,"application/json")};
            unsigned.Headers.Add("X-Ostrovok-Device",identity.Id);
            using var noKey=await http.SendAsync(unsigned);Check("knowing the device ID alone does not authorize a VDS request",noKey.StatusCode==HttpStatusCode.Unauthorized);
            using var content=JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            string? status=content.RootElement.GetProperty("status").GetString();
            Check("existing track cache remains readable after authentication migration",status is "ready" or "queued" or "running");
            File.WriteAllText(Arg("--report"),JsonSerializer.Serialize(new{failures,deviceId=identity.Id,status,checks},new JsonSerializerOptions{WriteIndented=true}));
            return failures==0?0:1;
        }
        catch(Exception error)
        {
            File.WriteAllText(Arg("--report"),JsonSerializer.Serialize(new{failures=failures+1,error=error.ToString(),checks},new JsonSerializerOptions{WriteIndented=true}));return 1;
        }
    }
}
