using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace DesktopIsland.Services;

internal sealed record WordTimingConnection(string Endpoint="",string Token="",bool Enabled=false);
internal sealed class WordTimingClient(HttpClient http,LocalStore store)
{
    internal static bool ValidEndpoint(Uri endpoint)=>endpoint.Scheme=="https"||endpoint.Scheme=="http"&&endpoint.IsLoopback;
    internal static string RequestJson(string id,LyricTrack track)=>JsonSerializer.Serialize(new{track=new{provider="yandex",id,title=track.Title,artist=track.Artist,duration=track.Duration}});
    internal async Task<LyricsResult?> ResolveAsync(string id,LyricTrack track,WordTimingConnection connection,CancellationToken cancellation)
    {
        if(!connection.Enabled||!Uri.TryCreate(connection.Endpoint,UriKind.Absolute,out var endpoint)||!ValidEndpoint(endpoint)||!string.IsNullOrEmpty(endpoint.UserInfo)||string.IsNullOrWhiteSpace(connection.Token)||connection.Token.Length<20||connection.Token.Any(char.IsWhiteSpace)||id.Length==0||!id.All(char.IsAsciiDigit))return null;
        string request=RequestJson(id,track);
        string cache="word-timings/"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(endpoint.AbsoluteUri+"\n"+request)))+".json";
        var cached=File.GetLastWriteTimeUtc(Path.Combine(store.Root,cache))>DateTime.UtcNow.AddDays(-7)?store.Load<LyricsResult?>(cache,()=>null):null;if(cached!=null)return cached;
        for(int attempt=0;attempt<60;attempt++)
        {
            using var message=new HttpRequestMessage(HttpMethod.Post,new Uri(endpoint,"v1/resolve"));
            message.Headers.Authorization=new AuthenticationHeaderValue("Bearer",connection.Token);
            message.Content=new StringContent(request,Encoding.UTF8,"application/json");
            using var response=await http.SendAsync(message,HttpCompletionOption.ResponseHeadersRead,cancellation);
            if(!response.IsSuccessStatusCode)return null;
            if(response.Content.Headers.ContentLength>2_000_000)return null;
            using var stream=await response.Content.ReadAsStreamAsync(cancellation);
            using var buffer=new MemoryStream();byte[] part=new byte[8192];int count;
            while((count=await stream.ReadAsync(part,cancellation))>0){if(buffer.Length+count>2_000_000)return null;await buffer.WriteAsync(part.AsMemory(0,count),cancellation);}
            using var document=JsonDocument.Parse(buffer.ToArray());
            var root=document.RootElement;string? status=root.GetProperty("status").GetString();
            if(status=="ready")
            {
                var result=ParseResult(root.GetProperty("result"),id,track.Duration);
                if(result!=null){Directory.CreateDirectory(Path.Combine(store.Root,"word-timings"));store.Save(cache,result);}
                return result;
            }
            if(status is not ("queued" or "running"))return null;
            await Task.Delay(attempt<3?2000:10000,cancellation);
        }
        return null;
    }
    internal static LyricsResult? ParseResult(JsonElement result,string id,double duration)
    {
        var owner=result.GetProperty("track");
        if(owner.GetProperty("provider").GetString()!="yandex"||owner.GetProperty("id").GetString()!=id||Math.Abs(owner.GetProperty("duration").GetDouble()-duration)>.05)return null;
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
                words.Add(new(when,offset,length,until));previousWord=until;previousCharacter=offset+length;
            }
            if(words.Count==0)return null;
            lines.Add(new(start,text,end,words.ToArray()));previous=start;
            if(lines.Count>500)return null;
        }
        return lines.Count==0?null:new("Сервер · метки слов",lines.ToArray());
    }
}
