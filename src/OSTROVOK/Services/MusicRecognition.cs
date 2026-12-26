using System.Net.Http;
using System.Diagnostics;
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

internal sealed class MusicRecognition
{
    private readonly List<IdentifiedSong> recent = [];
    private static readonly HttpClient client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 131072
    };

    internal IdentifiedSong[] History() => recent.ToArray();

    internal void Remember(IdentifiedSong song)
    {
        recent.RemoveAll(x => x.Artist == song.Artist && x.Title == song.Title);
        recent.Insert(0, song);
        if (recent.Count > 20) recent.RemoveAt(recent.Count - 1);
    }

    internal void Clear() => recent.Clear();

    internal static async Task<IdentifiedSong?> IdentifyAsync(byte[] wav, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string helper = Path.Combine(AppContext.BaseDirectory, "recognition", "OSTROVOK.MusicMatch.exe");
        if (!File.Exists(helper))
            throw new InvalidDataException("Компонент распознавания отсутствует. Переустановите OSTROVOK.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var info = new ProcessStartInfo(helper)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Не удалось запустить распознавание.");
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.StandardInput.BaseStream.WriteAsync(wav, timeout.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            await errors;
            if (process.ExitCode != 0)
                throw new InvalidDataException("Сервис распознавания недоступен. Попробуйте позже.");
            return Parse(await output);
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                await process.WaitForExitAsync();
            }
        }
    }

    internal static IdentifiedSong? Parse(string json)
    {
        using var data = JsonDocument.Parse(json);
        var result = data.RootElement;
        if (result.ValueKind == JsonValueKind.Null) return null;
        if (result.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Не удалось прочитать результат распознавания.");

        string? Read(string name) => result.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim() : null;
        string? title = Read("title");
        string? artist = Read("artist");
        if (string.IsNullOrEmpty(title) || string.IsNullOrEmpty(artist) || title.Length > 512 || artist.Length > 512)
            throw new InvalidDataException("В результате нет названия или исполнителя.");
        return new(artist, title, ArtworkAddress(Read("artwork"))?.AbsoluteUri);
    }

    internal static Uri? ArtworkAddress(string? template)
    {
        if (string.IsNullOrEmpty(template) || template.Length > 2048) return null;
        string address = template.Replace("{w}", "96").Replace("{h}", "96");
        return Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
            uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
            ((uri.IdnHost.EndsWith(".mzstatic.com", StringComparison.OrdinalIgnoreCase) &&
              uri.AbsolutePath.StartsWith("/image/thumb/", StringComparison.Ordinal)) ||
             (uri.IdnHost == "i.scdn.co" && uri.AbsolutePath.StartsWith("/image/", StringComparison.Ordinal))) ? uri : null;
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
        var samples = new short[rate * 12];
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
        try { stopped.Task.WaitAsync(TimeSpan.FromSeconds(13), token).GetAwaiter().GetResult(); }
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
