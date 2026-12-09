using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace OSTROVOK.Services;

internal sealed record OverlayResponse(byte[] Body, string Type = "application/json; charset=utf-8", int Status = 200);
internal sealed record OverlayControl(string Command, double Value, string Owner);

// Loopback TCP avoids a Windows HTTP URL reservation or an elevated installer.
internal sealed class BrowserOverlayServer(Func<string,Task<OverlayResponse>> read, Func<OverlayControl,Task<bool>> control) : IDisposable
{
    internal const int DefaultPort = 17843;
    private readonly CancellationTokenSource stop = new();
    private readonly SemaphoreSlim clients = new(8);
    private readonly SemaphoreSlim commands = new(1);
    private readonly string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    private TcpListener? listener;
    internal string Key => key;
    internal string Address => "http://127.0.0.1:" + Port + "/";
    internal int Port {get;private set;}
    internal void Start(int port = DefaultPort)
    {
        listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start(8); Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = AcceptAsync();
    }
    private async Task AcceptAsync()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var client = await listener!.AcceptTcpClientAsync(stop.Token);
                if (!clients.Wait(0)) { client.Dispose(); continue; }
                _ = HandleAsync(client);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }
    private bool LocalAuthority(string value) => value == "127.0.0.1:" + Port || value == "localhost:" + Port;
    private async Task HandleAsync(TcpClient client)
    {
        using(client)
        using(var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                var stream = client.GetStream(); var token = timeout.Token;
                var header = new List<byte>(); var one = new byte[1];
                while(header.Count < 8192)
                {
                    if(await stream.ReadAsync(one, token) == 0) return;
                    header.Add(one[0]);
                    int n=header.Count;
                    if(n>=4 && header[n-4]==13 && header[n-3]==10 && header[n-2]==13 && header[n-1]==10)break;
                }
                if(header.Count>=8192){await SendAsync(stream,new([],Status:431),token);return;}
                var lines=Encoding.ASCII.GetString(header.ToArray()).Split("\r\n");
                var first=lines[0].Split(' ');
                if(first.Length!=3||first[2] is not ("HTTP/1.1" or "HTTP/1.0")){await SendAsync(stream,new([],Status:400),token);return;}
                var headers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                foreach(string line in lines.Skip(1).Where(x=>x.Length>0))
                {
                    int colon=line.IndexOf(':');
                    if(colon<1||!headers.TryAdd(line[..colon],line[(colon+1)..].Trim())){await SendAsync(stream,new([],Status:400),token);return;}
                }
                if(!headers.TryGetValue("Host",out var host)||!LocalAuthority(host)||headers.ContainsKey("Transfer-Encoding"))
                {await SendAsync(stream,new([],Status:403),token);return;}
                string path=first[1].Split('?')[0]; OverlayResponse response;
                if(first[0]=="GET")
                {
                    if(headers.TryGetValue("Sec-Fetch-Site",out var site)&&site is "cross-site")response=new([],Status:403);
                    else if(path is "/" or "/overlay.js" or "/font.ttf" or "/api/state" or "/api/lyrics" or "/artwork") response=await read(path).WaitAsync(token);
                    else response=new([],Status:404);
                }
                else if(first[0]=="POST"&&path=="/api/control")
                {
                    if(!headers.TryGetValue("Origin",out var origin)||origin!="http://"+host
                       ||!headers.TryGetValue("X-OSTROVOK-Key",out var supplied)||supplied!=key
                       ||!headers.TryGetValue("Content-Type",out var type)||!type.StartsWith("application/json",StringComparison.OrdinalIgnoreCase))
                        response=new([],Status:403);
                    else if(!headers.TryGetValue("Content-Length",out var size)||!int.TryParse(size,out int length)||length is <2 or >1024)
                        response=new([],Status:400);
                    else if(!commands.Wait(0))response=new([],Status:429);
                    else
                    {
                        try
                        {
                            var body=new byte[length];await stream.ReadExactlyAsync(body,token);
                            using var json=JsonDocument.Parse(body);var root=json.RootElement;
                            string command=root.GetProperty("command").GetString()??"",owner=root.GetProperty("owner").GetString()??"";
                            double value=root.TryGetProperty("value",out var number)?number.GetDouble():0;
                            if(command is not ("toggle" or "next" or "previous" or "seek" or "volume" or "like" or "dislike")||!double.IsFinite(value)||owner.Length>2000)response=new([],Status:400);
                            else response=new([],Status:await control(new(command,value,owner))?204:409);
                        }
                        finally{commands.Release();}
                    }
                }
                else response=new([],Status:405);
                await SendAsync(stream,response,token);
            }
            catch(Exception ex) when(ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException) { }
            finally{clients.Release();}
        }
    }
    private static async Task SendAsync(NetworkStream stream,OverlayResponse response,CancellationToken token)
    {
        string headers=$"HTTP/1.1 {response.Status} Response\r\nContent-Type: {response.Type}\r\nContent-Length: {response.Body.Length}\r\nConnection: close\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\nContent-Security-Policy: default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(headers),token);
        await stream.WriteAsync(response.Body,token);
    }
    internal static byte[] Asset(string name)
    {
        using var input=typeof(BrowserOverlayServer).Assembly.GetManifestResourceStream("OSTROVOK.Services."+name)??throw new InvalidOperationException("Missing overlay resource");
        using var output=new MemoryStream();input.CopyTo(output);return output.ToArray();
    }
    public void Dispose(){stop.Cancel();listener?.Stop();}
}
