using System.Text.Json;
using System.Windows.Controls;
using OSTROVOK.Services;

namespace OSTROVOK;

public partial class MainWindow
{
    private async Task VerifyAppearanceMotionAsync(string output)
    {
        var checks=new List<object>();int failures=0;
        void Check(string name,bool pass,string? detail=null){checks.Add(new{name,pass,detail});if(!pass)failures++;}
        try
        {
            timer.Stop();lyricTimer.Stop();leaveTimer.Stop();settings.ReadAlong=true;settings.LyricsOnCompact=true;settings.ExpandOnClick=true;settings.MiniMode=false;settings.Pinned=true;Pin.IsChecked=true;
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
            CaptureVisual(example.Shell,Path.Combine(output,"red-compact.png"));
            example.moveGesture=example.draggingWindow=example.nativeMove=true;
            var heldWords=new HashSet<int>();
            try
            {
                foreach(double t in new[]{2.1,2.4,2.8,3.2})
                {
                    media.UpdateExternalPosition(t,true,true);
                    example.AdvanceAppearancePreview(this);
                    example.UpdateLyricPosition(t);
                    example.RenderCompactLyrics(null,EventArgs.Empty);
                    if(example.compactReadAlong?.TimingFrame is {Active:true} held)heldWords.Add(held.Start);
                }
                Check("held compact lyrics advance across words",heldWords.Count>=3,$"words={heldWords.Count}");
            }
            finally {example.moveGesture=example.draggingWindow=example.nativeMove=false;}
            preview.Play();await Task.Delay(950);
            Check("expanded preview uses the same advancing playback clock",example.AppearancePreviewExpanded&&Math.Abs(example.Timeline.Value-media.Position)<.15);
            CaptureVisual(preview,Path.Combine(output,"preview-expanded.png"));
            CaptureVisual(example.Shell,Path.Combine(output,"red-expanded.png"));
            await Task.Delay(1700); // Let the timed expansion return to compact first.
            var material = VisualDescendants<ComboBox>((FrameworkElement)preferences.Content)
                .Single(x => x.Items.Contains("Adaptive Glass"));
            foreach (bool glass in new[]{false,true})
            {
                material.SelectedItem = glass ? "Adaptive Glass" : "Классический";
                await Task.Delay(1050);
                example=preview.Example!;
                CaptureVisual(preview, Path.Combine(output,glass ? "settings-glass.png" : "settings-classic.png"));
                var fill = (System.Windows.Media.LinearGradientBrush)example.Shell.Background;
                Check($"settings preview glass={glass}", example.ShowingGlass == glass &&
                    fill.GradientStops.All(stop => stop.Color.A == (glass ? 175 : 255)), $"selected={material.SelectedItem} model={settings.AdaptiveGlass} example={example.ShowingGlass} alpha={fill.GradientStops[0].Color.A}");
                Check("isolated selection leaves Windows alone", !settings.GlassTransparencyChecked);
            }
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
