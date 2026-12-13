using System.Diagnostics;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OSTROVOK.Services;

namespace OSTROVOK;

public partial class MainWindow
{
    private async Task RecordTrackTransitionAsync(string output)
    {
        var frames=new List<(double Time,RenderTargetBitmap Bitmap,object State)>();
        var titleGaps=new List<double>();var paletteColors=new HashSet<string>();
        var watch=new Stopwatch();
        try
        {
            timer.Stop();lyricTimer.Stop();leaveTimer.Stop();settings.Pinned=true;Pin.IsChecked=true;
            settings.ReducedMotion=false;Motion.Reduced=false;settings.ArtworkTint=true;settings.PlayerHeight=740;
            settings.InterfaceFont=InterfaceFonts.Aminahs;ApplyShellAppearance();
            byte[] Cover(string file)
            {
                using var input=Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Welcome/"+file))!.Stream;
                using var bytes=new MemoryStream();input.CopyTo(bytes);return bytes.ToArray();
            }
            byte[] first=Cover("gta-vi.png"),second=Cover("revenge.jpg");
            var delayedCover=new TaskCompletionSource<byte[]>();
            media.FetchArtwork=(uri,token)=>uri.AbsolutePath.EndsWith("/2")?delayedCover.Task:Task.FromResult(first);
            neighborFetch=uri=>Task.FromResult(uri.AbsolutePath.EndsWith("/2")?second:first);
            void Queue(string owner,string nextId,string title,string artist,string art)
            {
                foreach(var pair in new[]{("NextOwner",owner),("NextTrackId",nextId),("NextTitle",title),("NextArtist",artist),("NextArtwork",art)})
                    typeof(YandexLyricsBridge).GetProperty(pair.Item1,System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.SetValue(yandexLyrics,pair.Item2);
            }
            var a=new YandexLyricsBridge.PlaybackState(10,.5,"101",false,false,true,true,"GTA VI","Big Baby Tape",111,true,"https://music-avatars.music.yandex.net/fixture/1");
            var b=a with{TrackId="102",Title="REVENGE",Artist="XXXTENTACION",ArtworkUrl="https://music-avatars.music.yandex.net/fixture/2"};
            yandexPlayback=a;yandexStateAt=Environment.TickCount64;Queue("101","102",b.Title,b.Artist,b.ArtworkUrl);
            media.UpdateNativePlayback(a);UpdateMedia();
            var lyrics=new LyricsResult("Recording fixture",[new(0,"Первая строка"),new(12,"Следующая строка")]);
            ShowLyrics(lyrics,"");SetExpanded(true);await AwaitShellAsync();await Task.Delay(750);UpdateLayout();
            await MeasurePlaybackWorkAsync(output,a);
            media.UpdateNativePlayback(a);UpdateMedia();ShowLyrics(lyrics,"");
            await Task.Delay(350);
            double requestedAt=0,coverAt=0,firstNewTitle=-1;
            void Frame(object? sender,EventArgs args)
            {
                if(firstNewTitle<0 && TrackTitle.Text==b.Title)firstNewTitle=watch.Elapsed.TotalMilliseconds;
                var bitmap=new RenderTargetBitmap((int)Math.Ceiling(Shell.ActualWidth),Math.Min(380,(int)Math.Ceiling(Shell.ActualHeight)),96,96,PixelFormats.Pbgra32);
                bitmap.Render(this);bitmap.Freeze();
                var title=TrackTitle.TranslatePoint(new Point(),TrackIdentity);
                var color=Shell.Background is SolidColorBrush solid?solid.Color.ToString():Shell.Background is LinearGradientBrush gradient?gradient.GradientStops[0].Color.ToString():"";
                var artBounds=ArtworkFrame.TransformToAncestor(TrackIdentity).TransformBounds(new Rect(ArtworkFrame.RenderSize));
                var titleBounds=TrackTitle.TransformToAncestor(TrackIdentity).TransformBounds(new Rect(TrackTitle.RenderSize));
                if(CoverRollActive)titleGaps.Add(titleBounds.Top-artBounds.Bottom);
                paletteColors.Add(color);
                var art=ArtworkFrame.TranslatePoint(new Point(ArtworkFrame.ActualWidth/2,ArtworkFrame.ActualHeight/2),TrackIdentity);
                frames.Add((watch.Elapsed.TotalMilliseconds,bitmap,new{title=TrackTitle.Text,artist=TrackArtist.Text,x=title.X,y=title.Y,artX=art.X,artY=art.Y,slides=PolishedMotion.SnapshotCount(TrackDetails),color,owner=identityOwner,albumLayout,artWidth=ArtworkFrame.ActualWidth}));
            }
            watch.Start();CompositionTarget.Rendering+=Frame;
            try
            {
                await Task.Delay(120);
                requestedAt=watch.Elapsed.TotalMilliseconds;
                yandexPlayback=b;yandexStateAt=Environment.TickCount64;
                media.UpdateNativePlayback(b);UpdateMedia();
                await Task.Delay(80);Queue("102","101",a.Title,a.Artist,a.ArtworkUrl);
                coverAt=watch.Elapsed.TotalMilliseconds;
                delayedCover.SetResult(second);UpdateMedia();ShowLyrics(lyrics,"");
                for(int i=0;i<8;i++){await Task.Delay(75);UpdateMedia();RefreshVideoPresentation();}
                await Task.Delay(700);
            }
            finally{CompositionTarget.Rendering-=Frame;}
            Directory.CreateDirectory(Path.Combine(output,"frames"));
            for(int i=0;i<frames.Count;i++)
            {
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(frames[i].Bitmap));
                using var file=File.Create(Path.Combine(output,"frames",$"{i:D4}.png"));encoder.Save(file);
            }
            File.WriteAllText(Path.Combine(output,"frames.json"),JsonSerializer.Serialize(frames.Select((f,i)=>new{frame=i,time=f.Time,state=f.State}),new JsonSerializerOptions{WriteIndented=true}));
            var intervals=frames.Zip(frames.Skip(1),(a,b)=>b.Time-a.Time).Order().ToArray();
            double Percentile(double p)=>intervals.Length==0?0:intervals[(int)((intervals.Length-1)*p)];
            File.WriteAllText(Path.Combine(output,"performance.json"),JsonSerializer.Serialize(new{
                frames=frames.Count,frameMedianMs=Percentile(.5),frameP95Ms=Percentile(.95),worstFrameMs=Percentile(1),
                selectionToTitleMs=firstNewTitle-requestedAt,coverToTitleMs=firstNewTitle-coverAt,
                renderTier=RenderCapability.Tier>>16,logicalProcessors=Environment.ProcessorCount}));
            var checks=new[]{new{name="caption commits after matching artwork",pass=firstNewTitle>=coverAt && coverAt>requestedAt},new{name="captured rendered intermediate frames",pass=frames.Count>=20},new{name="caption stays below its moving cover",pass=titleGaps.Count>5&&titleGaps.All(gap=>gap>=2)},new{name="palette changes through intermediate colors",pass=paletteColors.Count>=10}};
            File.WriteAllText(Path.Combine(output,"capture-report.json"),JsonSerializer.Serialize(new{failures=checks.Count(c=>!c.pass),checks,frameCount=frames.Count,minimumTitleGap=titleGaps.DefaultIfEmpty(0).Min(),paletteColors=paletteColors.Count},new JsonSerializerOptions{WriteIndented=true}));
            Application.Current.Shutdown(checks.All(c=>c.pass)?0:1);
        }
        catch(Exception error){File.WriteAllText(Path.Combine(output,"error.txt"),error.ToString());Application.Current.Shutdown(1);}
    }
}
