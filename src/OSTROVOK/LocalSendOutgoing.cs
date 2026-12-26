using System.Threading;
using System.Windows.Controls;
using OSTROVOK.Services;

namespace OSTROVOK;

public partial class MainWindow
{
    private LocalSendSender? localSendSender;
    private CancellationTokenSource? localSendOutgoing;

    private async Task StartLocalSendDiscoveryAsync(LocalSendReceiverHandle receiver, CancellationToken token)
    {
        var sender = new LocalSendSender(new(Alias: "OSTROVOK", Port: receiver.Port, Protocol: "https", Fingerprint: receiver.CertificateFingerprintSha256,
            BindAddress: receiver.BoundAddress, MaximumFiles: 64));
        try
        {
            await sender.StartDiscoveryAsync(token);
            if (closing || token.IsCancellationRequested)
            {
                await sender.DisposeAsync();
                return;
            }
            localSendSender = sender;
        }
        catch
        {
            await sender.DisposeAsync();
            throw;
        }
    }

    private async Task StopLocalSendDiscoveryAsync()
    {
        localSendOutgoing?.Cancel();
        var sender = localSendSender;
        localSendSender = null;
        if (sender != null) await sender.DisposeAsync();
    }

    private async Task PickLocalSendTargetAsync(FrameworkElement anchor, IEnumerable<string> paths)
    {
        if (!CheckSendSelection(paths, out var selected) || closing) return;
        if (localSendSender is not { } sender)
        {
            OpenPreferences(9);
            return;
        }
        if (localSendOutgoing != null) { Status.Text = "Дождитесь окончания передачи или отмените её."; return; }
        if (sender.Peers.Count == 0) await Task.Delay(500);
        if (closing || !ReferenceEquals(localSendSender, sender)) return;
        var targets = sender.Peers.Where(p => p.Protocol.Equals("https", StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.Alias, StringComparer.CurrentCultureIgnoreCase)
            .Select(peer => new FileTransferTarget(peer.Alias, peer.Address.ToString(), files => SendLocalFilesAsync(sender, peer, files)))
            .ToArray();
        ShowTransferTargets(anchor, targets, selected);
    }

    private async Task SendLocalFilesAsync(LocalSendSender sender, LocalSendPeer target, IReadOnlyList<string> paths)
    {
        if (closing || localSendOutgoing != null || !ReferenceEquals(localSendSender, sender) || localSendRun == null) return;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(localSendRun.Token);
        localSendOutgoing = cancellation;
        LocalSendCancelButton.Visibility = Visibility.Visible;
        string id = Guid.NewGuid().ToString("N");
        long position = 0, total = 0;
        long lastUpdate = 0;
        var progress = new Progress<LocalSendSendProgress>(p =>
        {
            if (closing || !ReferenceEquals(localSendOutgoing, cancellation)) return;
            position = p.TotalBytesSent;
            total = p.TotalBytes;
            long now = Environment.TickCount64;
            if (now - lastUpdate < 150 && position < total) return;
            lastUpdate = now;
            ShowTransferActivity(id, "Отправка файлов", $"{target.Alias} · {p.FileName}", position, total, true);
        });
        ShowTransferActivity(id, "Отправка файлов", $"Ожидаем подтверждения на {target.Alias}", 0, 0, true);
        try
        {
            var result = await Task.Run(() => sender.SendAsync(target, paths, progress, cancellation.Token), cancellation.Token);
            string title = result.Success ? "Файлы отправлены" : result.Cancelled ? "Отправка отменена" : "Не удалось отправить все файлы";
            ShowTransferActivity(id, title, $"Передано файлов: {result.FilesSent} из {result.FilesTotal}", result.Success ? total : position, total, false);
        }
        catch (OperationCanceledException) { ShowTransferActivity(id, "Отправка отменена", target.Alias, position, total, false); }
        catch (Exception ex) when (ex is IOException or System.Net.Http.HttpRequestException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.Net.Sockets.SocketException or System.Net.NetworkInformation.NetworkInformationException)
        {
            App.Diagnostics?.Error(DiagnosticArea.Connections, ex);
            ShowTransferActivity(id, "Отправка не завершена", target.Alias, position, total, false);
        }
        finally
        {
            localSendOutgoing = null;
            if (!closing) LocalSendCancelButton.Visibility = Visibility.Collapsed;
        }
    }

    private void CancelLocalSend(object sender, RoutedEventArgs e) => localSendOutgoing?.Cancel();
}
