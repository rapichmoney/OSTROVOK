using System.Threading;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace OSTROVOK;

public partial class MainWindow
{
    private sealed record IncomingFilePrompt(string Summary, TaskCompletionSource<bool> Decision);
    private IncomingFilePrompt? incomingFilePrompt;
    private bool LocalSendPromptVisible => incomingFilePrompt != null && (!expanded || Navigation.SelectedIndex != 1) && !UpdateNoticeActive &&
        !telegramNoticeActive && !(clipboardNoticeActive && settings.ClipboardNotifications) && !deviceNoticeActive;

    private async Task<bool> ConfirmLocalSendAsync(string details, CancellationToken cancellationToken)
    {
        var request = new IncomingFilePrompt(details, new(TaskCreationOptions.RunContinuationsAsynchronously));
        bool shown = await Dispatcher.InvokeAsync(() =>
        {
            if (closing || !settings.LocalSendEnabled || incomingFilePrompt != null || !TabEnabled(1)) return false;
            incomingFilePrompt = request;
            RefreshLocalSendPrompt();
            return true;
        }, DispatcherPriority.Background, cancellationToken);
        if (!shown) return false;

        try { return await request.Decision.Task.WaitAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) { return false; }
        finally
        {
            if (!Dispatcher.HasShutdownStarted)
                await Dispatcher.InvokeAsync(() =>
                {
                    if (!ReferenceEquals(incomingFilePrompt, request)) return;
                    incomingFilePrompt = null;
                    RefreshLocalSendPrompt();
                });
        }
    }

    private void RefreshLocalSendPrompt()
    {
        LocalSendIncoming.Visibility = incomingFilePrompt != null ? Visibility.Visible : Visibility.Collapsed;
        LocalSendIncomingInfo.Text = incomingFilePrompt?.Summary ?? "";
        UpdateCompactNotification(true);
        if (expanded && Navigation.SelectedIndex == 1 && !draggingWindow) AnimateExpansion(true);
    }

    private void AnswerLocalSend(object sender, RoutedEventArgs e)
    {
        if (sender is Button button) incomingFilePrompt?.Decision.TrySetResult((string?)button.Tag == "accept");
    }

    private void RenderLocalSendPrompt()
    {
        const string signature = "localsend-request";
        if (compactNoticeSignature != signature)
        {
            StopTelegramPlaneFlight();
            Motion.ClearContentMotion(CompactCardIcon);
            CompactCardIcon.Opacity = 1;
            CompactCardIcon.StrokeDashArray = null;
            CompactCardGhostIcon.Opacity = 0;
            CompactCardIcon.Data = Geometry.Parse("M 12,2 L 12,16 M 7,11 L 12,16 L 17,11 M 4,16 L 4,22 L 20,22 L 20,16");
            CompactCardIcon.Fill = Brushes.Transparent;
            CompactCardIcon.Stroke = (Brush)FindResource("Ink");
            compactNoticeSignature = signature;
        }
        CompactCardTitle.Text = "Входящие файлы";
        CompactCardText.Text = incomingFilePrompt?.Summary.ReplaceLineEndings(" · ") ?? "";
        CompactCardText.ToolTip = CompactCardText.Text;
        CompactCardAction.Content = "Запрос";
        NoticeQueueCount.Text = "";
        NoticeLifetime.Visibility = Visibility.Collapsed;
        compactNotificationWidth = 460;
    }

    private void OpenLocalSendPrompt()
    {
        if (!TabEnabled(1))
        {
            OpenPreferences(9);
            return;
        }
        SetExpanded(true);
        Navigation.SelectedIndex = 1;
    }
}
