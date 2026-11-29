using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Media;
using DesktopIsland.Services;

namespace DesktopIsland;

public partial class MainWindow
{
    private async Task RecordWelcomeTimelineAsync()
    {
        for(int i=0;i<100&&welcome?.Scene.HasRealIsland!=true;i++)await Task.Delay(100);
        if(welcome==null)return;
        await Task.Delay(2000);
        for(int step=0;step<5;step++)
        {
            if(welcome==null)return;welcome.GoTo(step);
            if(step==1){await Task.Delay(4000);if(welcome==null)return;welcome.Scene.ShowTransition();await Task.Delay(16000);}
            else await Task.Delay(10000);
        }
        if(welcome!=null){welcome.GoTo(1);welcome.Scene.LiveMode=true;}
    }
    private async Task VerifyWelcomeLiveAsync()
    {
        string output=Environment.GetCommandLineArgs().SkipWhile(x=>x!="--output").Skip(1).FirstOrDefault()??Path.Combine(store.Root,"welcome-live");Directory.CreateDirectory(output);
        for(int i=0;i<100&&welcome?.Scene.HasRealIsland!=true;i++)await Task.Delay(100);
        if(welcome==null||!welcome.Scene.HasRealIsland){File.WriteAllText(Path.Combine(output,"live-report.json"),"{\"error\":\"preview-not-ready\"}");Application.Current.Shutdown(1);return;}
        welcome.IsHitTestVisible=false;welcome.GoTo(1);welcome.Scene.LiveMode=true;
        await Task.Delay(1200);
        var samples=new List<object>();var errors=new List<double>();int comparedLines=0,matchingLines=0;
        for(int i=0;i<16;i++)
        {
            var state=await yandexLyrics.PlaybackAsync();
            if(state!=null&&welcome.Scene.CurrentTrackTitle==state.Title)
            {
                double sampledPosition=welcome.Scene.CurrentPosition;double error=Math.Abs(sampledPosition-state.Position);errors.Add(error);
                var track=await WelcomeCurrentTrackAsync();int expected=track.Lyrics?.Synced==true?LyricsService.LineAt(track.Lyrics.Lines,state.Position,settings.LyricsAdjustment+(settings.ReadAlong?settings.ReadAlongAdjustment:0)):-1;
                if(expected>=0){comparedLines++;if(expected==welcome.Scene.CurrentLyricIndex)matchingLines++;}
                samples.Add(new{error,position=sampledPosition,playerPosition=state.Position,expectedLine=expected,actualLine=welcome.Scene.CurrentLyricIndex});
            }
            await Task.Delay(250);
        }
        errors.Sort();bool pass=errors.Count>=10&&errors[(int)((errors.Count-1)*.95)]<.4;
        File.WriteAllText(Path.Combine(output,"live-report.json"),JsonSerializer.Serialize(new{pass,sampleCount=errors.Count,p95Seconds=errors.Count>0?errors[(int)((errors.Count-1)*.95)]:-1,maxSeconds=errors.Count>0?errors[^1]:-1,comparedLines,matchingLines,samples},new JsonSerializerOptions{WriteIndented=true}));
        Application.Current.Shutdown(pass?0:1);
    }
    private async Task VerifyWelcomeAsync()
    {
        var checks = new List<object>(); int failures = 0;
        void Check(string name, bool pass, string detail = "") { checks.Add(new { name, pass, detail }); if (!pass) failures++; }
        string output = Environment.GetCommandLineArgs().SkipWhile(x => x != "--output").Skip(1).FirstOrDefault() ?? Path.Combine(store.Root, "welcome"); Directory.CreateDirectory(output);
        try
        {
            timer.Stop(); lyricTimer.Stop(); leaveTimer.Stop(); settings.Pinned = false; Motion.VerificationOverride = true;
            var fresh = new AppSettings();
            Check("fresh install offers guide without automatically reading clipboard", WelcomeProgress.Initialize(fresh, false) && fresh.WelcomeVersion == 0 && fresh.ClipboardFeatureVersion == 1 && !fresh.ClipboardEnabled && !fresh.TelegramNotificationsEnabled);
            var legacy = new AppSettings { ClipboardEnabled = true, WelcomeStep = 99, HiddenTabs = [3] };
            Check("existing installations retain settings and are not forced through first setup", !WelcomeProgress.Initialize(legacy, true) && legacy.WelcomeVersion == 1 && legacy.ClipboardEnabled && legacy.HiddenTabs.SequenceEqual(new[] { 3 }) && legacy.WelcomeStep == 4);
            var resume = new AppSettings { WelcomeVersion = 0, WelcomeStep = 3, ClipboardEnabled = false, ClipboardFeatureVersion = 1 };
            Check("unfinished guide resumes without enabling declined features", WelcomeProgress.Initialize(resume, true) && resume.WelcomeStep == 3 && !resume.ClipboardEnabled);
            bool clipboardBefore = settings.ClipboardEnabled, notificationsBefore = settings.TelegramNotificationsEnabled, autoBefore = AutostartEnabled;
            ShowWelcome(true); welcome!.IsHitTestVisible = false; await Task.Delay(200);
            Check("guide opens as a branded native window", welcome is { IsVisible: true, Title: "Знакомство с OSTROVOK" } && welcome.Icon != null);
            Check("guide uses the bundled Aminahs font",welcome!.FontFamily.Source==InterfaceFonts.Resolve(InterfaceFonts.Aminahs).Source);
            for (int attempt = 0; attempt < 80 && !welcome!.Scene.HasRealIsland; attempt++) await Task.Delay(100);
            Check("preview renders the actual application visual tree", welcome!.Scene.HasRealIsland);
            Check("example has no tray clipboard listener or global hotkey", welcome.Scene.Sandboxed);
            Check("changing artwork palette replaces frozen resource brushes",welcome.VerifyFrozenPaletteResources());
            var fallback = WelcomeBuiltInTrack("gta-vi",new AppSettings());
            Check("offline example has GTA VI metadata and embedded artwork", fallback.Title == "GTA VI" && fallback.Artist == "Big Baby Tape" && fallback.Artwork?.PixelWidth > 0 && !fallback.Custom);
            string originalTitle = welcome.Scene.CurrentTrackTitle;
            welcome.Scene.Press("NextButton");
            Check("next button presents REVENGE in the isolated player", welcome.Scene.CurrentTrackTitle == "REVENGE");
            welcome.Scene.Press("PreviousButton");
            Check("previous button restores the original example track", welcome.Scene.CurrentTrackTitle == originalTitle);
            var atMoment=fallback with{Position=42.25,Playing=false,Lyrics=new LyricsResult("Timing check",[new LyricLine(42,"Проверочная строка",45)])};
            welcome.Scene.SynchronizeForVerification(atMoment);
            Check("live snapshot starts at the actual position instead of zero", Math.Abs(welcome.Scene.CurrentPosition-42.25)<.05);
            var firstLineVisual=welcome.Scene.CurrentLyricVisual;
            welcome.Scene.SynchronizeForVerification(atMoment with{Position=42.5,Lyrics=new LyricsResult("Timing check",[new LyricLine(42,"Проверочная строка",45)])});
            Check("identical lyric updates preserve existing text visuals", firstLineVisual!=null&&ReferenceEquals(firstLineVisual,welcome.Scene.CurrentLyricVisual));
            welcome.Scene.LiveMode=false;
            Check("guide never advertises a simulated download",!welcome.Scene.ExampleForVerification!.WelcomeExampleRing.IsVisible);
            for (int i = 0; i < 5; i++)
            {
                welcome!.GoTo(i); await Task.Delay(850); welcome.UpdateLayout();
                Check("step " + (i + 1) + " has its real title and matching scene", VisualDescendants<TextBlock>(welcome).Any(x => x.Text == WelcomeWindow.Titles[i]) && welcome.Step == i && welcome.Scene.Step == i);
                Check("all navigation buttons remain reachable at step " + (i + 1), VisualDescendants<Button>(welcome).Where(x => x.Content?.ToString() is "Далее" or "Позже" or "Начать работу").All(x => x.IsVisible && x.ActualWidth > 30));
                CaptureVisual(welcome, Path.Combine(output, "step-" + (i + 1) + ".png"));
            }
            Check("browsing guide does not change permissions clipboard or autostart", settings.ClipboardEnabled == clipboardBefore && settings.TelegramNotificationsEnabled == notificationsBefore && AutostartEnabled == autoBefore);
            var guide = welcome!;
            guide.GoTo(0);await Task.Delay(500);var example=guide.Scene.ExampleForVerification!;
            example.WelcomeExampleExpand(true);await Task.Delay(800);guide.Scene.Press("pin");
            Check("pin click reports its selected state",example.WelcomeExamplePinned);
            example.WelcomeExampleExpand(false);Check("pinned preview stays expanded when the pointer leaves",example.WelcomeExampleExpanded);
            guide.Scene.Press("pin");example.WelcomeExampleExpand(false);await Task.Delay(550);
            Check("unpinning allows the preview to collapse",!example.WelcomeExamplePinned&&!example.WelcomeExampleExpanded);
            guide.GoTo(3);await Task.Delay(700);int invalidBeforeShelf=guide.Scene.InvalidScriptClicks;guide.Scene.PlayFeature("shelf");await Task.Delay(4700);
            Check("file drag demonstration adds a real temporary file reference",example.WelcomeExampleShelfHasFile);
            Check("file scene never targets a hidden control",guide.Scene.InvalidScriptClicks==invalidBeforeShelf);
            guide.GoTo(4);guide.Scene.SetTools(CustomTabs.Select(x=>x.Id));await Task.Delay(750);
            Check("all enabled tools appear as real toolbar buttons",example.WelcomeExampleVisibleTabs.Order().SequenceEqual(CustomTabs.Select(x=>x.Id).Append(0).Order()));
            guide.Scene.SetTools([]);await Task.Delay(9200);
            Check("disabled tabs are enabled before the animated cursor clicks them",guide.Scene.InvalidScriptClicks==invalidBeforeShelf);
            guide.Scene.SetTools(CustomTabs.Where(x=>!settings.HiddenTabs.Contains(x.Id)).Select(x=>x.Id));
            guide.GoTo(4); guide.Activate();
            string settingsBeforeScript = JsonSerializer.Serialize(settings);
            int clicksBeforeScript = guide.Scene.ScriptClicks;
            await Task.Delay(7600);
            Check("drawn cursor actually presses the preview controls", guide.Scene.ScriptClicks - clicksBeforeScript >= 4, "clicks=" + (guide.Scene.ScriptClicks - clicksBeforeScript));
            using var beforeDocument = JsonDocument.Parse(settingsBeforeScript);
            using var afterDocument = JsonDocument.Parse(JsonSerializer.Serialize(settings));
            string[] changed = beforeDocument.RootElement.EnumerateObject().Where(x => x.Value.GetRawText() != afterDocument.RootElement.GetProperty(x.Name).GetRawText()).Select(x => x.Name).ToArray();
            Check("automatic tool demonstration never changes user settings", changed.Length == 0, string.Join(", ", changed));
            guide.GoTo(2); guide.GoTo(0); guide.GoTo(4); guide.GoTo(1); await Task.Delay(550);
            Check("rapid forward and backward navigation finishes on the latest step", guide.Step == 1 && guide.Scene.Step == 1 && VisualDescendants<TextBlock>(guide).Any(x => x.Text == WelcomeWindow.Titles[1]));
            Motion.Reduced = true; guide.Scene.RefreshMotion();
            Check("reduced motion stops preview timer", !guide.Scene.AnimationRunning);
            guide.GoTo(3); await Task.Delay(50); CaptureVisual(guide, Path.Combine(output, "reduced-motion.png"));
            guide.Width = 740; guide.Height = 500; await Task.Delay(70); guide.UpdateLayout();
            Check("narrow windows retain readable controls and hide the wide illustration", !guide.Scene.IsVisible && VisualDescendants<Button>(guide).Any(x => x.Content?.ToString() == "Далее" && x.IsVisible));
            CaptureVisual(guide, Path.Combine(output, "compact-layout.png"));
            guide.Close(); Check("closing guide disposes preview timers", welcome == null && !guide.Scene.AnimationRunning);
            Check("closing without completing preserves the last step", settings.WelcomeStep == 3);
            Motion.Reduced = false; ShowWelcome(); await Task.Delay(70); Check("guide reopens at the saved step", welcome?.Step == 3);
            welcome!.GoTo(4);
            VisualDescendants<Button>(welcome).Single(x => x.Content?.ToString() == "Начать работу").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check("finish marks completion and closes guide without requesting access", settings.WelcomeVersion == 1 && settings.WelcomeStep == 0 && settings.SetupVersion >= 1 && welcome == null && settings.TelegramNotificationsEnabled == notificationsBefore);
        }
        catch (Exception ex) { failures++; checks.Add(new { name = "exception", pass = false, detail = ex.ToString() }); }
        finally
        {
            welcome?.Close(); Motion.Reduced = false;
            File.WriteAllText(Path.Combine(output, "welcome-report.json"), JsonSerializer.Serialize(new { failures, checks }, new JsonSerializerOptions { WriteIndented = true }));
            Application.Current.Shutdown(failures == 0 ? 0 : 1);
        }
    }
}
