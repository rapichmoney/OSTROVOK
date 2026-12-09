using System.Net.Sockets;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OSTROVOK.Services;

namespace OSTROVOK;

public partial class MainWindow
{
    private BrowserOverlayServer? browserOverlay;
    private string browserOverlayError="";
    private LyricsResult? browserLyricsSource;
    private string browserLyricsOwner="";
    private int browserLyricsRevision;
    private byte[] browserLyricsJson="{}"u8.ToArray();
    private ImageSource? browserArtworkSource;
    private byte[] browserArtwork=[];
    private int browserArtworkRevision;
    internal string BrowserOverlayAddress=>"http://127.0.0.1:"+BrowserOverlayServer.DefaultPort+"/";
    internal string BrowserOverlayStatus=>browserOverlay!=null?"Доступен на этом ПК: "+BrowserOverlayAddress:browserOverlayError.Length>0?browserOverlayError:"Локальная страница выключена";
    private string BrowserMediaOwner=>media.Source+"\n"+media.TrackPageUrl+"\n"+media.Title+"\n"+media.Artist;
    private void ConfigureBrowserOverlay()
    {
        if(IsolatedMode||closing)return;
        if(!settings.BrowserOverlayEnabled){browserOverlay?.Dispose();browserOverlay=null;return;}
        if(browserOverlay!=null)return;
        var server=new BrowserOverlayServer(ReadBrowserOverlayAsync,ControlBrowserOverlayAsync);
        try{server.Start();browserOverlay=server;browserOverlayError="";}
        catch(SocketException){server.Dispose();browserOverlayError="Не удалось открыть порт 17843. Возможно, он занят другим приложением.";}
    }
    internal void OpenBrowserOverlay(bool copy)
    {
        settings.BrowserOverlayEnabled=true;ConfigureBrowserOverlay();SaveSettings();
        if(browserOverlay==null)return;
        if(copy)System.Windows.Clipboard.SetText(BrowserOverlayAddress);else Open(BrowserOverlayAddress);
    }
    private async Task<OverlayResponse> ReadBrowserOverlayAsync(string path)
    {
        if(path=="/")return new(BrowserOverlayServer.Asset("BrowserOverlay.html"),"text/html; charset=utf-8");
        if(path=="/overlay.js")return new(BrowserOverlayServer.Asset("BrowserOverlay.js"),"text/javascript; charset=utf-8");
        if(path=="/font.ttf")return new(BrowserOverlayServer.Asset("OverlayFont.ttf"),"font/ttf");
        return await Dispatcher.InvokeAsync(()=>ReadBrowserOverlay(path));
    }
    private OverlayResponse ReadBrowserOverlay(string path)
    {
        bool available=media.Available&&!media.IsVideo&&!clipMode;
        string owner=available?BrowserMediaOwner:"";
        var result=available&&!lyricsLoading?lyricsResult:null;
        if(!ReferenceEquals(browserLyricsSource,result)||browserLyricsOwner!=owner)
        {
            browserLyricsSource=result;browserLyricsOwner=owner;++browserLyricsRevision;
            var lines=result?.Lines??[];
            browserLyricsJson=JsonSerializer.SerializeToUtf8Bytes(new{owner,revision=browserLyricsRevision,plain=result?.PlainText??"",lines=lines.Select((line,index)=>
            {
                double end=LyricOutro.End(lines,index,media.Duration);
                return new{seconds=line.Seconds,endSeconds=end,text=line.Text,words=ReadAlongTiming.ExportWords(line,end).Select(w=>new{seconds=w.Seconds,endSeconds=w.EndSeconds,start=w.Start,length=w.Length})};
            })});
        }
        ImageSource? art=available?media.Artwork:null;
        if(!ReferenceEquals(browserArtworkSource,art))
        {
            browserArtworkSource=art;browserArtwork=[];++browserArtworkRevision;
            if(art is BitmapSource bitmap)
            {
                var scaled=new TransformedBitmap(bitmap,new ScaleTransform(Math.Min(1,192d/bitmap.PixelWidth),Math.Min(1,192d/bitmap.PixelWidth)));
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(scaled));using var bytes=new MemoryStream();encoder.Save(bytes);browserArtwork=bytes.ToArray();
            }
        }
        if(path=="/api/lyrics")return new(browserLyricsJson);
        if(path=="/artwork")return new(browserArtwork,"image/png",browserArtwork.Length>0?200:204);
        static string Hex(Color color)=>$"#{color.R:X2}{color.G:X2}{color.B:X2}";
        var palette=ExpandedMaterialColors();var compactPalette=CompactMaterialColors();
        return new(JsonSerializer.SerializeToUtf8Bytes(new{
            available,owner,title=available?media.Title:"",artist=available?media.Artist:"",position=available?media.Position:0,duration=available?media.Duration:0,
            playing=available&&media.Playing,canPlay=available&&media.CanPlay,canSeek=available&&CanSeekSelectedPlayer,
            canNext=available&&media.CanNext,canPrevious=available&&media.CanPrevious,
            readAlong=settings.ReadAlong,reducedMotion=settings.ReducedMotion,adjustment=LyricPositionAdjustment,
            verified=result?.ServerWordsComplete==true,lyricsRevision=browserLyricsRevision,artworkRevision=browserArtworkRevision,hasArtwork=browserArtwork.Length>0,
            key=browserOverlay?.Key??"",accent=Hex(playbackAccent.Color),top=Hex(palette.Top),middle=Hex(palette.Middle),bottom=Hex(palette.Bottom),rim=Hex(palette.Rim),
            compactTop=Hex(compactPalette.Top),compactMiddle=Hex(compactPalette.Middle),compactBottom=Hex(compactPalette.Bottom),radius=settings.Radius,
            font=settings.InterfaceFont,playerHeight=PlayerHasLyrics?(settings.PlayerHeight>0?Math.Clamp(settings.PlayerHeight,480,1600):480):550,
            albumLayout=!PlayerHasLyrics,volume=HasYandexVolume?yandexPlayback!.Volume:audio.Volume,canVolume=HasYandexVolume||audio.Available,
            canLike=HasYandexVolume&&yandexPlayback?.CanLike==true,canDislike=HasYandexVolume&&yandexPlayback?.CanDislike==true,liked=yandexPlayback?.Liked==true,
            levels=Enumerable.Range(0,4).Select(i=>surfaceAudio.Ready&&media.Playing?surfaceAudio.Band(i):0).ToArray()
        }));
    }
    private async Task<bool> ControlBrowserOverlayAsync(OverlayControl request)
    {
        return await(await Dispatcher.InvokeAsync(async()=>
        {
            if(closing||clipMode||!media.Available||media.IsVideo||request.Owner!=BrowserMediaOwner)return false;
            if(request.Command=="volume")
            {
                if(request.Value is <0 or >1)return false;
                if(HasYandexVolume){QueueYandexVolume(request.Value);return true;}
                return audio.SetVolume((float)request.Value);
            }
            if(request.Command is "like" or "dislike")
            {
                if(!HasYandexVolume)return false;
                var result=await yandexLyrics.PlaybackAsync(request.Command,expectedTrackId:yandexPlayback!.TrackId);
                if(result==null)return false;yandexPlayback=result;return true;
            }
            if(request.Command=="seek")return CanSeekSelectedPlayer&&request.Value>=0&&request.Value<=media.Duration&&await SeekSelectedPlayerAsync(request.Value);
            if(request.Command=="next"&&!media.CanNext||request.Command=="previous"&&!media.CanPrevious||request.Command=="toggle"&&!media.CanPlay)return false;
            return await CommandSelectedPlayerAsync(request.Command);
        }));
    }
}
