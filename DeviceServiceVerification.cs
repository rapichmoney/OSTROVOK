using System.Net;
using System.Net.Http;
using System.Text.Json;
using DesktopIsland.Services;

namespace DesktopIsland;
internal static class DeviceServiceVerification
{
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
