using System.Threading;
using System.Windows.Controls;
using Microsoft.Win32;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OSTROVOK.Services;

namespace OSTROVOK;

internal sealed class ReplayClipWindow : Window
{
    private readonly MediaElement video = new() { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close };
    private readonly MediaPlayer microphone = new();
    private readonly List<MediaPlayer> applicationPlayers = [];
    private readonly List<string> applicationPaths = [];
    private readonly List<Slider> applicationVolumes = [];
    private readonly List<bool> applicationReady = [];
    private readonly Slider position = new() { SmallChange = 1, LargeChange = 5, IsMoveToPointEnabled = true, IsEnabled = false };
    private readonly TextBlock time = new();
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private const string PauseGlyph = "M 8,5 L 8,19 M 16,5 L 16,19";
    private const string PlayGlyph = "M 8,5 L 19,12 L 8,19 Z";
    private readonly Button playback = IconButton("Пауза", PauseGlyph, 44);
    private bool ready;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly CancellationTokenSource lifetime = new();
    private readonly string microphonePath = Path.Combine(Path.GetTempPath(), $"OSTROVOK-mic-{Guid.NewGuid():N}.m4a");
    private readonly string systemPath = Path.Combine(Path.GetTempPath(), $"OSTROVOK-system-{Guid.NewGuid():N}.mp4");
    private bool playing = true, updatingPosition, microphoneReady, closed;

