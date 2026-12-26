using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OSTROVOK.Services;

internal sealed record LocalActivityAction(string Id, string Label);

internal sealed record LocalActivityEvent(
    string Source,
    string Id,
    string Title,
    string Status,
    string State,
    double? ProgressPercent,
    int? RemainingSeconds,
    IReadOnlyList<LocalActivityAction> Actions);

/// <summary>
/// Current-user-only local publisher for external OSTROVOK activities.
/// Constructing this service does not open a pipe. The host must explicitly call Start.
/// </summary>
internal sealed class LocalActivityServer : IAsyncDisposable
{
    internal const string PipeName = "OSTROVOK.Activity.v1";

    private const int MaxMessageBytes = 8192;
    private const int MaxConcurrentConnections = 8;
    private static readonly TimeSpan ConnectionTimeout = TimeSpan.FromSeconds(5);
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly JsonSerializerOptions ReplyJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    internal static string CreateBearerToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    private readonly Func<string, string, CancellationToken, ValueTask<bool>> authorize;
    private readonly Func<LocalActivityEvent, CancellationToken, ValueTask> publish;
    private readonly SemaphoreSlim connectionLimit = new(MaxConcurrentConnections, MaxConcurrentConnections);
    private readonly SemaphoreSlim publishOrder = new(1, 1);
    private readonly object taskGate = new();
    private readonly HashSet<Task> clients = new();
    private CancellationTokenSource? lifetime;
    private Task? acceptTask;

    internal LocalActivityServer(
        Func<string, string, CancellationToken, ValueTask<bool>> authorize,
        Func<LocalActivityEvent, CancellationToken, ValueTask> publish)
    {
        this.authorize = authorize ?? throw new ArgumentNullException(nameof(authorize));
        this.publish = publish ?? throw new ArgumentNullException(nameof(publish));
    }

    internal void Start()
    {
        lock (taskGate)
        {
            if (lifetime is not null)
                throw new InvalidOperationException("The local activity server has already been started.");

            lifetime = new CancellationTokenSource();
            acceptTask = AcceptConnectionsAsync(lifetime.Token);
        }
    }

