using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace OSTROVOK.Services;

internal sealed record LocalSendPeer(
    IPAddress Address,
    int Port,
    string Alias,
    string DeviceType,
    string Protocol,
    string Fingerprint,
    DateTimeOffset LastSeen,
    string? DeviceModel = null)
{
    internal string Id => $"{Address}:{Port}:{Fingerprint}";
}

internal sealed record LocalSendSenderOptions(
    IPAddress BindAddress,
    string Alias,
    int Port,
    string Protocol,
    string Fingerprint,
    string? DeviceModel = "Windows",
    string DeviceType = "desktop",
    int DiscoveryPort = 53317,
    int MaximumFiles = 100,
    long MaximumFileBytes = 2L * 1024 * 1024 * 1024,
    long MaximumTransferBytes = 4L * 1024 * 1024 * 1024);

internal sealed record LocalSendSendProgress(
    string FileName,
    int FileIndex,
    int FileCount,
    long BytesSent,
    long FileBytes,
    long TotalBytesSent,
    long TotalBytes);

internal sealed record LocalSendTransferResult(
    bool Success,
    bool Cancelled,
    int FilesSent,
    int FilesTotal,
    string? Error = null);

/// <summary>
/// LocalSend v2 discovery and sender. Discovery uses only the protocol multicast group,
/// and transfers use only a peer explicitly passed to SendAsync.
/// </summary>
internal sealed class LocalSendSender : IAsyncDisposable
{
    private const string ApiRoot = "/api/localsend/v2/";
    private static readonly IPAddress MulticastAddress = IPAddress.Parse("224.0.0.167");
    private static readonly TimeSpan AnnouncementInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PeerLifetime = TimeSpan.FromSeconds(45);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = 8
    };

    private readonly LocalSendSenderOptions options;
    private readonly object peerGate = new();
    private readonly Dictionary<string, LocalSendPeer> peers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> registrationAttempts = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource lifetime = new();
    private readonly List<UdpClient> sockets = new();
    private readonly List<Task> discoveryTasks = new();
    private int disposed;

    internal LocalSendSender(LocalSendSenderOptions options)
    {
        this.options = ValidateOptions(options);
    }

    internal event EventHandler<IReadOnlyList<LocalSendPeer>>? PeersChanged;

    internal IReadOnlyList<LocalSendPeer> Peers
    {
        get
        {
            lock (peerGate)
                return peers.Values.OrderByDescending(peer => peer.LastSeen).ToArray();
        }
    }

    internal Task StartDiscoveryAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        if (sockets.Count != 0)
            throw new InvalidOperationException("LocalSend discovery has already started.");

        cancellationToken.Register(static state => ((CancellationTokenSource)state!).Cancel(), lifetime);
        foreach (IPAddress address in GetLocalPrivateAddresses().Where(address => address.Equals(options.BindAddress)))
        {
            try
            {
                var udp = new UdpClient(AddressFamily.InterNetwork);
                udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                udp.Client.Bind(new IPEndPoint(address, options.DiscoveryPort));
                udp.JoinMulticastGroup(MulticastAddress, address);
                udp.Ttl = 1;
                sockets.Add(udp);
                discoveryTasks.Add(ReceiveAnnouncementsAsync(udp, lifetime.Token));
                discoveryTasks.Add(AnnounceAsync(udp, lifetime.Token));
            }
            catch (SocketException)
            {
                // An unavailable interface or occupied discovery socket must not block other LANs.
            }
            catch (NetworkInformationException)
            {
            }
        }

        if (sockets.Count == 0)
            throw new InvalidOperationException("No private IPv4 LAN interface is available for LocalSend discovery.");
        return Task.CompletedTask;
    }

    internal async Task<LocalSendTransferResult> SendAsync(
        LocalSendPeer selectedPeer,
        IReadOnlyList<string> filePaths,
        IProgress<LocalSendSendProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selectedPeer);
        ArgumentNullException.ThrowIfNull(filePaths);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        ValidatePeer(selectedPeer);
        if (filePaths.Count is < 1 || filePaths.Count > options.MaximumFiles)
            throw new ArgumentOutOfRangeException(nameof(filePaths), "Select between 1 and the configured maximum number of files.");

        var files = new List<PreparedFile>(filePaths.Count);
        long totalBytes = 0;
        foreach (string suppliedPath in filePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string path = Path.GetFullPath(suppliedPath);
            var fileInfo = new FileInfo(path);
            if (!fileInfo.Exists || (fileInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("A selected file is missing or is a reparse point.");
            if (fileInfo.Length > options.MaximumFileBytes || totalBytes > options.MaximumTransferBytes - fileInfo.Length)
                throw new IOException("The selected files exceed the configured LocalSend transfer limit.");
            totalBytes += fileInfo.Length;
            string hash;
            await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024,
                             FileOptions.Asynchronous | FileOptions.SequentialScan))
                hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false)).ToLowerInvariant();
            files.Add(new PreparedFile(Guid.NewGuid().ToString("N"), path, fileInfo.Name, fileInfo.Length,
                GetContentType(fileInfo.Extension), hash, fileInfo.LastWriteTimeUtc));
        }

        using HttpClient client = CreatePeerClient(selectedPeer);
        string? sessionId = null;
        int sent = 0;
        long totalSent = 0;
        try
        {
            var manifest = new PrepareRequest
            {
                Info = ToDeviceInfo(),
                Files = files.ToDictionary(file => file.Id, file => new PrepareFileInfo
                {
                    Id = file.Id,
                    FileName = file.Name,
                    Size = file.Size,
                    FileType = file.ContentType,
                    Sha256 = file.Sha256,
                    Metadata = new FileMetadata { Modified = file.Modified.ToUniversalTime().ToString("O") }
                }, StringComparer.Ordinal)
            };
            using var prepareContent = JsonContent.Create(manifest, options: JsonOptions);
            using HttpResponseMessage prepareResponse = await client.PostAsync(
                Endpoint(selectedPeer, "prepare-upload"), prepareContent, cancellationToken).ConfigureAwait(false);
            if (prepareResponse.StatusCode == HttpStatusCode.NoContent)
                return new LocalSendTransferResult(true, false, 0, files.Count);
            if (!prepareResponse.IsSuccessStatusCode)
                return new LocalSendTransferResult(false, false, 0, files.Count,
                    $"Receiver rejected transfer preparation (HTTP {(int)prepareResponse.StatusCode}).");

            PrepareResponse? prepared;
            await using (Stream responseStream = await prepareResponse.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
                prepared = await JsonSerializer.DeserializeAsync<PrepareResponse>(responseStream, JsonOptions, cancellationToken).ConfigureAwait(false);
            if (prepared is null || string.IsNullOrWhiteSpace(prepared.SessionId) || prepared.SessionId.Length > 256 || prepared.Files is null)
                return new LocalSendTransferResult(false, false, 0, files.Count, "The receiver returned an invalid LocalSend session.");
            sessionId = prepared.SessionId;

            for (int index = 0; index < files.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                PreparedFile file = files[index];
                if (!prepared.Files.TryGetValue(file.Id, out string? token) || string.IsNullOrWhiteSpace(token) || token.Length > 512)
                    continue;

                using var content = new ProgressFileContent(file, (bytes, fileBytes) =>
                    progress?.Report(new LocalSendSendProgress(file.Name, index + 1, files.Count,
                        bytes, fileBytes, totalSent + bytes, totalBytes)));
                using HttpResponseMessage uploadResponse = await client.PostAsync(
                    BuildUploadUri(selectedPeer, sessionId, file.Id, token), content, cancellationToken).ConfigureAwait(false);
                if (!uploadResponse.IsSuccessStatusCode)
                {
                    await TryCancelSessionAsync(client, selectedPeer, sessionId).ConfigureAwait(false);
                    return new LocalSendTransferResult(false, false, sent, files.Count,
                        $"Receiver failed to store {file.Name} (HTTP {(int)uploadResponse.StatusCode}).");
                }
                sent++;
                totalSent += file.Size;
                progress?.Report(new LocalSendSendProgress(file.Name, index + 1, files.Count,
                    file.Size, file.Size, totalSent, totalBytes));
            }

            if (sent != files.Count)
            {
                await TryCancelSessionAsync(client, selectedPeer, sessionId).ConfigureAwait(false);
                return new LocalSendTransferResult(false, false, sent, files.Count, "The receiver accepted only part of the selected files.");
            }
            return new LocalSendTransferResult(true, false, sent, files.Count);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (!string.IsNullOrEmpty(sessionId))
                await TryCancelSessionAsync(client, selectedPeer, sessionId).ConfigureAwait(false);
            return new LocalSendTransferResult(false, true, sent, files.Count, "Transfer cancelled.");
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException or CryptographicException)
        {
            if (!string.IsNullOrEmpty(sessionId))
                await TryCancelSessionAsync(client, selectedPeer, sessionId).ConfigureAwait(false);
            return new LocalSendTransferResult(false, false, sent, files.Count, exception.Message);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        lifetime.Cancel();
        foreach (UdpClient socket in sockets)
        {
            try { socket.Close(); } catch { }
            socket.Dispose();
        }
        try { await Task.WhenAll(discoveryTasks).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        lifetime.Dispose();
    }

    private async Task AnnounceAsync(UdpClient socket, CancellationToken cancellationToken)
    {
        byte[] announcement = JsonSerializer.SerializeToUtf8Bytes(new DeviceInfo
        {
            Alias = options.Alias,
            Version = "2.0",
            DeviceModel = options.DeviceModel,
            DeviceType = options.DeviceType,
            Fingerprint = options.Fingerprint,
            Port = options.Port,
            Protocol = options.Protocol,
            Download = false,
            Announce = true
        }, JsonOptions);
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await socket.SendAsync(announcement, new IPEndPoint(MulticastAddress, options.DiscoveryPort), cancellationToken).ConfigureAwait(false);
                await Task.Delay(AnnouncementInterval, cancellationToken).ConfigureAwait(false);
                ExpirePeers();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
            catch (SocketException) { await Task.Delay(AnnouncementInterval, cancellationToken).ConfigureAwait(false); }
        }
    }

    // Phones can answer our multicast announcement only over HTTPS.
    internal void AcceptRegistration(IPAddress address, DeviceInfo info)
    {
        if (Volatile.Read(ref disposed) != 0 || !IsOnConnectedPrivateSubnet(address)) return;
        if (TryCreatePeer(info, address, out var peer) &&
            !string.Equals(peer!.Fingerprint, options.Fingerprint, StringComparison.OrdinalIgnoreCase))
            UpsertPeer(peer);
    }

    private async Task ReceiveAnnouncementsAsync(UdpClient socket, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                UdpReceiveResult packet = await socket.ReceiveAsync(cancellationToken).ConfigureAwait(false);
                IPAddress address = NormalizeAddress(packet.RemoteEndPoint.Address);
                if (!IsOnConnectedPrivateSubnet(address) || packet.Buffer.Length is < 2 or > 16 * 1024)
                    continue;
                DeviceInfo? info;
                try { info = JsonSerializer.Deserialize<DeviceInfo>(packet.Buffer, JsonOptions); }
                catch (JsonException) { continue; }
                if (!TryCreatePeer(info, address, out LocalSendPeer? peer) ||
                    string.Equals(peer!.Fingerprint, options.Fingerprint, StringComparison.OrdinalIgnoreCase))
                    continue;
                UpsertPeer(peer);
                if (info!.Announce)
                    _ = RegisterPeerAsync(peer, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) when (cancellationToken.IsCancellationRequested) { break; }
            catch (SocketException) { await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken).ConfigureAwait(false); }
        }
    }

    private async Task RegisterPeerAsync(LocalSendPeer peer, CancellationToken cancellationToken)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateTimeOffset previous = registrationAttempts.GetOrAdd(peer.Id, DateTimeOffset.MinValue);
        if (now - previous < TimeSpan.FromSeconds(20) || !registrationAttempts.TryUpdate(peer.Id, now, previous)) return;
        try
        {
            using HttpClient client = CreatePeerClient(peer);
            using var content = JsonContent.Create(ToDeviceInfo(), options: JsonOptions);
            using HttpResponseMessage response = await client.PostAsync(Endpoint(peer, "register"), content, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return;
            await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            DeviceInfo? registered = await JsonSerializer.DeserializeAsync<DeviceInfo>(stream, JsonOptions, cancellationToken).ConfigureAwait(false);
            if (TryCreatePeer(registered, peer.Address, out LocalSendPeer? verified) &&
                string.Equals(verified!.Protocol, peer.Protocol, StringComparison.OrdinalIgnoreCase) &&
                verified.Port == peer.Port && string.Equals(verified.Fingerprint, peer.Fingerprint, StringComparison.OrdinalIgnoreCase))
                UpsertPeer(verified);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException or CryptographicException or OperationCanceledException)
        {
            // UDP discovery remains useful when the peer does not expose the HTTP registration API.
        }
    }

    private HttpClient CreatePeerClient(LocalSendPeer peer)
    {
        var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(4) };
        if (string.Equals(peer.Protocol, "https", StringComparison.OrdinalIgnoreCase))
        {
            byte[] expected = Convert.FromHexString(peer.Fingerprint);
            handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
            {
                if (certificate is null) return false;
                try
                {
                    byte[] actual = SHA256.HashData(certificate.GetRawCertData());
                    return CryptographicOperations.FixedTimeEquals(actual, expected);
                }
                catch (CryptographicException) { return false; }
            };
        }
        var client = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        return client;
    }

    private async Task TryCancelSessionAsync(HttpClient client, LocalSendPeer peer, string sessionId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            using var response = await client.PostAsync(BuildSessionUri(peer, "cancel", sessionId), content: null, timeout.Token).ConfigureAwait(false);
        }
        catch { }
    }

    private void UpsertPeer(LocalSendPeer peer)
    {
        IReadOnlyList<LocalSendPeer>? snapshot = null;
        lock (peerGate)
        {
            peers[peer.Id] = peer;
            if (peers.Count > 64)
            {
                string[] oldest = peers.Values.OrderBy(item => item.LastSeen).Take(peers.Count - 64).Select(item => item.Id).ToArray();
                foreach (string id in oldest) peers.Remove(id);
            }
            snapshot = peers.Values.OrderByDescending(item => item.LastSeen).ToArray();
        }
        PeersChanged?.Invoke(this, snapshot);
    }

    private void ExpirePeers()
    {
        IReadOnlyList<LocalSendPeer>? snapshot = null;
        lock (peerGate)
        {
            DateTimeOffset cutoff = DateTimeOffset.UtcNow - PeerLifetime;
            string[] stale = peers.Values.Where(peer => peer.LastSeen < cutoff).Select(peer => peer.Id).ToArray();
            if (stale.Length == 0) return;
            foreach (string id in stale) peers.Remove(id);
            snapshot = peers.Values.OrderByDescending(item => item.LastSeen).ToArray();
        }
        PeersChanged?.Invoke(this, snapshot);
    }

    private DeviceInfo ToDeviceInfo() => new()
    {
        Alias = options.Alias,
        Version = "2.0",
        DeviceModel = options.DeviceModel,
        DeviceType = options.DeviceType,
        Fingerprint = options.Fingerprint,
        Port = options.Port,
        Protocol = options.Protocol,
        Download = false
    };

    private static Uri Endpoint(LocalSendPeer peer, string action) =>
        new UriBuilder(peer.Protocol, peer.Address.ToString(), peer.Port, ApiRoot + action).Uri;

    private static Uri BuildSessionUri(LocalSendPeer peer, string action, string sessionId)
    {
        UriBuilder uri = new(Endpoint(peer, action)) { Query = "sessionId=" + Uri.EscapeDataString(sessionId) };
        return uri.Uri;
    }

    private static Uri BuildUploadUri(LocalSendPeer peer, string sessionId, string fileId, string token)
    {
        UriBuilder uri = new(Endpoint(peer, "upload"))
        {
            Query = "sessionId=" + Uri.EscapeDataString(sessionId) + "&fileId=" + Uri.EscapeDataString(fileId) + "&token=" + Uri.EscapeDataString(token)
        };
        return uri.Uri;
    }

    private static bool TryCreatePeer(DeviceInfo? info, IPAddress address, out LocalSendPeer? peer)
    {
        peer = null;
        if (info is null || string.IsNullOrWhiteSpace(info.Alias) || info.Alias.Length > 128 ||
            !string.Equals(info.Version?.Split('.')[0], "2", StringComparison.Ordinal) ||
            info.Port is < 1024 or > 65535 ||
            !(string.Equals(info.Protocol, "https", StringComparison.OrdinalIgnoreCase) || string.Equals(info.Protocol, "http", StringComparison.OrdinalIgnoreCase)) ||
            string.IsNullOrWhiteSpace(info.Fingerprint) || info.Fingerprint.Length > 256)
            return false;
        if (string.Equals(info.Protocol, "https", StringComparison.OrdinalIgnoreCase) &&
            (info.Fingerprint.Length != 64 || !info.Fingerprint.All(Uri.IsHexDigit)))
            return false;
        string alias = info.Alias!;
        string protocol = info.Protocol!.ToLowerInvariant();
        string fingerprint = info.Fingerprint!;
        peer = new LocalSendPeer(address, info.Port, alias, info.DeviceType ?? "desktop", protocol, fingerprint, DateTimeOffset.UtcNow, info.DeviceModel);
        return true;
    }

    private static void ValidatePeer(LocalSendPeer peer)
    {
        if (!IsPrivateAddress(NormalizeAddress(peer.Address)) || !IsOnConnectedPrivateSubnet(peer.Address) || peer.Address.AddressFamily != AddressFamily.InterNetwork ||
            peer.Port is < 1024 or > 65535 ||
            !(peer.Protocol is "http" or "https") || string.IsNullOrWhiteSpace(peer.Fingerprint) ||
            peer.Protocol == "https" && (peer.Fingerprint.Length != 64 || !peer.Fingerprint.All(Uri.IsHexDigit)))
            throw new ArgumentException("The selected peer is not a valid private LocalSend v2 device.", nameof(peer));
    }

    private static LocalSendSenderOptions ValidateOptions(LocalSendSenderOptions supplied)
    {
        ArgumentNullException.ThrowIfNull(supplied);
        if (supplied.BindAddress is null || supplied.BindAddress.AddressFamily != AddressFamily.InterNetwork ||
            !IsPrivateAddress(supplied.BindAddress) || !GetLocalPrivateAddresses().Contains(supplied.BindAddress) ||
            string.IsNullOrWhiteSpace(supplied.Alias) || supplied.Alias.Length > 128 || supplied.Port is < 1024 or > 65535 ||
            supplied.DiscoveryPort is < 1024 or > 65535 || !(supplied.Protocol is "http" or "https") ||
            string.IsNullOrWhiteSpace(supplied.Fingerprint) || supplied.Fingerprint.Length > 256 ||
            supplied.Protocol == "https" && (supplied.Fingerprint.Length != 64 || !supplied.Fingerprint.All(Uri.IsHexDigit)) ||
            supplied.MaximumFiles is < 1 or > 100 || supplied.MaximumFileBytes < 1 || supplied.MaximumTransferBytes < supplied.MaximumFileBytes)
            throw new ArgumentException("Invalid LocalSend sender options.", nameof(supplied));
        return supplied;
    }

    private static IEnumerable<IPAddress> GetLocalPrivateAddresses() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up && adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses)
        .Select(address => address.Address)
        .Where(address => address.AddressFamily == AddressFamily.InterNetwork && IsPrivateAddress(address))
        .Distinct();

    private static bool IsOnConnectedPrivateSubnet(IPAddress candidate)
    {
        if (!IsPrivateAddress(candidate)) return false;
        foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces().Where(item => item.OperationalStatus == OperationalStatus.Up))
        {
            foreach (UnicastIPAddressInformation unicast in adapter.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork || unicast.IPv4Mask is null ||
                    !IsPrivateAddress(unicast.Address)) continue;
                byte[] local = unicast.Address.GetAddressBytes();
                byte[] remote = candidate.GetAddressBytes();
                byte[] mask = unicast.IPv4Mask.GetAddressBytes();
                bool matches = true;
                for (int index = 0; index < 4; index++)
                    if ((local[index] & mask[index]) != (remote[index] & mask[index])) { matches = false; break; }
                if (matches) return true;
            }
        }
        return false;
    }

    private static bool IsPrivateAddress(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        byte[] bytes = address.GetAddressBytes();
        return bytes[0] == 10 || bytes[0] == 172 && bytes[1] is >= 16 and <= 31 || bytes[0] == 192 && bytes[1] == 168;
    }

    private static IPAddress NormalizeAddress(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    private static string GetContentType(string extension) => extension.ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".heic" => "image/heic",
        ".heif" => "image/heif",
        ".mp4" => "video/mp4",
        ".mov" => "video/quicktime",
        ".webm" => "video/webm",
        ".mp3" => "audio/mpeg",
        ".m4a" => "audio/mp4",
        ".wav" => "audio/wav",
        ".flac" => "audio/flac",
        ".pdf" => "application/pdf",
        ".txt" => "text/plain",
        _ => "application/octet-stream"
    };

    private sealed record PreparedFile(string Id, string Path, string Name, long Size, string ContentType, string Sha256, DateTime Modified);

    private sealed class ProgressFileContent(PreparedFile file, Action<long, long> report) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context, CancellationToken cancellationToken)
        {
            await using var input = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            byte[] buffer = new byte[128 * 1024];
            long copied = 0;
            int read;
            while ((read = await input.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
            {
                await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                copied += read;
                report(copied, file.Size);
            }
            if (copied != file.Size) throw new IOException("The selected file changed during transfer.");
        }

        protected override bool TryComputeLength(out long length) { length = file.Size; return true; }
    }

    internal sealed class DeviceInfo
    {
        [JsonPropertyName("alias")] public string? Alias { get; set; }
        [JsonPropertyName("version")] public string? Version { get; set; }
        [JsonPropertyName("deviceModel")] public string? DeviceModel { get; set; }
        [JsonPropertyName("deviceType")] public string? DeviceType { get; set; }
        [JsonPropertyName("fingerprint")] public string? Fingerprint { get; set; }
        [JsonPropertyName("port")] public int Port { get; set; }
        [JsonPropertyName("protocol")] public string? Protocol { get; set; }
        [JsonPropertyName("download")] public bool Download { get; set; }
        [JsonPropertyName("announce")] public bool Announce { get; set; }
    }

    private sealed class PrepareRequest
    {
        [JsonPropertyName("info")] public DeviceInfo? Info { get; set; }
        [JsonPropertyName("files")] public Dictionary<string, PrepareFileInfo>? Files { get; set; }
    }

    private sealed class PrepareFileInfo
    {
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("fileName")] public string? FileName { get; set; }
        [JsonPropertyName("size")] public long Size { get; set; }
        [JsonPropertyName("fileType")] public string? FileType { get; set; }
        [JsonPropertyName("sha256")] public string? Sha256 { get; set; }
        [JsonPropertyName("metadata")] public FileMetadata? Metadata { get; set; }
    }

    private sealed class FileMetadata
    {
        [JsonPropertyName("modified")] public string? Modified { get; set; }
    }

    private sealed class PrepareResponse
    {
        [JsonPropertyName("sessionId")] public string? SessionId { get; set; }
        [JsonPropertyName("files")] public Dictionary<string, string>? Files { get; set; }
    }
}
