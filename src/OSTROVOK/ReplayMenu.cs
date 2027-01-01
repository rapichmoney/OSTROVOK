using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using OSTROVOK.Services;

namespace OSTROVOK;

public partial class MainWindow
{
    private const int ReplayHotkey = 941, ReplayToggleHotkey = 942, ReplayMenuHotkey = 943;
    private readonly HashSet<int> replayKeys = [];
    private readonly Dictionary<int, string> replayHotkeyChords = [];
    private readonly Dictionary<int, string> replayHotkeyLabels = [];
    private int? replayHotkeyCapture;
    private string replayToggleGesture = "", replaySaveGesture = "";
    private const string ReplayIcon = "M 12,2 A 10,10 0 1 1 12,22 A 10,10 0 1 1 12,2 M 12,8 A 4,4 0 1 1 12,16 A 4,4 0 1 1 12,8";
    private Func<Task>? toggleReplay;
    private bool replayManuallyControlled, replayStartWithIsland;
    private bool pendingReplayStartupOffer, replayStartupOfferVisible;
    private Func<bool, bool>? applyReplayStartupChoice;

    private void TryReplayStartupOffer()
    {
        if (!pendingReplayStartupOffer || screenReplay == null || !PlaybackSurfaceVisible || HasCompactNotification ||
            shellMoving || draggingWindow || clipFullscreen || welcome?.IsVisible == true || preferences?.IsVisible == true) return;
        pendingReplayStartupOffer = false;
        replayStartupOfferVisible = true;
        UpdateCompactNotification(true);
    }

    private void EnableReplayStartup(object sender, RoutedEventArgs e) => ChooseReplayStartup(true);
    private void DisableReplayStartup(object sender, RoutedEventArgs e) => ChooseReplayStartup(false);

    private void ChooseReplayStartup(bool start)
    {
        if (!replayStartupOfferVisible || applyReplayStartupChoice?.Invoke(start) != true) return;
        replayStartupOfferVisible = false;
        settings.ReplayStartupOfferPending = false;
        SaveSettings();
        UpdateCompactNotification(true);
        if (start) _ = StartReplayOnLaunchAsync();
    }
    private ClipboardEntry? replayNotice;
    private string? replayNoticeClip;
    private bool replaySaving;
    private Action? refreshReplayMenu;
    private string? replaySaveResult;

