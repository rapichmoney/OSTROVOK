using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace OSTROVOK.Services;

internal sealed record IdentifiedSong(string Artist, string Title, string? Artwork = null)
{
    internal string Search(bool spotify) => (spotify ? "https://open.spotify.com/search/" :
        "https://music.yandex.ru/search?text=") + Uri.EscapeDataString(Artist + " " + Title);
}

internal sealed class MusicRecognition(LocalStore store)
{
    private const string HistoryFile = "recognized.json";
    private const string KeyFile = "audd.bin";
    private static readonly HttpClient client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 131072
    };

    internal bool Configured => File.Exists(Path.Combine(store.Root, KeyFile));

    internal bool SetKey(string key)
    {
        if (key.Length == 0)
        {
            try { File.Delete(Path.Combine(store.Root, KeyFile)); return true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
        try
        {
            var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser);
            return store.SaveText(KeyFile, Convert.ToBase64String(bytes));
        }
        catch (CryptographicException) { return false; }
    }

    internal string GetKey()
    {
        try
        {
            byte[] data = Convert.FromBase64String(store.LoadText(KeyFile));
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException) { return ""; }
    }

    internal IdentifiedSong[] History() => store.Load<IdentifiedSong[]>(HistoryFile, () => [])
        .Where(x => !string.IsNullOrWhiteSpace(x?.Title) && !string.IsNullOrWhiteSpace(x.Artist)).Take(20).ToArray();

    internal bool Remember(IdentifiedSong song) =>
        store.Save(HistoryFile, History().Prepend(song).DistinctBy(x => (x.Artist, x.Title)).Take(20).ToArray());

    internal bool Clear() => store.Save(HistoryFile, Array.Empty<IdentifiedSong>());

    internal static async Task<IdentifiedSong?> IdentifyAsync(string key, byte[] wav, CancellationToken token)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(key), "api_token");
        form.Add(new StringContent("apple_music"), "return");
        var clip = new ByteArrayContent(wav);
        clip.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(clip, "file", "sample.wav");
        using var response = await client.PostAsync("https://api.audd.io/", form, token);
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync(token));
    }

    internal static IdentifiedSong? Parse(string json)
    {
        using var data = JsonDocument.Parse(json);
        var root = data.RootElement;
        if (root.GetProperty("status").GetString() != "success")
            throw new InvalidDataException("Проверьте ключ и лимит запросов AudD.");
        var result = root.GetProperty("result");
        if (result.ValueKind == JsonValueKind.Null) return null;
        string? title = result.GetProperty("title").GetString()?.Trim();
        string? artist = result.GetProperty("artist").GetString()?.Trim();
        if (string.IsNullOrEmpty(title) || string.IsNullOrEmpty(artist) || title.Length > 512 || artist.Length > 512)
            throw new InvalidDataException("AudD вернул неполные данные о треке.");
        string? artwork = null;
        if (result.TryGetProperty("apple_music", out var apple) && apple.ValueKind == JsonValueKind.Object &&
            apple.TryGetProperty("artwork", out var image) && image.ValueKind == JsonValueKind.Object &&
            image.TryGetProperty("url", out var url) && url.ValueKind == JsonValueKind.String)
            artwork = ArtworkAddress(url.GetString())?.AbsoluteUri;
        return new(artist, title, artwork);
    }

    internal static Uri? ArtworkAddress(string? template)
    {
        if (string.IsNullOrEmpty(template) || template.Length > 2048) return null;
        string address = template.Replace("{w}", "96").Replace("{h}", "96");
        return Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
            uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
            uri.IdnHost.EndsWith(".mzstatic.com", StringComparison.OrdinalIgnoreCase) &&
            uri.AbsolutePath.StartsWith("/image/thumb/", StringComparison.Ordinal) ? uri : null;
    }

    internal static async Task<byte[]> FetchArtworkAsync(Uri address, CancellationToken token)
    {
        if (ArtworkAddress(address.AbsoluteUri) == null) throw new InvalidDataException();
        using var response = await client.GetAsync(address, token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentType?.MediaType is not ("image/jpeg" or "image/png"))
            throw new InvalidDataException();
        return await response.Content.ReadAsByteArrayAsync(token);
    }

    internal static byte[] Capture(CancellationToken token)
    {
        using var devices = new MMDeviceEnumerator();
        using var device = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        using var capture = new LoopbackAudio.OutputCapture(device);
        var format = capture.WaveFormat;
        int rate = format.SampleRate;
        if (rate is < 8000 or > 192000 || format.Channels is < 1 or > 32)
            throw new InvalidDataException("Выберите другое устройство вывода.");
        var samples = new short[rate * 8];
        int count = 0;
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new object();
        bool accepting = true;
        capture.DataAvailable += (_, e) =>
        {
            try
            {
                lock (gate)
                {
                    if (!accepting) return;
                    count += Downmix(format, e.Buffer.AsSpan(0, e.BytesRecorded), samples.AsSpan(count));
                }
                if (count == samples.Length) stopped.TrySetResult();
            }
            catch (Exception ex) { stopped.TrySetException(ex); }
        };
        capture.RecordingStopped += (_, e) =>
        {
            if (e.Exception != null) stopped.TrySetException(e.Exception);
            else stopped.TrySetResult();
        };
        token.ThrowIfCancellationRequested();
        capture.StartRecording();
        try { stopped.Task.WaitAsync(TimeSpan.FromSeconds(9), token).GetAwaiter().GetResult(); }
        catch (TimeoutException) { }
        finally
        {
            lock (gate) accepting = false;
            capture.StopRecording();
        }
        token.ThrowIfCancellationRequested();
        if (count < rate * 3 || !samples.Any(x => x is > 32 or < -32))
            throw new InvalidDataException("Звук не слышен. Проверьте устройство вывода.");
        using var buffer = new MemoryStream();
        using (var writer = new WaveFileWriter(new NAudio.Utils.IgnoreDisposeStream(buffer), new WaveFormat(rate, 16, 1)))
            writer.WriteSamples(samples, 0, count);
        return buffer.ToArray();
    }

    internal static int Downmix(WaveFormat format, ReadOnlySpan<byte> data, Span<short> output)
    {
        bool floating = format.Encoding == WaveFormatEncoding.IeeeFloat ||
            format is WaveFormatExtensible ext && ext.SubFormat == new Guid("00000003-0000-0010-8000-00AA00389B71");
        int bytes = format.BitsPerSample / 8;
        if (bytes is < 2 or > 4 || (floating && bytes != 4) || format.BlockAlign != format.Channels * bytes)
            throw new InvalidDataException("Устройство вывода использует неподдерживаемый формат.");
        int frames = Math.Min(output.Length, data.Length / format.BlockAlign);
        for (int i = 0; i < frames; i++)
        {
            double sum = 0;
            for (int c = 0; c < format.Channels; c++)
            {
                var s = data.Slice(i * format.BlockAlign + c * bytes, bytes);
                sum += floating ? BitConverter.ToSingle(s) * 32768.0 :
                    bytes == 4 ? BitConverter.ToInt32(s) >> 16 : BitConverter.ToInt16(s[^2..]);
            }
            output[i] = (short)Math.Clamp(sum / format.Channels, short.MinValue, short.MaxValue);
        }
        return frames;
    }
}
