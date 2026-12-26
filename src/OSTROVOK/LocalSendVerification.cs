using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using OSTROVOK.Services;

namespace OSTROVOK;

internal static class LocalSendVerification
{
    internal static async Task RunAsync(string root, Action<string,bool,string> check)
    {
        if (!IPAddress.TryParse(MainWindow.LocalSendAddresses().Values.FirstOrDefault(), out var address)) return;
        int port;
        var probe = new TcpListener(address, 0);
        probe.Start();
        try { port = ((IPEndPoint)probe.LocalEndpoint).Port; }
        finally { probe.Stop(); }

        string inbox = Path.Combine(root, "localsend-fixture");
        Directory.CreateDirectory(inbox);
        byte[] content = Encoding.UTF8.GetBytes("OSTROVOK LocalSend fixture");
        string file = "test.txt";
        string collision = Path.Combine(inbox, file);
        await File.WriteAllTextAsync(collision, "keep");
        bool consent = false;
        int requests = 0;
        var final = new TaskCompletionSource<LocalSendReceiveProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var discovery = new LocalSendSender(new(address, "Fixture", port, "https", new string('b', 64)));
        var options = new LocalSendReceiveOptions(address, inbox, (transfer, _) =>
        {
            requests++;
            return ValueTask.FromResult(consent && transfer.Files.Count == 1 && transfer.TotalBytes == content.Length);
        }, p =>
        {
            if (p.IsTerminal) final.TrySetResult(p);
            return ValueTask.CompletedTask;
        }, Port: port, OnRegistration: discovery.AcceptRegistration);
        await using var receiver = await LocalSendReceiver.StartAsync(options, timeout.Token);
        using var handler = new HttpClientHandler
        {
            UseProxy = false,
            ServerCertificateCustomValidationCallback = (_, cert, _, _) => cert != null &&
                string.Equals(Convert.ToHexString(SHA256.HashData(cert.RawData)), receiver.CertificateFingerprintSha256, StringComparison.OrdinalIgnoreCase)
        };
        using var http = new HttpClient(handler) { BaseAddress = new Uri($"https://{address}:{receiver.Port}/api/localsend/v2/") };
        using var registration = await http.PostAsJsonAsync("register", new
        {
            alias = "Phone", version = "2.0", protocol = "https", deviceType = "mobile",
            fingerprint = new string('c', 64), port = 53317
        }, timeout.Token);
        check("LocalSend receives a phone registration over HTTPS", registration.IsSuccessStatusCode &&
            discovery.Peers.SingleOrDefault()?.Alias == "Phone", "");
        var manifest = new
        {
            info = new { alias = "Fixture", version = "2.0", deviceType = "desktop" },
            files = new Dictionary<string,object> { ["test"] = new { id = "test", fileName = file, size = content.Length,
                fileType = "text/plain", sha256 = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant() } }
        };
        using var denied = await http.PostAsJsonAsync("prepare-upload",manifest,timeout.Token);
        check("LocalSend rejects unapproved files without writing to disk", denied.StatusCode == HttpStatusCode.Forbidden &&
            Directory.EnumerateFiles(inbox).Count() == 1, "");

        using var invalid = await http.PostAsJsonAsync("prepare-upload", new
        {
            manifest.info,
            files = new Dictionary<string,object> { ["unsafe"] = new { id = "unsafe", fileName = "../outside.txt",
                size = content.Length, fileType = "text/plain" } }
        }, timeout.Token);
        check("LocalSend rejects paths before asking for consent", invalid.StatusCode == HttpStatusCode.BadRequest &&
            requests == 1 && !File.Exists(Path.Combine(root, "outside.txt")), "");
        consent = true;
        string sendFolder = Path.Combine(root, "localsend-outbound-fixture");
        Directory.CreateDirectory(sendFolder);
        string source = Path.Combine(sendFolder, file);
        await File.WriteAllBytesAsync(source, content, timeout.Token);
        await using var sender = new LocalSendSender(new(Alias: "Fixture", BindAddress: address, Port: port,
            Protocol: "https", Fingerprint: new string('a',64)));
        var peer = new LocalSendPeer(address, receiver.Port, "OSTROVOK", "desktop", "https",
            receiver.CertificateFingerprintSha256, DateTimeOffset.UtcNow);
        var upload = await sender.SendAsync(peer, [source], cancellationToken: timeout.Token);
        var outcome = await final.Task.WaitAsync(timeout.Token);
        var receivedPath = outcome.SavedPaths?.SingleOrDefault();
        check("LocalSend receives a confirmed file and preserves a same-name original", upload.Success && upload.FilesSent == 1 &&
            requests == 2 && receivedPath != null && receivedPath != collision &&
            (await File.ReadAllBytesAsync(receivedPath)).SequenceEqual(content) && await File.ReadAllTextAsync(collision) == "keep", "");
    }
}
