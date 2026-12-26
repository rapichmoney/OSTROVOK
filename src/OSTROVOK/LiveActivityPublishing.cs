using System.Threading;
using System.Windows.Threading;
using OSTROVOK.Services;

namespace OSTROVOK;

public partial class MainWindow
{
    private LocalActivityServer? activityServer;
    private Task? activityServerStop;
    private int activityServerGeneration;

    private async void ConfigureActivityServer()
    {
        if (IsolatedMode || closing) return;
        if (!settings.ExternalActivities)
        {
            StopActivityServer();
            foreach (var id in liveActivityStore.Keys.Where(x => x.StartsWith("external:", StringComparison.Ordinal)).ToArray())
                liveActivityStore.Remove(id);
            RefreshLiveActivityRows();
            return;
        }

        if (activityServerStop is Task stopping) await stopping;
        if (closing || !settings.ExternalActivities || activityServer != null) return;
        int generation = ++activityServerGeneration;
        activityServer = new LocalActivityServer(
            async (source, token, cancellation) => await Dispatcher.InvokeAsync(
                () => !closing && generation == activityServerGeneration && CheckActivityPermission(source, token) != null,
                DispatcherPriority.Background, cancellation).Task,
            async (item, cancellation) => await Dispatcher.InvokeAsync(() =>
            {
                if (closing || generation != activityServerGeneration || !settings.ExternalActivities) return;
                var permission = ActivityPermissions.FirstOrDefault(x => x.Source == item.Source);
                if (permission != null) ApplyExternalActivity(item, permission.Name);
            }, DispatcherPriority.Background, cancellation).Task);
        activityServer.Start();
    }

    private void StopActivityServer()
    {
        if (activityServer == null) return;
        activityServerGeneration++;
        var server = activityServer;
        activityServer = null;
        activityServerStop = DrainActivityServerAsync(server);
    }

    private static async Task DrainActivityServerAsync(LocalActivityServer server)
    {
        try { await server.DisposeAsync(); }
        catch (IOException ex) { App.Diagnostics?.Error(DiagnosticArea.Connections, ex); }
    }

    private void ApplyExternalActivity(LocalActivityEvent item, string sourceName)
    {
        string key = $"external:{item.Source}:{item.Id}";
        int currentExternal = liveActivityStore.Values.Count(x => x.Id.StartsWith("external:", StringComparison.Ordinal));
        if (currentExternal >= 32 && !liveActivityStore.ContainsKey(key))
        {
            var oldest = liveActivityStore.Values.Where(x => x.Id.StartsWith("external:", StringComparison.Ordinal))
                .OrderBy(x => x.Running).ThenBy(x => x.UpdatedAt).First();
            liveActivityStore.Remove(oldest.Id);
        }

        string detail = item.State switch
        {
            "failed" => "Сбой · " + item.Status,
            "cancelled" => "Отменено · " + item.Status,
            "completed" => "Завершено · " + item.Status,
            _ => item.Status
        };
        if (item.RemainingSeconds is int seconds)
            detail += $" · Осталось {FormatTime(seconds)}";

        var now = DateTimeOffset.UtcNow;
        bool running = item.State == "running";
        liveActivityStore[key] = new(key, sourceName, item.Title, detail, item.ProgressPercent,
            now, now.AddMinutes(running ? 10 : 5), running, 20, null);
        RefreshLiveActivityRows();
    }
}
