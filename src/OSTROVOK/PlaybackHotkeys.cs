using System.Windows.Threading;
using OSTROVOK.Services;

namespace OSTROVOK;

public partial class MainWindow
{
    private static readonly (int Id, uint Key, string Command, string Label)[] PlaybackHotkeys =
    [
        (938, 0x24, "toggle", "Ctrl + Alt + Home · Пауза / продолжить"),
        (939, 0x21, "previous", "Ctrl + Alt + Page Up · Предыдущий трек"),
        (940, 0x22, "next", "Ctrl + Alt + Page Down · Следующий трек")
    ];
    private readonly HashSet<int> registeredPlaybackHotkeys = [];

    internal IEnumerable<string> PlaybackHotkeyLabels => PlaybackHotkeys.Select(binding =>
        registeredPlaybackHotkeys.Contains(binding.Id) ? binding.Label : binding.Label + " (недоступно)");

    private void RegisterPlaybackHotkeys()
    {
        const uint CtrlAltNoRepeat = 0x4003;
        foreach (var binding in PlaybackHotkeys)
            if (WindowInterop.RegisterHotKey(handle, binding.Id, CtrlAltNoRepeat, binding.Key))
                registeredPlaybackHotkeys.Add(binding.Id);
    }

    private bool DispatchPlaybackHotkey(int id)
    {
        if (closing || !registeredPlaybackHotkeys.Contains(id)) return false;
        string command = PlaybackHotkeys.First(binding => binding.Id == id).Command;
        Dispatcher.InvokeAsync(async () =>
        {
            if (closing || !media.Available && !clipMode) return;
            try { await MediaCommand(command); }
            catch (Exception ex) { App.Diagnostics?.Error(DiagnosticArea.Connections, ex); }
        }, DispatcherPriority.Input);
        return true;
    }

    private void UnregisterPlaybackHotkeys()
    {
        foreach (int id in registeredPlaybackHotkeys) WindowInterop.UnregisterHotKey(handle, id);
        registeredPlaybackHotkeys.Clear();
    }
}