    private async Task StartReplayOnLaunchAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(10));
        if (closing || !replayStartWithIsland || replayManuallyControlled || screenReplay?.Running == true) return;
        await ToggleReplayAsync(automatic: true);
    }

    private void ShowReplayNotice(string title, string detail, string? clip = null, int seconds = 4)
    {
        replayNotice = new ClipboardEntry();
        replayNoticeClip = clip;
        ShowClipboardNotice(replayNotice, title, detail, seconds);
    }
    private bool replayBusy, replayActive, replayEnabled;
    private StackPanel? replaySettings;
    private Button? replayMenuButton;
    private TextBlock? replayStatus;
    private ScreenReplay? screenReplay;
    private DateTime replayFeedbackUntil;
    private Action? refreshReplayGallery, refreshReplayControls;
    private sealed record ReplayPreferences(string Monitor = "", int Fps = 30, int Seconds = 60,
        int Bitrate = 12, string? Microphone = null, bool? Enabled = null, bool? MicrophoneEnabled = null, bool SeparateDiscord = false, bool? CaptureApplications = null, bool? StartWithIsland = null,
        string? ToggleHotkey = null, string? SaveHotkey = null, string? MenuHotkey = null);
    private static LocalStore ReplayStore() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OSTROVOK-Replay"));
    private readonly DispatcherTimer replayPoll = new() { Interval = TimeSpan.FromSeconds(1) };

    private void AddReplayMenu()
    {
        if (replayMenuButton is Button previous)
        {
            TopNavigation.Children.Add(previous);
            return;
        }

        var store = ReplayStore();
        var preferences = store.Load("settings.json", () => new ReplayPreferences());
        replayEnabled = preferences.Enabled ?? App.ReplayPreview;
        replayStartWithIsland = preferences.StartWithIsland ?? App.ReplayPreview;
        if (preferences.StartWithIsland.HasValue) pendingReplayStartupOffer = false;
        var button = replayMenuButton = IconButton("Откаты", ReplayIcon, false);
        DockPanel.SetDock(button, Dock.Right);
        TopNavigation.Children.Add(button);
        var compact = IconButton("Откаты", ReplayIcon, false);
        compact.Width = 26;
        compact.Height = 26;
        compact.Padding = new Thickness(5, 2, 5, 2);
        compact.Margin = new Thickness(0, 0, 6, 0);
        compact.Click += (_, _) => OpenReplayActions(compact);
        CompactStatusActions.Children.Insert(0, compact);
        var replayButtons = new[] { button, compact }.Select(target =>
        {
            var dot = new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Fill = Brushes.Salmon,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
            var elapsed = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold, MinWidth = 34,
                VerticalAlignment = VerticalAlignment.Center };
            var indicator = new StackPanel { Orientation = Orientation.Horizontal };
            indicator.Children.Add(dot);
            indicator.Children.Add(elapsed);
            return (Target: target, Icon: target.Content, Indicator: indicator, Dot: dot, Elapsed: elapsed);
        }).ToArray();
        bool pulsing = false;

        string bundled = Path.Combine(AppContext.BaseDirectory, "capture", "ffmpeg.exe");
        string? executable = File.Exists(bundled) ? bundled : LocalFileConversion.FindFfmpeg();
        if (executable != null) screenReplay = new ScreenReplay(executable);

        var panel = replaySettings = new StackPanel();
        var enabled = new CheckBox { Content = "Включить откаты", IsChecked = replayEnabled,
            Style = (Style)Application.Current.FindResource("SettingsSwitch") };
        panel.Children.Add(enabled);
        var startup = new CheckBox { Content = "Запускать запись вместе с OSTROVOK", IsChecked = replayStartWithIsland,
            Style = (Style)Application.Current.FindResource("SettingsSwitch") };
        var actions = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        panel.Children.Add(startup);
        panel.Children.Add(actions);
        var settingsPanel = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        var controls = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 8, 0, 0) };
        replayStatus = new TextBlock { Text = "Запись выключена", FontSize = 17,
            FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,8) };
        actions.Children.Add(replayStatus);
        var choices = new Dictionary<ComboBox, WrapPanel>();
        void RenderChoices(ComboBox selection)
        {
            var row = choices[selection];
            row.Children.Clear();
            for (int i = 0; i < selection.Items.Count; i++)
            {
                int index = i;
                var option = new Button
                {
                    Content = selection.Items[i]?.ToString(),
                    Margin = new Thickness(0, 0, 6, 6),
                    Padding = new Thickness(9, 6, 9, 6),
                    MinHeight = 32
                };
                option.SetResourceReference(StyleProperty, "QuietButton");
                option.Click += (_, _) => selection.SelectedIndex = index;
                row.Children.Add(option);
            }
            PaintChoices(selection);
        }

        void PaintChoices(ComboBox selection)
        {
            var row = choices[selection];
            row.IsEnabled = selection.IsEnabled;
            for (int i = 0; i < row.Children.Count; i++)
            {
                var option = (Button)row.Children[i];
                bool selected = i == selection.SelectedIndex;
                option.Background = selected ? (Brush)FindResource("SelectionSurface") : (Brush)FindResource("ControlSurface");
                Motion.RefreshButtonBackground(option);
                System.Windows.Automation.AutomationProperties.SetItemStatus(option, selected ? "Выбрано" : "");
            }
        }

        ComboBox Select(string title, object[] options, int index = 0)
        {
            settingsPanel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 5) });
            var selection = new ComboBox { ItemsSource = options, SelectedIndex = index };
            var row = new WrapPanel();
            choices.Add(selection, row);
            settingsPanel.Children.Add(row);
            RenderChoices(selection);
            selection.SelectionChanged += (_, _) => PaintChoices(selection);
            selection.IsEnabledChanged += (_, _) => PaintChoices(selection);
            return selection;
        }
        var displays = ReplayDisplay.EnumerateDisplays();
        var monitor = Select("Монитор", displays, Math.Max(0, Array.FindIndex(displays, display => display.Label == preferences.Monitor)));
        Slider SelectRange(string title, string[] labels, int index)
        {
            var heading = new DockPanel { Margin = new Thickness(0, 12, 0, 5) };
            var value = new TextBlock { Text = labels[index] };
            DockPanel.SetDock(value, Dock.Right);
            heading.Children.Add(value);
            heading.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold });
            settingsPanel.Children.Add(heading);
            var slider = new Slider { Maximum = labels.Length - 1, Value = index, TickFrequency = 1,
                IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, SmallChange = 1, LargeChange = 1 };
            System.Windows.Automation.AutomationProperties.SetName(slider, title);
            slider.ValueChanged += (_, _) => value.Text = labels[(int)slider.Value];
            settingsPanel.Children.Add(slider);
            return slider;
        }
        int[] rates = [30, 60];
        var fps = SelectRange("Кадры в секунду", ["30", "60"], preferences.Fps == 60 ? 1 : 0);
        int[] durations = [30, 60, 120, 180, 300, 600];
        var seconds = SelectRange("Длительность отката", ["30 сек", "1 мин", "2 мин", "3 мин", "5 мин", "10 мин"],
            Math.Max(0, Array.IndexOf(durations, preferences.Seconds)));
        int[] bitrates = [6, 12, 20];
        int qualityIndex = Array.IndexOf(bitrates, preferences.Bitrate);
        var quality = SelectRange("Битрейт видео", ["6 Мбит/с", "12 Мбит/с", "20 Мбит/с"], qualityIndex < 0 ? 1 : qualityIndex);
        settingsPanel.Children.Add(new TextBlock { Text = "Горячие клавиши", FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 20, 0, 8) });
        var hotkeyStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
        hotkeyStatus.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        settingsPanel.Children.Add(hotkeyStatus);
        void AddHotkeyRow(string label, int id)
        {
            var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            row.Tag = id;
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(154) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
            var name = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            var current = new TextBlock { Text = replayHotkeyLabels.GetValueOrDefault(id, "Не назначена"),
                TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0) };
            var bind = new Button { Content = "Изменить", MinHeight = 30, Padding = new Thickness(7, 3, 7, 3) };
            bind.SetResourceReference(StyleProperty, "QuietButton");
            bind.Click += (_, _) =>
            {
                replayHotkeyCapture = id;
                bind.Content = "Нажмите клавиши";
                settingsPanel.Focusable = true;
                settingsPanel.Focus();
                hotkeyStatus.Text = "Нажмите сочетание с Ctrl, Alt или Shift. Esc отменяет назначение.";
            };
            Grid.SetColumn(current, 1);
            Grid.SetColumn(bind, 2);
            row.Children.Add(name);
            row.Children.Add(current);
            row.Children.Add(bind);
            settingsPanel.Children.Add(row);
            bind.Tag = id;
        }
        AddHotkeyRow("Запись", ReplayToggleHotkey);
        AddHotkeyRow("Сохранить клип", ReplayHotkey);
        AddHotkeyRow("Панель откатов", ReplayMenuHotkey);
        settingsPanel.PreviewKeyDown += (_, e) =>
        {
            if (replayHotkeyCapture is not int id) return;
            e.Handled = true;
            if (e.Key == Key.Escape)
            {
                var cancelRow = settingsPanel.Children.OfType<Grid>().FirstOrDefault(child =>
                    child.Tag is int rowId && rowId == id);
                if (cancelRow?.Children[2] is Button selectedButton) selectedButton.Content = "Изменить";
                replayHotkeyCapture = null;
                hotkeyStatus.Text = "";
                return;
            }
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
                or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
            var mods = Keyboard.Modifiers;
            if ((mods & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift | ModifierKeys.Windows)) == 0)
            {
                hotkeyStatus.Text = "Добавь Ctrl, Alt или Shift, чтобы сочетание работало в других приложениях.";
                return;
            }
            string chord = string.Join("+", new[]
            {
                (mods & ModifierKeys.Control) != 0 ? "Ctrl" : null,
                (mods & ModifierKeys.Alt) != 0 ? "Alt" : null,
                (mods & ModifierKeys.Shift) != 0 ? "Shift" : null,
                (mods & ModifierKeys.Windows) != 0 ? "Win" : null,
                key.ToString()
            }.Where(part => part != null));
            if (!TryChangeReplayHotkey(id, chord, out var error))
            {
                hotkeyStatus.Text = error;
                return;
            }
            var selected = settingsPanel.Children.OfType<Grid>().FirstOrDefault(child =>
                child.Tag is int rowId && rowId == id);
            if (selected?.Children[1] is TextBlock chosenText) chosenText.Text = chord;
            if (selected?.Children[2] is Button chosenButton) chosenButton.Content = "Изменить";
            if (id == ReplayToggleHotkey)
            {
                preferences = preferences with { ToggleHotkey = chord };
                replayToggleGesture = chord;
            }
            else if (id == ReplayHotkey)
            {
                preferences = preferences with { SaveHotkey = chord };
                replaySaveGesture = chord;
            }
            else preferences = preferences with { MenuHotkey = chord };
            replayHotkeyCapture = null;
            ReplayStore().Save("settings.json", preferences);
            hotkeyStatus.Text = $"Назначено: {chord}";
        };
        var microphoneSwitch = new CheckBox { Content = "Микрофон",
            Style = (Style)Application.Current.FindResource("SettingsSwitch"),
            ToolTip = "Добавить микрофон к записи" };
        ToolTipService.SetShowOnDisabled(microphoneSwitch, true);
        var applicationsSwitch = new CheckBox { Content = "Записывать звук приложений отдельно",
            Style = (Style)Application.Current.FindResource("SettingsSwitch"), IsChecked = preferences.CaptureApplications ?? preferences.SeparateDiscord,
            ToolTip = "До шести приложений за сеанс записи. При выключенной настройке записывается общий звук Windows." };
        applicationsSwitch.Click += (_, _) =>
        {
            preferences = preferences with { CaptureApplications = applicationsSwitch.IsChecked == true };
            store.Save("settings.json", preferences);
        };
        settingsPanel.Children.Add(applicationsSwitch);
        settingsPanel.Children.Add(microphoneSwitch);
        var microphone = Select("Устройство ввода", Array.Empty<object>(), -1);
        var microphoneLabel = (TextBlock)settingsPanel.Children[settingsPanel.Children.Count - 2];
        Task? microphoneDiscovery = null;
        Button Add(Panel parent, string label)
        {
            var control = new Button { Content = label, MinHeight = 34, Margin = new Thickness(0, 5, 4, 0), Padding = new Thickness(8,5,8,5) };
            control.SetResourceReference(StyleProperty, "QuietButton");
            control.Click += (_, _) =>
            {
                var press = new ScaleTransform(.97, .97);
                control.RenderTransformOrigin = new Point(.5, .5);
                control.RenderTransform = press;
                Motion.Tween(press, ScaleTransform.ScaleXProperty, 1, 150);
                Motion.Tween(press, ScaleTransform.ScaleYProperty, 1, 150);
            };
            parent.Children.Add(control);
            return control;
        }
        actions.Children.Add(controls);
        var toggle = Add(controls, "Включить запись");
        var save = Add(controls, "Сохранить запись");
        actions.Children.Add(settingsPanel);
        var recordingClock = new Stopwatch();
        bool wasStalled = false, capacityNoticeSent = false;
        void Paint()
        {
            refreshReplayMenu?.Invoke();
            bool running = screenReplay?.Running == true;
            if (!running) { recordingClock.Reset(); capacityNoticeSent = false; }
            if (running && !capacityNoticeSent && screenReplay?.ApplicationCapacityExceeded == true)
            {
                capacityNoticeSent = true;
                ShowReplayNotice("Достигнут предел аудиодорожек", "Часть приложений не попадёт в клип. Доступно до шести дорожек.", seconds: 8);
            }
            bool recording = screenReplay?.Recording == true;
            bool stalled = screenReplay?.Stalled == true;
            applicationsSwitch.IsEnabled = !running && !replayBusy && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348);
            if (stalled && !wasStalled)
            {
                ReplayMessage("Запись зависла", "Новые фрагменты не поступают");
                ShowReplayNotice("Запись зависла", "Новые фрагменты не поступают. Готовую часть ещё можно сохранить.", seconds: 8);
            }
            bool recovered = recording && wasStalled;
            wasStalled = stalled;
            if (recording != replayActive)
            {
                replayActive = recording;
                if (!stalled) ShowReplayNotice(recording ? (recovered ? "Запись возобновилась" : "Запись началась") : "Запись остановлена",
                    recording ? (screenReplay?.ApplicationCaptureEnabled == true ? "Звук приложений записывается отдельно" : (microphoneSwitch.IsChecked == true ? "Микрофон включён" : "Микрофон выключен"))
                        : (screenReplay?.Error is { Length: > 0 } ? "Захват завершился с ошибкой" : "Фоновый буфер выключен"));
                if (recording && !recordingClock.IsRunning) recordingClock.Start();
                foreach (var item in replayButtons)
                {
                    item.Target.Content = recording ? item.Indicator : item.Icon;
                    item.Target.ToolTip = recording ? "Запись отката идёт. Открыть управление записью" : "Откаты";
                    System.Windows.Automation.AutomationProperties.SetItemStatus(item.Target, recording ? "Запись идёт" : "");
                }
                compact.Width = recording ? double.NaN : 26;
            }
            bool animateDot = recording && Motion.Enabled;
            if (animateDot != pulsing)
            {
                pulsing = animateDot;
                foreach (var item in replayButtons)
                    item.Dot.BeginAnimation(OpacityProperty, pulsing
                        ? new DoubleAnimation(1, .32, TimeSpan.FromMilliseconds(650))
                        { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() }
                        : null);
            }
            if (recording)
            {
                string elapsed = FormatTime(recordingClock.Elapsed.TotalSeconds);
                foreach (var item in replayButtons) item.Elapsed.Text = elapsed;
            }
            monitor.IsEnabled = fps.IsEnabled = seconds.IsEnabled = quality.IsEnabled = microphone.IsEnabled = !running && !replayBusy;
            microphoneSwitch.IsEnabled = !replayBusy && microphone.Items.Count > 0;
            microphoneLabel.Visibility = choices[microphone].Visibility = microphoneSwitch.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            choices[microphone].IsEnabled = !running && microphoneSwitch.IsEnabled;
            button.Visibility = compact.Visibility = actions.Visibility = replayEnabled ? Visibility.Visible : Visibility.Collapsed;
            enabled.IsEnabled = !replayBusy;
            double available = screenReplay?.BufferedSeconds ?? 0;
            if (recording && !replayBusy && DateTime.UtcNow >= replayFeedbackUntil)
            {
                string caption = $"Запись {FormatTime(recordingClock.Elapsed.TotalSeconds)}";
                if (replayStatus.Text != caption) replayStatus.Text = caption;
            }
            toggle.IsEnabled = !replayBusy && screenReplay != null && monitor.SelectedItem is ReplayDisplay;
            toggle.Content = running ? "Остановить запись" : "Включить запись";
            toggle.Background = (Brush)FindResource("SelectionSurface");
            save.Background = (Brush)FindResource("ControlSurface");
            Motion.RefreshButtonBackground(toggle);
            Motion.RefreshButtonBackground(save);
            save.IsEnabled = available > 0 && !replayBusy;
            save.Content = replaySaving ? "Сохраняется клип…" : ReplaySaveLabel(available);
            if (!running && screenReplay?.Error is { Length: > 0 } error &&
                !Equals(replayStatus.ToolTip, error))
            {
                ReplayMessage("Захват остановился", error);
                ShowReplayNotice("Захват остановился", error, seconds: 8);
            }
        }
        refreshReplayControls = Paint;
        applyReplayStartupChoice = start =>
        {
            var next = preferences with { StartWithIsland = start, Enabled = start ? true : preferences.Enabled };
            if (!store.Save("settings.json", next)) return false;
            preferences = next;
            replayStartWithIsland = start;
            startup.IsChecked = start;
            pendingReplayStartupOffer = false;
            if (start)
            {
                replayEnabled = true;
                enabled.IsChecked = true;
                if (handle != IntPtr.Zero) RegisterReplayHotkeys();
            }
            Paint();
            return true;
        };
        startup.Click += (_, _) =>
        {
            if (!applyReplayStartupChoice(startup.IsChecked == true)) startup.IsChecked = replayStartWithIsland;
        };
        if (screenReplay == null) replayStatus.Text = "Модуль записи недоступен";
        enabled.Click += async (_, _) =>
        {
            replayEnabled = enabled.IsChecked == true;
            replayManuallyControlled = true;
            preferences = preferences with { Enabled = replayEnabled };
            store.Save("settings.json", preferences);
            if (replayEnabled && handle != IntPtr.Zero) RegisterReplayHotkeys();
            else
            {
                foreach (int id in replayKeys) WindowInterop.UnregisterHotKey(handle, id);
                replayKeys.Clear();
            }
            Paint();
            if (!replayEnabled && screenReplay?.Running == true) await toggleReplay!();
            if (replayEnabled && prepareReplayMenu != null) await prepareReplayMenu();
        };
        toggleReplay = async () =>
        {
            if (screenReplay == null || replayBusy) return;
            replayBusy = true;
            ReplayMessage(screenReplay.Running ? "Останавливаем захват" : "Запускается захват");
            Paint();
            await Dispatcher.Yield(DispatcherPriority.Background);
            try
            {
                if (screenReplay.Running)
                {
                    await screenReplay.StopAsync();
                    ReplayMessage("Запись выключена");
                }
                else
                {
                    var display = (ReplayDisplay)monitor.SelectedItem;
                    int rate = rates[(int)fps.Value];
                    int duration = durations[(int)seconds.Value];
                    int bitrate = bitrates[(int)quality.Value];
                    string? input = microphoneSwitch.IsChecked == true ? microphone.SelectedItem as string : null;
                    bool captureApplications = applicationsSwitch.IsChecked == true;
                    await Task.Run(() => screenReplay.StartAsync(display.Output, rate, duration, bitrate, input, captureApplications));

                    replayPoll.Start();
                }
            }
            catch (Exception error)
            {
                ReplayMessage("Не удалось запустить захват", error.Message);
                ShowReplayNotice("Не удалось запустить захват", error.Message, seconds: 8);
            }
            finally { replayBusy = false; Paint(); }
        };
        toggle.Click += async (_, _) => await ToggleReplayAsync();
        save.Click += async (_, _) => { await SaveReplayAsync(); Paint(); };
        replayPoll.Tick += (_, _) =>
        {
            if (!replayBusy) screenReplay?.Trim();
            else screenReplay?.RefreshSegments();
            Paint();
            if (screenReplay?.Running != true) replayPoll.Stop();

        };

        actions.Children.Add(new TextBlock
        {
            Text = "Ctrl+Alt+F9  Настройки откатов",
            FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0)
        });
        var gallery = new StackPanel { Margin = new Thickness(0, 20, 0, 0) };
        gallery.Children.Add(new TextBlock { Text = "Последние клипы", FontWeight = FontWeights.SemiBold });
        var tiles = new UniformGrid { Columns = 3, Margin = new Thickness(0, 5, 0, 0) };
        gallery.Children.Add(tiles);
        var empty = new TextBlock { Text = "Сохранённые откаты появятся здесь", Margin = new Thickness(0, 5, 0, 0) };
        empty.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        gallery.Children.Add(empty);
        var galleryStatus = new TextBlock { Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0) };
        galleryStatus.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        gallery.Children.Add(galleryStatus);
        void SetGalleryStatus(string message)
        {
            galleryStatus.Text = message;
            galleryStatus.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        string[] visibleClips = [];
        refreshReplayGallery = () =>
        {
            var recent = Directory.Exists(ScreenReplay.Library)
                ? Directory.EnumerateFiles(ScreenReplay.Library, "Откат *.mp4")
                    .Where(path => !path.EndsWith(".partial.mp4", StringComparison.OrdinalIgnoreCase))
                    .OrderDescending(StringComparer.Ordinal).Take(3).ToArray()
                : [];
            if (visibleClips.SequenceEqual(recent)) return;
            visibleClips = recent;
            tiles.Children.Clear();
            empty.Visibility = recent.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (string clip in recent)
            {
                var stamp = File.GetLastWriteTime(clip);
                var thumbnail = new Image { Height = 62, Stretch = Stretch.UniformToFill };
                var tileContent = new StackPanel();
                tileContent.Children.Add(new Border { Background = (Brush)FindResource("ControlSurface"),
                    ClipToBounds = true, Child = thumbnail });
                tileContent.Children.Add(new TextBlock { Text = stamp.ToString("dd.MM.yyyy  HH:mm"),
                    FontSize = 10, Margin = new Thickness(0, 5, 0, 0) });
                var tile = new Button { Content = tileContent, Padding = new Thickness(3),
                    Margin = new Thickness(0, 0, 5, 0), ToolTip = Path.GetFileName(clip) };
                System.Windows.Automation.AutomationProperties.SetName(tile, $"Открыть запись от {stamp:dd.MM.yyyy HH:mm}");
                if (screenReplay != null) _ = LoadReplayThumbnailAsync(clip, thumbnail);
                tile.SetResourceReference(StyleProperty, "QuietButton");
                tile.SetResourceReference(BackgroundProperty, "ControlSurface");
                void OpenClip()
                {
                    if (screenReplay != null) new ReplayClipWindow(this, screenReplay, clip).Show();
                }
                void Perform(Action action, string failure)
                {
                    SetGalleryStatus("");
                    try
                    {
                        if (File.Exists(clip)) action();
                        else
                        {
                            refreshReplayGallery?.Invoke();
                            SetGalleryStatus("Клип больше недоступен.");
                        }
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException
                        or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException)
                    {
                        SetGalleryStatus(failure);
                    }
                }
                tile.Click += (_, _) => Perform(OpenClip, "Не удалось открыть клип.");
                var menu = new ContextMenu();
                PolishedMotion.Menu(menu);
                void AddAction(string label, Action action, string failure)
                {
                    var item = new MenuItem { Header = label };
                    item.Click += (_, _) => Perform(action, failure);
                    menu.Items.Add(item);
                }
                AddAction("Открыть клип", OpenClip, "Не удалось открыть клип.");
                AddAction("Показать в папке", () =>
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{clip}\"") { UseShellExecute = true });
                }, "Не удалось показать файл в папке.");
                AddAction("Копировать путь", () => Clipboard.SetText(clip), "Не удалось скопировать путь.");
                menu.Items.Add(new Separator());
                AddAction("Переместить в корзину", () =>
                {
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(clip,
                        Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                        Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin,
                        Microsoft.VisualBasic.FileIO.UICancelOption.DoNothing);
                    refreshReplayGallery?.Invoke();
                }, "Не удалось переместить клип в корзину. Закройте его и повторите.");
                tile.ContextMenu = menu;
                tiles.Children.Add(tile);
            }
        };
        actions.Children.Add(gallery);
        var library = Add(actions, "Папка клипов");
        library.HorizontalAlignment = HorizontalAlignment.Left;
        library.Click += (_, _) => OpenReplayLibrary();

        bool microphonesLoaded = false;
        void SaveChoices()
        {
            preferences = preferences with
            {
                Monitor = (monitor.SelectedItem as ReplayDisplay)?.Label ?? preferences.Monitor,
                Fps = rates[(int)fps.Value],
                Seconds = durations[(int)seconds.Value],
                Bitrate = bitrates[(int)quality.Value],
                Microphone = microphonesLoaded ? microphone.SelectedItem as string : preferences.Microphone,
                MicrophoneEnabled = microphonesLoaded ? microphoneSwitch.IsChecked == true : preferences.MicrophoneEnabled
            };
            store.Save("settings.json", preferences);
            Paint();
        }
        monitor.SelectionChanged += (_, _) => SaveChoices();
        fps.ValueChanged += (_, _) => SaveChoices();
        seconds.ValueChanged += (_, _) => SaveChoices();
        quality.ValueChanged += (_, _) => SaveChoices();
        microphoneSwitch.Click += async (_, _) =>
        {
            if (screenReplay?.Running == true)
            {
                replayBusy = true;
                Paint();
                try
                {
                    var input = microphoneSwitch.IsChecked == true ? microphone.SelectedItem as string : null;
                    await Task.Run(() => screenReplay.SetMicrophone(input));
                }
                catch (Exception error)
                {
                    microphoneSwitch.IsChecked = false;
                    ReplayMessage("Не удалось включить микрофон", error.Message);
                    replayFeedbackUntil = DateTime.UtcNow.AddSeconds(3);
                }
                finally { replayBusy = false; }
            }
            SaveChoices();
        };
        microphone.SelectionChanged += (_, _) => { if (microphonesLoaded) SaveChoices(); };
        async Task LoadMicrophonesAsync()
        {
            if (screenReplay == null) return;
            try
            {
                var names = await screenReplay.MicrophonesAsync();
                microphone.ItemsSource = names;
                microphone.SelectedIndex = names.Length == 0 ? -1 : Math.Max(0, Array.IndexOf(names, preferences.Microphone));
                microphoneSwitch.IsChecked = names.Length > 0 && (preferences.MicrophoneEnabled ?? names.Contains(preferences.Microphone));
                microphoneSwitch.ToolTip = names.Length == 0 ? "Устройство ввода не найдено" : microphoneSwitch.ToolTip;
                microphonesLoaded = true;
                RenderChoices(microphone);
            }
            catch (Exception error) { microphone.ToolTip = error.Message; }
        }
        prepareReplayMenu = () => microphoneDiscovery ??= LoadMicrophonesAsync();
        panel.Loaded += async (_, _) =>
        {
            refreshReplayGallery?.Invoke();
            if (replayEnabled) await prepareReplayMenu();
            Paint();
        };
        button.Click += (_, _) => OpenReplayActions(button);
        Paint();
    }

    private Func<Task>? prepareReplayMenu;

    private void OpenReplayActions(Button anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        TrackIslandMenu(menu);
        MenuItem Add(string label, bool enabled, Func<Task> command, string gesture = "")
        {
            var row = new Grid { MinWidth = 270 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) });
            var title = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(title);
            if (gesture.Length > 0)
            {
                var hint = new TextBlock { Text = gesture, FontSize = 10, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(12, 0, 0, 0), TextAlignment = TextAlignment.Right };
                hint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                Grid.SetColumn(hint, 1);
                row.Children.Add(hint);
            }
            var item = new MenuItem { Header = row, IsEnabled = enabled };
            System.Windows.Automation.AutomationProperties.SetName(item, label);
            item.Click += (_, _) => Dispatcher.InvokeAsync(async () => await command());
            menu.Items.Add(item);
            return item;
        }

        var record = Add("", false, () => ToggleReplayAsync(), replayToggleGesture);
        var save = Add("", false, SaveReplayAsync, replaySaveGesture);
        void Update()
        {
            void SetLabel(MenuItem item, string label)
            {
                var row = (Grid)item.Header;
                var title = row.Children.OfType<TextBlock>().FirstOrDefault(child => Grid.GetColumn(child) == 0);
                if (title != null) title.Text = label;
                System.Windows.Automation.AutomationProperties.SetName(item, label);
            }
            SetLabel(record, screenReplay?.Running == true ? "Остановить запись" : "Включить запись");
            SetLabel(save, replaySaving ? "Сохраняется клип…" : ReplaySaveLabel(screenReplay?.BufferedSeconds ?? 0));
            record.IsEnabled = !replayBusy && screenReplay != null;
            save.IsEnabled = !replayBusy && screenReplay?.BufferedSeconds > 0;
        }
        refreshReplayMenu = Update;
        menu.Closed += (_, _) => { if (refreshReplayMenu == Update) refreshReplayMenu = null; };
        Update();
        Add("Папка клипов", true, () =>
        {
            OpenReplayLibrary();
            return Task.CompletedTask;
        });
        menu.Items.Add(new Separator());
        Add("Настройки", true, () => { ShowReplayMenu(); return Task.CompletedTask; });
        anchor.ContextMenu = menu;
        menu.IsOpen = true;
    }

    private async Task LoadReplayThumbnailAsync(string clip, Image image)
    {
        try
        {
            var bytes = await screenReplay!.ThumbnailAsync(clip);
            using var stream = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            if (!closing) image.Source = bitmap;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or NotSupportedException
            or System.ComponentModel.Win32Exception or OperationCanceledException or FormatException) { }
    }

    private static void OpenReplayLibrary()
    {
        string folder = ScreenReplay.Library;
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
    }

    private async Task ToggleReplayAsync(bool automatic = false)
    {
        if (!automatic) replayManuallyControlled = true;
        if (!replayEnabled || toggleReplay == null || closing || replayBusy) return;
        if (prepareReplayMenu != null) await prepareReplayMenu();
        if (replayEnabled && !closing && (!automatic || !replayManuallyControlled)) await toggleReplay();
    }

    internal void AttachReplaySettings(Panel parent)
    {
        if (replaySettings == null) return;
        if (replaySettings.Parent is Panel oldParent) oldParent.Children.Remove(replaySettings);
        parent.Children.Add(replaySettings);
    }

    private void ShowReplayMenu()
    {
        if (replaySettings != null && !closing) OpenPreferences(12);
    }

    private static bool TryParseReplayHotkey(string chord, out uint modifiers, out uint key)
    {
        modifiers = 0x4000;
        key = 0;
        var parts = chord.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts[..Math.Max(0, parts.Length - 1)])
        {
            modifiers |= part.ToLowerInvariant() switch
            {
                "ctrl" or "control" => 0x2u,
                "alt" => 0x1u,
                "shift" => 0x4u,
                "win" or "windows" => 0x8u,
                _ => 0u
            };
        }
        if (parts.Length < 2 || parts.Take(parts.Length - 1).Any(part =>
                part.ToLowerInvariant() is not ("ctrl" or "control" or "alt" or "shift" or "win" or "windows")) ||
            !Enum.TryParse<Key>(parts[^1], true, out var parsed) || parsed is Key.None or Key.System)
            return false;
        key = (uint)KeyInterop.VirtualKeyFromKey(parsed);
        return key != 0 && (modifiers & 0xF) != 0;
    }

    private bool RegisterReplayChord(int id, string chord)
    {
        if (!TryParseReplayHotkey(chord, out uint modifiers, out uint key)) return false;
        if (!WindowInterop.RegisterHotKey(handle, id, modifiers, key)) return false;
        replayKeys.Add(id);
        replayHotkeyChords[id] = chord;
        replayHotkeyLabels[id] = chord;
        return true;
    }

    private bool TryChangeReplayHotkey(int id, string chord, out string error)
    {
        string? previous = replayHotkeyChords.GetValueOrDefault(id);
        if (replayKeys.Remove(id)) WindowInterop.UnregisterHotKey(handle, id);
        replayHotkeyChords.Remove(id);
        replayHotkeyLabels.Remove(id);
        if (RegisterReplayChord(id, chord))
        {
            error = "";
            return true;
        }
        if (previous != null) RegisterReplayChord(id, previous);
        error = $"Сочетание {chord} занято другой программой. Сохранил прежнее назначение.";
        if (previous != null) replayHotkeyLabels[id] = previous;
        return false;
    }

    private void RegisterReplayHotkeys()
    {
        if (!replayEnabled || screenReplay == null || replayKeys.Count > 0) return;
        var preferences = ReplayStore().Load("settings.json", () => new ReplayPreferences());
        string toggle = preferences.ToggleHotkey ?? "Alt+Shift+F10";
        string save = preferences.SaveHotkey ?? "Alt+F10";
        string menu = preferences.MenuHotkey ?? "Ctrl+Alt+F9";
        if (!RegisterReplayChord(ReplayToggleHotkey, toggle))
        {
            string fallback = "Ctrl+Alt+F7";
            if (RegisterReplayChord(ReplayToggleHotkey, fallback))
                replayHotkeyLabels[ReplayToggleHotkey] = $"{fallback} · резерв";
        }
        if (!RegisterReplayChord(ReplayHotkey, save))
        {
            string fallback = "Ctrl+Alt+F8";
            if (RegisterReplayChord(ReplayHotkey, fallback))
                replayHotkeyLabels[ReplayHotkey] = $"{fallback} · резерв";
        }
        RegisterReplayChord(ReplayMenuHotkey, menu);
        replayToggleGesture = replayHotkeyLabels.GetValueOrDefault(ReplayToggleHotkey, "Не назначена");
        replaySaveGesture = replayHotkeyLabels.GetValueOrDefault(ReplayHotkey, "Не назначена");
    }

    private bool DispatchReplayHotkey(int id)
    {
        if (closing || !replayKeys.Contains(id)) return false;
        _ = Dispatcher.InvokeAsync(async () =>
        {
            if (closing) return;
            if (id == ReplayMenuHotkey) ShowReplayMenu();
            else if (id == ReplayHotkey) await SaveReplayAsync();
            else await ToggleReplayAsync();
        });
        return true;
    }

    private void ReplayMessage(string text, string? detail = null)
    {
        if (replayStatus == null || replayStatus.Text == text && Equals(replayStatus.ToolTip, detail)) return;
        replayStatus.Text = text;
        replayStatus.ToolTip = detail;
        Motion.Enter(replayStatus, 3, 160);
    }

    private static string ReplaySaveLabel(double seconds) =>
        seconds > 0 ? $"Сохранить последние {FormatTime(Math.Round(seconds))}" : "Сохранить запись";

    private async Task SaveReplayAsync()
    {
        if (!replayEnabled || screenReplay == null || screenReplay.BufferedSeconds == 0 || replayBusy) return;
        replaySaving = replayBusy = true;
        replaySaveResult = null;
        refreshReplayControls?.Invoke();
        try
        {
            ReplayMessage("Сохраняется клип…");
            ShowReplayNotice("Сохраняется клип", "Запись продолжается");
            var (savedPath, duration) = await screenReplay.SaveAsync();
            refreshReplayGallery?.Invoke();
            replaySaveResult = "Клип сохранён";
            ReplayMessage(replaySaveResult, savedPath);
            ShowReplayNotice(replaySaveResult, $"{FormatTime(Math.Round(duration))} · {Path.GetFileName(savedPath)}", savedPath, seconds: 8);
        }
        catch (Exception error)
        {
            replaySaveResult = "Не удалось сохранить клип";
            ReplayMessage(replaySaveResult, error.Message);
            ShowReplayNotice(replaySaveResult, error.Message, seconds: 8);
        }
        finally
        {
            replayFeedbackUntil = DateTime.UtcNow.AddSeconds(3);
            replaySaving = replayBusy = false;
            refreshReplayControls?.Invoke();
        }
    }
}
