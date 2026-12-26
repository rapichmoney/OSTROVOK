using System.Net;
using System.Threading;
using System.Windows.Threading;
using OSTROVOK.Services;

namespace OSTROVOK;

public partial class MainWindow
{
    private LocalSendReceiverHandle? localSendReceiver;
    private readonly SemaphoreSlim localSendChanges = new(1,1);
    private string? localSendConfiguration;
    private CancellationTokenSource? localSendRun;
    private string localSendStatus = "Передача файлов выключена.";
    internal string LocalSendStatus => localSendStatus;

    private async void ConfigureLocalSend()
    {
        if (IsolatedMode || closing) return;
        await localSendChanges.WaitAsync();
        try
        {
            if (closing) return;
            string address = settings.LocalSendAddress ?? "";
            string folder = settings.LocalSendFolder ?? "";
            bool enabled = settings.LocalSendEnabled && TabEnabled(1);
            LocalSendShelfButton.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            string? configuration = enabled ? address + "\n" + folder : null;
            if (localSendReceiver != null && localSendConfiguration == configuration) return;
            await StopLocalSendAsync();

            if (!enabled)
            {
                localSendStatus = settings.LocalSendEnabled ? "Включите вкладку «Файлы» для приёма." : "Передача файлов выключена.";
                return;
            }
            if (!IPAddress.TryParse(address, out var bind) || !IsPrivateLanAddress(bind) ||
                !LocalSendAddresses().ContainsValue(address) || !Directory.Exists(folder))
            {
                localSendStatus = "Выберите подключение и папку для принятых файлов.";
                return;
            }

            var run = new CancellationTokenSource();
            localSendRun = run;
            var options = new LocalSendReceiveOptions(bind, folder, ConfirmIncomingFilesAsync, ShowIncomingProgressAsync, MaximumFiles: 64,
                OnRegistration: (remote, info) => localSendSender?.AcceptRegistration(remote, info));
            try
            {
                var receiver = await Task.Run(() => LocalSendReceiver.StartAsync(options, run.Token), run.Token);
                if (closing || run.IsCancellationRequested)
                {
                    await receiver.DisposeAsync();
                    return;
                }
                localSendReceiver = receiver;
                localSendConfiguration = configuration;
                localSendStatus = $"OSTROVOK принимает запросы на {address}.";
                if (expanded && Navigation.SelectedIndex == 1) AnimateExpansion(true);
                await StartLocalSendDiscoveryAsync(receiver, run.Token);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException or System.Net.Sockets.SocketException or ArgumentException or System.Security.Cryptography.CryptographicException or System.Net.NetworkInformation.NetworkInformationException)
            {
                localSendStatus = "Не удалось запустить LocalSend. Проверьте подключение и доступность порта 53317.";
                if (!closing) App.Diagnostics?.Error(DiagnosticArea.Connections, ex);
                await StopLocalSendAsync();
            }
        }
        finally { localSendChanges.Release(); }
    }

    private async Task StopLocalSendAsync()
    {
        incomingFilePrompt?.Decision.TrySetResult(false);
        var run = localSendRun;
        localSendRun = null;
        run?.Cancel();
        var receiver = localSendReceiver;
        localSendReceiver = null;
        localSendConfiguration = null;
        await StopLocalSendDiscoveryAsync();
        if (receiver != null) await receiver.DisposeAsync();
        run?.Dispose();
    }

    private async ValueTask<bool> ConfirmIncomingFilesAsync(LocalSendIncomingTransfer transfer, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        string summary = $"{transfer.SenderAlias} ({transfer.RemoteAddress}) · файлов: {transfer.Files.Count} · {DownloadEntry.FormatBytes(transfer.TotalBytes)}\n" +
            string.Join(", ", transfer.Files.Take(3).Select(x => x.FileName));
        if (transfer.Files.Count > 3) summary += $" и ещё {transfer.Files.Count - 3}";
        try { return await ConfirmLocalSendAsync(summary, limit.Token); }
        catch (OperationCanceledException) { return false; }
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> localSendUiUpdates = new();

    private async ValueTask ShowIncomingProgressAsync(LocalSendReceiveProgress p)
    {
        if (p.IsTerminal) localSendUiUpdates.TryRemove(p.SessionId, out _);
        else
        {
            long now = Environment.TickCount64;
            long previous = localSendUiUpdates.GetOrAdd(p.SessionId, now - 160);
            if (now - previous < 150 || !localSendUiUpdates.TryUpdate(p.SessionId, now, previous)) return;
        }
        if (Dispatcher.HasShutdownStarted) return;
        await Dispatcher.InvokeAsync(() =>
        {
            if (closing) return;
            string title = p.Status switch
            {
                "Completed" => "Файлы получены",
                "Cancelled" => "Приём отменён",
                "Expired" => "Срок приёма истёк",
                "Failed" => "Не удалось принять все файлы",
                _ => "Приём файлов"
            };
            string detail = p.IsTerminal && p.SavedPaths is { Count: > 0 } saved ? $"Сохранено файлов: {saved.Count}" : p.FileName;
            ShowTransferActivity(p.SessionId, title, detail, p.TotalReceivedBytes, p.TotalBytes, !p.IsTerminal);
            if (p.IsTerminal && p.SavedPaths is { Count: > 0 } paths)
            {
                foreach (string path in paths.Where(File.Exists))
                    if (!files.Any(x => x.Path.Equals(path, StringComparison.OrdinalIgnoreCase))) files.Add(new ShelfItem { Path = path });
                SaveShelfReferences();
            }
        }, DispatcherPriority.Background);
    }

    private void ShutDownLocalSend()
    {
        localSendRun?.Cancel();
        _ = StopLocalSendAsync();
    }
}
