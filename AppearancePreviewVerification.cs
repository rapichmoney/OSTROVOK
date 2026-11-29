using System.Text.Json;
using System.Windows.Controls;
using DesktopIsland.Services;

namespace DesktopIsland;

public partial class MainWindow
{
    private async Task VerifyAppearanceMotionAsync(string output)
    {
        var checks=new List<object>();int failures=0;
        void Check(string name,bool pass,string? detail=null){checks.Add(new{name,pass,detail});if(!pass)failures++;}
        try
        {
            timer.Stop();lyricTimer.Stop();leaveTimer.Stop();Motion.VerificationOverride=true;
            settings.ReadAlong=true;settings.LyricsOnCompact=true;settings.ExpandOnClick=true;settings.MiniMode=false;settings.Pinned=true;Pin.IsChecked=true;
            SetExpanded(false);await AwaitShellAsync();
            string text="Один два три четыре пять шесть семь восемь девять десять";
            var words=System.Text.RegularExpressions.Regex.Matches(text,@"\S+").Cast<System.Text.RegularExpressions.Match>().Select((m,i)=>new LyricWord(2+i*.18,m.Index,m.Length,2+(i+1)*.18)).ToArray();
            media.UpdateNativePlayback(new YandexLyricsBridge.PlaybackState(2,.5,"preview-fixture",false,false,true,true,"Проверка предпросмотра","OSTROVOK",30,true));
            UpdateMedia();ShowLyrics(new LyricsResult("Таймкоды слов",[new(2,text,4,words),new(4,"Следующая строка",30)]),"Таймкоды слов");
            OpenPreferences(1);await Task.Delay(1250);
            var preview=VisualDescendants<IslandMotionPreview>((FrameworkElement)preferences!.Content).Single();
            Check("preview uses real isolated controls",preview.UsesRealInterface);
            var example=preview.Example!;
            // Restart the fixture position without refreshing the preview: its clock must stay shared.
            media.UpdateExternalPosition(2,true,true);
            await Task.Delay(100);
            Check("preview follows a seek before the one-second data refresh",Math.Abs(media.Position-example.media.Position)<.03);
            int frames=preview.FrameCount,paints=preview.PaintCount,renders=example.compactReadAlong?.RenderCount??0;
            var starts=new HashSet<int>();var watch=System.Diagnostics.Stopwatch.StartNew();
            while(watch.ElapsedMilliseconds<900)
            {await Task.Delay(25);if(example.compactReadAlong?.TimingFrame is {Active:true} word)starts.Add(word.Start);}
            Check("compact preview paints continuously without geometry changes",preview.PaintCount-paints>=20,$"{preview.PaintCount-paints} paints / {watch.ElapsedMilliseconds}ms");
            Check("compact Read Along renders between data refreshes",(example.compactReadAlong?.RenderCount??0)-renders>=8,$"renders={(example.compactReadAlong?.RenderCount??0)-renders}, frames={preview.FrameCount-frames}");
            Check("multiple source words advance within one second",starts.Count>=3,$"words={starts.Count}");
            CaptureVisual(preview,Path.Combine(output,"preview-compact.png"));
            preview.Play();await Task.Delay(950);
            Check("expanded preview uses the same advancing playback clock",example.AppearancePreviewExpanded&&Math.Abs(example.Timeline.Value-media.Position)<.15);
            CaptureVisual(preview,Path.Combine(output,"preview-expanded.png"));
            preferences.WindowState=WindowState.Minimized;await Task.Delay(150);frames=preview.FrameCount;await Task.Delay(250);
            Check("minimized preview stops frame work",preview.FrameCount==frames);
            preferences.WindowState=WindowState.Normal;await Task.Delay(150);
            var scroll=VisualDescendants<ScrollViewer>((FrameworkElement)preferences.Content).First(x=>VisualDescendants<IslandMotionPreview>(x).Any());scroll.ScrollToEnd();await Task.Delay(150);frames=preview.FrameCount;await Task.Delay(250);
            Check("scrolled-out preview stops frame work",preview.FrameCount==frames);
            preferences.Close();await Task.Delay(150);frames=preview.FrameCount;await Task.Delay(150);
            Check("closed preview releases its frame subscription and isolated window",preview.Example==null&&preview.FrameCount==frames);
        }
        catch(Exception error){Check("preview verification completes",false,error.ToString());}
        File.WriteAllText(Path.Combine(output,"preview-report.json"),JsonSerializer.Serialize(new{failures,checks},new JsonSerializerOptions{WriteIndented=true}));
        Application.Current.Shutdown(failures==0?0:1);
    }
}
