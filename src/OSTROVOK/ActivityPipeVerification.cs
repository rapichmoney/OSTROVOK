using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using OSTROVOK.Services;

namespace OSTROVOK;

internal static class ActivityPipeVerification
{
    internal static async Task RunAsync(Action<string,bool,string> check)
    {
        var delivered = new List<LocalActivityEvent>();
        string token = LocalActivityServer.CreateBearerToken();
        await using var server = new LocalActivityServer(
            (source, supplied, _) => ValueTask.FromResult(source == "fixture" && supplied == token),
            (item, _) => { delivered.Add(item); return ValueTask.CompletedTask; });
        server.Start();

        static async Task<bool> SendAsync(object value)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            using var client = new NamedPipeClientStream(".", LocalActivityServer.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(timeout.Token);
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value) + "\n");
            await client.WriteAsync(bytes, timeout.Token);
            using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen:true);
            string? reply = await reader.ReadLineAsync(timeout.Token);
            using var json = JsonDocument.Parse(reply ?? "{}");
            return json.RootElement.TryGetProperty("accepted", out var accepted) && accepted.GetBoolean();
        }

        object Fixture(string supplied, string state, int percent) => new
            { version=1, source="fixture", token=supplied, id="operation", title="Тестовая операция", status="Проверка", state, progressPercent=percent };

        check("activity pipe rejects unapproved sources and invalid progress",
            !await SendAsync(Fixture("wrong-token", "running", 40)) &&
            !await SendAsync(Fixture(token, "running", 101)) && delivered.Count == 0, "");

        bool started = await SendAsync(Fixture(token, "running", 40));
        bool finished = await SendAsync(Fixture(token, "completed", 100));
        check("activity pipe preserves identity and completion across authorized events",
            started && finished && delivered.Count == 2 && delivered.All(x => x.Source == "fixture" && x.Id == "operation") &&
            delivered[0].ProgressPercent == 40 && delivered[1].State == "completed", "");
    }
}
