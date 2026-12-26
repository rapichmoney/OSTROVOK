using System.Windows.Controls;

namespace OSTROVOK;

public partial class MainWindow
{
    private sealed record FileTransferTarget(string Name, string Address, Func<IReadOnlyList<string>,Task> Send);

    private async void SendShelfFile(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement anchor || IsolatedMode) return;
        if (Shelf.SelectedItem is ShelfItem { IsLink: false } item && File.Exists(item.Path))
        {
            await PickLocalSendTargetAsync(anchor, [item.Path]);
            return;
        }
        var picker = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Отправить файлы на устройство" };
        if (picker.ShowDialog(this) == true) await PickLocalSendTargetAsync(anchor, picker.FileNames);
    }

    private void LocalSendFilesOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && localSendReceiver != null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void DropForLocalSend(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement anchor && !IsolatedMode && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            await PickLocalSendTargetAsync(anchor, paths);
    }

    private bool CheckSendSelection(IEnumerable<string> paths, out string[] filesToSend)
    {
        filesToSend = paths.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).Take(65).ToArray();
        if (filesToSend.Length is >= 1 and <= 64) return true;
        Status.Text = filesToSend.Length == 0 ? "Выберите файл на полке." : "За одну передачу можно отправить до 64 файлов.";
        return false;
    }

    private void ShowTransferTargets(FrameworkElement anchor, IReadOnlyList<FileTransferTarget> targets, string[] paths)
    {
        var menu = new ContextMenu { PlacementTarget = anchor };
        TrackIslandMenu(menu);
        foreach (var target in targets)
        {
            var item = new MenuItem { Header = target.Name + " · " + target.Address };
            item.Click += async (_, _) => await target.Send(paths);
            menu.Items.Add(item);
        }

        if (targets.Count == 0)
            menu.Items.Add(new MenuItem { Header = "Откройте LocalSend на iPhone в той же сети", IsEnabled = false });
        menu.Items.Add(new Separator());
        var settingsItem = new MenuItem { Header = "Настройки передачи файлов" };
        settingsItem.Click += (_, _) => OpenPreferences(9);
        menu.Items.Add(settingsItem);
        ContextMenuService.SetContextMenu(anchor, menu);
        menu.IsOpen = true;
    }

    private void ShowTransferActivity(string id, string title, string detail, long bytes, long total, bool running)
    {
        if (closing) return;
        var now = DateTimeOffset.UtcNow;
        double? percent = total > 0 ? Math.Clamp(bytes * 100d / total, 0, 100) : null;
        liveActivityStore["localsend:" + id] = new("localsend:" + id, "LocalSend", title, detail, percent,
            now, now.AddMinutes(running ? 10 : 5), running, 80, 1);
        RefreshLiveActivityRows();
    }
}