    internal async ValueTask StopAsync()
    {
        Task? accept;
        CancellationTokenSource? stop;
        lock (taskGate)
        {
            stop = lifetime;
            accept = acceptTask;
            lifetime = null;
            acceptTask = null;
        }

        if (stop is null)
            return;

        stop.Cancel();
        if (accept is not null)
        {
            try { await accept.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }

        Task[] pending;
        lock (taskGate)
        {
            pending = new Task[clients.Count];
            clients.CopyTo(pending);
        }

        try { await Task.WhenAll(pending).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        stop.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        connectionLimit.Dispose();
        publishOrder.Dispose();
    }

    private async Task AcceptConnectionsAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.InOut,
                    MaxConcurrentConnections,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
                    inBufferSize: 0,
                    outBufferSize: 0);

                await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                if (!connectionLimit.Wait(0))
                {
                    await WriteReplyAsync(pipe, ActivityReply.Busy, cancellationToken).ConfigureAwait(false);
                    pipe.Dispose();
                    pipe = null;
                    continue;
                }

                NamedPipeServerStream acceptedPipe = pipe;
                pipe = null;
                Task clientTask = HandleClientDeferredAsync(acceptedPipe, cancellationToken);
                lock (taskGate)
                    clients.Add(clientTask);
                _ = clientTask.ContinueWith(
                    completed =>
                    {
                        lock (taskGate)
                            clients.Remove(completed);
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                pipe?.Dispose();
                break;
            }
            catch (IOException)
            {
                pipe?.Dispose();
                if (cancellationToken.IsCancellationRequested)
                    break;
                await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken).ConfigureAwait(false);
            }
            catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
            {
                pipe?.Dispose();
                break;
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken serverCancellation)
    {
        using (pipe)
        using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(serverCancellation))
        {
            timeout.CancelAfter(ConnectionTimeout);
            CancellationToken cancellationToken = timeout.Token;
            try
            {
                byte[] frame = await ReadFrameAsync(pipe, cancellationToken).ConfigureAwait(false);
                if (!TryParseRequest(frame, out PublishRequest? request))
                {
                    await WriteReplyAsync(pipe, ActivityReply.InvalidRequest, cancellationToken).ConfigureAwait(false);
                    return;
                }
                PublishRequest parsedRequest = request!;

                bool approved;
                try
                {
                    approved = await authorize(parsedRequest.Source, parsedRequest.Token, cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    approved = false;
                }

                if (!approved)
                {
                    await WriteReplyAsync(pipe, ActivityReply.Denied, cancellationToken).ConfigureAwait(false);
                    return;
                }

                LocalActivityEvent activity = new(
                    parsedRequest.Source,
                    parsedRequest.Id,
                    parsedRequest.Title,
                    parsedRequest.Status,
                    parsedRequest.State,
                    parsedRequest.ProgressPercent,
                    parsedRequest.RemainingSeconds,
                    parsedRequest.Actions);

                try
                {
                    await publishOrder.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try { await publish(activity, cancellationToken).ConfigureAwait(false); }
                    finally { publishOrder.Release(); }
                }
                catch
                {
                    await WriteReplyAsync(pipe, ActivityReply.PublishFailed, cancellationToken).ConfigureAwait(false);
                    return;
                }

                await WriteReplyAsync(pipe, ActivityReply.AcceptReply, cancellationToken).ConfigureAwait(false);
            }
            catch (FrameTooLargeException)
            {
                try { await WriteReplyAsync(pipe, ActivityReply.TooLarge, CancellationToken.None).ConfigureAwait(false); }
                catch { }
            }
            catch (DecoderFallbackException)
            {
                try { await WriteReplyAsync(pipe, ActivityReply.InvalidRequest, CancellationToken.None).ConfigureAwait(false); }
                catch { }
            }
            catch (OperationCanceledException)
            {
                if (!serverCancellation.IsCancellationRequested)
                {
                    try { await WriteReplyAsync(pipe, ActivityReply.Timeout, CancellationToken.None).ConfigureAwait(false); }
                    catch { }
                }
            }
            catch (IOException) { }
            finally
            {
                connectionLimit.Release();
            }
        }
    }

    private async Task HandleClientDeferredAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
    {
        await Task.Yield();
        await HandleClientAsync(pipe, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<byte[]> ReadFrameAsync(Stream stream, CancellationToken cancellationToken)
    {
        byte[] frame = new byte[MaxMessageBytes];
        int length = 0;
        byte[] oneByte = new byte[1];
        while (true)
        {
            int count = await stream.ReadAsync(oneByte.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
            if (count == 0)
                throw new IOException("Publisher closed before completing its request.");

            byte value = oneByte[0];
            if (value == (byte)'\n')
                break;
            if (value == (byte)'\r')
                continue;
            if (length == frame.Length)
                throw new FrameTooLargeException();
            frame[length++] = value;
        }

        if (length == 0)
            throw new DecoderFallbackException("Request is empty.");

        byte[] result = new byte[length];
        Buffer.BlockCopy(frame, 0, result, 0, length);
        return result;
    }

    private static bool TryParseRequest(byte[] frame, out PublishRequest? request)
    {
        request = null;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(StrictUtf8.GetString(frame), new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 8
            });
        }
        catch (JsonException) { return false; }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return false;

            Dictionary<string, JsonElement> properties = new(StringComparer.Ordinal);
            foreach (JsonProperty property in root.EnumerateObject())
            {
                if (!properties.TryAdd(property.Name, property.Value))
                    return false;
            }

            if (properties.Count is < 7 or > 10 ||
                !TryGetInt(properties, "version", out int version) || version != 1 ||
                !TryGetString(properties, "source", 48, out string? source) || !IsIdentifier(source, 48) ||
                !TryGetString(properties, "token", 256, out string? token) || string.IsNullOrWhiteSpace(token) ||
                !TryGetString(properties, "id", 64, out string? id) || !IsIdentifier(id, 64) ||
                !TryGetString(properties, "title", 120, out string? title) || string.IsNullOrWhiteSpace(title) ||
                !TryGetString(properties, "status", 120, out string? status) || string.IsNullOrWhiteSpace(status) ||
                !TryGetString(properties, "state", 16, out string? state) || !IsState(state))
                return false;

            double? progress = null;
            if (properties.TryGetValue("progressPercent", out JsonElement progressElement))
            {
                if (progressElement.ValueKind != JsonValueKind.Number ||
                    !progressElement.TryGetDouble(out double value) || double.IsNaN(value) || double.IsInfinity(value) ||
                    value < 0 || value > 100)
                    return false;
                progress = value;
            }

            int? remaining = null;
            if (properties.TryGetValue("remainingSeconds", out JsonElement remainingElement))
            {
                if (remainingElement.ValueKind != JsonValueKind.Number ||
                    !remainingElement.TryGetInt32(out int value) || value < 0 || value > 86400)
                    return false;
                remaining = value;
            }

            IReadOnlyList<LocalActivityAction> actions = Array.Empty<LocalActivityAction>();
            if (properties.TryGetValue("actions", out JsonElement actionsElement))
            {
                if (actionsElement.ValueKind != JsonValueKind.Array || actionsElement.GetArrayLength() > 4)
                    return false;

                List<LocalActivityAction> parsedActions = new();
                foreach (JsonElement actionElement in actionsElement.EnumerateArray())
                {
                    if (actionElement.ValueKind != JsonValueKind.Object)
                        return false;
                    Dictionary<string, JsonElement> actionProperties = new(StringComparer.Ordinal);
                    foreach (JsonProperty property in actionElement.EnumerateObject())
                    {
                        if (!actionProperties.TryAdd(property.Name, property.Value))
                            return false;
                    }
                    if (actionProperties.Count != 2 ||
                        !TryGetString(actionProperties, "id", 32, out string? actionId) || !IsIdentifier(actionId, 32) ||
                        !TryGetString(actionProperties, "label", 48, out string? label) || string.IsNullOrWhiteSpace(label))
                        return false;
                    parsedActions.Add(new LocalActivityAction(actionId!, label!));
                }
                actions = parsedActions.AsReadOnly();
            }

            foreach (string key in properties.Keys)
            {
                if (key is not ("version" or "source" or "token" or "id" or "title" or "status" or "state" or "progressPercent" or "remainingSeconds" or "actions"))
                    return false;
            }

            request = new PublishRequest(source!, token!, id!, title!, status!, state!, progress, remaining, actions);
            return true;
        }
    }

    private static bool TryGetString(Dictionary<string, JsonElement> properties, string name, int maximumLength, out string? value)
    {
        value = null;
        if (!properties.TryGetValue(name, out JsonElement element) || element.ValueKind != JsonValueKind.String)
            return false;
        value = element.GetString();
        return value is not null && value.Length is > 0 && value.Length <= maximumLength && !ContainsControlCharacters(value);
    }

    private static bool TryGetInt(Dictionary<string, JsonElement> properties, string name, out int value)
    {
        value = 0;
        return properties.TryGetValue(name, out JsonElement element) &&
            element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out value);
    }

