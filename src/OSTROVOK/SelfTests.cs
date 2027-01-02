using System.Text.Json;
using System.Windows.Media;
using OSTROVOK.Services;

namespace OSTROVOK;

internal static class SelfTests
{
    internal static async Task<int> RunAsync(string[] args)
    {
        if(args.Contains("--verify-device-service"))return await DeviceServiceVerification.RunAsync(args);
        if(args.Contains("--verify-progressive-timings"))return await DeviceServiceVerification.RunProgressiveAsync(args);
        if(args.Contains("--verify-timing-refresh"))return await DeviceServiceVerification.RunRefreshAsync(args);
        var report = new List<object>();
        var root = Path.Combine(Path.GetTempPath(), "DesktopIsland-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        int failures = 0;
        void Check(string name, bool pass, string detail = "") { report.Add(new { name, pass, detail }); if (!pass) failures++; }
        try
        {
            await BrowserOverlayTests.RunAsync(Check);
            await ActivityPipeVerification.RunAsync(Check);
            await LocalSendVerification.RunAsync(root, Check);
            await FileConversionVerification.RunAsync(root, Check);
            int endpointAttempts = 0;
            using (var testEndpointMonitor = new EndpointVolumeMonitor(() =>
            {
                if (++endpointAttempts == 1) throw new ArgumentException("Unavailable endpoint");
                throw new System.Runtime.InteropServices.COMException("Endpoint removed");
            }))
            {
                testEndpointMonitor.FollowDefault(_ => { });
                testEndpointMonitor.FollowDefault(_ => { });
                Check("volume monitoring survives invalid and disconnected endpoints and retries on refresh",
                    endpointAttempts == 2);
            }
            await MusicRecognitionVerification.RunAsync(Check);
            var airPodsFrame = new byte[27];
            byte[] advertised = [0x07, 0x19, 0x01, 0x0E, 0x20, 0x55, 0xAA, 0xB8];
            advertised.CopyTo(airPodsFrame, 0);
            Check("AirPods Pro exposes separate levels for both earbuds and the case",
                AirPodsBattery.Parse(airPodsFrame) == new AirPodsCharge(100, 100, 80));
            airPodsFrame[6] = 0xF3;
            Check("AirPods Pro omits an unavailable level",
                AirPodsBattery.Parse(airPodsFrame) == new AirPodsCharge(null, 30, 80));
            airPodsFrame[5] |= 0x20;
            Check("AirPods Pro follows the advertising earbud when ordering left and right",
                AirPodsBattery.Parse(airPodsFrame) == new AirPodsCharge(30, null, 80));
            Check("AirPods Pro rejects truncated advertising data", AirPodsBattery.Parse(airPodsFrame.AsSpan(0, 8)) == null);
            Check("AirPods charge is attached only to a matching Bluetooth device",
                AirPodsBattery.MatchesDevice("00:11:22:33:44:55", "Headphones", 0x001122334455, "") &&
                AirPodsBattery.MatchesDevice(null, "My AirPods", 0x001122334455, "My AirPods") &&
                !AirPodsBattery.MatchesDevice("00:11:22:33:44:56", "My AirPods", 0x001122334455, ""));
            await using (var bluetooth = new BluetoothDeviceMonitor())
            {
                var enumerated = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                bluetooth.DevicesChanged += (_, _) => enumerated.TrySetResult(true);
                await bluetooth.StartAsync();
                try
                {
                    await enumerated.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    Check("Windows accepts the Bluetooth Classic and LE device queries", true);
                }
                catch (TimeoutException)
                {
                    Check("Windows accepts the Bluetooth Classic and LE device queries", false, "No successful snapshot");
                }
            }
            bool savedMotion=Motion.Reduced;
            Motion.Reduced=false;
            Check("app transitions honor the app preference without a verification override",Motion.Enabled);
            Motion.Reduced=true;
            Check("reduced motion still disables app transitions",!Motion.Enabled);
            Motion.Reduced=savedMotion;
            Check("queue navigation slides left and right while unrelated selections leave upward",MainWindow.TrackSlideDirection("next","previous","next")==-1&&MainWindow.TrackSlideDirection("next","previous","previous")==1&&MainWindow.TrackSlideDirection("next","previous","manual")==0);
            var store = new LocalStore(root);
            ShellInstallationTests.Run(root,Check);
            Check("lyric integrity fingerprints ignore spacing and punctuation",LyricsIntegrity.Fingerprint("One, two!")==LyricsIntegrity.Fingerprint("one\ntwo")&&LyricsIntegrity.Accepted(new LyricsResult("fixture",[new(0,"A corrected edition")])));
            Check("hidden player stops playback rendering and timer",MainWindow.PlaybackWork(false,true,true,true,true,true)==(false,false));
            Check("paused player stops playback rendering and timer",MainWindow.PlaybackWork(true,false,true,true,true,true)==(false,false));
            Check("other tabs need no playback ticks",MainWindow.PlaybackWork(true,true,false,false,false,true)==(false,false));
            Check("album only refreshes timeline",MainWindow.PlaybackWork(true,true,false,true,false,true)==(false,true));
            Check("visible lyrics keep frame updates",MainWindow.PlaybackWork(true,true,false,true,true,true)==(true,true));
            PlaybackCandidate[] choices=[new("youtube",2,true),new("a",3,false),new("b",3,false)];
            Check("playing song outranks selected video", PlaybackSelection.Choose(choices,"youtube","a")==1);
            Check("explicit music preference wins ties",PlaybackSelection.Choose(choices,"b","a")==2);
            Check("active song survives reordered players",PlaybackSelection.Choose(choices.Reverse().ToArray(),null,"a")==1);
            Check("video wins after music pauses",PlaybackSelection.Choose([choices[0],choices[1] with {Priority=0}],"a","a")==0);
            Check("no selection after last player exits",PlaybackSelection.Choose([],null,"a")==-1);
            NotificationTests.Run(Check);
            ClipTests.Run(Check);
            DeviceIdentityTests.Run(root,Check,args);
            PendingWordTimingsTests.Run(Check);
            await YouTubeWindowProbeTests.RunAsync(Check);
            KaraokeDrawingTests.Run(Check);
            await WordTimingClientTests.RunAsync(root,Check);
            await ArtworkTests.RunAsync(Check);
            Check("VPN detection recognizes routed clients and excludes ordinary LAN and Teredo",VpnConnections.IsVpn(System.Net.NetworkInformation.NetworkInterfaceType.Tunnel,"sing-tun Tunnel")&&VpnConnections.IsVpn(System.Net.NetworkInformation.NetworkInterfaceType.Ethernet,"WireGuard Tunnel")&&!VpnConnections.IsVpn(System.Net.NetworkInformation.NetworkInterfaceType.Ethernet,"Realtek Gaming GbE")&&!VpnConnections.IsVpn(System.Net.NetworkInformation.NetworkInterfaceType.Tunnel,"Teredo Tunneling"));
            var vpnTracker=new VpnConnections();Check("initial disconnected VPN state stays quiet",vpnTracker.Observe([])==null);
            var existingVpn=new VpnConnections();Check("an already connected VPN on startup does not announce a new connection",existingVpn.Observe([new("existing","Existing tunnel")])==null&&existingVpn.Observe([new("existing","Existing tunnel")])==null);
            Check("a VPN connection produces its real name once",vpnTracker.Observe([new("test","Test tunnel")]) is {Connected:true,Name:"Test tunnel"}&&vpnTracker.Observe([new("test","Test tunnel")])==null);
            Check("VPN disconnect produces a single state change",vpnTracker.Observe([]) is {Connected:false,Name:"Test tunnel"}&&vpnTracker.Observe([])==null);
            if(args.Contains("--vpn-current")){var active=VpnConnections.Read();Check("current VPN adapters are observed without changing the network",true,"count="+active.Length+"; names="+string.Join(";",active.Select(x=>x.Name)));}
            var phones = new UsbIphoneConnections();
            Check("USB startup announces an already connected iPhone and retains its presence", phones.Observe(["USB\\VID_05AC&PID_12A8\\A"]) == 1 && phones.Count == 1);
            Check("USB interfaces and repeated Windows events do not duplicate notifications", phones.Observe(["usb\\vid_05ac&pid_12a8\\a", "USB\\VID_05AC&PID_12A8\\A"]) == 0);
            Check("a second iPhone is announced once", phones.Observe(["USB\\VID_05AC&PID_12A8\\A", "USB\\VID_05AC&PID_12A8\\B"]) == 1);
            Check("disconnect is silent and clears connected status", phones.Observe([]) == 0 && phones.Count == 0);
            Check("physical reconnection announces the phone again", phones.Observe(["USB\\VID_05AC&PID_12A8\\A"]) == 1);
            Check("iPhone identification requires both its name and Apple USB ancestry", UsbIphoneConnections.IsIphone("Apple iPhone", "USB\\VID_05AC&PID_12A8\\A") && !UsbIphoneConnections.IsIphone("Apple iPad", "USB\\VID_05AC&PID_12AB\\A") && !UsbIphoneConnections.IsIphone("iPhone", "BTHENUM\\A") && !UsbIphoneConnections.IsIphone("iPhone", "USB\\VID_1234&PID_0001\\A"));
            Check("native USB enumeration returns unique nonempty identities", UsbIphoneMonitor.ReadConnected(System.Threading.CancellationToken.None) is var nativePhones && nativePhones.All(x => x.Length > 0) && nativePhones.Distinct(StringComparer.OrdinalIgnoreCase).Count() == nativePhones.Length);
            using (var canceledUsb = new System.Threading.CancellationTokenSource())
            {
                canceledUsb.Cancel(); bool usbWasCanceled = false;
                try { UsbIphoneMonitor.ReadConnected(canceledUsb.Token); } catch (OperationCanceledException) { usbWasCanceled = true; }
                Check("USB enumeration supports cancellation without leaking a native handle", usbWasCanceled);
            }
            await UpdateTests.RunAsync(root, (name, pass) => Check(name, pass));
            await DiagnosticTests.RunAsync(root, (name, pass) => Check(name, pass));
            YandexLaunchSetupTests.Run(root, (name, pass, detail) => Check(name, pass, detail));
            foreach (var display in new[] {(W:1280d,H:680d),(W:800d,H:560d),(W:640d,H:440d),(W:1920d,H:1040d)})
            {
                double fit = DisplayLayout.Scale(1.5, 440, 740, display.W, display.H);
                Check("content fits small display " + display.W, 440*fit <= display.W && 740*fit <= display.H);
            }
            Check("hidden tabs cannot remove player or settings", DisplayLayout.NormalizeHidden([0,9,3,3,-1,10,44]).SequenceEqual(new[] {3,10}));
            Check("gamepad wired connection never invents a percent", GamepadBattery.Describe(1,3) == "По USB");
            Check("gamepad levels describe reported battery", GamepadBattery.Describe(2,1) == "Низкий заряд");
            Check("unknown gamepad charge is explicit", GamepadBattery.Describe(255,0) == "Заряд не передаётся");

            Check("Read Along is off by default", !new AppSettings().ReadAlong);
            store.Save("read-along.json", new AppSettings { ReadAlong = true });
            Check("Read Along preference survives restart", store.Load("read-along.json", () => new AppSettings()).ReadAlong);
            Check("automatic paste is opt in", !new AppSettings().AutoPasteDoubleCopy);
            store.Save("auto-paste-settings.json", new AppSettings { AutoPasteDoubleCopy = true });
            Check("automatic paste choice survives settings reload", store.Load("auto-paste-settings.json", () => new AppSettings()).AutoPasteDoubleCopy);
            var doubleCopy = new DoubleCopyGesture();
            IntPtr copyWindow = new(123);
            Check("single copy remains an ordinary copy", doubleCopy.KeyDown(0x43, true, false, 1000, copyWindow, 10) == null);
            Check("held copy key does not count as a double copy", doubleCopy.KeyDown(0x43, true, false, 1100, copyWindow, 11) == null);
            doubleCopy.KeyUp(0x43);
            var doubleRequest = doubleCopy.KeyDown(0x43, true, false, 1200, copyWindow, 11);
            Check("two copy presses preserve the first clipboard sequence", doubleRequest is { BeforeFirstCopy: 10 } && doubleRequest.Window == copyWindow);
            doubleCopy.KeyUp(0x43);
            Check("a third copy does not retrigger the previous pair", doubleCopy.KeyDown(0x43, true, false, 1250, copyWindow, 12) == null);
            doubleCopy.Reset();
            doubleCopy.KeyDown(0x43, true, false, 2000, copyWindow, 20); doubleCopy.KeyUp(0x43);
            Check("copies from different applications are not paired", doubleCopy.KeyDown(0x43, true, false, 2200, new IntPtr(456), 21) == null);
            doubleCopy.Reset();
            doubleCopy.KeyDown(0x43, true, false, 3000, copyWindow, 30); doubleCopy.KeyUp(0x43);
            Check("slow copies are not paired", doubleCopy.KeyDown(0x43, true, false, 3700, copyWindow, 31) == null);
            doubleCopy.Reset();
            doubleCopy.KeyDown(0x43, true, false, 4000, copyWindow, 40); doubleCopy.KeyUp(0x43);
            doubleCopy.KeyDown(0x56, true, false, 4050, copyWindow, 41);
            Check("copy paste copy is not a translation gesture", doubleCopy.KeyDown(0x43, true, false, 4100, copyWindow, 41) == null);
            Check("explicit Russian translation needs no prior English activation", DoubleCopyGesture.OppositeLanguage("Проверка перевода") == "en" && DoubleCopyGesture.OppositeLanguage("я") == "en");
            Check("explicit English copy selects Russian", DoubleCopyGesture.OppositeLanguage("Translation check") == "ru");
            Check("double copy avoids URLs numbers and oversized requests", DoubleCopyGesture.OppositeLanguage("https://example.com") == null && DoubleCopyGesture.OppositeLanguage("12345") == null && DoubleCopyGesture.OppositeLanguage(new string('я', 4001)) == null);
            var approvalPolicy = new BrowserConnectionPolicy();
            Check("YouTube does not ask for browser access on startup", !approvalPolicy.TryStart());
            approvalPolicy.Request();
            Check("explicit YouTube connection grants a single attempt", approvalPolicy.TryStart() && !approvalPolicy.TryStart());
            Check("ten thousand refreshes after refusal or failure cannot prompt again", Enumerable.Range(0, 10000).All(_ => !approvalPolicy.TryStart()));
            approvalPolicy.Request(); approvalPolicy.Request();
            Check("repeated connect clicks do not queue multiple authorizations", approvalPolicy.TryStart() && !approvalPolicy.TryStart());
            approvalPolicy.Request(); approvalPolicy.Disable();
            Check("disconnect cancels pending browser authorization", !approvalPolicy.TryStart());
            Check("YouTube playback command loads its bundled adapter", YouTubeBrowserBridge.ToggleExpression("abcdefghijk").Contains("video.pause()"));
            bool rejectedVideoId = false;
            try { YouTubeBrowserBridge.ToggleExpression("invalid-video-id"); } catch (ArgumentException) { rejectedVideoId = true; }
            Check("YouTube playback command rejects invalid video identifiers", rejectedVideoId);
            Check("Yandex desktop music keeps its music layout on incomplete session metadata",
                !MediaService.VideoSource("ru.yandex.desktop.music", "", Windows.Media.MediaPlaybackType.Video) &&
                MediaService.VideoSource("chrome.exe", "YouTube", Windows.Media.MediaPlaybackType.Video));
            Check("queue transitions stay horizontal when neighbors are missing",
                MainWindow.ConfirmedTrackDirection("", "", "2", "1", "", "1") == -1 &&
                MainWindow.ConfirmedTrackDirection("", "", "1", "2", "2", "") == 1 &&
                MainWindow.ConfirmedTrackDirection("", "", "3", "2", "1", "") == -1);
            var skipHold = new MediaSourceStability();
            const string yandexSource = "ru.yandex.desktop.music";
            skipHold.HoldYandexDuringSkip(1000);
            Check("a Yandex skip cannot briefly switch to a stale YouTube session",
                !skipHold.Accept(yandexSource, "youtube.bridge", false, 3000) &&
                !skipHold.Accept(yandexSource, "youtube.bridge", false, 5000) &&
                skipHold.Accept(yandexSource, yandexSource, true, 5100));
            Check("the Yandex skip window expires so genuine source changes can settle",
                !skipHold.Accept(yandexSource, "youtube.bridge", false, 5500) &&
                skipHold.Accept(yandexSource, "youtube.bridge", false, 6700));
            var videoHold = new MediaSourceStability();
            Check("video holds through a missed browser sample", !videoHold.Accept("browser","",false,0,true) && !videoHold.Accept("browser","",false,3000,true));
            Check("video recovery resets loss timer", videoHold.Accept("browser","browser",false,3100,true) && !videoHold.Accept("browser","",false,5000,true));
            Check("persistent video loss releases header", videoHold.Accept("browser","",false,9500,true));
            var sourceHold = new MediaSourceStability();
            Check("short video and empty-session observations cannot replace music", !sourceHold.Accept("music", "video", false, 1000) && !sourceHold.Accept("music", "video", false, 1600) && sourceHold.Accept("music", "music", true, 1700) && !sourceHold.Accept("music", "", false, 1800));
            Check("confirmed music pause switches to video after a stable interval", !sourceHold.Accept("music", "video", false, 2000) && !sourceHold.Accept("music", "video", false, 3199) && sourceHold.Accept("music", "video", false, 3200));
            Check("resumed music wins immediately and clears the pending video switch", sourceHold.Accept("video", "music", true, 3300) && !sourceHold.Accept("music", "video", false, 3400));
            bool intermittentVideoHeld = true;
            for (int frame = 0; frame < 120; frame++)
            {
                long now = 4000 + frame * 16;
                if (frame % 10 == 0) intermittentVideoHeld &= !sourceHold.Accept("music", "video", false, now);
                else sourceHold.Accept("music", "music", true, now);
            }
            Check("intermittent lower priority observations never flash over the music", intermittentVideoHeld);
            using (var videoOwner = new MediaService())
            {
                typeof(MediaService).GetProperty(nameof(MediaService.Source))!.SetValue(videoOwner, "youtube.bridge");
                typeof(MediaService).GetProperty(nameof(MediaService.IsVideo))!.SetValue(videoOwner, true);
                typeof(MediaService).GetProperty(nameof(MediaService.Playing))!.SetValue(videoOwner, true);
                var pausedMusic = new YandexLyricsBridge.PlaybackState(8, .5, "paused", false, false, true, true, "Paused song", "Artist", 120, false);
                Check("paused Yandex poll cannot replace a playing browser video without SMTC", !videoOwner.UpdateNativePlayback(pausedMusic) && videoOwner.Source == "youtube.bridge" && videoOwner.Playing);
            }
            Check("approval endpoint uses discovered loopback port", YouTubeBrowserBridge.ParseEndpoint(["9222", "/devtools/browser/abc-123"])?.AbsoluteUri == "ws://127.0.0.1:9222/devtools/browser/abc-123");
            Check("approval discovery rejects malformed or external endpoints", YouTubeBrowserBridge.ParseEndpoint(["0", "/devtools/browser/abc"]) == null && YouTubeBrowserBridge.ParseEndpoint(["9222", "ws://external.example/path"]) == null && YouTubeBrowserBridge.ParseEndpoint(["bad"]) == null);
            Check("Telegram voice playback never enters music selection", MediaService.ExcludedMediaSource("TelegramDesktop.TDesktop") && MediaService.ExcludedMediaSource("org.telegram.desktop") && !MediaService.ExcludedMediaSource("ru.yandex.desktop.music") && !MediaService.ExcludedMediaSource("chrome"));
            Check("patched and ordinary Yandex Windows sessions select the same direct timing provider", new[]{"Яндекс Музыка.exe","YandexMusic.exe","YANDEXMUSIC.EXE","ru.yandex.desktop.music"}.All(source=>MediaService.CanonicalSource(source)=="ru.yandex.desktop.music"));
            Check("unrelated media sources retain their identity", new[]{"chrome","browser.exe","TelegramDesktop.TDesktop","NotYandexMusic.exe"}.All(source=>MediaService.CanonicalSource(source)==source));
            Check("YouTube browser adapter ignores unrelated pages", YouTubeBrowserBridge.IsYouTubePage("https://www.youtube.com/watch?v=abcdefghijk") && !YouTubeBrowserBridge.IsYouTubePage("https://youtube.com.example.org/watch?v=abcdefghijk") && !YouTubeBrowserBridge.IsYouTubePage("https://mail.example.com/"));
            using var youtubeFixture = JsonDocument.Parse("""{"id":"abcdefghijk","title":"Example video","artist":"Example channel","playing":true,"position":20,"duration":300}""");
            Check("YouTube adapter reads title channel playing state and timeline", YouTubeBrowserBridge.Parse(youtubeFixture.RootElement) is { Title: "Example video", Artist: "Example channel", Playing: true, Position: 20, Duration: 300 });
            var youtubePresence = DiscordPresenceService.CreatePresence(true, true, true, "Example video", "Example channel", 20, 300, DateTime.UtcNow, "https://i.ytimg.com/vi/abcdefghijk/hqdefault.jpg", "https://www.youtube.com/watch?v=abcdefghijk", true);
            Check("YouTube RPC contains video thumbnail link and watch timer", youtubePresence.Type == DiscordRPC.ActivityType.Watching && youtubePresence.Assets.LargeImageKey.Contains("i.ytimg.com") && youtubePresence.Buttons.First().Label == "Открыть видео" && youtubePresence.Timestamps != null);
            if (args.Contains("--youtube-browser-current"))
            {
                var youtube = await YouTubeBrowserBridge.Shared.ReadAsync();
                Check("live browser YouTube connection", youtube != null, youtube == null ? YouTubeBrowserBridge.Shared.Status : $"title={youtube.Title}, artist={youtube.Artist}, playing={youtube.Playing}, position={youtube.Position:0}, duration={youtube.Duration:0}");
            }
            Check("YouTube fallback extracts only the displayed video title", YouTubeWindowProbe.VideoTitle("Example - YouTube — Яндекс Браузер") == "Example" && YouTubeWindowProbe.VideoTitle("Unrelated browser window") == null);
            if (args.Contains("--youtube-window-current")||args.Contains("--youtube-window-metadata"))
            {
                bool metadataOnly=args.Contains("--youtube-window-metadata");
                var probe = metadataOnly?new YouTubeWindowProbe(playing:_=>true):new YouTubeWindowProbe();
                var video = await probe.ReadAsync();
                if (video == null) { await Task.Delay(600); video = await probe.ReadAsync(); }
                Check(metadataOnly?"live visible YouTube metadata resolves without changing playback":"live YouTube fallback detects playing video", video?.Playing == true, video?.Title ?? probe.Status);
                await Task.Delay(2100);video=await probe.ReadAsync()??video;
                Check("live YouTube fallback reads the visible video ID",video?.Id.Length==11,video?.Id??probe.Status);
                Check("live YouTube fallback resolves public channel metadata",video?.Artist is {Length:>0} channel&&channel!="YouTube",video?.Artist??probe.Status);
            }
            Check("playing music wins over playing background video", MediaService.SessionPriority(true, false) > MediaService.SessionPriority(true, true));
            Check("playing video wins over paused music", MediaService.SessionPriority(true, true) > MediaService.SessionPriority(false, false));
            Check("browser video metadata classified without fetching browsing history", MediaService.VideoSource("chrome", "Channel", null) && MediaService.VideoSource("browser", "Channel", Windows.Media.MediaPlaybackType.Video));
            Check("browser music stays music when declared by Windows", !MediaService.VideoSource("chrome", "Artist", Windows.Media.MediaPlaybackType.Music));
            var videoPresence = DiscordPresenceService.CreatePresence(true, true, true, "Video title", "Channel", 5, 60, DateTime.UtcNow, video: true);
            Check("Discord video presence shows Watching title channel and timer", videoPresence.Type == DiscordRPC.ActivityType.Watching && videoPresence.Details == "Video title" && videoPresence.State == "Channel" && videoPresence.Timestamps != null);
            var intro = new TrackIntroduction();
            Check("new track introduction lasts its first second", intro.Begin("A", 1000) && intro.IsActive("A", 1999) && !intro.IsActive("A", 2000));
            Check("metadata refresh does not restart track introduction", !intro.Begin("A", 2100) && !intro.IsActive("A", 2100));
            Check("next song gets a separate introduction", intro.Begin("B", 2200) && intro.IsActive("B", 2500) && !intro.IsActive("A", 2500));
            Check("Discord Application ID validates without using account tokens", DiscordPresenceService.ValidApplicationId("123456789012345678") && !DiscordPresenceService.ValidApplicationId("not-an-id"));
            var applicationPresence=DiscordPresenceService.CreatePresence(true,true,true,"Track","Artist",15,90,DateTime.UtcNow,applicationActivity:true);
            Check("Discord application mode keeps app identity while preserving track details and time",applicationPresence.Type==DiscordRPC.ActivityType.Playing&&applicationPresence.StatusDisplay==DiscordRPC.StatusDisplayType.Name&&applicationPresence.Details=="Track"&&applicationPresence.State=="0:10 / 1:40 · Artist"&&applicationPresence.Timestamps!=null&&applicationPresence.Assets.SmallImageKey==DiscordPresenceService.ApplicationAsset);
            var untimedVideo = DiscordPresenceService.CreatePresence(true, true, true, "Video", "YouTube", 0, 0, DateTime.UtcNow, video: true, applicationActivity: true);
            Check("Discord does not advertise an untimed video as a game session",
                untimedVideo.Type == DiscordRPC.ActivityType.Watching && untimedVideo.Timestamps == null && untimedVideo.State == "YouTube");

            var packageLogos=new[]{"StoreLogo.png","Logo44.png","Logo150.png"};
            Check("sparse package logos exist beside the executable at their external manifest paths",packageLogos.All(x=>File.Exists(Path.Combine(AppContext.BaseDirectory,"Assets",x))));
            var privatePresence = DiscordPresenceService.CreatePresence(false, true, true, "Private title", "Private artist", 10, 100, DateTime.UtcNow);
            Check("Discord can show island without revealing track metadata", privatePresence.Details == "OSTROVOK" && !privatePresence.State.Contains("Private"));
            var playingPresence = DiscordPresenceService.CreatePresence(true, true, true, "Synthetic title", "Synthetic artist", 10, 100, DateTime.UtcNow);
            Check("Discord music presence contains artist and playback timestamps", playingPresence.Details == "Synthetic title" && playingPresence.State == "Synthetic artist" && playingPresence.Timestamps != null);
            var pausedPresence = DiscordPresenceService.CreatePresence(true, true, false, "Synthetic title", "Synthetic artist", 10, 100, DateTime.UtcNow);
            Check("Discord pause keeps the track position without a running timer", pausedPresence.State == "На паузе · 0:10 / 1:40 · Synthetic artist" && pausedPresence.Timestamps == null);
            var pausedVideoPresence = DiscordPresenceService.CreatePresence(true, true, false, "Synthetic video", "YouTube", 1034, 1320, DateTime.UtcNow, video: true, applicationActivity: true);
            Check("Discord video pause shows the actual position in application mode", pausedVideoPresence.State == "На паузе · 17:14 / 22:00 · YouTube" && pausedVideoPresence.Timestamps == null);
            var coverPresence = DiscordPresenceService.CreatePresence(true, true, true, "Track", "Artist", 10, 100, DateTime.UtcNow, "https://avatars.yandex.net/get-music-content/album/400x400", "https://music.yandex.ru/track/123");
            Check("Discord cover and song link use current public music metadata", coverPresence.Assets.LargeImageKey.StartsWith("https://avatars.yandex.net/") && coverPresence.Assets.SmallImageKey == DiscordPresenceService.ApplicationAsset && coverPresence.Buttons.First().Url == "https://music.yandex.ru/track/123");
            var customApplication=DiscordPresenceService.CreatePresence(true,true,true,"Track","Artist",1,90,DateTime.UtcNow,applicationImage:DiscordPresenceService.ApplicationImage);
            Check("a custom Discord application retains its public image fallback",customApplication.Assets.SmallImageKey==DiscordPresenceService.ApplicationImage);
            Check("Discord includes a GitHub shortcut within its two button limit", coverPresence.Buttons.Length == 2 && coverPresence.Buttons.Last().Label == "GitHub" && coverPresence.Buttons.Last().Url == "https://github.com/rapichmoney/OSTROVOK");
            var hiddenCover = DiscordPresenceService.CreatePresence(false, true, true, "Private title", "Private artist", 10, 100, DateTime.UtcNow, "https://avatars.yandex.net/get-music-content/private/400x400", "https://music.yandex.ru/track/123");
            Check("Discord private mode hides artwork song link and image tooltip", hiddenCover.Assets.LargeImageKey == DiscordPresenceService.ApplicationAsset && !hiddenCover.Assets.LargeImageText.Contains("Private") && !hiddenCover.Buttons.Any(x => x.Url.Contains("/track/")));
            var invalidCover = DiscordPresenceService.CreatePresence(true, true, false, "Track", "Artist", 10, 100, DateTime.UtcNow, "https://localhost/image?token=private", "https://example.com/track/123");
            Check("Discord rejects private or unrelated image and track URLs", invalidCover.Assets.LargeImageKey == DiscordPresenceService.ApplicationAsset && invalidCover.Buttons.Single().Label == "GitHub");
            var stableWidth = new StableMusicWidth();
            Check("first music title can start compact", stableWidth.Resolve(220, 544, true) == 220);
            Check("timed lyrics widen current music session", stableWidth.Resolve(544, 544, true) == 544);
            Check("next title and repeated lyric searches never shrink music session", Enumerable.Range(0, 20).All(_ => stableWidth.Resolve(220, 544, true) == 544));
            Check("manual width limit still takes effect", stableWidth.Resolve(220, 440, true) == 440);
            Check("idle clears retained music width", stableWidth.Resolve(318, 544, false) == 318 && stableWidth.Resolve(220, 544, true) == 220);
            using (var fallback = new MediaService())
            {
                fallback.UpdateNativePlayback(new YandexLyricsBridge.PlaybackState(21, .46, "test", false, false, true, true, "Synthetic", "Test", 128, true));
                Check("native player remains usable without Windows media session", fallback.Available && fallback.CanSeek && fallback.CanPlay && fallback.Source == "ru.yandex.desktop.music");
                fallback.UpdateNativePlayback(new YandexLyricsBridge.PlaybackState(8, .46, "test", false, false, true, true, "Synthetic", "Test", 128, false));
                Check("native paused position accepts backwards seek", fallback.Position == 8 && !fallback.Playing && fallback.Duration == 128);
            }
            if (args.Contains("--yandex-playback")||args.Contains("--artwork-current"))
            {
                var liveBridge = new YandexLyricsBridge();
                var liveState = await liveBridge.PlaybackAsync();
                Check("live CSharp Yandex playback connection", liveState != null, liveBridge.PlaybackError);
                if (liveState != null)
                {
                    using var liveMedia = new MediaService { SelectedSource = "ru.yandex.desktop.music" };
                    await liveMedia.InitializeAsync(); liveMedia.UpdateNativePlayback(liveState); await liveMedia.RefreshAsync();
                    Check("native playback status survives a Windows media refresh", liveMedia.Source != "ru.yandex.desktop.music" || liveMedia.Playing == liveState.Playing);
                    if(args.Contains("--artwork-current"))
                    {
                        for(int attempt=0;attempt<90&&liveMedia.Artwork==null;attempt++){await Task.Delay(100);liveMedia.UpdateNativePlayback(liveState);}
                        Check("current player artwork loads into the CSharp media service",liveMedia.Artwork!=null,$"title={liveMedia.Title}; source={liveMedia.Source}; urlAvailable={!string.IsNullOrEmpty(liveState.ArtworkUrl)}; ready={liveMedia.ArtworkReady}; error={liveMedia.ArtworkError}; width={liveMedia.Artwork?.PixelWidth}");
                    }
                }
            }
            foreach (var backdrop in new[] { new[] { Color.FromRgb(24, 26, 29), Color.FromRgb(75, 78, 84) }, new[] { Color.FromRgb(230, 230, 230), Colors.White }, new[] { Color.FromRgb(106, 65, 95), Color.FromRgb(21, 23, 26) } })
            {
                var contrast = ControlContrast.For(backdrop);
                Check("slider rail stays visible on background " + backdrop[0], backdrop.All(x => ControlContrast.Ratio(x, contrast.Rail) >= 3));
                Check("slider thumb and rim keep opposite colors " + backdrop[0], ControlContrast.Ratio(contrast.Ink, contrast.Rim) >= 20);
            }
            var pausedVideo = new PausePresentation();
            Check("paused video stays visible", pausedVideo.IsActive(true,false,0,true) && pausedVideo.IsActive(true,false,60000,true));
            Check("closed video releases header", !pausedVideo.IsActive(false,false,60001,true));
            var pause = new PausePresentation();
            Check("paused music stays visible during grace period", pause.IsActive(true, false, 1000) && pause.IsActive(true, false, 5999));
            Check("paused music becomes idle after five seconds", !pause.IsActive(true, false, 6000));
            Check("playback resumes presentation immediately", pause.IsActive(true, true, 6001));
            Check("second pause receives its own grace period", pause.IsActive(true, false, 9000) && !pause.IsActive(true, false, 14000));
            Check("closed player clears pause deadline", !pause.IsActive(false, false, 15000) && pause.IsActive(true, false, 20000));
            Check("missing settings use defaults", store.Load("settings.json", () => new AppSettings()).Topmost);
            var settings = new AppSettings { Left = -1920, Top = 12, ClipboardEnabled = true, Pinned = true };
            Check("save settings", store.Save("settings.json", settings));
            var loaded = store.Load("settings.json", () => new AppSettings());
            Check("settings round trip preserves negative monitor coordinates", loaded.Left == -1920 && loaded.Top == 12 && loaded.Pinned && loaded.ClipboardEnabled);
            const string note = "Первая строка\nВторая строка — проверка кириллицы";
            Check("unicode notes round trip", store.SaveText("notes.txt", note) && store.LoadText("notes.txt") == note);
            Check("writes leave no partial temporary file", !File.Exists(Path.Combine(root, "notes.txt.writing")));
            File.WriteAllText(Path.Combine(root, "bad.json"), "{ broken");
            bool errorRaised = false; store.Error += _ => errorRaised = true;
            Check("corrupt JSON falls back", store.Load("bad.json", () => new AppSettings()).Topmost);
            Check("corrupt JSON raises an error and keeps original", errorRaised && Directory.GetFiles(root, "bad.json.damaged-*").Length == 1 && File.ReadAllText(Path.Combine(root, "bad.json")) == "{ broken");
            var task = new TaskItem { Text = "Проверочная задача" }; bool notified = false;
            task.PropertyChanged += (_, e) => notified = e.PropertyName == "Done"; task.Done = true;
            store.Save("tasks.json", new[] { task });
            Check("task completion notifies and persists", notified && store.Load("tasks.json", () => Array.Empty<TaskItem>()).Single().Done);
            var entry = new CalendarEntry { Title = "Проверка напоминания", StartsAt = new DateTime(2026, 11, 13, 14, 30, 0), Reminded = true };
            store.Save("calendar.json", new[] { entry }); var recovered = store.Load("calendar.json", () => Array.Empty<CalendarEntry>()).Single();
            Check("calendar reminder ID and state persist", recovered.Id == entry.Id && recovered.Reminded && recovered.StartsAt == entry.StartsAt);
            Check("temporary download classification", DownloadEntry.IsTemporary("music.CRDOWNLOAD") && DownloadEntry.IsTemporary("a.part") && !DownloadEntry.IsTemporary("report.pdf"));
            Check("human file sizes", DownloadEntry.FormatBytes(1048576) == "1,0 МБ" || DownloadEntry.FormatBytes(1048576) == "1.0 МБ");
            var monitor = new SystemMonitor(); monitor.Refresh(); await Task.Delay(150); monitor.Refresh();
            Check("native memory metrics", monitor.MemoryTotal > 0 && monitor.MemoryUsed <= monitor.MemoryTotal && monitor.MemoryPercent is >= 0 and <= 100);
            Check("native CPU sample is bounded", monitor.Cpu is >= 0 and <= 100);
            var audio = new AudioService();
            BeatDetectorTests.Run(Check);
            bool audioReady = audio.Refresh();
            if (!audioReady && args.Contains("--allow-missing-audio") && audio.Error.Contains("0x80070490", StringComparison.OrdinalIgnoreCase))
                Check("missing audio endpoint is reported as unavailable", !audio.Available, "No render device on this test host; volume hardware check omitted.");
            else
                Check("read Windows audio endpoint without changing volume", audioReady && audio.Volume is >= 0 and <= 1, audio.Error);
            using var media = new MediaService(); await media.InitializeAsync();
            if(args.Contains("--audio-output-current"))
            {
                var outputs=await AudioOutputs.ListAsync();
                Check("active audio outputs have unique endpoint IDs and a selected default",outputs.Length>0&&outputs.Select(x=>x.Id).Distinct().Count()==outputs.Length&&outputs.Count(x=>x.Selected)==1,"outputs="+outputs.Length);
                var selected=outputs.SingleOrDefault(x=>x.Selected);
                Check("output selection API accepts the existing default without rerouting sound",selected!=null&&AudioOutputs.Select(selected.Id),"");
            }
            if(args.Contains("--loopback-current"))
            {
                using var loopback=new LoopbackAudio();loopback.SetActive(true);await Task.Delay(1500);
                using var process=System.Diagnostics.Process.GetCurrentProcess();var cpu=process.TotalProcessorTime;var watch=System.Diagnostics.Stopwatch.StartNew();double maximum=0;
                for(int i=0;i<100;i++){await Task.Delay(50);loopback.SetActive(true);maximum=Math.Max(maximum,loopback.Level);}
                process.Refresh();
                Check("WASAPI loopback receives real output samples without a microphone",loopback.Ready&&loopback.Samples>0,$"samples={loopback.Samples}; beats={loopback.Beats}; maxLevel={maximum:0.000}; oneCoreCpuPercent={(process.TotalProcessorTime-cpu).TotalSeconds/watch.Elapsed.TotalSeconds*100:0.00}; error={loopback.Error}");
                loopback.SetActive(false);await Task.Delay(400);
                Check("disabling loopback releases capture and resets its level",!loopback.Ready&&loopback.Level==0,"");
            }
            if (args.Contains("--media-current"))
                Check("current media snapshot", true, $"available={media.Available}, playing={media.Playing}, video={media.IsVideo}, title={media.Title}, artist={media.Artist}, source={media.Source}, sessions={media.Sessions.Count}");
            Check("Windows media API initializes", media.Error == null, media.Error ?? $"sessions={media.Sessions.Count}");
            Check("web links reject executable schemes", ShelfItem.IsWebLink("https://example.com/path?q=1") && !ShelfItem.IsWebLink("javascript:alert(1)") && !ShelfItem.IsWebLink("file:///C:/test.exe"));
            Check("content determines shell height", MainWindow.PageHeight(0, false) < MainWindow.PageHeight(0, true) && MainWindow.PageHeight(1, false) != MainWindow.PageHeight(5, false));
            Check("ten selectable animation profiles", SettingsWindow.AnimationStyles.Distinct().Count() == 10 && SettingsWindow.AnimationStyles.All(x => Motion.ShellProfile(x).Duration >= 100));
            foreach (string style in SettingsWindow.AnimationStyles)
            {
                foreach (bool opening in new[] { true, false })
                {
                    var plan = MotionDynamics.Plan(style, opening);
                    double from = opening ? 44 : 900, target = opening ? 900 : 44;
                    var safe = MotionDynamics.SafeGeometry(plan.Height.Easing, from, target, 30, 1000);
                    bool valid = Enumerable.Range(0, 501).All(i => { double size = from + (target - from) * safe.Ease(i / 500d); return double.IsFinite(size) && size >= 29.99 && size <= 1000.01; });
                    Check("spring geometry remains valid: " + style + (opening ? " open" : " close"), valid && Math.Abs(safe.Ease(1) - 1) < .0001);
                }
            }
            Check("stretch separates width and height timing", MotionDynamics.Plan("Тянучка", true).Height.Delay > MotionDynamics.Plan("Тянучка", true).Width.Delay);
            Check("animation tempo changes duration", MotionDynamics.Plan("Капля", true, 140).Duration < MotionDynamics.Plan("Капля", true, 70).Duration);
            const string weatherFixture = """
            {"current":{"time":"2026-11-13T14:00","temperature_2m":5,"relative_humidity_2m":93,"apparent_temperature":1,"weather_code":3,"wind_speed_10m":5},"hourly":{"time":["2026-11-13T13:00","2026-11-13T14:00","2026-11-13T15:00"],"temperature_2m":[4,5,6],"weather_code":[3,3,61]},"daily":{"time":["2026-11-13","2026-11-14"],"temperature_2m_max":[8,9],"temperature_2m_min":[2,3],"weather_code":[3,61]}}
            """;
            var weather = WeatherService.Parse("Тестовый город", weatherFixture);
            Check("weather current conditions parsed", weather.Temperature == 5 && weather.FeelsLike == 1 && weather.Humidity == 93 && weather.High == 8 && weather.Low == 2);
            Check("weather hourly and daily series parsed", weather.Hours.Length == 3 && weather.Days.Length == 2 && weather.Days[1].Low == 3 && WeatherService.Describe(61) == "Дождь");
            Check("forecast scene keeps source weather codes", weather.Hours[0].Code >= 0 && weather.Days[0].Code >= 0 && weather.Days[1].Code >= 0);
            Check("weather scenes distinguish sun clouds rain and snow", WeatherScene.KindFor(0) == WeatherSceneKind.Sun && WeatherScene.KindFor(3) == WeatherSceneKind.Clouds && WeatherScene.KindFor(61) == WeatherSceneKind.Rain && WeatherScene.KindFor(85) == WeatherSceneKind.Snow);
            Check("weather scenes preserve fog showers and thunder", WeatherScene.KindFor(45) == WeatherSceneKind.Fog && WeatherScene.KindFor(80) == WeatherSceneKind.Rain && WeatherScene.KindFor(95) == WeatherSceneKind.Storm && WeatherScene.KindFor(-1) == WeatherSceneKind.Unknown);
            var orel = new WeatherLocation("Орёл", "Орловская область", "Россия", 52.97, 36.07);
            var moscow = new WeatherLocation("Москва", "Москва", "Россия", 55.75, 37.62);
            var petersburg = new WeatherLocation("Санкт-Петербург", "", "Россия", 59.94, 30.31);
            var citySettings = new AppSettings { WeatherLocation = orel };
            WeatherCityList.Normalize(citySettings);
            Check("saved weather city migrates without changing priority", citySettings.WeatherLocations.SequenceEqual(new[] { orel }) && citySettings.WeatherLocation == orel);
            WeatherCityList.Add(citySettings, moscow); WeatherCityList.Add(citySettings, petersburg);
            Check("adding cities preserves the primary city", citySettings.WeatherLocations.Count == 3 && citySettings.WeatherLocation == orel);
            Check("same coordinates cannot be added under a second name", !WeatherCityList.Add(citySettings, orel with { Name = "Oryol" }) && citySettings.WeatherLocations.Count == 3);
            WeatherCityList.Move(citySettings, petersburg, -1); WeatherCityList.Move(citySettings, petersburg, -1);
            Check("city order controls compact weather priority", citySettings.WeatherLocation == petersburg && citySettings.WeatherCity == petersburg.Name && citySettings.WeatherLocations[1] == orel);
            Check("city cannot move beyond the first position", !WeatherCityList.Move(citySettings, petersburg, -1));
            var restoredCities = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(citySettings))!;
            Check("weather city priority survives settings serialization", restoredCities.WeatherLocations.SequenceEqual(citySettings.WeatherLocations));
            WeatherCityList.Remove(citySettings, petersburg);
            Check("removing primary city promotes the next saved city", citySettings.WeatherLocation == orel);
            WeatherCityList.Remove(citySettings, orel); WeatherCityList.Remove(citySettings, moscow); WeatherCityList.Normalize(citySettings);
            Check("removing all cities does not resurrect a legacy city", citySettings.WeatherLocation == null && citySettings.WeatherCity == "" && citySettings.WeatherLocations.Count == 0);
            var lrc = LyricsService.ParseLrc("[ar:Synthetic]\n[offset:+100]\n[00:01.20]Первая тестовая строка\n[00:03.500][00:06.50]Повтор\n[00:05.00]\n[00:07.05]<00:07.05>Тест <00:07.50>слов");
            Check("LRC fractions, repeated timestamps and blanks", lrc.Length == 5 && Math.Abs(lrc[0].Seconds - 1.1) < .001 && lrc[2].Text == "" && lrc[3].Text == "Повтор");
            Check("LRC word tags do not leak into text", lrc[4].Text == "Тест слов");
            Check("enhanced LRC preserves source word times", lrc[4].Words is { Length: 2 } w && Math.Abs(w[0].Seconds - 6.95) < .001 && Math.Abs(w[1].Seconds - 7.4) < .001 && w[1].Start == 5 && w[1].Length == 4);
            Check("word marker waits for source onset", LyricsService.WordCharacterAt(lrc[4], 6.9) == -1);
            Check("word marker obeys uneven word timing", LyricsService.WordCharacterAt(lrc[4], 7.39) < 4 && LyricsService.WordCharacterAt(lrc[4], 7.4) > 5);
            Check("plain line timing is not labelled as word timing", LyricsService.WordCharacterAt(lrc[0], 2) == null);
            var partialWords = new LyricLine(0, "Du du hast du hast", 5, [new(1,3,2,1.4),new(3,11,2,3.4)]);
            var repaired = ReadAlongTiming.ExportWords(partialWords,5);
            Check("partial timings preserve repeated anchors and estimate missing words", repaired.Length==5 &&
                repaired[0].Estimated && repaired[1].Seconds==1 && !repaired[1].Estimated &&
                repaired[2]==new LyricWord(1.4,6,4,3,true) && repaired[3].Seconds==3 && repaired[4].Estimated);
            Check("seek restores source and estimated states", ReadAlongTiming.At(partialWords,5,3).FromSource &&
                !ReadAlongTiming.At(partialWords,5,2).FromSource && ReadAlongTiming.At(partialWords,5,2).Start==6);
            var touching = ReadAlongTiming.ExportWords(new LyricLine(0,"a b c",2,[new(0,0,1,1),new(1,4,1,2)]),2);
            Check("missing word shares a touching interval without moving the next onset",
                touching.Length==3 && touching[0].Seconds==0 && touching[1].Estimated &&
                touching[0].EndSeconds==touching[1].Seconds && touching[2].Seconds==1);
            var fast = ReadAlongTiming.ExportWords(new LyricLine(0,"a b c d",1,[new(0,2,1,.1),new(.1,6,1,1)]),1);
            Check("short prefix and middle are grouped without flashing",fast.Length==2 &&
                fast[0].Start==0 && fast[0].Length==3 && fast[0].Estimated && fast[1].Seconds==.1 && fast[1].Start==4 && fast[1].Length==3);
            var repeatGap=new LyricLine(0,"du hast du hast",2,[new(0,0,2,.4),new(.4,3,4,.5),new(.5,11,4,1)]);
            Check("unmeasured repeat cannot light up with the preceding word",
                ReadAlongTiming.At(repeatGap,2,.45).Length==4 && ReadAlongTiming.At(repeatGap,2,.5).Start==8);
            var spacedWords = new LyricLine(0, "one two", 6, [new(1, 0, 3, 1.8), new(4, 4, 3, 4.6)]);
            LyricLine[] vocalGaps=[new(1,"Первая строка",2),new(2.1,""),new(3,"Вторая строка",4)];
            Check("a model vocal gap preserves the last read line without claiming active vocals",LyricsService.LineAt(vocalGaps,2.05)==-1&&LyricsService.DisplayLineAt(vocalGaps,2.05)==0);
            Check("an empty separator between sung lines does not restore the track caption",LyricsService.DisplayLineAt(vocalGaps,2.5)==0);
            Check("the next model line takes over exactly at its own start",LyricsService.DisplayLineAt(vocalGaps,3)==2);
            Check("intro final outro and backwards seek do not retain a stale lyric line",LyricsService.DisplayLineAt(vocalGaps,.5)==-1&&LyricsService.DisplayLineAt(vocalGaps,4.1)==-1&&LyricsService.DisplayLineAt(vocalGaps,.9)==-1);
            LyricLine[] instrumentalTail=[new(188.79,"previous phrase",190.4,[new(188.8,0,8,189.1),new(189.2,9,6,190.3)]),new(190.4,"Или дождь моросил",250.02)];
            double tailEnd=LyricOutro.End(instrumentalTail,1,250.02);
            Check("untimed final phrase is not stretched through a minute of instrumental outro",tailEnd>190.4&&tailEnd<198&&LyricsService.DisplayLineAt(instrumentalTail,205)==-1&&!ReadAlongTiming.At(instrumentalTail[1],tailEnd,205).Active);
            Check("outro inference preserves original timing records and mid-song intervals",instrumentalTail[1].EndSeconds==250.02&&LyricOutro.End(instrumentalTail,0,250.02)==190.4);
            LyricLine[] exactTail=[new(10,"one two",60,[new(10,0,3,11),new(12,4,3,13)])];
            Check("measured last-word end retires the final line before the recording ends",LyricsService.DisplayLineAt(exactTail,12)==0&&LyricsService.DisplayLineAt(exactTail,13.3)==-1);
            LyricLine[] ordinaryTail=[new(10,"ordinary phrase",16)];
            Check("normal final-line duration is preserved and backwards seeks restore it",LyricOutro.End(ordinaryTail,0,16)==16&&LyricsService.DisplayLineAt(ordinaryTail,15)==0&&LyricsService.DisplayLineAt(instrumentalTail,191)==1);
            Check("source word starts only at its own timestamp", !ReadAlongTiming.At(spacedWords, 6, .99).Active && ReadAlongTiming.At(spacedWords, 6, 1).Start == 0);
            var wordGap = ReadAlongTiming.At(spacedWords, 6, 2);
            Check("word gap keeps already read text without holding an active word", !wordGap.Active && wordGap.ReadThrough == 3 && wordGap.FromSource && LyricsService.WordCharacterAt(spacedWords, 2) == -1);
            Check("uneven source word onset is preserved", !ReadAlongTiming.At(spacedWords, 6, 3.99).Active && ReadAlongTiming.At(spacedWords, 6, 4).Start == 4);
            var cachedWordFrame=ReadAlongTiming.At(spacedWords,6,1.1);
            long allocationBefore=GC.GetAllocatedBytesForCurrentThread();
            for(int frame=0;frame<10000;frame++)ReadAlongTiming.At(spacedWords,6,1.1);
            long frameAllocations=GC.GetAllocatedBytesForCurrentThread()-allocationBefore;
            Check("unchanged lyric frames reuse the same object without per-frame allocations",ReferenceEquals(cachedWordFrame,ReadAlongTiming.At(spacedWords,6,1.2))&&frameAllocations==0,$"bytes={frameAllocations}, calls=10000");
            var finishedWords = ReadAlongTiming.At(spacedWords, 6, 5);
            Check("last word stops before a trailing instrumental gap", !finishedWords.Active && finishedWords.ReadThrough == 7);
            var overlappingWords = spacedWords with { Words = [new(1, 0, 3, 5), new(2, 4, 3, 3)] };
            Check("next onset takes priority over overlapping word end", ReadAlongTiming.At(overlappingWords, 6, 2.01).Start == 4);
            var lineOnly = new LyricLine(0, "Я возвращаюсь домой", 4);
            Check("line-only estimates are not presented as source word timings", !ReadAlongTiming.At(lineOnly, 4, .1).FromSource && ReadAlongTiming.At(lineOnly, 4, .1).Start == 0);
            Check("estimated words stay within the line duration", !ReadAlongTiming.At(lineOnly, 4, 4).Active && ReadAlongTiming.At(lineOnly, 4, 4).ReadThrough == lineOnly.Text.Length);
            Check("punctuation is not assigned its own spoken word", ReadAlongTiming.At(new LyricLine(0,"— Привет",2),2,.01).Start == 2);
            var repeatedWords = LyricsService.ParseLrc("[00:01.00][00:10.00]<00:01.20>One <00:02.00>two<00:02.50>");
            Check("repeated word timings shift with their line", repeatedWords.Length == 2 && repeatedWords[1].Words is { Length: 2 } rw && Math.Abs(rw[0].Seconds - 10.2) < .001 && Math.Abs(rw[1].EndSeconds!.Value - 11.5) < .001);
            using var wordPayload = JsonDocument.Parse("""{"state":"ready","plain":"","lines":[{"seconds":1,"text":"one two","words":[{"seconds":1.5,"start":0,"length":3},{"seconds":4,"start":4,"length":3}]}]}""");
            Check("native bridge retains validated word timestamps", YandexLyricsBridge.ParseResult(wordPayload.RootElement)?.Lines[0].Words is { Length: 2 } nw && nw[1].Seconds == 4);

            Check("lyric line changes at exact timestamp", LyricsService.LineAt(lrc, 1.09) == -1 && LyricsService.LineAt(lrc, 1.1) == 0 && LyricsService.LineAt(lrc, 3.4) == 1);
            Check("lyric selection follows seeking backwards", LyricsService.LineAt(lrc, 7) == 4 && LyricsService.LineAt(lrc, 2) == 0);
            Check("manual lyric offset applies", LyricsService.LineAt(lrc, .6, .5) == 0 && LyricsService.LineAt(lrc, 1.1, -.5) == -1);
            var playbackClock = new PlaybackClock(); var sampleAt = DateTimeOffset.UtcNow;
            playbackClock.Sample(10, 100, true, 1, sampleAt, sampleAt);
            Check("playing clock advances between Windows samples", playbackClock.At(sampleAt.AddSeconds(1.25)) == 11.25);
            playbackClock.Sample(20, 100, false, 1, sampleAt, sampleAt);
            Check("paused clock stays fixed", playbackClock.At(sampleAt.AddSeconds(5)) == 20);
            playbackClock.Sample(40, 100, true, 2, sampleAt, sampleAt);
            Check("playback speed and duration respected", playbackClock.At(sampleAt.AddSeconds(2)) == 44 && playbackClock.At(sampleAt.AddSeconds(90)) == 100);
            playbackClock.Sample(3, 100, true, 1, sampleAt.AddSeconds(4), sampleAt.AddSeconds(4));
            Check("seek replaces previous clock anchor", playbackClock.At(sampleAt.AddSeconds(4.5)) == 3.5);
            var smooth = new SynchronizedPlaybackClock();
            smooth.Sample(10, 100, true, sampleAt);
            double beforeCorrection = smooth.At(sampleAt.AddSeconds(1));
            smooth.Sample(10.7, 100, true, sampleAt.AddSeconds(1));
            Check("late native sample does not rewind rendered lyric position", Math.Abs(smooth.At(sampleAt.AddSeconds(1)) - beforeCorrection) < .00001);
            double beforeForwardCorrection = smooth.At(sampleAt.AddSeconds(2));
            smooth.Sample(12.2, 100, true, sampleAt.AddSeconds(2));
            Check("early native sample does not jump rendered lyric position", Math.Abs(smooth.At(sampleAt.AddSeconds(2)) - beforeForwardCorrection) < .00001);
            double lastPosition = smooth.At(sampleAt.AddSeconds(2)); bool monotonic = true;
            for (int frame = 1; frame <= 600; frame++)
            {
                double seconds = 2 + frame / 60d;
                if (frame % 60 == 0) smooth.Sample(10 + seconds + (frame % 120 == 0 ? -.3 : .25), 100, true, sampleAt.AddSeconds(seconds));
                double value = smooth.At(sampleAt.AddSeconds(seconds)); monotonic &= value >= lastPosition; lastPosition = value;
            }
            Check("native jitter remains continuous over 600 rendering frames", monotonic);
            smooth.Sample(3, 100, true, sampleAt.AddSeconds(13), true);
            Check("explicit backwards seek remains immediate", smooth.At(sampleAt.AddSeconds(13)) == 3);
            smooth.Sample(3.25, 100, true, sampleAt.AddSeconds(13.1), true);
            Check("sub-second manual seek bypasses smoothing", smooth.At(sampleAt.AddSeconds(13.1)) == 3.25);
            smooth.Sample(5, 100, false, sampleAt.AddSeconds(14));
            Check("smoothed clock freezes on pause", smooth.At(sampleAt.AddSeconds(20)) == 5);
            smooth.Sample(50, 100, true, sampleAt.AddSeconds(21));
            Check("native external seek is detected", smooth.At(sampleAt.AddSeconds(21)) == 50);
            using var matchingRecord = JsonDocument.Parse("""{"trackName":"Example","artistName":"Artist","duration":200}""");
            Check("lyrics do not match wrong artist or version", LyricsService.Matches(matchingRecord.RootElement, new LyricTrack("Example", "Artist", "", 200)) && !LyricsService.Matches(matchingRecord.RootElement, new LyricTrack("Example", "Other", "", 200)) && !LyricsService.Matches(matchingRecord.RootElement, new LyricTrack("Example", "Artist", "", 210)));
            if (args.Contains("--lyrics-live"))
            {
                var foundLyrics = await new LyricsService().FindAsync(new LyricTrack("Wonderwall", "Oasis", "", 258));
                Check("live lyrics lookup returns timed text", foundLyrics.Synced && foundLyrics.RecordId != null, $"record={foundLyrics.RecordId}, timedLines={foundLyrics.Lines.Length}, status={foundLyrics.Status}");
            }
            if (args.Contains("--lyrics-current"))
            {
                Check("current Windows music session available", media.Available, media.Available ? $"title={media.Title}, artist={media.Artist}, duration={media.Duration:0}, playing={media.Playing}, source={media.Source}" : "No active Windows media session");
                if (media.Available)
                {
                    var actual = await new LyricsService().FindAsync(new LyricTrack(media.Title, media.Artist, media.Album, media.Duration));
                    Check("current track timed lyrics found", actual.Synced, $"record={actual.RecordId}, timedLines={actual.Lines.Length}, status={actual.Status}");
                }
            }
            using var nativeFixture = JsonDocument.Parse("""{"state":"ready","id":"test","lines":[{"seconds":1.2,"text":"Тестовая строка"}],"plain":""}""");
            Check("native Yandex timing data parsed", YandexLyricsBridge.ParseResult(nativeFixture.RootElement)?.Lines.Single().Seconds == 1.2);
            using var nativePlain = JsonDocument.Parse("""{"state":"ready","id":"test","lines":[],"plain":"Текст без таймкодов"}""");
            Check("native plain text does not become timed lyrics", YandexLyricsBridge.ParseResult(nativePlain.RootElement) is { Synced: false, PlainText: "Текст без таймкодов" });
            using var nativePlaceholder=JsonDocument.Parse("""{"state":"ready","lines":[{"seconds":0,"text":"..."}],"plain":"♪ — ..."}""");
            Check("native punctuation placeholders cannot become timed lyrics or a warm cache",YandexLyricsBridge.ParseResult(nativePlaceholder.RootElement)==null);
            using var nativePlaceholderPlain=JsonDocument.Parse("""{"state":"ready","lines":[{"seconds":0,"text":"..."}],"plain":"Настоящий текст"}""");
            Check("native timed placeholder preserves real plain lyrics for remote upgrade",YandexLyricsBridge.ParseResult(nativePlaceholderPlain.RootElement) is {Synced:false,PlainText:"Настоящий текст"});
            using var nativeGap=JsonDocument.Parse("""{"state":"ready","lines":[{"seconds":0,"text":"♪"},{"seconds":2,"text":"Настоящая строка"}],"plain":""}""");
            Check("real timed lyrics retain musical intro rows",YandexLyricsBridge.ParseResult(nativeGap.RootElement)?.Lines.Length==2);
            LyricLine[] nativeGaps = [new(1, "Тест", 2), new(4, "Следующая строка", 5)];
            Check("native end timestamps clear highlight during silence", LyricsService.LineAt(nativeGaps, 1.5) == 0 && LyricsService.LineAt(nativeGaps, 2) == -1 && LyricsService.LineAt(nativeGaps, 3) == -1 && LyricsService.LineAt(nativeGaps, 4.5) == 1 && LyricsService.LineAt(nativeGaps, 5) == -1);
            await LyricsFallbackTests.RunAsync(Check);
            Check("Telegram filter accepts native Telegram identifiers", TelegramNotificationService.IsTelegram("TelegramDesktop.TDesktop", "Telegram") && TelegramNotificationService.IsTelegram("Win32.SomeId", "Telegram Desktop"));
            Check("Telegram filter excludes other applications", !TelegramNotificationService.IsTelegram("DesktopIsland.Desktop", "OSTROVOK") && !TelegramNotificationService.IsTelegram("Microsoft.Outlook", "Outlook"));
            if (args.Contains("--notifications-live"))
            {
                Check("Windows notification package identity available", TelegramNotificationService.HasIdentity);
                if (TelegramNotificationService.HasIdentity)
                {
                    var access = Windows.UI.Notifications.Management.UserNotificationListener.Current.GetAccessStatus();
                    Check("Windows notification access granted", access == Windows.UI.Notifications.Management.UserNotificationListenerAccessStatus.Allowed, access.ToString());
                    if (access == Windows.UI.Notifications.Management.UserNotificationListenerAccessStatus.Allowed)
                    {
                        var notifications = await Windows.UI.Notifications.Management.UserNotificationListener.Current.GetNotificationsAsync(Windows.UI.Notifications.NotificationKinds.Toast);
                        Check("Windows notification enumeration succeeds", true, "count=" + notifications.Count);
                        if (args.Contains("--notifications-watch"))
                        {
                            string watchReport = (args.SkipWhile(x => x != "--report").Skip(1).FirstOrDefault() ?? Path.Combine(root, "report.json")) + ".watch.json";
                            var observed = new Dictionary<uint, object>(); int maximum = notifications.Count;
                            for (int sample = 0; sample < 360; sample++)
                            {
                                var current = await Windows.UI.Notifications.Management.UserNotificationListener.Current.GetNotificationsAsync(Windows.UI.Notifications.NotificationKinds.Toast);
                                maximum = Math.Max(maximum, current.Count);
                                foreach (var item in current)
                                {
                                    try
                                    {
                                        string appId = item.AppInfo.AppUserModelId, name = item.AppInfo.DisplayInfo.DisplayName;
                                        observed[item.Id] = new { appId, name, telegram = TelegramNotificationService.IsTelegram(appId, name), templates = item.Notification.Visual.Bindings.Select(x => x.Template).ToArray() };
                                    }
                                    catch (Exception ex) { observed[item.Id] = new { error = ex.HResult.ToString("X8") }; }
                                }
                                File.WriteAllText(watchReport, JsonSerializer.Serialize(new { sample, maximum, observed = observed.Values.ToArray() }));
                                await Task.Delay(250);
                            }
                            Check("notification watch completed", true, "maximum=" + maximum + ", sources=" + observed.Count);
                        }
                    }
                }
            }
            Check("translation skips Russian clipboard text", !TranslationService.ShouldTranslate("Это проверка русского текста"));
            Check("translation accepts foreign scripts", TranslationService.ShouldTranslate("Hello world") && TranslationService.ShouldTranslate("Bonjour le monde") && TranslationService.ShouldTranslate("你好世界"));
            Check("translation ignores links numbers and long tokens", !TranslationService.ShouldTranslate("https://example.com") && !TranslationService.ShouldTranslate("12345") && !TranslationService.ShouldTranslate(new string('a', 64)));
            Check("translation length limit does not truncate text", !TranslationService.ShouldTranslate(new string('a', 4001)));
            using var translatedFixture = JsonDocument.Parse("""[[["Привет, ","Hello ",null],["мир","world",null]],null,"en"]""");
            Check("translation joins segments and detects source language", TranslationService.Parse(translatedFixture.RootElement) == new TranslationResult("Привет, мир", "en"));
            int googleCalls = 0, fallbackCalls = 0;
            using var fallbackClient = new System.Net.Http.HttpClient(new TranslationHandler(request =>
            {
                if (request.RequestUri!.Host == "translate.googleapis.com") { googleCalls++; return new(System.Net.HttpStatusCode.TooManyRequests); }
                fallbackCalls++;
                return new(System.Net.HttpStatusCode.OK) { Content = new System.Net.Http.StringContent("""{"responseStatus":200,"responseData":{"translatedText":"Привет, мир!","detectedLanguage":"en"}}""") };
            }));
            var resilientTranslator = new TranslationService(fallbackClient);
            var fallbackResult = await resilientTranslator.TranslateAsync("Hello world", System.Threading.CancellationToken.None);
            Check("translation falls back when Google rate limits requests", fallbackResult.Text == "Привет, мир!" && fallbackResult.Provider == "MyMemory" && googleCalls == 1 && fallbackCalls == 1);
            await resilientTranslator.TranslateAsync("Hello again", System.Threading.CancellationToken.None);
            Check("translation cooldown avoids repeated Google rate limited calls", googleCalls == 1 && fallbackCalls == 2);
            await resilientTranslator.TranslateAsync("Hello world", System.Threading.CancellationToken.None);
            Check("repeated translation uses memory cache", googleCalls == 1 && fallbackCalls == 2);
            string unicodeSample = string.Concat(Enumerable.Repeat("Проверка 😀 translation\n", 70));
            var segments = TranslationService.SplitFallbackText(unicodeSample);
            Check("fallback segments preserve Unicode and all source characters within API byte limit", string.Concat(segments) == unicodeSample && segments.All(x => System.Text.Encoding.UTF8.GetByteCount(x) <= 480 && !char.IsLowSurrogate(x[0]) && !char.IsHighSurrogate(x[^1])));
            using var quotaFixture = JsonDocument.Parse("""{"responseStatus":429,"responseDetails":"LIMIT"}""");
            bool quotaRejected = false;
            try { TranslationService.ParseFallback(quotaFixture.RootElement); } catch (TranslationUnavailableException) { quotaRejected = true; }
            Check("fallback quota errors never become translation text", quotaRejected);
            using var canceled = new System.Threading.CancellationTokenSource(); canceled.Cancel();
            bool translationCanceled = false;
            try { await resilientTranslator.TranslateAsync("Canceled request", canceled.Token); } catch (OperationCanceledException) { translationCanceled = true; }
            Check("translation cancellation prevents outgoing requests", translationCanceled && googleCalls == 1 && fallbackCalls == 2);
            var replyGate = new ClipboardTranslationGate();
            Check("Russian copy does not translate before English activation", replyGate.SelectTarget("Привет, как дела?", true) == null);
            Check("English copy requests Russian without arming reply early", replyGate.SelectTarget("Hello, how are you?", true) == "ru" && !replyGate.EnglishReplyArmed);
            replyGate.Complete("ru", "en");
            Check("English to Russian success arms reverse Russian copy", replyGate.SelectTarget("У меня всё хорошо", true) == "en");
            Check("new Russian copy can replace a pending reverse request", replyGate.SelectTarget("У меня отлично", true) == "en");
            replyGate.Complete("en", "ru");
            Check("successful reverse translation consumes activation", !replyGate.EnglishReplyArmed && replyGate.SelectTarget("Следующий русский текст", true) == null);
            replyGate.Complete("ru", "fr");
            Check("non-English incoming translation does not arm English reply", !replyGate.EnglishReplyArmed);
            replyGate.Complete("ru", "en"); replyGate.SelectTarget("Привет", false);
            Check("disabling translation clears reverse activation", !replyGate.EnglishReplyArmed);
            int targetRequests = 0;
            using var targetClient = new System.Net.Http.HttpClient(new TranslationHandler(request =>
            {
                targetRequests++;
                bool english = request.RequestUri!.Query.Contains("tl=en", StringComparison.Ordinal);
                return new(System.Net.HttpStatusCode.OK) { Content = new System.Net.Http.StringContent(english ? """[[["English fixture",null,null]],null,"ru"]""" : """[[["Русский пример",null,null]],null,"en"]""") };
            }));
            var targetTranslator = new TranslationService(targetClient);
            var russianTarget = await targetTranslator.TranslateAsync("fixture", System.Threading.CancellationToken.None);
            var englishTarget = await targetTranslator.TranslateAsync("fixture", System.Threading.CancellationToken.None, "en");
            Check("translation cache keeps target languages separate", targetRequests == 2 && russianTarget.Text != englishTarget.Text);
            if (args.Contains("--translate-live"))
            {
                var translated = await new TranslationService().TranslateAsync("Hello world", System.Threading.CancellationToken.None);
                Check("live translation returns Russian text", translated.Language == "en" && translated.Text.Any(c => c is >= 'А' and <= 'я'), "Synthetic text only");
                var reverse = await new TranslationService().TranslateAsync("Привет, мир", System.Threading.CancellationToken.None, "en");
                Check("live reverse translation returns English text", reverse.Language == "ru" && reverse.Text.Any(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z'), "Synthetic text only");
            }
            if (args.Contains("--yandex-live"))
            {
                var native = new YandexLyricsBridge();
                string? target = args.SkipWhile(x => x != "--yandex-track-id").Skip(1).FirstOrDefault();
                var nativeResult = await native.FindAsync(new LyricTrack(media.Title, media.Artist, media.Album, media.Duration), System.Threading.CancellationToken.None, target, args.Contains("--yandex-plain"));
                Check("live Yandex native lyrics available", nativeResult != null && (nativeResult.Synced || nativeResult.PlainText.Length > 0), $"target={target ?? "current"}, timedLines={nativeResult?.Lines.Length ?? 0}, plainCharacters={nativeResult?.PlainText.Length ?? 0}, status={native.Status}");
            }
            if (args.Contains("--weather-live"))
            {
                var service = new WeatherService(); var found = await service.SearchAsync("Орёл");
                Check("live weather city search", found.Length > 0);
                if (found.Length > 0)
                {
                    var actual = await service.FetchAsync(found[0]);
                    Check("live forecast has hourly and weekly data", actual.Hours.Length == 24 && actual.Days.Length == 7 && double.IsFinite(actual.Temperature), $"city={actual.City}, retrieved={actual.RetrievedAt:O}");
                }
            }
        }
        catch (Exception ex) { failures++; report.Add(new { name = "unhandled exception", pass = false, detail = ex.ToString() }); }
        var output = args.SkipWhile(x => x != "--report").Skip(1).FirstOrDefault() ?? Path.Combine(root, "report.json");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        File.WriteAllText(output, JsonSerializer.Serialize(new { failures, checks = report }, new JsonSerializerOptions { WriteIndented = true }));
        return failures == 0 ? 0 : 1;
    }

    private sealed class TranslationHandler(Func<System.Net.Http.HttpRequestMessage, System.Net.Http.HttpResponseMessage> respond) : System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, System.Threading.CancellationToken token)
            => Task.FromResult(respond(request));
    }
}