    internal ReplayClipWindow(MainWindow island, ScreenReplay replay, string clip, double systemLevel = 100,
        double microphoneLevel = 100, IReadOnlyList<double>? applicationLevels = null)
    {
        Owner = island;
        Title = Path.GetFileNameWithoutExtension(clip);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Width = 820;
        Height = 620;
        MinWidth = 580;
        MinHeight = 350;
        Background = new SolidColorBrush(Color.FromRgb(23, 24, 27));
        Foreground = Brushes.White;
        FontFamily = island.FontFamily;

        var root = new DockPanel();
        var controls = new StackPanel { Margin = new Thickness(16, 10, 16, 14) };
        DockPanel.SetDock(controls, Dock.Bottom);
        root.Children.Add(controls);
        var timeline = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(time, Dock.Right);
        time.Margin = new Thickness(12, 0, 0, 0);
        time.VerticalAlignment = VerticalAlignment.Center;
        timeline.Children.Add(time);
        timeline.Children.Add(position);
        controls.Children.Add(timeline);

        var transport = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        transport.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        transport.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        transport.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var caption = new TextBlock { Text = Title, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        transport.Children.Add(caption);

        var center = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(center, 1);
        transport.Children.Add(center);
        var library = Directory.EnumerateFiles(Path.GetDirectoryName(clip)!, "Откат *.mp4")
            .Where(path => !path.EndsWith(".partial.mp4", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        int current = Array.FindIndex(library, path => string.Equals(path, clip, StringComparison.OrdinalIgnoreCase));
        var previous = IconButton("Предыдущий клип", "M 5,6 L 5,18 M 18,5 L 7,12 L 18,19 Z");
        var next = IconButton("Следующий клип", "M 19,6 L 19,18 M 6,5 L 17,12 L 6,19 Z");
        previous.IsEnabled = current > 0;
        next.IsEnabled = current >= 0 && current + 1 < library.Length;
        var back = new Button { Content = "−10 с", ToolTip = "Назад на 10 секунд", Padding = new Thickness(5, 3, 5, 3), IsEnabled = false };
        var ahead = new Button { Content = "+10 с", ToolTip = "Вперёд на 10 секунд", Padding = new Thickness(5, 3, 5, 3), IsEnabled = false };
        back.SetResourceReference(StyleProperty, "QuietButton");
        ahead.SetResourceReference(StyleProperty, "QuietButton");
        playback.IsEnabled = false;
        foreach (var button in new[] { previous, back, playback, ahead, next }) center.Children.Add(button);
        back.Click += (_, _) => SeekBy(-10);
        ahead.Click += (_, _) => SeekBy(10);

        var tools = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(tools, 2);
        transport.Children.Add(tools);
        var fullscreen = IconButton("Полный экран", "M 14,4 L 20,4 L 20,10 M 20,4 L 13,11 M 10,20 L 4,20 L 4,14 M 4,20 L 11,13");
        var mixer = IconButton("Громкость дорожек", "M 3,9 L 7,9 L 12,5 L 12,19 L 7,15 L 3,15 Z M 16,8 Q 20,12 16,16 M 19,5 Q 25,12 19,19");
        var save = IconButton("Сохранить копию с текущим звуком", "M 4,4 L 17,4 L 20,7 L 20,20 L 4,20 Z M 8,4 L 8,10 L 16,10 L 16,4 M 8,20 L 8,14 L 16,14 L 16,20");
        save.IsEnabled = false;
        tools.Children.Add(save);
        tools.Children.Add(mixer);
        tools.Children.Add(fullscreen);

        var audioControls = new StackPanel();
        var audioPanel = new Border { Child = audioControls, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 6, 10, 8),
            Margin = new Thickness(0, 4, 0, 4), Visibility = Visibility.Collapsed };
        audioPanel.SetResourceReference(Border.BackgroundProperty, "ControlSurface");
        audioPanel.SetResourceReference(Border.BorderBrushProperty, "Line");
        mixer.Click += (_, _) => audioPanel.Visibility = audioPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        controls.Children.Add(transport);
        var systemVolume = AddVolume(audioControls, "Системный звук", value => video.Volume = value);
        var micVolume = AddVolume(audioControls, "Микрофон", value => microphone.Volume = value);
        systemVolume.Value = systemLevel;
        micVolume.Value = microphoneLevel;
        micVolume.IsEnabled = false;
        controls.Children.Add(audioPanel);

        bool exporting = false;
        bool hasMicrophone = false;
        string[] applicationNames = [];
        void OpenNeighbor(int index)
        {
            if (exporting || !File.Exists(library[index])) return;
            var neighbor = new ReplayClipWindow(island, replay, library[index], systemVolume.Value, micVolume.Value,
                applicationVolumes.Select(slider => slider.Value).ToArray());
            neighbor.Left = Left;
            neighbor.Top = Top;
            neighbor.Width = RestoreBounds.Width > 0 ? RestoreBounds.Width : Width;
            neighbor.Height = RestoreBounds.Height > 0 ? RestoreBounds.Height : Height;
            neighbor.WindowStartupLocation = WindowStartupLocation.Manual;
            Close();
            neighbor.Show();
        }
        previous.Click += (_, _) => OpenNeighbor(current - 1);
        next.Click += (_, _) => OpenNeighbor(current + 1);

        save.Click += async (_, _) =>
        {
            var dialog = new SaveFileDialog
            {
                Title = "Сохранить копию клипа",
                Filter = "Видео MP4 (*.mp4)|*.mp4",
                DefaultExt = ".mp4",
                FileName = Path.GetFileNameWithoutExtension(clip) + " — копия",
                InitialDirectory = Path.GetDirectoryName(clip)
            };
            if (dialog.ShowDialog(this) != true) return;
            if (library.Any(path => string.Equals(Path.GetFullPath(path), Path.GetFullPath(dialog.FileName), StringComparison.OrdinalIgnoreCase)))
            {
                status.Text = "Выберите новое имя, чтобы сохранить исходные клипы.";
                return;
            }
            exporting = true;
            save.IsEnabled = false;
            status.Text = "Сохраняется копия клипа…";
            try
            {
                await replay.ExportClipAsync(clip, dialog.FileName, systemVolume.Value / 100,
                    micVolume.Value / 100, hasMicrophone, lifetime.Token,
                    applicationVolumes.Select(slider => slider.Value / 100).ToArray());
                if (!closed) status.Text = "Копия сохранена · " + Path.GetFileName(dialog.FileName);
            }
            catch (OperationCanceledException) when (closed) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (!closed) status.Text = "Не удалось сохранить копию. " + error.Message;
            }
            finally
            {
                exporting = false;
                if (!closed) save.IsEnabled = ready;
            }
        };

        bool full = false;
        var previousState = WindowState.Normal;
        void ToggleFullscreen()
        {
            if (!full)
            {
                previousState = WindowState;
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                WindowState = WindowState.Maximized;
            }
            else
            {
                WindowStyle = WindowStyle.SingleBorderWindow;
                ResizeMode = ResizeMode.CanResize;
                WindowState = previousState;
            }
            full = !full;
            SetIcon(fullscreen, full ? "Выйти из полноэкранного режима" : "Полный экран",
                full ? "M 20,4 L 14,4 L 14,10 M 14,10 L 20,4 M 4,20 L 10,20 L 10,14 M 10,14 L 4,20"
                    : "M 14,4 L 20,4 L 20,10 M 20,4 L 13,11 M 10,20 L 4,20 L 4,14 M 4,20 L 11,13");
        }
        fullscreen.Click += (_, _) => ToggleFullscreen();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F11 || (e.Key == Key.Escape && full)) ToggleFullscreen();
            else if (e.OriginalSource is Slider or ButtonBase) return;
            else if (playback.IsEnabled && e.Key == Key.Space) SetPlaying(!playing);
            else if (playback.IsEnabled && e.Key == Key.Left) SeekBy(-5);
            else if (playback.IsEnabled && e.Key == Key.Right) SeekBy(5);
            else return;
            e.Handled = true;
        };
        controls.Children.Add(status);
        var viewport = new Border { Background = Brushes.Black, Child = video, Focusable = true };
        viewport.MouseLeftButtonDown += (_, e) =>
        {
            viewport.Focus();
            if (e.ClickCount == 2) ToggleFullscreen();

        };
        root.Children.Add(viewport);
        Content = root;

