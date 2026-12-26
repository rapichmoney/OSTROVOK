using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Controls;
using System.Windows.Input;
using OSTROVOK.Services;

namespace OSTROVOK;

public partial class MainWindow
{
    private CancellationTokenSource? conversionCancellation;

    private void InitializeFileConversion() => Shelf.PreviewMouseRightButtonUp += OpenShelfFileActions;

    private void OpenShelfFileActions(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(Shelf, source) is not ListBoxItem { DataContext: ShelfItem file } ||
            file.IsLink || !File.Exists(file.Path)) return;

        var menu = new ContextMenu { PlacementTarget = Shelf, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        TrackIslandMenu(menu);
        string? ffmpeg = LocalFileConversion.FindFfmpeg();
        var formats = LocalFileConversion.FormatsFor(file.Path, ffmpeg != null);
        var item = new MenuItem { Header = "Конвертировать", IsEnabled = conversionCancellation == null && formats.Length > 0 };
        item.Click += (_, _) => Dispatcher.BeginInvoke(new Action(() => ShowConversionOptions(file.Path, formats, ffmpeg)));
        menu.Items.Add(item);
        if (formats.Length == 0 && ffmpeg == null)
            menu.Items.Add(new MenuItem { Header = "Для видео и аудио нужен FFmpeg в PATH", IsEnabled = false });
        e.Handled = true;
        menu.IsOpen = true;
    }

    private void ShowConversionOptions(string path, ConversionFormat[] formats, string? ffmpeg)
    {
        if (closing || conversionCancellation != null || formats.Length == 0) return;
        var panel = new StackPanel { Width = 235 };
        panel.Children.Add(new TextBlock { Text = Path.GetFileName(path), TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold });
        var format = new ComboBox { ItemsSource = formats, DisplayMemberPath = nameof(ConversionFormat.Name),
            SelectedIndex = 0, Margin = new Thickness(0, 8, 0, 4) };
        System.Windows.Automation.AutomationProperties.SetName(format, "Формат результата");
        panel.Children.Add(format);
        var qualityGroup = new StackPanel();
        var qualityLabel = new TextBlock { Text = "Качество · 85%" };
        var quality = new Slider { Minimum = 1, Maximum = 100, Value = 85, TickFrequency = 1, IsSnapToTickEnabled = true, Margin = new Thickness(0,2,0,6) };
        System.Windows.Automation.AutomationProperties.SetName(quality, "Качество");
        quality.ValueChanged += (_, e) => qualityLabel.Text = $"Качество · {e.NewValue:0}%";
        qualityGroup.Children.Add(qualityLabel);
        qualityGroup.Children.Add(quality);
        panel.Children.Add(qualityGroup);
        void RefreshQuality() => qualityGroup.Visibility = format.SelectedItem is ConversionFormat { CanSetQuality: true } ? Visibility.Visible : Visibility.Collapsed;
        format.SelectionChanged += (_, _) => RefreshQuality();
        RefreshQuality();

        var menu = new ContextMenu { PlacementTarget = Shelf, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        TrackIslandMenu(menu);
        var choose = new Button { Content = "Выбрать папку и начать", Padding = new Thickness(10,7,10,7), HorizontalAlignment = HorizontalAlignment.Left };
        panel.Children.Add(choose);
        menu.Items.Add(new MenuItem { Header = panel, StaysOpenOnClick = true });
        choose.Click += async (_, _) =>
        {
            if (IsolatedMode || format.SelectedItem is not ConversionFormat selected) return;
            menu.IsOpen = false;
            using var dialog = new System.Windows.Forms.FolderBrowserDialog { Description = "Папка для результата",
                UseDescriptionForTitle = true, SelectedPath = Path.GetDirectoryName(path) ?? "" };
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                await ConvertShelfFileAsync(path, dialog.SelectedPath, selected, (int)quality.Value, ffmpeg);
        };
        menu.IsOpen = true;
    }

    private async Task ConvertShelfFileAsync(string source, string destination, ConversionFormat format, int quality, string? ffmpeg)
    {
        if (closing || conversionCancellation != null) return;
        using var cancellation = new CancellationTokenSource();
        conversionCancellation = cancellation;
        ShelfConversionCancel.Visibility = Visibility.Visible;
        const string id = "convert:active";
        string name = Path.GetFileName(source);
        string title = "Конвертация " + name;
        void Report(string detail, double? percent, bool running)
        {
            if (closing) return;
            var now = DateTimeOffset.UtcNow;
            liveActivityStore[id] = new(id, "Файлы", title, detail, percent,
                now, now.AddMinutes(running ? 10 : 5), running, 70, 1);
            Status.Text = detail + (percent is double p ? $" · {p:0}%" : "");
            RefreshLiveActivityRows();
        }
        try
        {
            Report("Подготовка", null, true);
            var progress = new Progress<ConversionProgress>(p =>
            {
                if (ReferenceEquals(conversionCancellation, cancellation)) Report(p.Stage, p.Percent, true);
            });
            string result = await Task.Run(() => LocalFileConversion.ConvertAsync(source, destination, format, quality,
                ffmpeg, progress, cancellation.Token), cancellation.Token);
            if (closing) return;
            AddPaths([result]);
            Report("Сохранено · " + Path.GetFileName(result), 100, false);
        }
        catch (OperationCanceledException) { Report("Конвертация отменена", null, false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
            COMException or InvalidDataException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            App.Diagnostics?.Error(DiagnosticArea.Application, ex);
            if (Path.GetExtension(source).Equals(".heic", StringComparison.OrdinalIgnoreCase) || format.Extension == ".heic")
                Report("Не удалось преобразовать HEIC. Проверьте поддержку HEIF в Windows.", null, false);
            else Report("Не удалось конвертировать файл", null, false);
        }
        finally
        {
            conversionCancellation = null;
            if (!closing) ShelfConversionCancel.Visibility = Visibility.Collapsed;
        }
    }

    private void CancelShelfConversion(object sender, RoutedEventArgs e) => conversionCancellation?.Cancel();
}
