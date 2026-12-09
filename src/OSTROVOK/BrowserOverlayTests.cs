using System.Net;
using System.Net.Http;
using System.Text;
using OSTROVOK.Services;

namespace OSTROVOK;

internal static class BrowserOverlayTests
{
    internal static async Task RunAsync(Action<string,bool,string> check)
    {
        int calls=0;
        using var server=new BrowserOverlayServer(path=>Task.FromResult(new OverlayResponse(Encoding.UTF8.GetBytes("{\"title\":\"fixture\"}"))),request=>{calls++;return Task.FromResult(request.Owner=="track-1");});
        server.Start(0);
        using var client=new HttpClient{BaseAddress=new Uri(server.Address),Timeout=TimeSpan.FromSeconds(4)};
        using var state=await client.GetAsync("api/state");
        check("browser overlay serves state on loopback without HTTP URL registration",state.StatusCode==HttpStatusCode.OK&&(await state.Content.ReadAsStringAsync()).Contains("fixture"),"");
        check("browser overlay responses prevent external script loading and framing",state.Headers.GetValues("Content-Security-Policy").Single().Contains("frame-ancestors 'none'")&&!state.Headers.Contains("Access-Control-Allow-Origin"),"");
        async Task<HttpStatusCode> Post(string? key,string origin,string owner="track-1",string command="toggle")
        {
            using var request=new HttpRequestMessage(HttpMethod.Post,"api/control");
            request.Headers.Add("Origin",origin);if(key!=null)request.Headers.Add("X-OSTROVOK-Key",key);
            request.Content=new StringContent(System.Text.Json.JsonSerializer.Serialize(new{command,owner,value=1}),Encoding.UTF8,"application/json");
            using var response=await client.SendAsync(request);return response.StatusCode;
        }
        check("foreign origins cannot control the music player",await Post(server.Key,"https://example.com")==HttpStatusCode.Forbidden&&calls==0,"");
        check("overlay commands require the current session key",await Post(null,server.Address.TrimEnd('/'))==HttpStatusCode.Forbidden&&calls==0,"");
        check("same-origin session controls reach the selected player",await Post(server.Key,server.Address.TrimEnd('/'))==HttpStatusCode.NoContent&&calls==1,"");
        check("stale song commands are rejected",await Post(server.Key,server.Address.TrimEnd('/'),"old-track")==HttpStatusCode.Conflict,"");
        check("arbitrary commands cannot reach the application",await Post(server.Key,server.Address.TrimEnd('/'),command:"execute")==HttpStatusCode.BadRequest&&calls==2,"");
        using var foreign=new HttpRequestMessage(HttpMethod.Get,"api/state");foreign.Headers.Host="example.com:"+server.Port;
        using var rejected=await client.SendAsync(foreign);
        check("foreign Host headers cannot read local media state",rejected.StatusCode==HttpStatusCode.Forbidden,"");
        using var crossSite=new HttpRequestMessage(HttpMethod.Get,"api/state");crossSite.Headers.Add("Sec-Fetch-Site","cross-site");
        using var crossResponse=await client.SendAsync(crossSite);
        check("cross-site fetches cannot read media state",crossResponse.StatusCode==HttpStatusCode.Forbidden,"");
        check("overlay resources and the shared native font are embedded in the portable application",BrowserOverlayServer.Asset("BrowserOverlay.html").Length>1000&&BrowserOverlayServer.Asset("BrowserOverlay.js").Length>1000&&BrowserOverlayServer.Asset("OverlayFont.ttf").Length>10000,"");
        server.Dispose();
        using var restarted=new BrowserOverlayServer(_=>Task.FromResult(new OverlayResponse([])),_=>Task.FromResult(true));restarted.Start(server.Port);
        check("disabling overlay releases its port for restart",restarted.Port==server.Port,"");
    }
}