        playback.Click += (_, _) => SetPlaying(!playing);
        video.MediaOpened += (_, _) =>
        {
            if (!video.NaturalDuration.HasTimeSpan) return;
            position.Maximum = video.NaturalDuration.TimeSpan.TotalSeconds;
            position.IsEnabled = playback.IsEnabled = back.IsEnabled = ahead.IsEnabled = true;
            ready = true;
            save.IsEnabled = !exporting;
            timer.Start();
        };
        video.MediaEnded += (_, _) => SetPlaying(false);
        video.MediaFailed += (_, _) =>
        {
            SetPlaying(false);
            status.Text = "Не удалось воспроизвести клип.";
        };
        microphone.MediaOpened += (_, _) =>
        {
            microphoneReady = true;
            micVolume.IsEnabled = true;
            if (!exporting) status.Text = "";
            microphone.Position = video.Position;
            if (playing) microphone.Play();
        };
        microphone.MediaFailed += (_, _) => status.Text = "Не удалось воспроизвести дорожку микрофона.";
        void OpenApplicationTrack(string name, string path, double initialLevel)
        {
            var player = new MediaPlayer();
            applicationPlayers.Add(player);
            applicationPaths.Add(path);
            var volume = AddVolume(audioControls, name, value => player.Volume = value);
            volume.Value = initialLevel;
            volume.IsEnabled = false;
            applicationVolumes.Add(volume);
            applicationReady.Add(false);
            int index = applicationPlayers.Count - 1;
            player.MediaOpened += (_, _) =>
            {
                applicationReady[index] = true;
                volume.IsEnabled = true;
                player.Position = video.Position;
                if (playing) player.Play();
            };
            player.MediaFailed += (_, _) => status.Text = $"Не удалось воспроизвести дорожку «{name}».";
            player.Open(new Uri(path));
        }
        position.ValueChanged += (_, _) =>
        {
            if (updatingPosition) return;
            video.Position = TimeSpan.FromSeconds(position.Value);
            if (microphoneReady) microphone.Position = video.Position;
            for (int i = 0; i < applicationPlayers.Count; i++)
                if (applicationReady[i]) applicationPlayers[i].Position = video.Position;
        };
        timer.Tick += (_, _) =>
        {
            updatingPosition = true;
            if (!position.IsMouseCaptureWithin) position.Value = video.Position.TotalSeconds;
            updatingPosition = false;
            time.Text = $"{video.Position:m\\:ss} / {TimeSpan.FromSeconds(position.Maximum):m\\:ss}";
            if (playing && microphoneReady && Math.Abs((video.Position - microphone.Position).TotalMilliseconds) > 200)
                microphone.Position = video.Position;
            if (playing)
                for (int i = 0; i < applicationPlayers.Count; i++)
                    if (applicationReady[i] && Math.Abs((video.Position - applicationPlayers[i].Position).TotalMilliseconds) > 200)
                        applicationPlayers[i].Position = video.Position;
        };

