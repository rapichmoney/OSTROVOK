using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace OSTROVOK;

public partial class MainWindow
{
    private async Task VerifyUiAsync()
    {
        var checks = new List<object>(); int failures = 0;
        void Check(string name, bool pass, string? detail = null) { checks.Add(new { name, pass, detail }); if (!pass) failures++; }
        var output = Environment.GetCommandLineArgs().SkipWhile(x => x != "--output").Skip(1).FirstOrDefault() ?? Path.Combine(store.Root, "verification");
        Directory.CreateDirectory(output);
        if (Environment.GetCommandLineArgs().Contains("--verify-recognition"))
        {
            await VerifyRecognitionAsync(output);
            return;
        }
        if(Environment.GetCommandLineArgs().Contains("--verify-glass")){await VerifyGlassAsync(output);return;}
        if(Environment.GetCommandLineArgs().Contains("--record-track-transition")){await RecordTrackTransitionAsync(output);return;}
        if(Environment.GetCommandLineArgs().Contains("--verify-notice-input")){await VerifyNotificationInputAsync(output);return;}
        if(Environment.GetCommandLineArgs().Contains("--verify-preview")){await VerifyAppearanceMotionAsync(output);return;}
        if(Environment.GetCommandLineArgs().Contains("--verify-remote-timing")){await VerifyRemoteTimingAsync(output);return;}
        try
        {
            timer.Stop(); lyricTimer.Stop(); Pin.IsChecked = true;
            var bundledTypeface = new Typeface(InterfaceFonts.Resolve(InterfaceFonts.Aminahs), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
            bool bundledLoaded = bundledTypeface.TryGetGlyphTypeface(out var bundledGlyph);
            Check("bundled Aminahs font resolves to its own glyphs", bundledLoaded && bundledGlyph.FamilyNames.Values.Any(x => x.Contains("Aminahs")));
            Check("bundled font supplies Russian glyphs", bundledLoaded && "АЯаяЁё".All(x => bundledGlyph.CharacterToGlyphMap.ContainsKey(x)));
            settings.InterfaceFont = InterfaceFonts.Aminahs; ApplyShellAppearance();
            Check("starts compact", Width == CompactWidth && Body.Visibility == Visibility.Collapsed);
            VerifyFullscreenOverlay((name, ok) => Check(name, ok));
            Check("main process exposes native large small and class icons without entering Alt Tab",WindowBrand.NativeIconsPresent(this)&&WindowBrand.NativeClassIconsPresent(this)&&!ShowInTaskbar);
            UpdateIdleClockHands(new DateTime(2026, 11, 15, 3, 15, 30));
            Check("idle dial shows actual hour minute and second angles", Math.Abs(IdleHourHand.Angle - 97.75) < .01 && Math.Abs(IdleMinuteHand.Angle - 93) < .01 && Math.Abs(IdleSecondHand.Angle - 180) < .01);
            UpdateIdleClockHands(DateTime.Now); UpdateLayout();
            var dateBounds = IdleDateBadge.TransformToAncestor(Header).TransformBounds(new Rect(IdleDateBadge.RenderSize));
            Check("idle calendar badge fits compact panel", IdleDateBadge.IsVisible && dateBounds.Right <= Header.ActualWidth + 1 && !string.IsNullOrWhiteSpace(Battery.Text));
            Capture(Path.Combine(output, "idle-designed.png"));
            var compactLeft = Left; var compactWidth = Width; var compactHeight = Height;
            SetCompactResize(compactLeft, compactWidth, 90, false);
            Check("compact right edge widens without expanding", Width == compactWidth + 90 && Left == compactLeft && Height == compactHeight && !expanded && Body.Visibility == Visibility.Collapsed);
            var fixedRight = Left + Width;
            SetCompactResize(Left, Width, -70, true);
            Check("compact left edge keeps opposite edge fixed", Math.Abs(Left + Width - fixedRight) < .1 && Width == compactWidth + 160 && !expanded);
            Check("compact custom width persists in settings", settings.CompactWidthOverride == Width);
            Check("manual width survives idle layout refresh", Math.Abs(StandbyCompactWidth - Width) < .1);
            SetCompactResize(Left, Width, 10000, false);
            Check("compact resize stops at monitor edge", Left + Width <= Services.WindowInterop.WorkArea(handle).Right + .1);
            settings.CompactWidthOverride = 0; Width = compactWidth; Left = compactLeft;
            SetExpanded(true);
            Check("expansion starts animation clocks", shellMoving && HasAnimatedProperties);
            await Task.Delay(100); UpdateLayout(); Capture(Path.Combine(output, "expanding.png"));
            Check("both window dimensions change during expansion", ActualWidth > CompactWidth && ActualHeight > CompactHeight);
            await AwaitShellAsync();
            Check("hover expansion layout", Width == ExpandedWidth && Height == ExpandedHeight && Body.Visibility == Visibility.Visible);
            Check("expansion finishes without retained geometry", !shellMoving && double.IsNaN(Body.Width) && Body.Opacity == 1);
            Check("window animation clocks released", !HasAnimatedProperties);
            Check("only current toolbar tab shows a caption", toolbar.All(x => x.Value.Label.Visibility == (x.Key == Navigation.SelectedIndex ? Visibility.Visible : Visibility.Collapsed)));
            Check("captioned toolbar fits window", TopNavigation.ActualWidth <= Shell.ActualWidth - 28);
            Check("header exposes all configurable tabs and four utility actions",toolbar.Count==CustomTabs.Length+1&&TopNavigation.Children.OfType<System.Windows.Controls.Button>().Count()==CustomTabs.Length+5);
            Check("every enabled toolbar icon fits inside the navigation row",toolbar.Values.Where(x=>x.Button.IsVisible).All(x=>x.Button.ActualWidth>=ToolbarIconWidth-.5&&x.Button.TranslatePoint(new Point(),TopNavigation).X+x.Button.ActualWidth<=TopNavigation.ActualWidth+.5));
            Navigation.SelectedIndex = 0; UpdateToolbar();
            Check("selected tab uses current island palette", ToolbarIndicator.Visibility == Visibility.Visible && ToolbarIndicator.Background is SolidColorBrush selectedTab && selectedTab.Color.A == 255);
            toolbar[0].Button.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left) { RoutedEvent = System.Windows.Controls.Control.MouseDoubleClickEvent });
            await AwaitShellAsync();
            Check("double click player collapses island and blocks hover reopening", !expanded && collapseUntilPointerLeaves);
            Expand(this, new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount));
            Check("pointer over collapsed player does not reopen it", !expanded);
            collapseUntilPointerLeaves = false; SetExpanded(true); await AwaitShellAsync();
            for (int i = 0; i < 11; i++)
            {
                Navigation.SelectedIndex = i;
                if (i == 10)
                {
                    WeatherDescription.Text = "Переменная облачность"; WeatherCityLabel.Text = "Проверочный город";
                    WeatherTemperature.Text = "3°"; WeatherFeels.Text = "Ощущается как 0°";
                    WeatherHiLo.Text = "Макс. 5° · мин. 2°"; WeatherWind.Text = "Ветер 12,5 м/с"; WeatherHumidity.Text = "Влажность 82%";
                    ForecastList.ItemsSource = Enumerable.Range(0, 6).Select(x => new Services.WeatherPoint($"{(19 + x) % 24}:00", 3 + x, "Переменная облачность")).ToArray();
                }
                await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.Render);
                await AwaitShellAsync();
                Check("navigation page " + i, ContentTabs.SelectedIndex == i && ContentTabs.SelectedContent != null);
                if (i is 1 or 2)
                {
                    var actions = i == 1 ? (FrameworkElement)ShelfActions : ClipboardActions;
                    Check("all action buttons fit page " + i, VisualDescendants<System.Windows.Controls.Button>(actions).All(x =>
                    {
                        var bounds = x.TransformToAncestor(Body).TransformBounds(new Rect(x.RenderSize));
                        return bounds.Left >= 0 && bounds.Right <= Body.ActualWidth + 1 && bounds.Bottom <= Body.ActualHeight + 1;
                    }));
                }
                if (i == 10)
                {
                    var description = WeatherDescription.TransformToAncestor(Body).TransformBounds(new Rect(WeatherDescription.RenderSize));
                    var details = WeatherHiLo.TransformToAncestor(Body).TransformBounds(new Rect(WeatherHiLo.RenderSize));
                    Check("long weather description stays above weather details", description.Bottom <= details.Top && description.Right <= Body.ActualWidth);
                }
                Capture(Path.Combine(output, $"page-{i:00}.png"));
            }
            SetExpanded(false); await AwaitShellAsync();
            IdleDateBadge.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)); await AwaitShellAsync();
            Check("compact calendar control opens calendar page", expanded && Navigation.SelectedIndex == 5);
            Notes.Text = "Проверочная заметка\nСохраняется между запусками."; FlushNotes();
            foreach (int tab in toolbar.Keys)
            {
                Navigation.SelectedIndex = tab;
                var button = toolbar[tab].Button;
                button.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = System.Windows.Input.Mouse.MouseEnterEvent });
                button.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = System.Windows.Input.Mouse.MouseLeaveEvent });
            }
            Navigation.SelectedIndex = 7; await Task.Delay(520); UpdateLayout();
            Check("visited tabs release hover colors and only selected section stays highlighted", ToolbarIndicator.IsVisible && animatedTab == 7 && toolbar.All(x => x.Value.Button.Background is SolidColorBrush brush && brush.Color == Colors.Transparent) && toolbar.Count(x => x.Value.Label.IsVisible) == 1);
            Capture(Path.Combine(output, "single-active-tab.png"));
            Check("notes edited in control persist", store.LoadText("notes.txt") == Notes.Text);
            TaskInput.Text = "Проверить сохранение задачи"; AddTask(this, new RoutedEventArgs());
            Check("add task from input", tasks.Count == 1 && TaskInput.Text == "");
            tasks[0].Done = true;
            Check("checkbox model persists completion", store.Load("tasks.json", () => Array.Empty<TaskItem>()).Single().Done);
            ClearDone(this, new RoutedEventArgs()); Check("remove completed tasks", tasks.Count == 0);
            EventTitle.Text = "Проверка календаря"; EventTime.Text = "14:30"; AddEvent(this, new RoutedEventArgs());
            Check("calendar entry created", calendar.Count == 1 && calendar[0].StartsAt.Date == selectedDay && calendar[0].StartsAt.Hour == 14);
            EventTime.Text = "28:65"; EventTitle.Text = "Некорректное время"; AddEvent(this, new RoutedEventArgs());
            Check("invalid event time rejected", calendar.Count == 1);
            ChangeCalendarView("Неделя");
            Check("calendar week lists local events", EventList.Items.Count == 1 && MonthGrid.Visibility == Visibility.Collapsed);
            ChangeCalendarView("Месяц");
            Check("calendar month shows its day grid", MonthGrid.Visibility == Visibility.Visible && MonthGrid.Children.Count == 49);
            ChangeCalendarView("День");
            var synthetic = Path.Combine(store.Root, "sample.txt"); File.WriteAllText(synthetic, "synthetic verification file");
            AddPaths(new[] { synthetic, synthetic }); Check("shelf deduplicates files", files.Count == 1);
            Shelf.SelectedIndex = 0; RemoveFile(this, new RoutedEventArgs());
            Check("removing shelf reference preserves source", files.Count == 0 && File.Exists(synthetic));
            var folder = Path.Combine(store.Root, "downloads"); Directory.CreateDirectory(folder);
            downloads.Start(folder);
            var path = Path.Combine(folder, "sample.crdownload"); await File.WriteAllTextAsync(path, "synthetic bytes");
            await Task.Delay(700);
            Check("watcher observes newly created download", downloads.Items.Any(x => x.Path == path));
            var final = Path.Combine(folder, "sample.txt"); File.Move(path, final);
            await Task.Delay(700);
            Check("watcher handles browser rename", downloads.Items.Any(x => x.Path == final) && downloads.Items.All(x => x.Path != path));
            foreach (var item in downloads.Items) item.LastChanged = DateTime.Now.AddSeconds(-6);
            downloads.Tick();
            Check("stable download labelled without invented percent", downloads.Items.Single().Complete && downloads.Items.Single().Status == "Файл не менялся 5 секунд");
            downloads.Dispose();
            var reminder = new CalendarEntry { Title = "Проверочное напоминание", StartsAt = DateTime.Now.AddSeconds(-1) }; calendar.Add(reminder);
            CheckReminders(); int count = activity.Count; CheckReminders();
            Check("due reminder fires exactly once", reminder.Reminded && activity.Count == count && activity.Any(x => x.Detail.StartsWith("Проверочное напоминание")));
            settings.Left = -100000; settings.Top = -100000; Left = settings.Left.Value; Top = settings.Top.Value; ClampToMonitor();
            var area = Services.WindowInterop.WorkArea(handle);
            Check("offscreen position repaired", Left >= area.Left && Top >= area.Top);
            Navigation.SelectedIndex = 0; ResetPosition(this, new RoutedEventArgs());
            await media.InitializeAsync(); UpdateMedia(); await Task.Delay(400); UpdateLayout();
            Capture(Path.Combine(output, "music.png"));
            Navigation.SelectedIndex = 7; await AwaitShellAsync(); UpdateLayout(); Capture(Path.Combine(output, "system.png"));
            SetExpanded(false);
            await AwaitShellAsync(); UpdateLayout(); Capture(Path.Combine(output, "compact.png"));
            Check("animated collapse completes", Width == CompactPresentationWidth && Height == CompactHeight && Body.Visibility == Visibility.Collapsed && !shellMoving);
            SetExpanded(true); await Task.Delay(65); SetExpanded(false); await Task.Delay(60); SetExpanded(true); await AwaitShellAsync();
            Check("rapid reversal preserves final state", Width == ExpandedWidth && Height == ExpandedHeight && Body.Visibility == Visibility.Visible && Body.Opacity == 1 && !shellMoving);
            LessMotion.IsChecked = true; ReducedMotionChanged(this, new RoutedEventArgs());
            SetExpanded(false);
            Check("reduced motion collapses immediately", Width == CompactPresentationWidth && Height == CompactHeight && !shellMoving && !Motion.Enabled);
            SetExpanded(true);
            Check("reduced motion expands immediately", Width == ExpandedWidth && Body.Visibility == Visibility.Visible && Body.Opacity == 1);
            Check("reduced motion preference persists", store.Load("settings.json", () => new AppSettings()).ReducedMotion);
            var oldPin = settings.Pinned;
            settings.CompactWidthOverride = 544;
            settings.MiniMode = true; settings.Pinned = true; settings.CollapseDelayMs = 2000; ApplyPreferences();
            TopNavigation.Children.OfType<System.Windows.Controls.Button>().Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Свернуть остров")
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Check("manual minimization preserves pin and delay", !expanded && settings.Pinned && Pin.IsChecked == true && leaveTimer.Interval.TotalMilliseconds == 2000);
            Check("mini island shows only a narrow clock", Width == CompactWidth && Width == 100 && KeyboardText.Visibility == Visibility.Collapsed);
            settings.MinimizeToTray = true;
            SetExpanded(true);
            MinimizeFromButton();
            Check("tray minimization hides window without closing", !IsVisible && !closing && settings.Pinned);
            settings.MinimizeToTray = false;
            Reveal(); MinimizeIsland();
            Check("tray restore allows compact mode", IsVisible && !expanded);
            SelectedCompactWidth = 140;
            settings.MiniMode = false;
            Check("clock and compact widths are independent", SelectedCompactWidth == 544 && settings.ClockWidthOverride == 140);
            settings.Pinned = oldPin; settings.CollapseDelayMs = 450; settings.CompactWidthOverride = settings.ClockWidthOverride = 0;
            settings.CompactScale = 125; ApplyPreferences();
            Check("compact size setting changes actual geometry", Width == CompactPresentationWidth && Height == 55);
            settings.CompactScale = 100; settings.ExpandedScale = 100; ApplyPreferences();
            settings.ExpandOnClick = true; SetExpanded(false); suppressHover = false; Expand(this, new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0)); suppressHover = true;
            Check("click opening ignores a plain hover", !expanded);
            settings.ExpandOnClick = false; settings.ReducedMotion = false; Motion.Reduced = false;
            Navigation.SelectedIndex = 5; SetExpanded(true); await AwaitShellAsync();
            foreach (var style in SettingsWindow.AnimationStyles)
            {
                settings.AnimationStyle = style;
                SetExpanded(false); await AwaitShellAsync();
                Check("animation collapses safely: " + style, Math.Abs(Width - CompactPresentationWidth) < .1 && Math.Abs(Height - CompactHeight) < .1 && !shellMoving, $"size={Width:0.###}x{Height:0.###}, target={CompactPresentationWidth:0.###}x{CompactHeight:0.###}, moving={shellMoving}, expanded={expanded}");
                SetExpanded(true); await AwaitShellAsync();
                Check("animation expands safely: " + style, Math.Abs(Width - ExpandedWidth) < .1 && Math.Abs(Height - ExpandedHeight) < .1 && !shellMoving);
            }
            settings.AnimationStyle = "Капля";
            files.Add(new ShelfItem { Path = "https://example.com/reference" }); SaveShelfReferences();
            Check("shelf persists links separately from legacy file list", store.Load("links.json", () => Array.Empty<string>()).Single() == "https://example.com/reference" && store.Load("files.json", () => Array.Empty<string>()).Length == 0);
            OpenPreferences(1); await Task.Delay(300);
            Check("settings open in their own window", preferences?.IsVisible == true && preferences.Title == "Настройки OSTROVOK");
            if (preferences?.Content is FrameworkElement settingsVisual)
            {
                CaptureVisual(settingsVisual, Path.Combine(output, "settings-window.png"));
                Check("settings sidebar has no redundant save caption", !VisualDescendants<System.Windows.Controls.TextBlock>(settingsVisual).Any(x => System.Windows.Automation.AutomationProperties.GetAutomationId(x) == "SettingsSaveStatus"));
                Check("settings use island colors instead of a fixed background", preferences!.Background is LinearGradientBrush);
                Check("settings use native minimize maximize and close controls", preferences!.WindowStyle == WindowStyle.SingleBorderWindow && preferences.ResizeMode == ResizeMode.CanResize);
                Check("settings remain above their island owner", ReferenceEquals(preferences.Owner, this) && preferences.Topmost == Topmost);
                Check("settings expose both native taskbar icon sizes", WindowBrand.NativeIconsPresent(preferences));
                var nativeSettingsHandle = new System.Windows.Interop.WindowInteropHelper(preferences).Handle;
                Check("taskbar uses an explicit window identity and icon independent of package cache", Services.TaskbarIdentity.Read(nativeSettingsHandle, 5) == Services.TaskbarIdentity.Id && Services.TaskbarIdentity.Read(nativeSettingsHandle, 3) == WindowBrand.TaskbarIconPath && File.Exists(WindowBrand.TaskbarIconPath));
                var savedPaletteImage = paletteArtwork; bool savedPaletteActive = paletteActive;
                var warmPaletteImage = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 40, 80, 180, 255 }, 4);
                UpdateArtworkMaterial(true, warmPaletteImage); UpdateLayout();
                Check("settings palette keeps animated brushes instead of replacing them", preferences!.Background is LinearGradientBrush transitionTheme && transitionTheme.GradientStops[0].HasAnimatedProperties);
                await Task.Delay(480);
                Check("open settings follow artwork palette changes", preferences!.Background is LinearGradientBrush liveTheme && liveTheme.GradientStops[0].Color.R > liveTheme.GradientStops[0].Color.B && preferences.Resources["ControlSurface"] is SolidColorBrush controlTheme && controlTheme.Color.R > controlTheme.Color.B);
                CaptureVisual(settingsVisual, Path.Combine(output, "settings-artwork-theme.png"));
                UpdateArtworkMaterial(savedPaletteActive, savedPaletteImage);
                var previewControl = VisualDescendants<IslandMotionPreview>(settingsVisual).FirstOrDefault();
                previewControl?.Refresh();await Task.Delay(50);
                Check("settings preview renders an isolated instance of the real island",previewControl?.UsesRealInterface==true);
                Check("settings preview matches current content font size and album palette",previewControl?.Example?.AppearancePreviewMatches(this)==true);
                if(previewControl?.Example is MainWindow previewExample){previewExample.ExpandAppearancePreview(false);await previewExample.AwaitShellAsync();}
                double previewWidth=previewControl?.Example?.AppearancePreviewWidth??0;
                previewControl?.Play(); await Task.Delay(150);
                Check("settings preview plays real spring geometry",previewControl?.Example?.AppearancePreviewExpanded==true&&Math.Abs(previewControl.Example.AppearancePreviewWidth-previewWidth)>.1);
                CaptureVisual(settingsVisual, Path.Combine(output, "settings-preview-moving.png"));
                var toggle = VisualDescendants<System.Windows.Controls.CheckBox>(settingsVisual).FirstOrDefault();
                if (toggle != null)
                {
                    toggle.BringIntoView(); toggle.ApplyTemplate(); await Task.Delay(120);
                    Check("settings checkbox uses switch motion role", Motion.GetRole(toggle) == "Switch");
                    bool wasChecked = toggle.IsChecked == true;
                    toggle.IsChecked = !wasChecked; await Task.Delay(60);
                    var knob = toggle.Template.FindName("SwitchKnob", toggle) as FrameworkElement;
                    Check("settings switch thumb animates on state change", knob?.RenderTransform is TranslateTransform switchShift && switchShift.HasAnimatedProperties, $"loaded={toggle.IsLoaded}, enabled={Motion.Enabled}, knob={knob?.GetType().Name}, transform={knob?.RenderTransform?.GetType().Name}, state={toggle.IsChecked}");
                    await Task.Delay(300);
                    Check("settings switch releases animation clock", knob?.RenderTransform is TranslateTransform settledSwitch && !settledSwitch.HasAnimatedProperties && Math.Abs(settledSwitch.X - (toggle.IsChecked == true ? 18 : 0)) < .1, $"transform={knob?.RenderTransform}, state={toggle.IsChecked}");
                    CaptureVisual(settingsVisual, Path.Combine(output, "settings-switches.png"));
                    toggle.IsChecked = wasChecked;
                }
            }
            var cityFixtures = new[] { new Services.WeatherLocation("Орёл", "Орловская область", "Россия", 52.97, 36.07), new Services.WeatherLocation("Москва", "Москва", "Россия", 55.75, 37.62), new Services.WeatherLocation("Санкт-Петербург", "", "Россия", 59.94, 30.31) };
            foreach (var city in cityFixtures)
            {
                await AddWeatherCityAsync(city);
                weatherSnapshots[city] = new Services.WeatherSnapshot(city.Name, DateTime.Now, 4, 2, 3, 70, 2, 6, 0, [], []);
            }
            RenderWeatherState(); RenderSavedWeatherCities();
            preferences?.SelectPage(2); await Task.Delay(450);
            Check("weather page shows summaries for all saved cities", SavedWeatherList.Items.Count == 3);
            if (preferences?.Content is FrameworkElement citySettingsVisual)
            {
                var up = VisualDescendants<System.Windows.Controls.Button>(citySettingsVisual).FirstOrDefault(x => System.Windows.Automation.AutomationProperties.GetName(x) == "Выше: Санкт-Петербург");
                up?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)); await Task.Delay(50);
                Check("weather reorder control updates the persisted city order", settings.WeatherLocations[1].Name == "Санкт-Петербург");
                up = VisualDescendants<System.Windows.Controls.Button>(citySettingsVisual).FirstOrDefault(x => System.Windows.Automation.AutomationProperties.GetName(x) == "Выше: Санкт-Петербург");
                up?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)); await Task.Delay(50);
                Check("first city supplies island weather", settings.WeatherLocation == cityFixtures[2] && forecast?.City == "Санкт-Петербург");
                await MoveWeatherCityAsync(cityFixtures[2], 1); await MoveWeatherCityAsync(cityFixtures[2], 1);
            }
            if (preferences?.Content is FrameworkElement weatherSettings) CaptureVisual(weatherSettings, Path.Combine(output, "weather-settings.png"));
            await VerifyWeatherScenesAsync(Check, output);
            preferences?.SelectPage(5); await Task.Delay(450);
            if (preferences?.Content is FrameworkElement musicSettings)
            {
                var actions = VisualDescendants<System.Windows.Controls.Button>(musicSettings).Select(x => x.Content?.ToString()).ToArray();
                Check("lyrics actions are available only in music settings", actions.Contains("Искать текст текущей песни заново") && actions.Contains("Открыть файл LRC для текущей песни"));
                CaptureVisual(musicSettings, Path.Combine(output, "music-settings.png"));
            }
            foreach(var destination in new[]{
                (Id:8,Present:"Показывать OSTROVOK в Discord",Absent:"Запускать при входе в Windows"),
                (Id:4,Present:"Запускать при входе в Windows",Absent:"Показывать OSTROVOK в Discord"),
                (Id:3,Present:"Вставлять перевод после двойного Ctrl+C",Absent:"Отслеживать новые файлы в папке"),
                (Id:9,Present:"Отслеживать новые файлы в папке",Absent:"Вставлять перевод после двойного Ctrl+C"),
                (Id:7,Present:"Удерживать уведомление при наведении",Absent:"Вставлять перевод после двойного Ctrl+C")})
            {
                preferences?.SelectPage(destination.Id);await Task.Delay(380);
                if(preferences?.Content is FrameworkElement settingsPage)
                {
                    var options=VisualDescendants<System.Windows.Controls.CheckBox>(settingsPage).Select(x=>x.Content?.ToString()).ToArray();
                    Check("settings destinations retain their controls after navigation reorder: "+destination.Id,options.Contains(destination.Present)&&!options.Contains(destination.Absent));
                }
                else Check("settings destination remains available: "+destination.Id,false);
            }
            if (preferences?.Content is FrameworkElement searchRoot)
            {
                preferences.SelectPage(0);
                searchRoot.UpdateLayout();
                var categories = VisualDescendants<System.Windows.Controls.ListBox>(searchRoot)
                    .FirstOrDefault(list => list.Items.OfType<System.Windows.Controls.ListBoxItem>().Any(item =>
                        System.Windows.Automation.AutomationProperties.GetName(item) == "Файлы и буфер"));
                Check("settings sidebar includes a separate experimental category",
                    categories?.Items.Count == 6 &&
                    categories.Items.OfType<System.Windows.Controls.ListBoxItem>().Any(item =>
                        System.Windows.Automation.AutomationProperties.GetName(item) == "Экспериментальное"));
                var appearance = VisualDescendants<System.Windows.Controls.Button>(searchRoot)
                    .FirstOrDefault(button => System.Windows.Automation.AutomationProperties.GetName(button) == "Внешний вид");
                appearance?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Check("appearance opens inside the island category", appearance != null &&
                    categories?.SelectedIndex == 0 &&
                    VisualDescendants<System.Windows.Controls.Button>(searchRoot).Any(button =>
                        System.Windows.Automation.AutomationProperties.GetName(button) == "Внешний вид" &&
                        System.Windows.Automation.AutomationProperties.GetItemStatus(button) == "Открыт"));
                var queryBox = VisualDescendants<System.Windows.Controls.TextBox>(searchRoot)
                    .FirstOrDefault(t => System.Windows.Automation.AutomationProperties.GetName(t) == "Поиск настроек");
                if (queryBox != null) queryBox.Text = "перевод";
                await Task.Delay(180);
                var result = VisualDescendants<System.Windows.Controls.Button>(searchRoot)
                    .FirstOrDefault(b => b.Content?.ToString() == "Вставлять перевод после двойного Ctrl+C");
                Check("settings search finds translation options", result != null);
                result?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                await Task.Delay(380);
                Check("search opens clipboard preferences", queryBox?.Text == "" &&
                    VisualDescendants<System.Windows.Controls.CheckBox>(searchRoot).Any(c => c.Content?.ToString() == "Сохранять историю скопированного текста"));
            }
            preferences?.Close();
            TogglePreferences();
            Check("settings button opens preferences", preferences?.IsVisible == true);
            TogglePreferences();
            Check("settings button closes preferences on second press", preferences == null);
            var moreButton = TopNavigation.Children.OfType<System.Windows.Controls.Button>().Single(x => System.Windows.Automation.AutomationProperties.GetName(x) == "Разделы");
            moreButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)); await Task.Delay(150);
            var moreMenu = moreButton.ContextMenu;
            Pin.IsChecked = false;
            TryAutoCollapse();
            Check("open sections menu keeps island expanded outside its window", expanded && moreMenu?.IsOpen == true && IslandInteractionActive);
            Check("sections menu keeps all secondary tools reachable and readable", moreMenu?.Background is SolidColorBrush menuBrush && ReferenceEquals(menuBrush,FindResource("PopupSurface")) && moreMenu.Items.Count == 10 && moreMenu.Items.OfType<System.Windows.Controls.MenuItem>().Any(x => x.Header?.ToString() == "Уведомления") && moreMenu.Items.OfType<System.Windows.Controls.MenuItem>().All(x => x.Foreground is SolidColorBrush ink && ink.Color == Color.FromRgb(240, 241, 243)));
            if (moreMenu != null) { CaptureVisual(moreMenu, Path.Combine(output, "more-menu.png")); moreMenu.IsOpen = false; }
            Check("closing menu gives pointer time to return to island", IslandInteractionActive);
            Pin.IsChecked = true;
            // Remaining screens are driven by the test, not the physical pointer.
            leaveTimer.Stop();
            var syntheticLyrics = new Services.LyricsResult("Проверка таймкодов · тестовые строки", [new(1, "Первая тестовая строка"), new(3, "Вторая тестовая строка"), new(6, "Третья тестовая строка")]);
            // From this point the UI uses synthetic tracks, independent of live player events.
            media.Updated -= UpdateMedia;
            CompositionTarget.Rendering -= RenderCompactLyrics;
            media.Dispose();
            typeof(Services.MediaService).GetProperty(nameof(media.Source))!.SetValue(media, "ru.yandex.desktop.music");
            media.UpdateNativePlayback(new Services.YandexLyricsBridge.PlaybackState(0, .46, "ui-fixture", false, false, true, true, "Проверочный трек", "Тест интерфейса", 180, false));
            void LayoutSyntheticPlayer()
            {
                HomePanel.Visibility = Visibility.Collapsed; MediaPanel.Visibility = Visibility.Visible;
                Height = 618; UpdateLayout();
            }
            ShowLyrics(syntheticLyrics, syntheticLyrics.Status); UpdateLyricPosition(1.5);
            Check("timed lyric highlights first line", currentLyricIndex == 0 && lyricViews[0].FontWeight == FontWeights.SemiBold);
            var timingViews=lyricViews.ToArray();var timingFills=lyricFills.ToArray();double timingWidth=Width,timingHeight=Height,timingScroll=LyricsScroll.VerticalOffset;
            var timingUpgrade=syntheticLyrics with{Status="Сервер · метки слов",Lines=syntheticLyrics.Lines.Select(x=>x with{Words=[new(x.Seconds,0,6,x.Seconds+.5)]}).ToArray()};
            var boundaryStage=new Services.PendingWordTimings();boundaryStage.Stage("ui-track",lyricsResult,timingUpgrade,1.5);
            Check("remote words leave current UI intact until the next line",boundaryStage.Take("ui-track",lyricsResult,2.99)==null&&ReferenceEquals(lyricsResult,syntheticLyrics));
            CommitRemoteWordTimings(boundaryStage.Take("ui-track",lyricsResult,3)!);
            Check("word timing upgrade keeps controls geometry scroll and current line",lyricViews.SequenceEqual(timingViews)&&lyricFills.SequenceEqual(timingFills)&&Width==timingWidth&&Height==timingHeight&&LyricsScroll.VerticalOffset==timingScroll&&currentLyricIndex==0);
            UpdateLyricPosition(3.1);
            Check("next line uses server word times on the existing renderer",currentLyricIndex==1&&lyricsResult?.Lines[1].Words?[0].Seconds==3);
            ShowLyrics(syntheticLyrics,syntheticLyrics.Status);UpdateLyricPosition(1.5);
            UpdateLyricPosition(4);
            Check("timed lyric advances without changing glyph weight and reflowing lines", currentLyricIndex == 1 && lyricViews[0].FontWeight == FontWeights.SemiBold && lyricViews[1].FontWeight == FontWeights.SemiBold);
            UpdateLyricPosition(1.25);
            Check("backwards seek moves lyric highlight backwards", currentLyricIndex == 0);
            Navigation.SelectedIndex = 0; await AwaitShellAsync();
            Check("page transition releases outgoing image", PageSnapshot.Source == null && PageSnapshot.Visibility == Visibility.Collapsed);
            HomePanel.Visibility = Visibility.Collapsed; MediaPanel.Visibility = Visibility.Visible;
            Height = 618; TrackTitle.Text = "Проверочный трек"; TrackArtist.Text = "Тест интерфейса"; UpdateLayout();
            Capture(Path.Combine(output, "lyrics-synthetic.png"));
            Timeline.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left) { RoutedEvent = PreviewMouseLeftButtonDownEvent, Handled = true });
            Check("seek begins even when slider marks mouse event handled", seeking);
            seeking = false;
            Check("playback glyph has readable contrast on accent", PlaybackIcon.Fill is SolidColorBrush playbackInk && PlayButton.Background is SolidColorBrush playbackSurface && ContrastRatio(playbackInk.Color, playbackSurface.Color) >= 4.5);
            UpdatePlaybackButton(true); string pauseGeometry = PlaybackIcon.Data.ToString();
            Check("playing state shows pause action", System.Windows.Automation.AutomationProperties.GetName(PlayButton) == "Пауза" && ReferenceEquals(PlayButton.Content, PlaybackIcon));
            UpdatePlaybackButton(false);
            Check("stopped state shows play glyph rather than text", System.Windows.Automation.AutomationProperties.GetName(PlayButton) == "Воспроизвести" && PlaybackIcon.Data.ToString() != pauseGeometry && PlayButton.ActualWidth == 48);
            Check("transport has playback and two Yandex rating actions", PlayButton.Parent is System.Windows.Controls.StackPanel transport && transport.Children.OfType<System.Windows.Controls.Button>().Count() == 5);
            var savedSource = media.Source; var savedPlayback = yandexPlayback;
            typeof(Services.MediaService).GetProperty(nameof(media.Source))!.SetValue(media, "ru.yandex.desktop.music");
            yandexPlayback = new(10, .4, "synthetic", true, false, true, true); UpdateYandexRating(); UpdateLayout();
            Check("Yandex ratings reflect native liked state", YandexLikeButton.IsVisible && YandexDislikeButton.IsVisible && YandexLikeButton.IsEnabled && ReferenceEquals(YandexLikeIcon.Data, FindResource("Yandex_liked_xs")));
            var ratingBounds = YandexLikeButton.TransformToAncestor(MediaPanel).TransformBounds(new Rect(YandexLikeButton.RenderSize));
            Check("Yandex rating buttons fit player width", ratingBounds.Right <= MediaPanel.ActualWidth && YandexDislikeButton.TransformToAncestor(MediaPanel).Transform(new Point()).X >= 0);
            Capture(Path.Combine(output, "yandex-rating-synthetic.png"));
            Capture(Path.Combine(output, "aminahs-player.png"));
            ratingYandex = true; UpdateYandexRating();
            Check("rating command prevents double click", !YandexLikeButton.IsEnabled && !YandexDislikeButton.IsEnabled);
            ratingYandex = false;
            typeof(Services.MediaService).GetProperty(nameof(media.Source))!.SetValue(media, "other-player"); UpdateYandexRating();
            Check("Yandex ratings hidden for other players", YandexLikeButton.Visibility == Visibility.Collapsed && YandexDislikeButton.Visibility == Visibility.Collapsed);
            typeof(Services.MediaService).GetProperty(nameof(media.Source))!.SetValue(media, savedSource); yandexPlayback = savedPlayback; UpdateYandexRating();
            MuteButton.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = System.Windows.Input.Mouse.MouseEnterEvent });
            await Task.Delay(170);
            Check("quiet action hover stays translucent instead of turning white", MuteButton.Template.FindName("Frame", MuteButton) is System.Windows.Controls.Border quietFrame && quietFrame.Background is SolidColorBrush quietBrush && quietBrush.Color.A <= 32);
            MuteButton.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = System.Windows.Input.Mouse.MouseLeaveEvent });
            var artworkBounds = ArtworkViewport.TransformToAncestor(MediaPanel).TransformBounds(new Rect(ArtworkViewport.RenderSize));
            Check("player has no secondary settings menus or repeated lyric label", !Players.IsVisible && !LyricsStatus.IsVisible && artworkBounds.Top >= 0);
            foreach (var size in new[] { (Width: 480, Height: 120), (Width: 120, Height: 480) })
            {
                var pixels = new byte[size.Width * size.Height * 4];
                for (int p = 0; p < pixels.Length; p += 4) { pixels[p] = 110; pixels[p + 1] = 145; pixels[p + 2] = 175; pixels[p + 3] = 255; }
                Artwork.Source = BitmapSource.Create(size.Width, size.Height, 96, 96, PixelFormats.Bgra32, null, pixels, size.Width * 4);
                ArtFallback.Visibility = Visibility.Collapsed; UpdateLayout();
                var viewport = ArtworkViewport.TransformToAncestor(MediaPanel).TransformBounds(new Rect(ArtworkViewport.RenderSize));
                var title = TrackTitle.TransformToAncestor(MediaPanel).TransformBounds(new Rect(TrackTitle.RenderSize));
                Check("non-square artwork stays inside its slot: " + size.Width + "x" + size.Height,
                    ArtworkViewport.ActualWidth == 96 && ArtworkViewport.ActualHeight == 96 && ArtworkViewport.ClipToBounds && ArtworkViewport.Clip?.Bounds == new Rect(0, 0, 96, 96) && (MusicCarousel?viewport.Bottom<title.Top:viewport.Right<title.Left));
                Capture(Path.Combine(output, "artwork-" + size.Width + "x" + size.Height + ".png"));
            }
            var longLyrics = new Services.LyricsResult("Проверка повторного раскрытия", Enumerable.Range(0, 40).Select(i => new Services.LyricLine(i * 5, i == 4 ? "Длинная проверочная строка, которая переносится и заполняется последовательно на нескольких строках" : "Тестовая строка " + i)).ToArray());
            ShowLyrics(longLyrics, longLyrics.Status); UpdateLyricPosition(0); await Task.Delay(80);
            UpdateLyricPosition(21); await Task.Delay(70); UpdateLayout();
            double movingOffset = LyricsScroll.VerticalOffset;
            await Task.Delay(680); UpdateLayout();
            Check("current lyric scroll eases into its reading position", LyricsScroll.VerticalOffset > movingOffset && !LyricsScroll.HasAnimatedProperties);
            double earlyProgress = lyricFills[4].Progress;
            UpdateLyricPosition(23);
            Check("wrapped active lyric fills progressively across its full text", lyricViews[4].ActualHeight > 24 && lyricFills[4].ActualHeight >= lyricViews[4].ActualHeight && lyricFills[4].Progress > earlyProgress && lyricFills[4].Progress < 1);
            Capture(Path.Combine(output, "lyrics-karaoke-expanded.png"));
            double automaticOffset = LyricsScroll.VerticalOffset;
            LyricsScroll.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = PreviewMouseWheelEvent });
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.Render);
            double manualOffset = LyricsScroll.VerticalOffset;
            Check("mouse wheel scrolls lyrics and enables manual priority", manualLyricsScroll && manualOffset > automaticOffset && FollowLyricsButton.IsVisible);
            UpdateLyricPosition(125); await Task.Delay(100); UpdateLayout();
            Check("sung line changes do not steal manual scroll position", Math.Abs(LyricsScroll.VerticalOffset - manualOffset) < 1);
            LyricsScroll.RaiseEvent(new System.Windows.Controls.Primitives.DragStartedEventArgs(0, 0) { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragStartedEvent });
            Check("lyrics scrollbar drag retains manual priority", manualLyricsScroll);
            ResumeLyricsFollow(this, new RoutedEventArgs()); await Task.Delay(80); UpdateLayout();
            Check("follow button restores automatic lyric tracking", !manualLyricsScroll && !FollowLyricsButton.IsVisible && LyricsScroll.VerticalOffset > manualOffset);
            Check("keyboard language letters are white", KeyboardText.Foreground is SolidColorBrush languageInk && languageInk.Color == Colors.White);
            SetExpanded(false); await AwaitShellAsync();
            UpdateLyricPosition(125);
            Check("compact playback advances lyric index while text is hidden", currentLyricIndex == 25 && !LyricsScroll.IsVisible);
            SetExpanded(true); await AwaitShellAsync(); LayoutSyntheticPlayer(); await Task.Delay(100); UpdateLayout();
            var activeBounds = lyricViews[25].TransformToAncestor(LyricsScroll).TransformBounds(new Rect(lyricViews[25].RenderSize));
            Check("reopening paused lyrics reveals unchanged current line", currentLyricIndex == 25 && LyricsScroll.VerticalOffset > 0 && activeBounds.Top >= 0 && activeBounds.Bottom <= LyricsScroll.ActualHeight);
            Capture(Path.Combine(output, "lyrics-reopened.png"));
            Navigation.SelectedIndex = 2; await AwaitShellAsync();
            Navigation.SelectedIndex = 0; await AwaitShellAsync(); LayoutSyntheticPlayer(); await Task.Delay(100); UpdateLayout();
            activeBounds = lyricViews[25].TransformToAncestor(LyricsScroll).TransformBounds(new Rect(lyricViews[25].RenderSize));
            Check("returning to player reveals current lyric without a new timestamp", activeBounds.Top >= 0 && activeBounds.Bottom <= LyricsScroll.ActualHeight);
            SetExpanded(false); await AwaitShellAsync();
            CompactTrack.Text = longLyrics.Lines[25].Text;
            ApplyCompactPlayback(true, false, Artwork.Source);
            UpdateCompactLyricProgress(126, 25); UpdateLayout();
            double initialFill = CompactLyricFill.Clip.Bounds.Width;
            Check("compact player keeps artwork without an indicator on pause", CompactArtworkFrame.IsVisible && !CompactPlaybackBars.IsVisible && !Clock.IsVisible && !KeyboardBadge.IsVisible && !Battery.IsVisible);
            ApplyCompactPlayback(true, true, Artwork.Source); await Task.Delay(120);
            Check("playing compact indicator animates all bars", CompactPlaybackBars.IsVisible && equalizerAnimating && CompactPlaybackBars.Children.OfType<System.Windows.Shapes.Rectangle>().All(x => x.RenderTransform.HasAnimatedProperties));
            SetExpanded(true); await AwaitShellAsync();
            Check("hidden compact indicator releases animation clocks", !equalizerAnimating && CompactPlaybackBars.Children.OfType<System.Windows.Shapes.Rectangle>().All(x => !x.RenderTransform.HasAnimatedProperties));
            SetExpanded(false); await AwaitShellAsync(); ApplyCompactPlayback(true, false, Artwork.Source);
            Check("paused compact indicator hides and releases animation clocks", !equalizerAnimating && !CompactPlaybackBars.IsVisible && CompactPlaybackBars.Children.OfType<System.Windows.Shapes.Rectangle>().All(x => !x.RenderTransform.HasAnimatedProperties));
            UpdateCompactLyricProgress(128, 25);
            double laterFill = CompactLyricFill.Clip.Bounds.Width;
            Check("compact lyric fills progressively within its line interval", CompactLyricFill.IsVisible && initialFill > 0 && laterFill > initialFill);
            UpdateCompactLyricProgress(128, 25);
            Check("compact lyric fill stays fixed when playback position is paused", CompactLyricFill.Clip.Bounds.Width == laterFill);
            var existingClip = CompactLyricFill.Clip;
            ApplyCompactPlayback(true, false, Artwork.Source);
            Check("media refresh keeps unspoken text muted without replacing the fill clip", ReferenceEquals(CompactTrack.Foreground, FindResource("Muted")) && ReferenceEquals(existingClip, CompactLyricFill.Clip));
            UpdateCompactLyricProgress(128.05, 25);
            Check("sub-tick playback advances cached lyric clip smoothly", ReferenceEquals(existingClip, CompactLyricFill.Clip) && CompactLyricFill.Clip.Bounds.Width > laterFill);
            var tintedMaterial = CompactMaterialColors();
            await Task.Delay(760);
            var paletteBrush=Shell.Background as LinearGradientBrush;
            var paletteStart=paletteBrush!.GradientStops[0].Color;
            Check("compact material follows warm artwork while keeping white text readable", tintedMaterial.Top.R > tintedMaterial.Top.B && ContrastRatio(tintedMaterial.Top, Color.FromRgb(240, 241, 243)) >= 4.5);
            settings.ArtworkTint = false; UpdateArtworkMaterial(true, Artwork.Source);
            Check("palette transition retains the existing brush and its first visible color",ReferenceEquals(Shell.Background,paletteBrush)&&paletteBrush.GradientStops[0].Color==paletteStart);
            await Task.Delay(240);var paletteMiddle=paletteBrush.GradientStops[0].Color;
            ApplyShellAppearance();
            Check("appearance refresh preserves an intermediate palette color",ReferenceEquals(Shell.Background,paletteBrush)&&paletteMiddle!=paletteStart&&paletteBrush.GradientStops[0].Color==paletteMiddle&&paletteMiddle!=CompactMaterialColors().Top);
            await Task.Delay(560);
            Check("palette settles at the new material without a final jump",paletteBrush.GradientStops[0].Color==CompactMaterialColors().Top);
            Check("artwork tint can be disabled without changing player state", CompactMaterialColors().Top == Color.FromRgb(39, 40, 42) && CompactArtworkFrame.IsVisible);
            settings.ArtworkTint = true; UpdateArtworkMaterial(true, Artwork.Source); await Task.Delay(350);
            Capture(Path.Combine(output, "compact-karaoke.png"));
            pausePresentation.IsActive(true, true, Environment.TickCount64);
            RefreshIdleContent(); await AwaitShellAsync(); UpdateLayout();
            double loadingWidth = StandbyCompactWidth;
            BeginLyricsLoading();
            Check("lyrics search preserves compact width", lyricsLoading && Math.Abs(StandbyCompactWidth - loadingWidth) < 1);
            var savedOverride = settings.CompactWidthOverride;
            settings.CompactWidthOverride = 544;
            Check("manual width replaces pending lyric width", Math.Abs(StandbyCompactWidth - CompactWidth) < .1);
            settings.CompactWidthOverride = savedOverride;
            Check("lyrics search preserves expanded player layout", PlayerHasLyrics);
            ShowLyrics(longLyrics, longLyrics.Status); UpdateLyricPosition(125);
            Check("lyrics arrival releases loading state", !lyricsLoading && lyricsResult?.Synced == true);
            double retainedWidth = StandbyCompactWidth;
            ShowLyrics(new Services.LyricsResult("Новая песня без готового текста", []), "Новая песня без готового текста"); RefreshIdleContent();
            Check("new song without lyrics retains established music width", Math.Abs(StandbyCompactWidth - retainedWidth) < 1);
            UpdateCompactText("Смена песни A"); await Task.Delay(40);
            UpdateCompactText("Смена песни B");
            int outgoingAlpha = 0;
            if (CompactTextSnapshot.Source is BitmapSource outgoingText)
            {
                var pixels = new byte[outgoingText.PixelWidth * outgoingText.PixelHeight * 4];
                outgoingText.CopyPixels(pixels, outgoingText.PixelWidth * 4, 0);
                for (int i = 3; i < pixels.Length; i += 4) outgoingAlpha = Math.Max(outgoingAlpha, pixels[i]);
            }
            Check("interrupted compact fade captures fully opaque outgoing text", outgoingAlpha >= 240, $"header={Header.IsVisible}, width={CompactTextContent.ActualWidth}, maxAlpha={outgoingAlpha}");
            UpdateCompactText("Проверка перехода строки"); await Task.Delay(420);
            Check("compact text fade releases its outgoing snapshot", CompactTextSnapshot.Source == null && CompactTextSnapshot.Visibility == Visibility.Collapsed && CompactTextContent.Opacity == 1);
            pausePresentation.IsActive(true, true, Environment.TickCount64); RefreshIdleContent(); await AwaitShellAsync(); UpdateLayout();
            string originalTitle = media.Title;
            BeginTrackVisualHold(CurrentVisualKey, verification: true);
            typeof(Services.MediaService).GetProperty(nameof(media.Title))!.SetValue(media, "Следующий трек");
            BeginTrackVisualHold(CurrentVisualKey, verification: true);
            typeof(Services.MediaService).GetProperty(nameof(media.ArtworkReady))!.SetValue(media, false);
            UpdateMedia();
            ShowLyrics(new Services.LyricsResult("Текста нет", []), "Текста нет"); RefreshIdleContent();
            await Task.Delay(1100); UpdateTrackIntroduction(); RefreshIdleContent();
            Check("loading track shows new title and artist beyond introduction second", trackVisualPending && IsTrackIntroduction && CompactTrack.Text == CompactTrackCaption && Shell.Opacity == 1 && TrackVisualSnapshot.Source == null && CompactPresentationWidth == heldWindowWidth);
            lyricsReadyVisualKey = "obsolete-track";
            typeof(Services.MediaService).GetProperty(nameof(media.ArtworkReady))!.SetValue(media, true);
            TryCommitTrackVisual(); await Task.Delay(30);
            Check("stale lyric completion cannot commit a newer track", trackVisualPending);
            lyricsReadyVisualKey = CurrentVisualKey; TryCommitTrackVisual(); await Task.Delay(360); UpdateLayout();
            Check("ready lyrics finish loading without hiding island", !trackVisualPending && TrackVisualSnapshot.Source == null && Shell.Opacity == 1);
            ShowLyrics(new Services.LyricsResult("Интро", [new Services.LyricLine(10, "Первая строка")]), "Интро"); UpdateLyricPosition(0); RefreshIdleContent();
            Check("intro shows track title and artist before first timed line", CompactTrack.Text == CompactTrackCaption && CompactTrack.Text.Contains(media.Artist) && !HasTimedCompactLyrics);
            Check("compact artist shares the expanded artist and visualizer color transition",compactCaptionStyled&&CompactTrack.Inlines.LastInline is System.Windows.Documents.Run artistRun&&artistRun.Text==" · "+media.Artist&&ReferenceEquals(artistRun.Foreground,playbackAccent));
            ShowLyrics(new Services.LyricsResult("Пустое интро", [new Services.LyricLine(0, ""), new Services.LyricLine(10, "Первая строка")]), "Пустое интро"); UpdateLyricPosition(1); RefreshIdleContent();
            Check("empty timed line keeps track caption visible", CompactTrack.Text == CompactTrackCaption && !HasTimedCompactLyrics);
            await Task.Delay(1050); UpdateTrackIntroduction();
            UpdateLyricPosition(11); RefreshIdleContent();
            Check("first sung line replaces caption when its time arrives", CompactTrack.Text == "Первая строка" && HasTimedCompactLyrics);
            Check("timed lyrics clear the artist-specific text styling",!compactCaptionStyled&&CompactTrack.Inlines.Count==1);
            ShowLyrics(new Services.LyricsResult("Метки модели",[new(1,"Прочитанная строка",1.5),new(2,"Следующая строка",2.5)]),"Метки модели");
            UpdateLyricPosition(1.6);RefreshIdleContent();
            Check("model gaps keep the read lyric instead of flashing the title",currentLyricIndex==0&&HasTimedCompactLyrics&&CompactTrack.Text=="Прочитанная строка"&&!compactCaptionStyled);
            UpdateLyricPosition(2);RefreshIdleContent();
            Check("the next model lyric replaces the held line at its start",currentLyricIndex==1&&CompactTrack.Text=="Следующая строка");
            UpdateLyricPosition(2.6);RefreshIdleContent();
            Check("the actual final outro can restore the track caption",!HasTimedCompactLyrics&&compactCaptionStyled);
            typeof(Services.MediaService).GetProperty(nameof(media.Title))!.SetValue(media, originalTitle);
            CancelTrackVisualHold();
            SetExpanded(true); await AwaitShellAsync(); LayoutSyntheticPlayer();
            ShowLyrics(new Services.LyricsResult("Во внешних источниках текста нет", []), "Во внешних источниках текста нет");
            Height = 432; UpdateLayout();
            Capture(Path.Combine(output, "player-without-lyrics.png"));
            Check("empty lyrics use concise status with source details in tooltip", LyricsStatus.Text == "Текст песни не найден" && (string)LyricsStatus.ToolTip == "Во внешних источниках текста нет");
            var volumeBounds = Volume.TransformToAncestor(MediaPanel).TransformBounds(new Rect(Volume.RenderSize));
            Check("short player keeps volume controls inside visible panel", volumeBounds.Top >= 0 && volumeBounds.Bottom <= MediaPanel.ActualHeight + 1);
            ShowLyrics(new Services.LyricsResult("Текст без таймкодов", [], "Проверочный обычный текст"), "Текст без таймкодов");
            Top = Services.WindowInterop.WorkArea(handle).Top;
            Height = 630; UpdateLayout();
            double oldLyricsHeight = LyricsScroll.ActualHeight, oldWidth = Width;
            Pin.IsChecked = false; settings.Pinned = false;
            ResizeIslandStarted(HeightHandle, new System.Windows.Controls.Primitives.DragStartedEventArgs(0, 0));
            ResizeIslandBy(160); UpdateLayout();
            Check("resizing grows lyrics viewport without scaling text or width", Height > 630 && LyricsScroll.ActualHeight > oldLyricsHeight && Width == oldWidth && TrackTitle.FontSize == 21);
            Check("resize holds view during drag without enabling pin", Pin.IsChecked == false && !settings.Pinned && draggingWindow);
            ResizeIslandBy(10000);
            Check("resize stops at work area bottom", Top + Height <= Services.WindowInterop.WorkArea(handle).Bottom + .1);
            ResizeIslandCompleted(HeightHandle, new System.Windows.Controls.Primitives.DragCompletedEventArgs(0, 160, false));
            Check("resize releases interaction state", !draggingWindow);
            Check("expanded view has separate move and resize handles", MoveHandle.IsVisible && HeightHandle.IsVisible);
            Capture(Path.Combine(output, "lyrics-resized.png"));
            UpdateLyricPosition(50);
            Check("plain lyrics do not simulate synchronization", currentLyricIndex == -1 && lyricViews.Count == 0 && LyricsLines.Children.Count == 1);
            settings.ClipboardNotifications = true; settings.AutoTranslateClipboard = false;
            var guardedReply = new ClipboardEntry { Text = "Русский ответ", Translation = "English reply" };
            noticeEntry = guardedReply; verificationClipboardText = "Другой текст";
            translationGate.Complete("ru", "en");
            await CopyTranslationResultAsync(guardedReply, System.Threading.CancellationToken.None);
            Check("reverse reply never overwrites a newer clipboard copy", verificationClipboardText == "Другой текст" && translationGate.EnglishReplyArmed);
            verificationClipboardText = guardedReply.Text;
            await CopyTranslationResultAsync(guardedReply, System.Threading.CancellationToken.None);
            Check("reverse reply writes English once and keeps source in history", verificationClipboardText == "English reply" && lastClipboard == "English reply" && !translationGate.EnglishReplyArmed && guardedReply.Text == "Русский ответ");
            DismissClipboardNotice(this, EventArgs.Empty); await AwaitShellAsync();
            string copiedFixture = Path.Combine(output, "copied-file-fixture.txt"); File.WriteAllText(copiedFixture, "Synthetic clipboard file test");
            HandleCopiedFiles([copiedFixture]); SetExpanded(false); await AwaitShellAsync(); UpdateLayout();
            Check("file copy shows native-style card with shelf action", CompactCard.IsVisible && CompactCardTitle.Text == "Файл скопирован" && CompactCardText.Text == "copied-file-fixture.txt" && CompactCardAction.Content as string == "На полку");
            Capture(Path.Combine(output, "file-copy-notice.png"));
            CompactCardActionClick(this, new RoutedEventArgs());
            Check("file copy card adds original file reference to shelf", files.Any(x => x.Path == copiedFixture) && !clipboardNoticeActive);
            SetExpanded(true); await AwaitShellAsync();
            var copied = new ClipboardEntry { Text = "Проверка копирования текста" };
            HandleCopiedText(copied); UpdateLayout();
            Check("clipboard notification appears inside expanded island", ClipboardNotice.IsVisible && ClipboardNoticeTitle.Text == "Текст скопирован");
            Capture(Path.Combine(output, "clipboard-notice.png"));
            SetExpanded(false); await AwaitShellAsync();
            SetExpanded(true); await AwaitShellAsync();
            Check("expanded clipboard never duplicates toolbar", ClipboardNotice.IsVisible && !CompactCard.IsVisible);
            SetExpanded(false); await AwaitShellAsync();
            Check("clipboard becomes a compact notification card", CompactCard.IsVisible && CompactCardTitle.Text == "Текст скопирован" && Header.Visibility == Visibility.Collapsed && !CompactNotice.IsVisible && CompactTrack.Visibility == Visibility.Collapsed && ClipboardNotice.Visibility == Visibility.Collapsed && Math.Abs(Height - CompactPresentationHeight) < .1);
            Capture(Path.Combine(output, "clipboard-compact.png"));
            double shortNoticeWidth = Width;
            var beforeNoticeColors = CompactMaterialColors();
            ShowClipboardNotice(copied, "Проверка ширины уведомления", new string('W', 150), 5);
            Check("notification inherits current island material", CompactMaterialColors() == beforeNoticeColors);
            await AwaitShellAsync(); UpdateLayout();
            Check("long notification expands horizontally while preserving compact height", Width > shortNoticeWidth && Math.Abs(Height - CompactPresentationHeight) < .1);
            Check("notification width is capped inside its monitor", Width <= 1040 && Left + Width <= Services.WindowInterop.WorkArea(handle).Right + 1);
            ShowClipboardNotice(copied, "Текст скопирован", copied.Text, 5); await AwaitShellAsync();
            Check("notification finishes without old frame or exposed resize handles", CompactSnapshot.Source == null && !CompactLeftHandle.IsVisible && !CompactRightHandle.IsVisible);
            ShowClipboardNotice(copied, "Переводим на русский…", copied.Text, 15, busy: true);
            Check("translation indicator animates during request", CompactNoticeIcon.RenderTransform is RotateTransform activeRotation && activeRotation.HasAnimatedProperties);
            var loadingRotation = CompactNoticeIcon.RenderTransform as RotateTransform;
            DismissClipboardNotice(this, EventArgs.Empty);
            Check("translation animation stops when notice closes", loadingRotation?.HasAnimatedProperties == false);
            await AwaitShellAsync();
            Check("dismissing clipboard notice restores compact content", CompactCard.Visibility == Visibility.Collapsed && Header.IsVisible && CompactTrack.Visibility == Visibility.Visible && Math.Abs(Height - CompactHeight) < .1);
            Navigation.SelectedIndex = 0;
            copied.Translation = "Проверочный перевод";
            ShowClipboardNotice(copied, "Перевод на русский", copied.Translation, 5);
            Check("collapsed notification morphs with outgoing frame and delayed incoming content", CompactSnapshot.Source != null && CompactCard.HasAnimatedProperties && shellMoving);
            OpenClipboardNotice(this, new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            Check("opening translated notice remembers previous player page", Navigation.SelectedIndex == 2 && clipboardReturnTab == 0 && clipboardNoticeTimer.Interval == TimeSpan.FromSeconds(5));
            UpdateTranslationHover(true);
            Check("translation stays open while reading", !clipboardNoticeTimer.IsEnabled && clipboardNoticeActive);
            UpdateTranslationHover(false);
            Check("translation resumes after pointer leaves", clipboardNoticeTimer.IsEnabled);
            var returnWatch = System.Diagnostics.Stopwatch.StartNew();
            while (clipboardNoticeActive && returnWatch.Elapsed < TimeSpan.FromSeconds(6.5)) await Task.Delay(50);
            await AwaitShellAsync();
            Check("translation returns to player after five seconds", Navigation.SelectedIndex == 0 && !clipboardNoticeActive && clipboardReturnTab == null && returnWatch.Elapsed.TotalSeconds >= 4.9, $"tab={Navigation.SelectedIndex}, active={clipboardNoticeActive}, return={clipboardReturnTab}, timer={clipboardNoticeTimer.IsEnabled}, elapsed={returnWatch.Elapsed.TotalSeconds:0.00}");
            Navigation.SelectedIndex = 3;
            ShowClipboardNotice(copied, "Перевод на русский", copied.Translation, 5);
            OpenClipboardNotice(this, new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            Check("translation remembers a non-player page", clipboardReturnTab == 3);
            Navigation.SelectedIndex = 1;
            DismissClipboardNotice(this, EventArgs.Empty);
            Check("manual navigation cancels automatic return", Navigation.SelectedIndex == 1 && clipboardReturnTab == null);
            settings.TelegramNotificationsEnabled = true;
            Navigation.SelectedIndex = 0; SetExpanded(true); await AwaitShellAsync();
            ReceiveTelegramNotification(new Services.TelegramMessage(1, "Проверка уведомления", "Это тест интерфейса, а не сообщение Telegram.", DateTimeOffset.UtcNow));
            Check("Telegram banner preserves player page", TelegramNotice.IsVisible && Navigation.SelectedIndex == 0 && TelegramNoticeTitle.Text == "Проверка уведомления" && ClipboardNotice.Visibility == Visibility.Collapsed);
            Capture(Path.Combine(output, "telegram-expanded.png"));
            ReceiveTelegramNotification(new Services.TelegramMessage(2, "Второе тестовое уведомление", "Проверка очереди сообщений", DateTimeOffset.UtcNow));
            Check("Telegram messages queue instead of overwriting", telegramQueue.Count == 1 && TelegramNoticeTitle.Text == "Проверка уведомления");
            DismissTelegramNotice(this, EventArgs.Empty);
            Check("Telegram queue advances to next message", telegramQueue.Count == 0 && TelegramNoticeTitle.Text == "Второе тестовое уведомление");
            SetExpanded(false); await AwaitShellAsync();
            Check("Telegram uses two-line compact card without track overlap", CompactCard.IsVisible && CompactCardTitle.Text.Contains("Telegram") && Header.Visibility == Visibility.Collapsed && !CompactTelegramHost.IsVisible && CompactTrack.Visibility == Visibility.Collapsed && Math.Abs(Height - CompactPresentationHeight) < .1);
            FlyTelegramPlane(); await Task.Delay(210);
            Check("Telegram uses the official logo without a flying overlay", !planeFlying && !FlyingTelegramPlane.IsVisible && CompactCardBrand.Source!=null);
            Capture(Path.Combine(output, "telegram-plane-in-flight.png"));
            await Task.Delay(1100);
            Check("Telegram plane lands and releases its animation clocks", !planeFlying && !FlyingTelegramPlane.IsVisible && ReferenceEquals(FlyingTelegramPlane.RenderTransform, Transform.Identity) && !CompactCardIcon.HasAnimatedProperties);
            bool savedReduced = Motion.Reduced; Motion.Reduced = true; FlyTelegramPlane();
            Check("Telegram plane respects reduced motion", !planeFlying && !CompactCardIcon.HasAnimatedProperties);
            Motion.Reduced = savedReduced;
            Capture(Path.Combine(output, "telegram-compact.png"));
            await Task.Delay(5300); await AwaitShellAsync();
            Check("Telegram message clears after five seconds", !telegramNoticeActive && CompactCard.Visibility == Visibility.Collapsed && Header.IsVisible && CompactTrack.Visibility == Visibility.Visible && Navigation.SelectedIndex == 0);
            DisableTelegramNotifications();
            await VerifySocialNotificationsAsync(Check, output);
            await VerifyDeviceNoticeAsync(Check, output);
            ReceiveTelegramNotification(new Services.TelegramMessage(3, "Тест", "Не должен появиться", DateTimeOffset.UtcNow));
            Check("disabled Telegram listener does not show messages", !telegramNoticeActive && telegramQueue.Count == 0);
            settings.HideStyle = "Капля вверх";
            HideAnimated(); await Task.Delay(80); Reveal(); await AwaitShellAsync(); await Task.Delay(750);
            Check("show cancels an in-flight hide without losing window", IsVisible && !hiding && IsHitTestVisible && Opacity == 1);
            foreach (string hide in new[] { "Капля вверх", "Схлопывание", "Растворение" })
            {
                settings.HideStyle = hide; HideAnimated(); await Task.Delay(520);
                Check("hide completes and releases input: " + hide, !IsVisible && !hiding && IsHitTestVisible);
                Reveal(); await AwaitShellAsync(); await Task.Delay(750);
                Check("show restores opacity and geometry: " + hide, IsVisible && IsHitTestVisible && Opacity == 1);
            }
            Navigation.SelectedIndex=0;SetExpanded(true);await AwaitShellAsync();
            var videoFields=new[]{"IsVideo","Artwork","Duration","CanPlay","Artist","Source"};
            var videoSaved=videoFields.ToDictionary(name=>name,name=>typeof(Services.MediaService).GetProperty(name)!.GetValue(media));
            foreach(var pair in new Dictionary<string,object?>{{"IsVideo",true},{"Artwork",null},{"Duration",0d},{"CanPlay",false},{"Artist","YouTube"}})
                typeof(Services.MediaService).GetProperty(pair.Key)!.SetValue(media,pair.Value);
            RefreshVideoPresentation();
            Check("title-only video removes music placeholder and unknown timeline",ArtworkFrame.Visibility==Visibility.Collapsed&&ArtworkColumn.Width.Value==0&&Timeline.Visibility==Visibility.Collapsed&&TimelineLabels.Visibility==Visibility.Collapsed);
            Check("title-only video shows source and hides unavailable controls and lyrics",VideoSourceBadge.Visibility==Visibility.Visible&&TrackArtist.Visibility==Visibility.Collapsed&&TransportButtons.Visibility==Visibility.Collapsed&&PlayerLyricsArea.Visibility==Visibility.Collapsed);
            typeof(Services.MediaService).GetProperty(nameof(media.CanPlay))!.SetValue(media,true);
            RefreshVideoPresentation();
            Check("title-only YouTube offers playback on its tile",VideoFallback.Visibility==Visibility.Visible && ArtworkFrame.Visibility==Visibility.Visible);
            typeof(Services.MediaService).GetProperty(nameof(media.CanPlay))!.SetValue(media,false);
            RefreshVideoPresentation();
            var videoTitleSaved=TrackTitle.Text;
            TrackTitle.Text="Название видео без обложки и длительности занимает всю ширину острова";
            await AwaitShellAsync();Capture(Path.Combine(output,"youtube-title-only.png"));
            TrackTitle.Text=videoTitleSaved;
            var savedVideoId=typeof(Services.MediaService).GetField("youtubeId",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(media);
            typeof(Services.MediaService).GetProperty(nameof(media.Source))!.SetValue(media,"youtube.window");
            typeof(Services.MediaService).GetField("youtubeId",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.SetValue(media,"abcdefghijk");
            typeof(Services.MediaService).GetProperty(nameof(media.Artist))!.SetValue(media,"Fixture channel");
            media.SetPreviewArtwork(new BitmapImage(new Uri("pack://application:,,,/Assets/Welcome/revenge.jpg")));
            RefreshVideoPresentation();
            Check("enriched YouTube window keeps a widescreen thumbnail and real channel",ArtworkFrame.Visibility==Visibility.Visible&&Artwork.Width==144&&Artwork.Height==81&&TrackArtist.Visibility==Visibility.Visible);
            Check("enriched YouTube fallback supplies video links and artwork to the UI and RPC",OpenYouTubeButton.Visibility==Visibility.Visible&&media.TrackPageUrl=="https://www.youtube.com/watch?v=abcdefghijk"&&media.ArtworkUrl=="https://i.ytimg.com/vi/abcdefghijk/hqdefault.jpg");
            typeof(Services.MediaService).GetField("youtubeId",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.SetValue(media,savedVideoId);
            foreach(var pair in videoSaved)typeof(Services.MediaService).GetProperty(pair.Key)!.SetValue(media,pair.Value);
            var savedAlbumLyrics=lyricsResult;
            ShowLyrics(new Services.LyricsResult("Текст не найден",[]),"Текст не найден");RefreshVideoPresentation();await Task.Delay(650);UpdateLayout();
            Check("missing lyrics use centered album-first layout without an empty lyric region",albumLayout&&Artwork.Width==176&&System.Windows.Controls.Grid.GetRow(TrackDetails)==1&&TrackTitle.TextAlignment==TextAlignment.Center&&TrackArtist.TextAlignment==TextAlignment.Center&&PlayerLyricsArea.Visibility==Visibility.Collapsed);
            Check("notification cards do not add an outline around the player",ClipboardNotice.BorderThickness==new Thickness(0)&&TelegramNotice.BorderThickness==new Thickness(0)&&ContentTabs.FocusVisualStyle==null);
            Check("album view omits duplicate queue and manual lyric search",FindName("NextTrackRow")==null&&FindName("FindAlbumLyrics")==null);
            Capture(Path.Combine(output,"album-first-no-lyrics.png"));
            foreach(int direction in new[]{-1,1,0})
            {
                string original=TrackTitle.Text;
                PolishedMotion.SlideTrack(TrackIdentity,()=>TrackTitle.Text=original+" · next",direction);
                await Task.Delay(180);
                var outgoing=PolishedMotion.TrackSlideOffset(TrackIdentity);
                var incoming=TrackIdentity.RenderTransform as TranslateTransform;
                Check("track carousel separates outgoing and incoming movement: "+direction,outgoing!=null&&incoming!=null&&(direction==0?outgoing.Value.Y<0&&incoming.Y>0:outgoing.Value.X*direction>0&&incoming.X*direction<0));
                await Task.Delay(600);
                Check("track carousel releases outgoing frame: "+direction,!PolishedMotion.IsTrackSliding(TrackIdentity)&&PolishedMotion.SnapshotCount(TrackIdentity)==0);
                TrackTitle.Text=original;
            }
            ShowLyrics(savedAlbumLyrics,savedAlbumLyrics?.Status??"");
            RefreshVideoPresentation();await AwaitShellAsync();
            Check("music presentation returns centered after title-only video",ArtworkFrame.Visibility==Visibility.Visible&&ArtworkColumn.Width.Value==0&&Artwork.Width==96&&Artwork.Height==96&&TrackTitle.TextAlignment==TextAlignment.Center&&TrackArtist.TextAlignment==TextAlignment.Center&&System.Windows.Controls.Grid.GetRow(TrackDetails)==1&&VideoSourceBadge.Visibility==Visibility.Collapsed&&Timeline.Visibility==Visibility.Visible&&TransportButtons.Visibility==Visibility.Visible&&OpenYouTubeButton.Visibility==Visibility.Collapsed);
            var savedNeighborFetch=neighborFetch;
            // This scenario owns its cover. Earlier playback fixtures may end without artwork.
            Artwork.Source = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null,
                new byte[] { 70, 105, 140, 255, 80, 120, 160, 255, 90, 135, 180, 255, 100, 150, 200, 255 }, 8);
            ArtFallback.Visibility = Visibility.Collapsed;
            using(var neighborStream=new MemoryStream())
            {
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create((BitmapSource)Artwork.Source));encoder.Save(neighborStream);
                byte[] coverBytes=neighborStream.ToArray();int requests=0;
                neighborFetch=_=>{requests++;return Task.FromResult(coverBytes);};
                string shown="",url="https://music-avatars.music.yandex.net/verification/cover";
                SetNeighborCover(NextCoverButton,NextCoverImage,url,"Next",ref shown,true,"Next artist");
                Check("neighbor card shows the track and artist below its cover",NextCoverTitle.Text=="Next"&&NextCoverArtist.Text=="Next artist");
                Check("queue artwork is decoded through the download path",NextCoverImage.Source is BitmapSource&&NextCoverButton.Visibility==Visibility.Visible&&requests==1);
                NextCoverImage.Source=null;
                SetNeighborCover(NextCoverButton,NextCoverImage,url,"Next",ref shown,true);
                Check("queue artwork cache restores a missing image without another request",NextCoverImage.Source!=null&&requests==1);
                var pendingCover=new TaskCompletionSource<byte[]>();neighborFetch=_=>pendingCover.Task;
                SetNeighborCover(NextCoverButton,NextCoverImage,url+"-late","Late",ref shown,true);
                Check("queue metadata remains visible while artwork is loading",NextCoverButton.Visibility==Visibility.Visible&&NextCoverTitle.Text=="Late"&&NextCoverImage.Source==null);
                SetNeighborCover(NextCoverButton,NextCoverImage,"","",ref shown,false);
                pendingCover.SetResult(coverBytes);await Task.Delay(50);
                Check("late queue artwork cannot restore a departed track",NextCoverImage.Source==null&&NextCoverButton.Visibility==Visibility.Collapsed);
            }
            neighborFetch=savedNeighborFetch;
            PreviousCoverImage.Source=NextCoverImage.Source=Artwork.Source;
            PreviousCoverButton.Visibility=NextCoverButton.Visibility=Visibility.Visible;UpdateLayout();
            var nextOrigin=NextCoverImage.TranslatePoint(new Point(32,32),TrackIdentity);
            var centerOrigin=ArtworkFrame.TranslatePoint(new Point(ArtworkFrame.ActualWidth/2,ArtworkFrame.ActualHeight/2),TrackIdentity);
            NextCoverButton.Visibility=Visibility.Collapsed;
            RollCoverCarousel(-1,sourceOrigin:nextOrigin);
            var rolling=ArtworkFrame.RenderTransform as TransformGroup;
            var rollingMove=rolling?.Children.OfType<TranslateTransform>().FirstOrDefault();
            var rollingSize=rolling?.Children.OfType<ScaleTransform>().FirstOrDefault();
            Check("lyric player rolls the next side cover towards its centered artwork",rollingMove?.X>0&&rollingSize?.ScaleX<1);
            Check("new queue data cannot move the starting position of the rolling cover",rollingMove!=null&&Math.Abs(rollingMove.X-(nextOrigin.X-centerOrigin.X))<1&&rollingMove.Y==0);
            await Task.Delay(180);
            double initialOffset=rollingMove?.X??0;
            ShowLyrics(null,"");
            Check("media presentation refresh retains the active cover transform",ReferenceEquals(ArtworkFrame.RenderTransform,rolling)&&CoverRollActive);
            await Task.Delay(150);
            Check("cover roll progresses across intermediate frames",rollingMove!=null&&rollingMove.X>0&&rollingMove.X<initialOffset);
            ShowLyrics(savedAlbumLyrics,savedAlbumLyrics?.Status??"");
            await Task.Delay(430);
            Check("cover roll settles at full center size",rollingMove!=null&&Math.Abs(rollingMove.X)<.01&&rollingSize!=null&&Math.Abs(rollingSize.ScaleX-1)<.01);
            RollCoverCarousel(1);
            Check("previous cover rolls from the left",ArtworkFrame.RenderTransform is TransformGroup leftRoll&&leftRoll.Children.OfType<TranslateTransform>().First().X<0);
            await Task.Delay(760);RefreshCarouselNeighbors();
            Capture(Path.Combine(output,"centered-lyrics-player.png"));
            var beforeClipPin=settings.Pinned;
            var clipFixture=new Services.YandexClip("ui-fixture","200","Fixture clip",128,new Uri("https://strm.yandex.ru/fixture/master.m3u8"));
            EnterClipPresentation(clipFixture);
            Check("clip mode holds its audio owner without changing pin preferences",media.ClipOwnerTrackId=="ui-fixture"&&settings.Pinned==beforeClipPin);
            Check("clip action stays selected throughout video playback",ClipAvailableMark.IsChecked==true);
            var clipPalette=BitmapSource.Create(1,1,96,96,PixelFormats.Bgra32,null,new byte[]{32,96,224,255},4);clipPalette.Freeze();
            var savedClipPalette=paletteArtwork;bool savedClipPaletteActive=paletteActive;
            UpdateArtworkMaterial(true,clipPalette);UpdateEqualizerTint();
            var beforeClipColor=artworkColor;
            ApplyCompactPlayback(false,false,clipPalette);
            Check("paused audio keeps cover colors and artist accent while a clip plays",paletteActive&&artworkColor==beforeClipColor&&ReferenceEquals(TrackArtist.Foreground,playbackAccent));
            UpdateArtworkMaterial(savedClipPaletteActive,savedClipPalette);UpdateEqualizerTint();
            Check("clip mode hides audio lyric lines and synchronization badge",PlayerLyricsArea.Visibility==Visibility.Collapsed&&WordTimingMark.Visibility==Visibility.Collapsed&&ClipPanel.Visibility==Visibility.Visible);
            Check("clip controls stay disabled until a first frame is ready",!PlayButton.IsEnabled&&!Timeline.IsEnabled&&!Volume.IsEnabled);
            clipLoading=false;RefreshClipPresentation();
            var tabClipOwner=media.ClipOwnerTrackId;var tabClipView=clipView;double tabClipPosition=clipPosition;
            int[] clipTabHidden=settings.HiddenTabs;settings.HiddenTabs=[];
            foreach(int clipTab in new[]{2,1,7,0}){Navigation.SelectedIndex=clipTab;await AwaitShellAsync();}
            settings.HiddenTabs=clipTabHidden;
            Check("navigation preserves the clip owner player position and selected action",clipMode&&media.ClipOwnerTrackId==tabClipOwner&&ReferenceEquals(clipView,tabClipView)&&clipPosition==tabClipPosition&&ClipAvailableMark.IsChecked==true);
            await AwaitShellAsync();UpdateLayout();
            double oldTransportY=PlayerTransport.TranslatePoint(new Point(),PlayerPlaybackArea).Y;
            double oldClipY=ClipPanel.TranslatePoint(new Point(),PlayerPlaybackArea).Y;
            var clipMovement=MoveClipBlocksAsync(true);
            Check("clip reorder starts at the previous rendered positions without a cut",Math.Abs(PlayerTransport.TranslatePoint(new Point(),PlayerPlaybackArea).Y-oldTransportY)<1&&Math.Abs(ClipPanel.TranslatePoint(new Point(),PlayerPlaybackArea).Y-oldClipY)<1,$"motion={Motion.Enabled}; controls={oldTransportY} -> {PlayerTransport.TranslatePoint(new Point(),PlayerPlaybackArea).Y}; clip={oldClipY} -> {ClipPanel.TranslatePoint(new Point(),PlayerPlaybackArea).Y}");
            await clipMovement;
            Check("clip moves above the same transport controls",clipAboveTransport&&ClipPanel.TranslatePoint(new Point(),PlayerPlaybackArea).Y<PlayerTransport.TranslatePoint(new Point(),PlayerPlaybackArea).Y&&ReferenceEquals(Timeline.Parent,PlayerTransport)&&ReferenceEquals(PlayButton.Parent,PlayerTransport.Children[2]));
            await MoveClipBlocksAsync(false);
            Check("return movement restores the song control order",!clipAboveTransport&&PlayerTransport.TranslatePoint(new Point(),PlayerPlaybackArea).Y<ClipPanel.TranslatePoint(new Point(),PlayerPlaybackArea).Y&&PlayerTransport.RenderTransform==Transform.Identity&&ClipPanel.RenderTransform==Transform.Identity);
            var beforeFullscreen=new Rect(Left,Top,Width,Height);var existingViewport=ClipViewport;
            SetClipFullscreen(true);UpdateLayout();
            Check("fullscreen reuses the clip viewport on the current monitor",clipFullscreen&&ReferenceEquals(ClipFullscreenViewport.Children[0],existingViewport)&&ClipFullscreenHost.IsVisible&&new Rect(Left,Top,Width,Height)==Services.WindowInterop.MonitorArea(handle));
            WindowKeyDown(this,new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,System.Windows.PresentationSource.FromVisual(this),0,System.Windows.Input.Key.Escape){RoutedEvent=PreviewKeyDownEvent});
            Check("Escape restores island bounds without closing the clip",!clipFullscreen&&clipMode&&new Rect(Left,Top,Width,Height)==beforeFullscreen&&ClipPanel.Children.Contains(existingViewport));
            var lyricReturn=CloseClipAsync(true);
            Check("return to lyrics keeps the live clip visible while text enters",!Motion.Enabled||clipClosing&&ClipPanel.Visibility==Visibility.Visible&&PlayerLyricsArea.Visibility==Visibility.Visible);
            await lyricReturn;
            Check("closing a clip restores audio lyrics and releases its media owner",media.ClipOwnerTrackId==null&&PlayerLyricsArea.Visibility==Visibility.Visible&&ClipPanel.Visibility==Visibility.Collapsed);
            Check("closing a clip clears the selected action",ClipAvailableMark.IsChecked==false);
            await AwaitShellAsync();UpdateLayout();
            ClipboardNoticeText.Text="Проверка движения уведомления";
            SetExpandedNoticeVisible(ClipboardNotice,true);
            Check("expanded notification animates its layout height",!Motion.Enabled||ClipboardNotice.HasAnimatedProperties);
            await Task.Delay(480);UpdateLayout();double beforeNoticeClose=ClipboardNotice.ActualHeight;
            SetExpandedNoticeVisible(ClipboardNotice,false);UpdateLayout();
            Check("closing notification retains its occupied space at the first frame",!Motion.Enabled||ClipboardNotice.Visibility==Visibility.Visible&&Math.Abs(ClipboardNotice.ActualHeight-beforeNoticeClose)<1);
            await Task.Delay(480);
            Check("notification releases its layout only after closing motion",ClipboardNotice.Visibility==Visibility.Collapsed&&double.IsNaN(ClipboardNotice.Height));
            if (Environment.GetCommandLineArgs().Contains("--translate-live"))
            {
                settings.ClipboardEnabled = true; settings.AutoTranslateClipboard = true;
                var foreign = new ClipboardEntry { Text = "Hello world" };
                HandleCopiedText(foreign);
                for (int attempt = 0; attempt < 80 && foreign.TranslationState == "Переводим на русский…"; attempt++) await Task.Delay(200);
                Check("automatic copy flow shows real Russian translation", foreign.Translation.Any(c => c is >= 'А' and <= 'я') && CompactCardText.Text == foreign.Translation.Replace('\n', ' '));
                Check("automatic translation keeps original clipboard entry", foreign.Text == "Hello world");
                SetExpanded(true); await AwaitShellAsync();
                Check("translated notice offers separate copy action", CopyNoticeTranslation.IsVisible && ClipboardNoticeText.Text == foreign.Translation);
                Capture(Path.Combine(output, "translation-live.png"));
                Check("English to Russian live result arms next Russian copy", translationGate.EnglishReplyArmed);
                var reply = new ClipboardEntry { Text = "Привет, мир" };
                verificationClipboardText = reply.Text;
                HandleCopiedText(reply);
                for (int attempt = 0; attempt < 100 && reply.TranslationState.StartsWith("Переводим на ", StringComparison.Ordinal); attempt++) await Task.Delay(200);
                Check("single copy keeps Russian original", reply.Translation.Any(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z') && verificationClipboardText == reply.Text);
                Check("reverse reply preserves original and consumes trigger", reply.Text == "Привет, мир" && !translationGate.EnglishReplyArmed && ClipboardNoticeTitle.Text == "Перевод на английский");
            }
        }
        catch (Exception ex) { failures++; checks.Add(new { name = "exception", pass = false, detail = ex.ToString() }); }
        finally
        {
            File.WriteAllText(Path.Combine(output, "ui-report.json"), JsonSerializer.Serialize(new { failures, checks }, new JsonSerializerOptions { WriteIndented = true }));
            System.Windows.Application.Current.Shutdown(failures == 0 ? 0 : 1);
        }
    }
    private static IEnumerable<T> VisualDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in VisualDescendants<T>(child)) yield return nested;
        }
    }
    private static double ContrastRatio(Color first, Color second)
    {
        double Channel(byte value) { double v = value / 255d; return v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4); }
        double Luminance(Color c) => .2126 * Channel(c.R) + .7152 * Channel(c.G) + .0722 * Channel(c.B);
        double a = Luminance(first), b = Luminance(second);
        return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
    }
    private void Capture(string path)
    {
        UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(this);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(Shell); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path); encoder.Save(stream);
    }
    private static void CaptureVisual(FrameworkElement visual, string path)
    {
        visual.UpdateLayout(); var dpi = VisualTreeHelper.GetDpi(visual);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(visual.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(visual.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(visual); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var stream = File.Create(path); encoder.Save(stream);
    }
    private async Task VerifyRecognitionAsync(string output)
    {
        timer.Stop();
        lyricTimer.Stop();
        verificationRecognitionAudio = await File.ReadAllBytesAsync(Path.Combine(output, "sample.wav"));
        recognitionConsent = true;
        Pin.IsChecked = true;
        Navigation.SelectedIndex = 0;
        SetExpanded(true);
        await AwaitShellAsync();
        HomePanel.Visibility = Visibility.Collapsed;
        MediaPanel.Visibility = Visibility.Visible;
        UpdateLayout();
        bool unknown = CurrentRecognitionTrack() == null;
        RecognizeSong.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        long deadline = Environment.TickCount64 + 38000;
        while (recognitionCancellation != null && Environment.TickCount64 < deadline)
            await Task.Delay(50);
        var result = recognition.History().SingleOrDefault();
        bool passed = unknown && result != null &&
            result.Title.Contains("Vesti la Giubba", StringComparison.OrdinalIgnoreCase) &&
            result.Artist.Contains("Enrico Caruso", StringComparison.OrdinalIgnoreCase);
        File.WriteAllText(Path.Combine(output, "recognition.json"), JsonSerializer.Serialize(new { passed, unknown, result }));
        Application.Current.Shutdown(passed ? 0 : 1);
    }

    private async Task AwaitShellAsync()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (shellMoving && watch.Elapsed < TimeSpan.FromSeconds(3)) await Task.Delay(30);
        await Task.Delay(50);
    }
}
