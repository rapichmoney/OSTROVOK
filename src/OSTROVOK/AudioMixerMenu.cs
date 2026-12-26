using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using OSTROVOK.Services;

namespace OSTROVOK;

public partial class MainWindow
{
    private void AddMixerControls(ContextMenu menu)
    {
        var panel = new StackPanel { Width = 260 };
        var master = new MixerSlider("Общая громкость", false);
        master.SetLevel(audio.Volume);
        master.Slider.IsEnabled = audio.Available;
        panel.Children.Add(master.Element);
        master.Slider.ValueChanged += (_, e) =>
        {
            if (master.Sampling || IsolatedMode) return;
            if (audio.SetVolume((float)(e.NewValue / 100))) RefreshVolume();
        };

        var list = new StackPanel();
        var section = new TextBlock { Text = "Приложения", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 4) };
        panel.Children.Add(section);
        panel.Children.Add(new ScrollViewer { MaxHeight = 210, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list });
        var empty = new TextBlock { Text = "Нет активных приложений", Margin = new Thickness(0, 2, 0, 5) };
        empty.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        list.Children.Add(empty);
        menu.Items.Insert(0, new MenuItem { Header = panel, StaysOpenOnClick = true });
        menu.Items.Insert(1, new Separator());

        var items = new Dictionary<(string Endpoint, string Session), MixerSlider>();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        bool refreshing = false;
        async void Refresh(object? sender, EventArgs e)
        {
            if (!menu.IsOpen || closing || refreshing) return;
            if (audio.Available && !master.Slider.IsMouseCaptureWithin) master.SetLevel(audio.Volume);
            master.Slider.IsEnabled = audio.Available;
            refreshing = true;
            try
            {
                var sessions = await Task.Run(ApplicationAudioMixer.ListActiveSessions);
                if (closing || !menu.IsOpen) return;
                var keys = new HashSet<(string, string)>();
                foreach (var session in sessions)
                {
                    if (!session.IsActive) continue;
                    var key = (session.EndpointId, session.Key);
                    keys.Add(key);
                    if (!items.TryGetValue(key, out var item))
                    {
                        item = new MixerSlider(session.DisplayName, true) { Session = session };
                        MixerSlider row = item;
                        item.Slider.ValueChanged += (_, args) =>
                        {
                            if (row.Sampling || IsolatedMode) return;
                            row.PendingValue = (float)(args.NewValue / 100);
                            row.WriteDelay.Stop();
                            row.WriteDelay.Start();
                        };
                        item.WriteDelay.Tick += (_, _) => { _ = WriteMixerVolumeAsync(row); };
                        items.Add(key, item);
                        list.Children.Add(item.Element);
                    }
                    item.Session = session;
                    if (!item.Slider.IsMouseCaptureWithin && !item.Writing && item.PendingValue == null)
                        item.SetLevel(session.Volume);
                }
                foreach (var key in items.Keys.Where(key => !keys.Contains(key)).ToArray())
                {
                    items[key].WriteDelay.Stop();
                    list.Children.Remove(items[key].Element);
                    items.Remove(key);
                }
                empty.Text = "Нет активных приложений";
                empty.Visibility = keys.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or UnauthorizedAccessException)
            {
                if (!menu.IsOpen) return;
                foreach (var row in items.Values) { row.WriteDelay.Stop(); list.Children.Remove(row.Element); }
                items.Clear();
                empty.Text = "Микшер недоступен";
                empty.Visibility = Visibility.Visible;
            }
            finally { refreshing = false; }
        }
        timer.Tick += Refresh;
        menu.Opened += (_, _) => { timer.Start(); Refresh(null, EventArgs.Empty); };
        menu.Closed += (_, _) =>
        {
            timer.Stop();
            foreach (var row in items.Values) _ = WriteMixerVolumeAsync(row);
        };
    }

    private async Task WriteMixerVolumeAsync(MixerSlider row)
    {
        row.WriteDelay.Stop();
        if (closing || IsolatedMode || row.Writing || row.PendingValue is not float value || row.Session is not { } snapshot) return;

        row.PendingValue = null;
        row.Writing = true;
        try
        {
            if (!await Task.Run(() => ApplicationAudioMixer.SetVolume(snapshot, value)) && !closing)
                Status.Text = "Аудиосессия изменилась. Выберите приложение ещё раз.";
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            if (!closing) Status.Text = "Не удалось изменить громкость приложения.";
        }
        finally
        {
            row.Writing = false;
            if (row.PendingValue != null && !closing) row.WriteDelay.Start();
        }
    }

    private sealed class MixerSlider
    {
        internal readonly Slider Slider = new() { Minimum = 0, Maximum = 100, SmallChange = 1, LargeChange = 10, IsMoveToPointEnabled = true };
        internal readonly StackPanel Element = new() { Margin = new Thickness(0, 0, 0, 6) };
        internal readonly DispatcherTimer WriteDelay = new() { Interval = TimeSpan.FromMilliseconds(85) };
        internal ApplicationAudioSession? Session;
        internal float? PendingValue;
        internal bool Sampling, Writing;

        internal MixerSlider(string label, bool application)
        {
            var header = new DockPanel();
            var percent = new TextBlock { Margin = new Thickness(8, 0, 0, 0) };
            percent.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            DockPanel.SetDock(percent, Dock.Right);
            header.Children.Add(percent);
            header.Children.Add(new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis,
                FontWeight = application ? FontWeights.Normal : FontWeights.SemiBold });
            Element.Children.Add(header);
            Element.Children.Add(Slider);
            System.Windows.Automation.AutomationProperties.SetName(Slider, label);
            Slider.ValueChanged += (_, e) => percent.Text = $"{e.NewValue:0}%";
            percent.Text = "0%";
        }

        internal void SetLevel(double value)
        {
            Sampling = true;
            try { Slider.Value = Math.Clamp(value, 0, 1) * 100; }
            finally { Sampling = false; }
        }
    }
}
