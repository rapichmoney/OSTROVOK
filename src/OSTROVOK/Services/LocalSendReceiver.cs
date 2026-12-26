using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;

namespace OSTROVOK.Services;

internal sealed record LocalSendReceiveFile(string Id, string FileName, long Size, string FileType, string? Sha256);

internal sealed record LocalSendIncomingTransfer(
    string SessionId,
    IPAddress RemoteAddress,
    string SenderAlias,
    string? SenderDeviceType,
    IReadOnlyList<LocalSendReceiveFile> Files,
    long TotalBytes);

internal sealed record LocalSendReceiveProgress(
    string SessionId,
    string FileName,
    int FileIndex,
    int FileCount,
    long BytesReceived,
    long FileBytes,
    long TotalReceivedBytes,
    long TotalBytes,
    string Status = "Receiving",
    bool IsTerminal = false,
    string? SavedPath = null,
    IReadOnlyList<string>? SavedPaths = null,
    string? Error = null);

internal sealed record LocalSendReceiveOptions(
    IPAddress BindAddress,
    string DestinationFolder,
    Func<LocalSendIncomingTransfer, CancellationToken, ValueTask<bool>> ConfirmAsync,
    Func<LocalSendReceiveProgress, ValueTask>? ProgressAsync = null,
    int Port = 53317,
    int MaximumFiles = 100,
    long MaximumFileBytes = 2L * 1024 * 1024 * 1024,
    long MaximumTransferBytes = 4L * 1024 * 1024 * 1024,
    TimeSpan? SessionLifetime = null,
    Action<IPAddress,LocalSendSender.DeviceInfo>? OnRegistration = null);