        Loaded += async (_, _) =>
        {
            status.Text = "Открывается клип";
            try
            {
                var token = lifetime.Token;
                hasMicrophone = await replay.ExtractAudioTrackAsync(clip, microphonePath, 1, token);
                try { applicationNames = await replay.ListApplicationTracksAsync(clip, token); }
                catch (IOException) { applicationNames = []; }
                for (int i = 0; i < Math.Min(applicationNames.Length, 6); i++)
                {
                    string path = Path.Combine(Path.GetTempPath(), $"OSTROVOK-app-extract-{Guid.NewGuid():N}.m4a");
                    bool extracted = await replay.ExtractAudioTrackAsync(clip, path, i + 2, token);
                    if (!extracted) { try { File.Delete(path); } catch { } continue; }
                    OpenApplicationTrack(applicationNames[i], path, applicationLevels != null && i < applicationLevels.Count
                        ? applicationLevels[i] : 100);
                }
                if (hasMicrophone) await replay.PrepareSystemPlaybackAsync(clip, systemPath, token);
                if (closed) return;
                video.Source = new Uri(hasMicrophone ? systemPath : clip);
                video.Play();
                if (hasMicrophone) microphone.Open(new Uri(microphonePath));
                if (!hasMicrophone && applicationPlayers.Count == 0) status.Text = "В клипе нет отдельных дорожек микрофона или приложений.";
                else if (!hasMicrophone) status.Text = "В клипе нет отдельной дорожки микрофона.";
                else if (applicationPlayers.Count == 0) status.Text = "В клипе нет отдельных дорожек приложений.";
            }
            catch (OperationCanceledException) { }
            catch (IOException) { if (!closed) status.Text = "Не удалось открыть клип."; }
            finally { if (closed) DeletePlaybackFiles(); }
        };
        Closed += (_, _) =>
        {
            closed = true;
            lifetime.Cancel();
            timer.Stop();
            video.Close();
            microphone.Close();
            foreach (var player in applicationPlayers) player.Close();
            lifetime.Dispose();
            DeletePlaybackFiles();
        };
    }

    private void SeekBy(double seconds) =>
        position.Value = Math.Clamp(position.Value + seconds, 0, position.Maximum);

    private void SetPlaying(bool value)
    {
        playing = value;
        SetIcon(playback, value ? "Пауза" : "Воспроизвести", value ? PauseGlyph : PlayGlyph);
        if (value)
        {
            if (position.Value >= position.Maximum) position.Value = 0;
            video.Play();
            if (microphoneReady) { microphone.Position = video.Position; microphone.Play(); }
            for (int i = 0; i < applicationPlayers.Count; i++)
                if (applicationReady[i]) { applicationPlayers[i].Position = video.Position; applicationPlayers[i].Play(); }
        }
        else
        {
            video.Pause();
            if (microphoneReady) microphone.Pause();
            for (int i = 0; i < applicationPlayers.Count; i++)
                if (applicationReady[i]) applicationPlayers[i].Pause();
        }
    }

    private static Button IconButton(string title, string glyph, double size = 34)
    {
        var button = new Button { Width = size, Height = size, Padding = new Thickness(0),
            Margin = new Thickness(2), Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        button.SetResourceReference(StyleProperty, "QuietButton");
        SetIcon(button, title, glyph);
        return button;
    }

    private static void SetIcon(Button button, string title, string glyph)
    {
        button.ToolTip = title;
        System.Windows.Automation.AutomationProperties.SetName(button, title);
        var icon = new System.Windows.Shapes.Path { Data = Geometry.Parse(glyph), Width = 16, Height = 16,
            Stroke = Brushes.White, StrokeThickness = 1.65, Stretch = Stretch.Uniform,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        button.Content = icon;
    }

    private static Slider AddVolume(Panel parent, string title, Action<double> setVolume)
    {
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0), MinHeight = 28 };
        var label = new TextBlock { Text = title, Width = 130, VerticalAlignment = VerticalAlignment.Center };
        var percent = new TextBlock { Text = "100%", Width = 48, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(label, Dock.Left);
        DockPanel.SetDock(percent, Dock.Right);
        var slider = new Slider { Maximum = 100, Value = 100, IsMoveToPointEnabled = true };
        System.Windows.Automation.AutomationProperties.SetName(slider, title);
        slider.ValueChanged += (_, _) => { setVolume(slider.Value / 100); percent.Text = $"{slider.Value:0}%"; };
        setVolume(1);
        row.Children.Add(label);
        row.Children.Add(percent);
        row.Children.Add(slider);
        parent.Children.Add(row);
        return slider;
    }

    private void DeletePlaybackFiles()
    {
        foreach (var path in new[] { microphonePath, systemPath }.Concat(applicationPaths))
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
