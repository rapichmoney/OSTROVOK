using System.Collections.Concurrent;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace DesktopIsland.Services;
internal sealed class DeviceAuthorization
{
    private static readonly ConcurrentDictionary<string,Lazy<DeviceIdentity>> identities=new();
    private static readonly ConcurrentDictionary<string,SemaphoreSlim> gates=new();
    private static readonly ConcurrentDictionary<string,byte> registered=new();
    internal static DeviceIdentity Identity(string root)=>identities.GetOrAdd(root,static path=>new Lazy<DeviceIdentity>(()=>DeviceIdentity.LoadOrCreate(path),LazyThreadSafetyMode.ExecutionAndPublication)).Value;
    internal static HttpRequestMessage SignedRequest(DeviceIdentity identity,Uri endpoint,string path,string json)
    {
        byte[] body=Encoding.UTF8.GetBytes(json);
        var message=new HttpRequestMessage(HttpMethod.Post,new Uri(endpoint,path)){Content=new ByteArrayContent(body)};
        message.Content.Headers.ContentType=new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        identity.Sign(message,body);return message;
    }
    internal static async Task<DeviceIdentity?> RegisterAsync(HttpClient http,Uri endpoint,string root,CancellationToken cancellation)
    {
        var identity=Identity(root);string key=endpoint.AbsoluteUri+"\n"+identity.Id;
        if(registered.ContainsKey(key))return identity;
        var gate=gates.GetOrAdd(key,static _=>new SemaphoreSlim(1,1));await gate.WaitAsync(cancellation);
        try
        {
            if(registered.ContainsKey(key))return identity;
            using var request=SignedRequest(identity,endpoint,"v1/devices/register",JsonSerializer.Serialize(new{publicKey=identity.PublicKey}));
            using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancellation);
            if((int)response.StatusCode is 408 or 429 or >=500)
                throw new HttpRequestException("Temporary timing registration response",null,response.StatusCode);
            if(!response.IsSuccessStatusCode||response.Content.Headers.ContentLength>4096)return null;
            using var stream=await response.Content.ReadAsStreamAsync(cancellation);
            using var buffer=new MemoryStream();byte[] part=new byte[1024];int count;
            while((count=await stream.ReadAsync(part,cancellation))>0){if(buffer.Length+count>4096)return null;await buffer.WriteAsync(part.AsMemory(0,count),cancellation);}
            using var data=JsonDocument.Parse(buffer.ToArray());
            if(data.RootElement.GetProperty("deviceId").GetString()!=identity.Id||data.RootElement.GetProperty("status").GetString()!="active")return null;
            registered[key]=0;return identity;
        }
        finally{gate.Release();}
    }
}
