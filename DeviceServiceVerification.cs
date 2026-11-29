using System.Net;
using System.Net.Http;
using System.Text.Json;
using DesktopIsland.Services;

namespace DesktopIsland;
internal static class DeviceServiceVerification
{
    internal static async Task<int> RunProgressiveAsync(string[] args)
    {
        string Arg(string name)=>args.SkipWhile(value=>value!=name).Skip(1).First();
        var checks=new List<object>();int failures=0,fragments=0;double first=-1;
        void Check(string name,bool pass){checks.Add(new{name,pass});if(!pass)failures++;}
        try
        {
            var store=new LocalStore();var connection=store.Load("word-timing-server.json",()=>new WordTimingConnection());
            using var trackFile=JsonDocument.Parse(File.ReadAllText(Arg("--track")));var value=trackFile.RootElement;
            string id=value.GetProperty("id").GetString()!;
            var track=new LyricTrack(value.GetProperty("title").GetString()!,value.GetProperty("artist").GetString()!,"",value.GetProperty("duration").GetDouble());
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
                if(first<0)first=clock.Elapsed.TotalSeconds;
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
            Check("complete result is explicitly marked for the small synchronization indicator",result?.ServerWordsComplete==true);
            if(result!=null)foreach(var line in result.Lines.Where(line=>line.Words?.Length>0))if(accepted.TryGetValue((line.Seconds,line.Text),out var words))immutable&=words.SequenceEqual(line.Words!);
            Check("previously accepted real word times stay identical across fragments and final result",immutable&&accepted.Count>0);
            clock.Restart();var cached=await service.ResolveAsync(id,track,connection,default);double cacheMs=clock.Elapsed.TotalMilliseconds;
            Check("complete real result is reused from the local cache",cached?.ServerWordsComplete==true&&cacheMs<1000);
            File.WriteAllText(Arg("--report"),JsonSerializer.Serialize(new{failures,firstPartialSeconds=first,totalSeconds=total,fragments,cacheMs,checks},new JsonSerializerOptions{WriteIndented=true}));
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