    private static bool IsIdentifier(string? value, int maximumLength)
    {
        if (value is null || value.Length is < 1 || value.Length > maximumLength)
            return false;
        foreach (char character in value)
        {
            if (!(character is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '_' or '-'))
                return false;
        }
        return true;
    }

    private static bool IsState(string? state) =>
        string.Equals(state, "running", StringComparison.Ordinal) ||
        string.Equals(state, "completed", StringComparison.Ordinal) ||
        string.Equals(state, "failed", StringComparison.Ordinal) ||
        string.Equals(state, "cancelled", StringComparison.Ordinal);

    private static bool ContainsControlCharacters(string value)
    {
        foreach (char character in value)
        {
            if (char.IsControl(character))
                return true;
        }
        return false;
    }

    private static async Task WriteReplyAsync(Stream stream, ActivityReply reply, CancellationToken cancellationToken)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(reply, ReplyJson);
        await stream.WriteAsync(bytes.AsMemory(), cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(new byte[] { (byte)'\n' }.AsMemory(), cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private sealed record PublishRequest(
        string Source,
        string Token,
        string Id,
        string Title,
        string Status,
        string State,
        double? ProgressPercent,
        int? RemainingSeconds,
        IReadOnlyList<LocalActivityAction> Actions);

    private sealed record ActivityReply(bool Accepted, string? Error)
    {
        internal static ActivityReply AcceptReply => new(true, null);
        internal static ActivityReply InvalidRequest => new(false, "invalid_request");
        internal static ActivityReply Denied => new(false, "not_authorized");
        internal static ActivityReply Busy => new(false, "busy");
        internal static ActivityReply TooLarge => new(false, "message_too_large");
        internal static ActivityReply Timeout => new(false, "timeout");
        internal static ActivityReply PublishFailed => new(false, "publish_failed");
    }

    private sealed class FrameTooLargeException : Exception { }
}