/// <summary>
/// Explicitly started, single-interface LocalSend v2 HTTPS upload receiver.
/// It does not create firewall rules, open files, or start itself from application construction.
/// </summary>
internal static class LocalSendReceiver
{
    private const int MaximumManifestBytes = 256 * 1024;
    private const int MaximumHeaderBytes = 16 * 1024;
    private const int MaximumNameLength = 240;
    private const int MaximumIdLength = 128;
    private static readonly TimeSpan DefaultSessionLifetime = TimeSpan.FromMinutes(15);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        MaxDepth = 8
    };

    internal static async Task<LocalSendReceiverHandle> StartAsync(
        LocalSendReceiveOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ValidateOptions(options);

        string destination = Path.GetFullPath(options.DestinationFolder);
        if (!Directory.Exists(destination))
            throw new DirectoryNotFoundException("The selected LocalSend destination folder does not exist.");
        if ((File.GetAttributes(destination) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The selected LocalSend destination folder cannot be a reparse point.");

        X509Certificate2 certificate = CreateCertificate(options.BindAddress);
        string fingerprint = Convert.ToHexString(SHA256.HashData(certificate.RawData)).ToLowerInvariant();
        var state = new ReceiverState(options, destination);
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(),
            ApplicationName = typeof(LocalSendReceiver).Assembly.FullName
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server =>
        {
            server.AddServerHeader = false;
            server.Limits.MaxRequestHeadersTotalSize = MaximumHeaderBytes;
            server.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(8);
            server.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(20);
            server.Limits.MaxRequestBodySize = options.MaximumTransferBytes;
            server.Limits.MinRequestBodyDataRate = new MinDataRate(512, TimeSpan.FromSeconds(15));
            server.Listen(options.BindAddress, options.Port, listen => listen.UseHttps(certificate));
        });

        WebApplication app = builder.Build();
        state.SetLifetime(app.Lifetime.ApplicationStopping);
        app.MapPost("/api/localsend/v2/prepare-upload", context => PrepareUploadAsync(context, state));
        app.MapPost("/api/localsend/v2/upload", context => UploadAsync(context, state));
        app.MapPost("/api/localsend/v2/cancel", context => CancelAsync(context, state));
        app.MapPost("/api/localsend/v2/register", context => RegisterAsync(context, fingerprint, options));
        app.MapGet("/api/localsend/v2/info", context => InfoAsync(context, fingerprint));

        try
        {
            await app.StartAsync(cancellationToken).ConfigureAwait(false);
            return new LocalSendReceiverHandle(app, state.Stop, certificate, options.BindAddress, options.Port, fingerprint);
        }
        catch
        {
            await app.DisposeAsync().ConfigureAwait(false);
            certificate.Dispose();
            throw;
        }
    }

    private static void ValidateOptions(LocalSendReceiveOptions options)
    {
        if (options.BindAddress.AddressFamily != AddressFamily.InterNetwork || !IsPrivateLanAddress(options.BindAddress))
            throw new ArgumentException("LocalSend must bind to an explicitly selected private LAN IPv4 address.", nameof(options));
        if (options.Port is < 1024 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(options), "The LocalSend TCP port must be between 1024 and 65535.");
        if (options.MaximumFiles is < 1 or > 100)
            throw new ArgumentOutOfRangeException(nameof(options), "The file limit must be between 1 and 100.");
        if (options.MaximumFileBytes is < 1 or > 8L * 1024 * 1024 * 1024)
            throw new ArgumentOutOfRangeException(nameof(options), "The per-file limit must be between 1 byte and 8 GiB.");
        if (options.MaximumTransferBytes < options.MaximumFileBytes || options.MaximumTransferBytes > 16L * 1024 * 1024 * 1024)
            throw new ArgumentOutOfRangeException(nameof(options), "The transfer limit must be at least the per-file limit and no more than 16 GiB.");
        if (string.IsNullOrWhiteSpace(options.DestinationFolder))
            throw new ArgumentException("A destination folder is required.", nameof(options));
        ArgumentNullException.ThrowIfNull(options.ConfirmAsync);
        TimeSpan lifetime = options.SessionLifetime ?? DefaultSessionLifetime;
        if (lifetime < TimeSpan.FromMinutes(1) || lifetime > TimeSpan.FromHours(1))
            throw new ArgumentOutOfRangeException(nameof(options), "A LocalSend session must expire between one minute and one hour.");
    }

    private static async Task PrepareUploadAsync(HttpContext context, ReceiverState state)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!IsPrivateLanAddress(NormalizeAddress(context.Connection.RemoteIpAddress)))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        if (!state.TryEnterPrepare())
        {
            context.Response.StatusCode = StatusCodes.Status409Conflict;
            return;
        }

        try
        {
            if (!IsJsonRequest(context.Request) || context.Request.ContentLength is > MaximumManifestBytes)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            PrepareRequest? request;
            try
            {
                request = await ReadManifestAsync(context.Request, context.RequestAborted).ConfigureAwait(false);
            }
            catch (JsonException)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            if (!TryValidateManifest(request, state.Options, out string? alias, out string? deviceType,
                    out List<LocalSendReceiveFile>? files, out long totalBytes))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            if (files!.Count == 0)
            {
                context.Response.StatusCode = StatusCodes.Status204NoContent;
                return;
            }

            var session = new ReceiveSession(
                Convert.ToHexString(RandomNumberGenerator.GetBytes(24)),
                NormalizeAddress(context.Connection.RemoteIpAddress),
                files,
                totalBytes,
                DateTimeOffset.UtcNow + (state.Options.SessionLifetime ?? DefaultSessionLifetime));
            var incoming = new LocalSendIncomingTransfer(session.Id, session.RemoteAddress, alias!, deviceType, files, totalBytes);
            bool accepted;
            using var confirmTimeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, state.LifetimeToken);
            confirmTimeout.CancelAfter(TimeSpan.FromMinutes(2));
            try
            {
                accepted = await state.Options.ConfirmAsync(incoming, confirmTimeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            catch
            {
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                return;
            }

            if (!accepted)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            if (!state.TryStoreSession(session))
            {
                context.Response.StatusCode = StatusCodes.Status409Conflict;
                return;
            }

            var response = new PrepareResponse
            {
                SessionId = session.Id,
                Files = session.Files.ToDictionary(file => file.Id, file => session.Tokens[file.Id], StringComparer.Ordinal)
            };
            context.Response.StatusCode = StatusCodes.Status200OK;
            await context.Response.WriteAsJsonAsync(response, JsonOptions, context.RequestAborted).ConfigureAwait(false);
        }
        finally
        {
            state.ExitPrepare();
        }
    }

    private static async Task UploadAsync(HttpContext context, ReceiverState state)
    {
        context.Response.Headers.CacheControl = "no-store";
        string? sessionId = Query(context, "sessionId", 64);
        string? fileId = Query(context, "fileId", MaximumIdLength);
        string? token = Query(context, "token", 64);
        if (sessionId is null || fileId is null || token is null)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        if (!state.TryGetAuthorizedFile(sessionId, fileId, token, NormalizeAddress(context.Connection.RemoteIpAddress), out ReceiveSession? session, out ReceiveFile? file))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        if (!session!.TryBeginFile(fileId))
        {
            context.Response.StatusCode = StatusCodes.Status409Conflict;
            return;
        }

        var requestLimit = context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
        if (requestLimit is { IsReadOnly: false })
            requestLimit.MaxRequestBodySize = file!.Metadata.Size;
        if (context.Request.ContentLength is not long contentLength || contentLength != file!.Metadata.Size)
        {
            session.EndFile(fileId, success: false);
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using var requestStop = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, session.Cancellation.Token, state.LifetimeToken);
        string tempPath = Path.Combine(state.DestinationFolder, $".ostrovok-localsend-{Guid.NewGuid():N}.partial");
        bool moved = false;
        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long received = 0;
            await using (var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                byte[] buffer = new byte[64 * 1024];
                while (received < file.Metadata.Size)
                {
                    int wanted = (int)Math.Min(buffer.Length, file.Metadata.Size - received);
                    int read = await context.Request.Body.ReadAsync(buffer.AsMemory(0, wanted), requestStop.Token).ConfigureAwait(false);
                    if (read == 0)
                        throw new InvalidDataException("The upload ended before the declared file size.");
                    await output.WriteAsync(buffer.AsMemory(0, read), requestStop.Token).ConfigureAwait(false);
                    sha.AppendData(buffer, 0, read);
                    received += read;
                    long totalReceived = session.AddReceived(read);
                    await ReportProgressAsync(state.Options.ProgressAsync,
                        new LocalSendReceiveProgress(session.Id, file.Metadata.FileName, file.Index, session.Files.Count,
                            received, file.Metadata.Size, totalReceived, session.TotalBytes)).ConfigureAwait(false);
                }

                await output.FlushAsync(requestStop.Token).ConfigureAwait(false);
            }

            if (file.Metadata.Sha256 is string expected)
            {
                string actual = Convert.ToHexString(sha.GetHashAndReset());
                if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(actual), Encoding.ASCII.GetBytes(expected)))
                {
                    session.EndFile(fileId, success: false);
                    context.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
                    return;
                }
            }

            string savedPath = MoveToUniqueDestination(tempPath, state.DestinationFolder, file.Metadata.FileName);
            moved = true;
            session.EndFile(fileId, success: true);
            session.AddSavedPath(fileId, savedPath);
            await ReportProgressAsync(state.Options.ProgressAsync,
                new LocalSendReceiveProgress(session.Id, file.Metadata.FileName, file.Index, session.Files.Count,
                    file.Metadata.Size, file.Metadata.Size, session.BytesReceived, session.TotalBytes,
                    Status: "FileSaved", SavedPath: savedPath)).ConfigureAwait(false);
            if (session.IsComplete && session.TryMarkTerminal())
            {
                state.RemoveSession(session.Id, session);
                await ReportProgressAsync(state.Options.ProgressAsync,
                    new LocalSendReceiveProgress(session.Id, file.Metadata.FileName, file.Index, session.Files.Count,
                        file.Metadata.Size, file.Metadata.Size, session.BytesReceived, session.TotalBytes,
                        Status: "Completed", IsTerminal: true, SavedPaths: session.SavedPaths)).ConfigureAwait(false);
            }
            context.Response.StatusCode = StatusCodes.Status200OK;
        }
        catch (OperationCanceledException)
        {
            session.EndFile(fileId, success: false);
            if (session.Cancellation.IsCancellationRequested || state.LifetimeToken.IsCancellationRequested)
                await ReportTerminalAsync(state, session, "Cancelled", "Transfer was cancelled.").ConfigureAwait(false);
            if (!context.Response.HasStarted)
                context.Response.StatusCode = StatusCodes.Status408RequestTimeout;
        }
        catch (InvalidDataException)
        {
            session.EndFile(fileId, success: false);
            if (!context.Response.HasStarted)
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
        }
        catch (IOException)
        {
            session.EndFile(fileId, success: false);
            if (!context.Response.HasStarted)
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        }
        catch (UnauthorizedAccessException)
        {
            session.EndFile(fileId, success: false);
            if (!context.Response.HasStarted)
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        }
        finally
        {
            if (!moved)
            {
                session.EndFile(fileId, success: false);
                try { File.Delete(tempPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static async Task CancelAsync(HttpContext context, ReceiverState state)
    {
        context.Response.Headers.CacheControl = "no-store";
        string? sessionId = Query(context, "sessionId", 64);
        if (sessionId is null)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        ReceiveSession? session = state.FindSession(sessionId);
        if (session is not null && session.RemoteAddress.Equals(NormalizeAddress(context.Connection.RemoteIpAddress)))
        {
            await ReportTerminalAsync(state, session, "Cancelled", "Sender cancelled the transfer.").ConfigureAwait(false);
            state.RemoveSession(session.Id, session);
        }
        context.Response.StatusCode = StatusCodes.Status200OK;
    }

    private static async Task RegisterAsync(HttpContext context, string fingerprint, LocalSendReceiveOptions options)
    {
        IPAddress remote = NormalizeAddress(context.Connection.RemoteIpAddress);
        if (!IsPrivateLanAddress(remote)) { context.Response.StatusCode = 403; return; }
        if (context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is {} limit)
            limit.MaxRequestBodySize = 16384;
        try
        {
            var info = await JsonSerializer.DeserializeAsync<LocalSendSender.DeviceInfo>(
                context.Request.Body, JsonOptions, context.RequestAborted);
            if (info != null) options.OnRegistration?.Invoke(remote, info);
        }
        catch (JsonException) { context.Response.StatusCode = 400; return; }
        await InfoAsync(context, fingerprint).ConfigureAwait(false);
    }

    private static async Task InfoAsync(HttpContext context, string fingerprint)
    {
        context.Response.Headers.CacheControl = "no-store";
        var response = new DeviceInfo
        {
            Alias = "OSTROVOK",
            Version = "2.0",
            DeviceModel = "Windows",
            DeviceType = "desktop",
            Fingerprint = fingerprint,
            Protocol = "https",
            Port = context.Connection.LocalPort,
            Download = false
        };
        await context.Response.WriteAsJsonAsync(response, JsonOptions, context.RequestAborted).ConfigureAwait(false);
    }

    private static async Task<PrepareRequest?> ReadManifestAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream();
        byte[] buffer = new byte[16 * 1024];
        int read;
        while ((read = await request.Body.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) != 0)
        {
            if (stream.Length + read > MaximumManifestBytes)
                return null;
            stream.Write(buffer, 0, read);
        }
        byte[] manifest = stream.ToArray();
        using JsonDocument document = JsonDocument.Parse(manifest, new JsonDocumentOptions { MaxDepth = 8 });
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("files", out JsonElement files) || files.ValueKind != JsonValueKind.Object)
            return null;
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in files.EnumerateObject())
        {
            if (!seenIds.Add(property.Name) || seenIds.Count > 100)
                return null;
        }
        return JsonSerializer.Deserialize<PrepareRequest>(manifest, JsonOptions);
    }

    private static bool TryValidateManifest(
        PrepareRequest? request,
        LocalSendReceiveOptions options,
        out string? alias,
        out string? deviceType,
        out List<LocalSendReceiveFile>? files,
        out long totalBytes)
    {
        alias = null;
        deviceType = null;
        files = null;
        totalBytes = 0;
        if (request?.Info is null || request.Files is null || request.Files.Count > options.MaximumFiles)
            return false;
        if (string.IsNullOrWhiteSpace(request.Info.Alias) || request.Info.Alias.Length > 128 || request.Info.Alias.Any(char.IsControl) ||
            !string.Equals(request.Info.Version?.Split('.')[0], "2", StringComparison.Ordinal))
            return false;

        var validated = new List<LocalSendReceiveFile>(request.Files.Count);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, PrepareFile?> pair in request.Files)
        {
            PrepareFile? value = pair.Value;
            if (value is null || !IsValidId(pair.Key) || !string.Equals(pair.Key, value.Id, StringComparison.Ordinal) ||
                !ids.Add(pair.Key) || value.Size < 0 || value.Size > options.MaximumFileBytes ||
                !TryNormalizeFileName(value.FileName, out string? name) ||
                !TryNormalizeSha256(value.Sha256, out string? hash) ||
                (value.FileType?.Length ?? 0) > 256)
                return false;
            if (totalBytes > options.MaximumTransferBytes - value.Size)
                return false;
            totalBytes += value.Size;
            validated.Add(new LocalSendReceiveFile(pair.Key, name!, value.Size, value.FileType ?? "application/octet-stream", hash));
        }

        alias = request.Info.Alias;
        deviceType = request.Info.DeviceType;
        files = validated;
        return true;
    }

    private static bool TryNormalizeFileName(string? supplied, out string? safeName)
    {
        safeName = null;
        if (string.IsNullOrWhiteSpace(supplied) || supplied.Length > MaximumNameLength || supplied is "." or "..")
            return false;
        string normalized;
        try { normalized = supplied.Normalize(NormalizationForm.FormC); }
        catch (ArgumentException) { return false; }
        if (normalized.Length > MaximumNameLength || normalized.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            normalized.Contains('/') || normalized.Contains('\\') || normalized.Contains(':') ||
            normalized.Any(char.IsControl) || normalized.EndsWith(' ') || normalized.EndsWith('.'))
            return false;
        string stem = normalized.Split('.')[0].TrimEnd(' ', '.');
        if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
            IsNumberedDeviceName(stem, "COM") || IsNumberedDeviceName(stem, "LPT"))
            return false;
        safeName = normalized;
        return true;
    }

    private static bool IsNumberedDeviceName(string name, string prefix) =>
        name.Length == prefix.Length + 1 && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && name[^1] is >= '1' and <= '9';

    private static bool TryNormalizeSha256(string? supplied, out string? normalized)
    {
        normalized = null;
        if (supplied is null) return true;
        if (supplied.Length != 64 || !supplied.All(Uri.IsHexDigit)) return false;
        normalized = supplied.ToUpperInvariant();
        return true;
    }

    private static bool IsValidId(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= MaximumIdLength &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.');

    private static bool IsJsonRequest(HttpRequest request) =>
        request.ContentType is not null && request.ContentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase);

    private static string? Query(HttpContext context, string name, int maximumLength)
    {
        if (!context.Request.Query.TryGetValue(name, out Microsoft.Extensions.Primitives.StringValues values) || values.Count != 1)
            return null;
        string? value = values[0];
        return string.IsNullOrEmpty(value) || value.Length > maximumLength ? null : value;
    }

    private static string MoveToUniqueDestination(string sourcePath, string folder, string fileName)
    {
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string extension = Path.GetExtension(fileName);
        for (int suffix = 0; suffix < 10_000; suffix++)
        {
            string candidateName = suffix == 0 ? fileName : $"{stem} ({suffix}){extension}";
            string candidatePath = Path.GetFullPath(Path.Combine(folder, candidateName));
            if (!string.Equals(Path.GetDirectoryName(candidatePath), folder, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The destination file path escaped the selected folder.");
            try
            {
                File.Move(sourcePath, candidatePath, overwrite: false);
                return candidatePath;
            }
            catch (IOException) when (File.Exists(candidatePath) || Directory.Exists(candidatePath))
            {
            }
        }
        throw new IOException("A unique destination name could not be reserved.");
    }

    private static async ValueTask ReportProgressAsync(Func<LocalSendReceiveProgress, ValueTask>? callback, LocalSendReceiveProgress progress)
    {
        if (callback is null) return;
        try { await callback(progress).ConfigureAwait(false); }
        catch { }
    }

    private static async ValueTask ReportTerminalAsync(ReceiverState state, ReceiveSession session, string status, string? error)
    {
        if (!session.TryMarkTerminal()) return;
        await ReportProgressAsync(state.Options.ProgressAsync,
            new LocalSendReceiveProgress(session.Id, string.Empty, -1, session.Files.Count,
                session.BytesReceived, 0, session.BytesReceived, session.TotalBytes,
                Status: status, IsTerminal: true, SavedPaths: session.SavedPaths, Error: error)).ConfigureAwait(false);
    }

    private static X509Certificate2 CreateCertificate(IPAddress address)
    {
        using RSA rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=OSTROVOK LocalSend", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(address);
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        // Schannel needs a named key container for the server handshake.
        // Import a temporary user key and let the certificate handle release it on disposal.
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(1));
        byte[] pfx = generated.Export(X509ContentType.Pfx);
        try { return X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet); }
        finally { CryptographicOperations.ZeroMemory(pfx); }
    }

    private static bool IsPrivateLanAddress(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        byte[] bytes = address.GetAddressBytes();
        return bytes[0] == 10 || bytes[0] == 172 && bytes[1] is >= 16 and <= 31 || bytes[0] == 192 && bytes[1] == 168;
    }

    private static IPAddress NormalizeAddress(IPAddress? address)
    {
        if (address is null) return IPAddress.None;
        return address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
    }

    private sealed class PrepareRequest
    {
        [JsonPropertyName("info")] public SenderInfo? Info { get; set; }
        [JsonPropertyName("files")] public Dictionary<string, PrepareFile?>? Files { get; set; }
    }

    private sealed class SenderInfo
    {
        [JsonPropertyName("alias")] public string? Alias { get; set; }
        [JsonPropertyName("version")] public string? Version { get; set; }
        [JsonPropertyName("deviceType")] public string? DeviceType { get; set; }
    }

    private sealed class PrepareFile
    {
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("fileName")] public string? FileName { get; set; }
        [JsonPropertyName("size")] public long Size { get; set; }
        [JsonPropertyName("fileType")] public string? FileType { get; set; }
        [JsonPropertyName("sha256")] public string? Sha256 { get; set; }
    }

    private sealed class PrepareResponse
    {
        [JsonPropertyName("sessionId")] public required string SessionId { get; init; }
        [JsonPropertyName("files")] public required Dictionary<string, string> Files { get; init; }
    }

    private sealed class DeviceInfo
    {
        [JsonPropertyName("alias")] public required string Alias { get; init; }
        [JsonPropertyName("version")] public required string Version { get; init; }
        [JsonPropertyName("deviceModel")] public required string DeviceModel { get; init; }
        [JsonPropertyName("deviceType")] public required string DeviceType { get; init; }
        [JsonPropertyName("fingerprint")] public required string Fingerprint { get; init; }
        [JsonPropertyName("protocol")] public required string Protocol { get; init; }
        [JsonPropertyName("port")] public required int Port { get; init; }
        [JsonPropertyName("download")] public required bool Download { get; init; }
    }

    private sealed class ReceiveFile(LocalSendReceiveFile metadata, int index)
    {
        internal LocalSendReceiveFile Metadata { get; } = metadata;
        internal int Index { get; } = index;
        internal string Token { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        internal int State;
    }

    private sealed class ReceiveSession
    {
        private readonly ConcurrentDictionary<string, ReceiveFile> files;
        private readonly long totalBytes;
        private long bytesReceived;
        private int completedFiles;
        private int terminalReported;
        private readonly ConcurrentDictionary<string, string> savedPaths = new(StringComparer.Ordinal);

        internal ReceiveSession(string id, IPAddress remoteAddress, IReadOnlyList<LocalSendReceiveFile> entries, long totalBytes, DateTimeOffset expiresAt)
        {
            Id = id;
            RemoteAddress = remoteAddress;
            ExpiresAt = expiresAt;
            this.totalBytes = totalBytes;
            files = new ConcurrentDictionary<string, ReceiveFile>(entries.Select((entry, index) => new KeyValuePair<string, ReceiveFile>(entry.Id, new ReceiveFile(entry, index))), StringComparer.Ordinal);
        }

        internal string Id { get; }
        internal IPAddress RemoteAddress { get; }
        internal DateTimeOffset ExpiresAt { get; }
        internal long TotalBytes => totalBytes;
        internal long BytesReceived => Interlocked.Read(ref bytesReceived);
        internal CancellationTokenSource Cancellation { get; } = new();
        internal IReadOnlyList<string> SavedPaths => savedPaths.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Value).ToArray();
        internal IReadOnlyList<LocalSendReceiveFile> Files => files.Values.OrderBy(file => file.Index).Select(file => file.Metadata).ToArray();
        internal IReadOnlyDictionary<string, string> Tokens => files.ToDictionary(pair => pair.Key, pair => pair.Value.Token, StringComparer.Ordinal);
        internal bool IsComplete => Volatile.Read(ref completedFiles) == files.Count;
        internal long AddReceived(int count) => Interlocked.Add(ref bytesReceived, count);

        internal bool HasToken(string fileId, string token, out ReceiveFile? file)
        {
            file = null;
            if (!files.TryGetValue(fileId, out ReceiveFile? found)) return false;
            byte[] expected = Encoding.ASCII.GetBytes(found.Token);
            byte[] supplied = Encoding.ASCII.GetBytes(token);
            if (expected.Length != supplied.Length || !CryptographicOperations.FixedTimeEquals(expected, supplied)) return false;
            file = found;
            return true;
        }

        internal bool TryBeginFile(string fileId) => files.TryGetValue(fileId, out ReceiveFile? file) && Interlocked.CompareExchange(ref file.State, 1, 0) == 0;

        internal void EndFile(string fileId, bool success)
        {
            if (!files.TryGetValue(fileId, out ReceiveFile? file)) return;
            int previous = Interlocked.Exchange(ref file.State, success ? 2 : 0);
            if (success && previous != 2) Interlocked.Increment(ref completedFiles);
        }

        internal void AddSavedPath(string fileId, string path) => savedPaths.TryAdd(fileId, path);
        internal string? GetSavedPath(string fileId) => savedPaths.TryGetValue(fileId, out string? path) ? path : null;
        internal bool TryMarkTerminal() => Interlocked.Exchange(ref terminalReported, 1) == 0;

        internal void Cancel() => Cancellation.Cancel();
    }

    private sealed class ReceiverState(LocalSendReceiveOptions options, string destinationFolder)
    {
        private readonly SemaphoreSlim prepareGate = new(1, 1);
        private readonly object sessionGate = new();
        private ReceiveSession? activeSession;
        private int prepareEntered;
        private CancellationToken lifetimeToken;

        internal LocalSendReceiveOptions Options { get; } = options;
        internal string DestinationFolder { get; } = destinationFolder;
        internal CancellationToken LifetimeToken => lifetimeToken;

        internal void SetLifetime(CancellationToken token) => lifetimeToken = token;

        internal bool TryEnterPrepare() => Interlocked.CompareExchange(ref prepareEntered, 1, 0) == 0 && prepareGate.Wait(0);
        internal void ExitPrepare()
        {
            if (Interlocked.Exchange(ref prepareEntered, 0) != 0) prepareGate.Release();
        }

        internal bool TryStoreSession(ReceiveSession session)
        {
            lock (sessionGate)
            {
                if (activeSession is not null && activeSession.ExpiresAt > DateTimeOffset.UtcNow) return false;
                activeSession?.Cancel();
                activeSession = session;
                _ = ExpireSessionAsync(session);
                return true;
            }
        }

        private async Task ExpireSessionAsync(ReceiveSession session)
        {
            TimeSpan delay = session.ExpiresAt - DateTimeOffset.UtcNow;
            if (delay < TimeSpan.Zero) delay = TimeSpan.Zero;
            try { await Task.Delay(delay, lifetimeToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            if (RemoveSession(session.Id, session))
                await LocalSendReceiver.ReportTerminalAsync(this, session, "Expired", "Transfer session expired.").ConfigureAwait(false);
        }

        internal ReceiveSession? FindSession(string id)
        {
            lock (sessionGate)
                return activeSession is { } session && session.Id == id && session.ExpiresAt > DateTimeOffset.UtcNow ? session : null;
        }

        internal bool TryGetAuthorizedFile(string sessionId, string fileId, string token, IPAddress remoteAddress, out ReceiveSession? session, out ReceiveFile? file)
        {
            session = FindSession(sessionId);
            file = null;
            return session is not null && session.RemoteAddress.Equals(remoteAddress) && session.HasToken(fileId, token, out file);
        }

        internal bool RemoveSession(string id, ReceiveSession expected)
        {
            lock (sessionGate)
            {
                if (!ReferenceEquals(activeSession, expected) || activeSession.Id != id) return false;
                activeSession = null;
                expected.Cancel();
                return true;
            }
        }

        internal void Stop()
        {
            ReceiveSession? session;
            lock (sessionGate)
            {
                session = activeSession;
                session?.Cancel();
                activeSession = null;
            }
            if (session is not null)
                _ = LocalSendReceiver.ReportTerminalAsync(this, session, "Cancelled", "OSTROVOK stopped receiving.");
        }
    }
}

internal sealed class LocalSendReceiverHandle : IAsyncDisposable
{
    private readonly WebApplication application;
    private readonly Action stopState;
    private readonly X509Certificate2 certificate;
    private int stopped;

    internal LocalSendReceiverHandle(WebApplication application, Action stopState, X509Certificate2 certificate, IPAddress address, int port, string fingerprint)
    {
        this.application = application;
        this.stopState = stopState;
        this.certificate = certificate;
        BoundAddress = address;
        Port = port;
        CertificateFingerprintSha256 = fingerprint;
    }

    internal IPAddress BoundAddress { get; }
    internal int Port { get; }
    internal string CertificateFingerprintSha256 { get; }

    internal async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref stopped, 1) != 0) return;
        stopState();
        await application.StopAsync(cancellationToken).ConfigureAwait(false);
        await application.DisposeAsync().ConfigureAwait(false);
        certificate.Dispose();
    }

    public ValueTask DisposeAsync() => new(StopAsync());
}
