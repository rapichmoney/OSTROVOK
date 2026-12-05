using System.Text.Json;
using System.Threading;

namespace DesktopIsland.Services;

internal sealed record YandexClip(string TrackId,string ClipId,string Title,double Duration,Uri Stream);

public sealed partial class YandexLyricsBridge
{
    private static readonly string clipBootstrap=ReadClipResource("YandexClips.js");
    internal static string ReadClipResource(string name)
    {
        using var stream=typeof(YandexLyricsBridge).Assembly.GetManifestResourceStream("DesktopIsland.Services."+name)!;
        using var reader=new StreamReader(stream);return reader.ReadToEnd();
    }
    internal static bool ValidClipStream(Uri uri)=>ClipMediaResource.Allowed(uri)&&uri.AbsolutePath.EndsWith(".m3u8",StringComparison.Ordinal);
    internal async Task<YandexClip?> FindClipAsync(string trackId,CancellationToken cancellation)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation);timeout.CancelAfter(TimeSpan.FromSeconds(18));
        using var cdp=await ConnectAsync(timeout.Token);if(cdp==null)return null;
        if((await cdp.EvaluateAsync(bootstrap,timeout.Token)).ValueKind!=JsonValueKind.True)return null;
        if((await cdp.EvaluateAsync(clipBootstrap,timeout.Token)).ValueKind!=JsonValueKind.True)return null;
        var result=await cdp.EvaluateAsync("window.__islandClips.read("+JsonSerializer.Serialize(trackId)+")",timeout.Token);
        if(result.ValueKind!=JsonValueKind.Object||result.GetProperty("trackId").GetString()!=trackId)return null;
        if(!Uri.TryCreate(result.GetProperty("stream").GetString(),UriKind.Absolute,out var stream)||!ValidClipStream(stream))return null;
        double duration=result.GetProperty("duration").GetDouble();string id=result.GetProperty("clipId").GetString()??"";
        if(id.Length==0||!id.All(char.IsAsciiDigit)||!double.IsFinite(duration)||duration<=0||duration>14400)return null;
        return new(trackId,id,result.GetProperty("title").GetString()??"",duration,stream);
    }
}
