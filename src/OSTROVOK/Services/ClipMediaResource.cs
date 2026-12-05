using System.Net;
using System.Net.Http;
using System.Threading;

namespace DesktopIsland.Services;

internal static class ClipMediaResource
{
    private static readonly HttpClient client=new(new HttpClientHandler { AllowAutoRedirect=false,AutomaticDecompression=DecompressionMethods.All }) { Timeout=TimeSpan.FromSeconds(25) };
    internal static bool Allowed(Uri uri)=>uri.IsAbsoluteUri&&uri.Scheme=="https"&&uri.Port==443&&string.IsNullOrEmpty(uri.UserInfo)&&(uri.Host=="strm.yandex.ru"||uri.Host.EndsWith(".strm.yandex.net",StringComparison.Ordinal));
    internal static async Task<(byte[] Body,int Status,string Headers)> ReadAsync(Uri uri,string? range,CancellationToken cancel)
    {
        for(int redirect=0;redirect<5;redirect++)
        {
            if(!Allowed(uri))throw new InvalidOperationException("Clip media host rejected");
            using var request=new HttpRequestMessage(HttpMethod.Get,uri);
            if(System.Net.Http.Headers.RangeHeaderValue.TryParse(range,out var parsed))request.Headers.Range=parsed;
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancel).ConfigureAwait(false);
            if((int)response.StatusCode is >=300 and <400&&response.Headers.Location is {} location)
            { uri=location.IsAbsoluteUri?location:new Uri(uri,location);continue; }
            const int limit=32*1024*1024;
            if(response.Content.Headers.ContentLength>limit)throw new InvalidOperationException("Clip segment too large");
            using var input=await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
            using var output=new MemoryStream();var buffer=new byte[32768];int count;
            while((count=await input.ReadAsync(buffer,cancel).ConfigureAwait(false))>0)
            { if(output.Length+count>limit)throw new InvalidOperationException("Clip segment too large");await output.WriteAsync(buffer.AsMemory(0,count),cancel).ConfigureAwait(false); }
            string headers="Access-Control-Allow-Origin: *\r\nAccess-Control-Expose-Headers: Content-Length, Content-Range, Accept-Ranges\r\nCache-Control: no-store\r\nContent-Type: "+(response.Content.Headers.ContentType?.ToString()??"application/octet-stream")+"\r\n";
            if(response.Content.Headers.ContentRange is {} contentRange)headers+="Content-Range: "+contentRange+"\r\n";
            if(response.Headers.AcceptRanges.Contains("bytes"))headers+="Accept-Ranges: bytes\r\n";
            return (output.ToArray(),(int)response.StatusCode,headers);
        }
        throw new InvalidOperationException("Clip redirect limit");
    }
}
