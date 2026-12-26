using System.Windows.Media;

namespace OSTROVOK;

internal sealed record LiveActivity(string Id, string Source, string Title, string Detail, double? Progress,
    DateTimeOffset UpdatedAt, DateTimeOffset ExpiresAt, bool Running, int Priority, int? Destination)
{
    public string Summary => (Id.StartsWith("external:", StringComparison.Ordinal) ? Source + " · " : "") + (Progress.HasValue ? $"{Detail} · {Progress:0}%" : Detail);
    public Visibility ProgressVisibility => Progress.HasValue ? Visibility.Visible : Visibility.Collapsed;
}

public partial class MainWindow
{
    private readonly Dictionary<string, LiveActivity> liveActivityStore = new(StringComparer.Ordinal);
    private readonly ObservableCollection<LiveActivity> liveActivityRows = [];
    private LiveActivity? compactActivity;
    private bool LiveActivityVisible => compactActivity != null && !expanded && !HasPrimaryCompactNotification && !LocalSendPromptVisible;

    private void CaptureBuiltInActivities()
    {
        if (closing || !ready || IsolatedMode) return;
        var now = DateTimeOffset.UtcNow;
        foreach (var id in liveActivityStore.Values.Where(x => x.ExpiresAt <= now).Select(x => x.Id).ToArray())
            liveActivityStore.Remove(id);

        var downloadsNow = settings.DownloadActivities && settings.DownloadsEnabled && downloads.Running
            ? downloads.Items.Where(x => !x.Complete && x.LastChanged >= now.LocalDateTime.AddSeconds(-30)).Take(10).ToArray()
            : [];
        var activeDownloadKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in downloadsNow)
        {
            string key = "downloads:" + file.Path;
            activeDownloadKeys.Add(key);
            var modified = new DateTimeOffset(file.LastChanged);
            liveActivityStore[key] = new(key, "Загрузки", file.Name, file.Size, null, modified,
                modified.AddSeconds(30), true, 30, 6);
        }
        foreach (var id in liveActivityStore.Keys.Where(x => x.StartsWith("downloads:", StringComparison.Ordinal) &&
            !activeDownloadKeys.Contains(x)).ToArray()) liveActivityStore.Remove(id);

        const string update = "updates:app";
        if (!settings.UpdateActivities) liveActivityStore.Remove(update);
        else if (installingUpdate)
            liveActivityStore[update] = new(update, "Обновления", "Обновляем OSTROVOK",
                updateDownloadComplete ? "Проверка архива" : "Скачивание", updateDownloadPercent, now, now.AddMinutes(2), true, 100, null);
        else if (updateSuccessNoticeActive)
            liveActivityStore[update] = new(update, "Обновления", "OSTROVOK " + updateSuccessVersion,
                "Обновление установлено", null, now, now.AddMinutes(5), false, 100, null);
        else if (liveActivityStore.TryGetValue(update, out var previous) && previous.Running)
            liveActivityStore.Remove(update);

        RefreshLiveActivityRows();
    }

    private void RefreshLiveActivityRows()
    {
        var next = liveActivityStore.Values.OrderByDescending(x => x.Running).ThenByDescending(x => x.Priority)
            .ThenByDescending(x => x.UpdatedAt).Take(20).ToArray();
        if (liveActivityRows.Count != next.Length ||
            !liveActivityRows.Select(x => (x.Id, x.Title, x.Summary, x.Running)).SequenceEqual(next.Select(x => (x.Id, x.Title, x.Summary, x.Running))))
        {
            liveActivityRows.Clear();
            foreach (var item in next) liveActivityRows.Add(item);
        }

        var card = settings.CompactLiveActivities ? next.FirstOrDefault(x => x.Running) : null;
        bool repaint = compactActivity?.Id != card?.Id || compactActivity?.Summary != card?.Summary || compactActivity?.Title != card?.Title;
        compactActivity = card;
        if (repaint && !expanded) UpdateCompactNotification(true);
    }

    private void RenderLiveActivity()
    {
        if (compactActivity is not { } entry) return;
        const string icon = "M 3,12 L 7,12 L 9,6 L 13,18 L 16,10 L 21,10";
        StopTelegramPlaneFlight();
        if (compactNoticeSignature != entry.Id)
        {
            Motion.ClearContentMotion(CompactCardIcon);
            CompactCardIcon.Opacity = 1;
            CompactCardIcon.StrokeDashArray = null;
            CompactCardGhostIcon.Opacity = 0;
            CompactCardIcon.Data = Geometry.Parse(icon);
            CompactCardIcon.Fill = Brushes.Transparent;
            CompactCardIcon.Stroke = (Brush)FindResource("Ink");
            compactNoticeSignature = entry.Id;
        }
        CompactCardTitle.Text = entry.Title;
        CompactCardText.Text = entry.Summary;
        CompactCardText.ToolTip = entry.Summary;
        CompactCardAction.Content = "События";
        compactNotificationWidth = 440;
        NoticeQueueCount.Text = "";
        NoticeLifetime.Visibility = Visibility.Collapsed;
    }

    private void OpenLiveActivities()
    {
        SetExpanded(true);
        Navigation.SelectedIndex = TabEnabled(8) ? 8 : (compactActivity?.Destination is int tab && TabEnabled(tab) ? tab : 0);
    }
}
