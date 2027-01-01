using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Channels;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace OSTROVOK.Services;

internal sealed class ScreenReplay : IDisposable
{
    private sealed class SystemCapture(MMDevice device) : WasapiCapture(device, false, 40)
    {
        protected override AudioClientStreamFlags GetAudioClientStreamFlags() =>
            base.GetAudioClientStreamFlags() | AudioClientStreamFlags.Loopback |
            AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality;
    }

    private sealed class MicrophoneCapture(MMDevice device) : WasapiCapture(device, false, 20)
    {
        protected override AudioClientStreamFlags GetAudioClientStreamFlags() =>
            base.GetAudioClientStreamFlags() | AudioClientStreamFlags.AutoConvertPcm |
            AudioClientStreamFlags.SrcDefaultQuality;
    }

    private static readonly WaveFormat AudioFormat = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
    private MicrophoneCapture? microphoneCapture;
    private MMDevice? microphoneEndpoint;
    private BufferedWaveProvider? microphoneBuffer;

    private readonly string ffmpeg;
    private Process? encoder;
    private MMDeviceEnumerator? devices;
    private MMDevice? endpoint;
    private SystemCapture? capture;
    private CancellationTokenSource? lifetime;
    private string? spool;
    private Task? pump;
    private int limit;
    internal bool Running => encoder is { HasExited: false };
    private long startedAt, lastSegmentAt;
    private string? latestSegment;
    private const int ApplicationTrackLimit = 6;
    private const int ApplicationCaptureLimit = 16;
    private Task? applicationMonitor, applicationCleanup;
    private sealed record ApplicationInput(BufferedWaveProvider Buffer, Task Capture, CancellationTokenSource Stop);
    private sealed class ApplicationTrack(string name)
    {
        internal readonly string Name = name;
        internal ApplicationInput[] Inputs = [];
    }
    private readonly ApplicationTrack?[] applicationTracks = new ApplicationTrack?[ApplicationTrackLimit];
    private int applicationCapacityExceeded;
    internal bool ApplicationCapacityExceeded => Volatile.Read(ref applicationCapacityExceeded) != 0;
    private const int StallMilliseconds = 6000;
    internal bool Recording => Running && lastSegmentAt != 0 && !Stalled;
    internal bool Stalled => Running && Environment.TickCount64 - (lastSegmentAt == 0 ? startedAt : lastSegmentAt) >= StallMilliseconds;
    internal bool ApplicationCaptureEnabled { get; private set; }
    private const string SegmentIndex = "segments.csv";
    private sealed record Segment(string Name, double Duration);
    private Segment[] segments = [];
    internal double BufferedSeconds => SelectSegments().Sum(segment => segment.Duration);
    internal static string Library => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "OSTROVOK");
    internal string? Error { get; private set; }

    internal ScreenReplay(string ffmpeg) => this.ffmpeg = ffmpeg;

    private ProcessStartInfo Command(params string[] args)
    {
        var info = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardError = true, RedirectStandardOutput = true
        };
        foreach (var argument in args) info.ArgumentList.Add(argument);
        return info;
    }

    internal async Task<byte[]> ThumbnailAsync(string clip)
    {
        using var tool = Process.Start(Command("-v", "error", "-nostdin", "-ss", "0.5",
            "-i", clip, "-map", "0:v:0", "-frames:v", "1", "-vf", "scale=240:-2",
            "-an", "-c:v", "mjpeg", "-f", "image2pipe", "pipe:1"))
            ?? throw new IOException("Не удалось открыть клип.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var output = new MemoryStream();
        try
        {
            await Task.WhenAll(tool.StandardOutput.BaseStream.CopyToAsync(output, timeout.Token),
                tool.StandardError.ReadToEndAsync(timeout.Token));
            await tool.WaitForExitAsync(timeout.Token);
            if (tool.ExitCode != 0 || output.Length == 0) throw new IOException("Предпросмотр клипа недоступен.");
            return output.ToArray();
        }
        finally { if (!tool.HasExited) tool.Kill(entireProcessTree: true); }
    }

    internal Task<string[]> MicrophonesAsync() => Task.Run(() =>
    {
        using var enumerator = new MMDeviceEnumerator();
        var names = new List<string>();
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            using (device) names.Add(device.FriendlyName);
        }
        return names.Distinct().ToArray();
    });

    internal void SetMicrophone(string? name)
    {
        Interlocked.Exchange(ref microphoneBuffer, null);
        microphoneCapture?.Dispose();
        microphoneCapture = null;
        microphoneEndpoint?.Dispose();
        microphoneEndpoint = null;
        if (name == null) return;

        using var enumerator = new MMDeviceEnumerator();
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            if (microphoneEndpoint == null && device.FriendlyName == name) microphoneEndpoint = device;
            else device.Dispose();
        }
        if (microphoneEndpoint == null) throw new IOException("Микрофон недоступен.");
        try
        {
            var buffer = new BufferedWaveProvider(AudioFormat, TimeSpan.FromMilliseconds(200))
            {
                DiscardOnBufferOverflow = true
            };
            var input = microphoneCapture = new MicrophoneCapture(microphoneEndpoint) { WaveFormat = AudioFormat };
            input.DataAvailable += (_, packet) => buffer.AddSamples(packet.Buffer, 0, packet.BytesRecorded);
            input.RecordingStopped += (_, _) => Interlocked.CompareExchange(ref microphoneBuffer, null, buffer);
            Volatile.Write(ref microphoneBuffer, buffer);
            input.StartRecording();
        }
        catch
        {
            SetMicrophone(null);
            throw;
        }
    }

    internal async Task ExportClipAsync(string clip, string destination, double systemGain,
        double microphoneGain, bool hasMicrophone, CancellationToken cancellation, IReadOnlyList<double>? applicationGains = null)
    {
        if (string.Equals(Path.GetFullPath(clip), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Выберите другое имя для копии.");

        var pending = Path.Combine(Path.GetDirectoryName(destination)!, $".OSTROVOK-{Guid.NewGuid():N}.mp4");
        string system = systemGain.ToString("F4", CultureInfo.InvariantCulture);
        string mic = microphoneGain.ToString("F4", CultureInfo.InvariantCulture);
        var args = new List<string> { "-v", "error", "-nostdin", "-i", clip, "-map", "0:v:0" };
        if (hasMicrophone || applicationGains is { Count: > 0 })
        {
            string filters = $"[0:a:0]volume={system}[system];";
            string inputs = "[system]";
            int count = 1;
            if (hasMicrophone)
            {
                filters += $"[0:a:1]volume={mic}[mic];";
                inputs += "[mic]";
                count++;
            }
            int source = 2;
            if (applicationGains != null)
            {
                foreach (double gain in applicationGains)
                {
                    filters += $"[0:a:{source}]volume={gain.ToString("F4", CultureInfo.InvariantCulture)}[app{source}];";
                    inputs += $"[app{source}]";
                    source++;
                    count++;
                }
            }
            args.AddRange(["-filter_complex",
                filters + inputs + $"amix=inputs={count}:duration=first:normalize=0,alimiter=limit=0.98:level=false:latency=true[audio]",
                "-map", "[audio]"]);
        }
        else args.AddRange(["-map", "0:a:0", "-af", $"volume={system}"]);
        args.AddRange(["-c:v", "copy", "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", pending]);

        try
        {
            using var tool = Process.Start(Command(args.ToArray())) ?? throw new IOException("Не удалось начать экспорт.");
            try
            {
                string error = await tool.StandardError.ReadToEndAsync(cancellation);
                await tool.WaitForExitAsync(cancellation);
                cancellation.ThrowIfCancellationRequested();
                if (tool.ExitCode != 0) throw new IOException(error.Trim());
            }
            finally
            {
                if (!tool.HasExited) { tool.Kill(entireProcessTree: true); await tool.WaitForExitAsync(); }
            }
            File.Move(pending, destination, overwrite: true);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }

    internal async Task PrepareSystemPlaybackAsync(string clip, string output, CancellationToken cancellation)
    {
        using var tool = Process.Start(Command("-v", "error", "-nostdin", "-i", clip,
            "-map", "0:v:0", "-map", "0:a:0", "-c", "copy", output))
            ?? throw new IOException("Не удалось открыть клип.");
        try
        {
            string error = await tool.StandardError.ReadToEndAsync(cancellation);
            await tool.WaitForExitAsync(cancellation);
            if (tool.ExitCode != 0) throw new IOException(error.Trim());
        }
        finally { if (!tool.HasExited) { tool.Kill(entireProcessTree: true); tool.WaitForExit(); } }
    }

    internal async Task<bool> ExtractAudioTrackAsync(string clip, string output, int index, CancellationToken cancellation)
    {
        using var tool = Process.Start(Command("-v", "error", "-nostdin", "-i", clip,
            "-map", $"0:a:{index}", "-c:a", "copy", output)) ?? throw new IOException("Не удалось прочитать аудиодорожки.");
        try
        {
            await tool.StandardError.ReadToEndAsync(cancellation);
            await tool.WaitForExitAsync(cancellation);
            return tool.ExitCode == 0;
        }
        finally { if (!tool.HasExited) { tool.Kill(entireProcessTree: true); tool.WaitForExit(); } }
    }

    internal async Task<string[]> ListApplicationTracksAsync(string clip, CancellationToken cancellation)
    {
        using var tool = Process.Start(Command("-hide_banner", "-nostdin", "-i", clip))
            ?? throw new IOException("Не удалось прочитать дорожки клипа.");
        try
        {
            string details = await tool.StandardError.ReadToEndAsync(cancellation);
            await tool.WaitForExitAsync(cancellation);
            var streams = System.Text.RegularExpressions.Regex.Split(details, @"(?m)^\s*Stream #");
            return streams.Skip(1).Where(stream => stream.Split('\n')[0].Contains(": Audio:", StringComparison.Ordinal))
                .Skip(2).Select((stream, index) =>
                {
                    var name = System.Text.RegularExpressions.Regex.Match(stream, @"(?m)^\s*handler_name\s*:\s*([^\r\n]+)");
                    return name.Success ? name.Groups[1].Value.Trim() : $"Приложение {index + 1}";
                }).ToArray();
        }
        finally { if (!tool.HasExited) { tool.Kill(entireProcessTree: true); await tool.WaitForExitAsync(); } }
    }

    private int PackAudioTracks(byte[] systemAudio, ref byte[] microphoneAudio, ref byte[] packed,
        ref byte[] applicationAudio)
    {
        int channels = ApplicationCaptureEnabled ? 16 : 4;
        int length = systemAudio.Length * channels / 2;
        if (microphoneAudio.Length < systemAudio.Length) microphoneAudio = new byte[systemAudio.Length];
        if (packed.Length < length) packed = new byte[length];
        var buffer = Volatile.Read(ref microphoneBuffer);
        buffer?.Read(microphoneAudio, 0, systemAudio.Length);
        bool hasMicrophone = buffer != null && ReferenceEquals(buffer, Volatile.Read(ref microphoneBuffer));
        var system = MemoryMarshal.Cast<byte, float>(systemAudio.AsSpan());
        var microphone = MemoryMarshal.Cast<byte, float>(microphoneAudio.AsSpan());
        var output = MemoryMarshal.Cast<byte, float>(packed.AsSpan(0, length));
        output.Clear();
        for (int i = 0, j = 0; i < system.Length; i += 2, j += channels)
        {
            if (!ApplicationCaptureEnabled) { output[j] = system[i]; output[j + 1] = system[i + 1]; }
            if (hasMicrophone) { output[j + 2] = microphone[i]; output[j + 3] = microphone[i + 1]; }
        }
        if (!ApplicationCaptureEnabled) return length;

        if (applicationAudio.Length < systemAudio.Length) applicationAudio = new byte[systemAudio.Length];
        var samples = MemoryMarshal.Cast<byte, float>(applicationAudio.AsSpan(0, systemAudio.Length));
        for (int slot = 0; slot < applicationTracks.Length; slot++)
        {
            var track = Volatile.Read(ref applicationTracks[slot]);
            if (track == null) continue;
            foreach (var input in Volatile.Read(ref track.Inputs))
            {
                input.Buffer.Read(applicationAudio, 0, systemAudio.Length);
                for (int i = 0, j = 4 + slot * 2; i < samples.Length; i += 2, j += channels)
                {
                    output[j] += samples[i];
                    output[j + 1] += samples[i + 1];
                }
            }
        }
        return length;
    }

    internal async Task StartAsync(int output, int fps, int seconds, int bitrateMbps, string? microphone, bool captureApplications = false)
    {
        await StopAsync();
        Error = null;
        lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        ApplicationCaptureEnabled = captureApplications && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348);
        Volatile.Write(ref applicationCapacityExceeded, 0);
        limit = seconds;
        spool = Path.Combine(Path.GetTempPath(), "OSTROVOK-Replay-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(spool);
        var packets = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(12)
        { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true });
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-nostdin",
            "-thread_queue_size", "2", "-f", "lavfi", "-i", $"ddagrab=output_idx={output}:framerate={fps}:dup_frames=1",
            "-thread_queue_size", "64", "-probesize", "32", "-analyzeduration", "1", "-f", "f32le", "-ar", "48000",
            "-ch_layout", ApplicationCaptureEnabled ? "0xffff" : "quad", "-i", "pipe:0"
        };
        int audioTracks = ApplicationCaptureEnabled ? 2 + ApplicationTrackLimit : 2;
        var graph = new System.Text.StringBuilder($"[1:a]asplit={audioTracks}");
        for (int i = 0; i < audioTracks; i++) graph.Append($"[source{i}]");
        for (int i = 0; i < audioTracks; i++)
            graph.Append($";[source{i}]pan=stereo|c0=c{i * 2}|c1=c{i * 2 + 1}[audio{i}]");
        args.AddRange(["-filter_complex", graph.ToString()]);
        for (int i = 0; i < audioTracks; i++) args.AddRange(["-map", $"[audio{i}]"]);
        string bitrate = bitrateMbps.ToString(System.Globalization.CultureInfo.InvariantCulture) + "M";
        args.AddRange(["-map", "0:v", "-fps_mode:v", "vfr", "-c:v", "h264_nvenc", "-preset", "p2",
            "-tune", "ull", "-zerolatency", "1", "-bf", "0", "-rc", "cbr",
            "-b:v", bitrate, "-maxrate", bitrate, "-bufsize", bitrate, "-g", fps.ToString(),
            "-forced-idr", "1", "-force_key_frames", "expr:gte(t,n_forced)", "-c:a", "aac",
            "-b:a", "160k", "-f", "segment", "-segment_time", "1",
            "-segment_list", Path.Combine(spool, SegmentIndex), "-segment_list_size", (seconds + 8).ToString(CultureInfo.InvariantCulture),
            "-reset_timestamps", "1",
            Path.Combine(spool, "%09d.ts")]);
        try
        {
            void PushSystem(byte[] bytes, int count)
            {
                if (count > 0) packets.Writer.TryWrite(bytes.AsSpan(0, count).ToArray());
            }
            if (ApplicationCaptureEnabled) applicationMonitor = Task.Run(() => MonitorApplicationsAsync(token));
            else
            {
                devices = new MMDeviceEnumerator();
                endpoint = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                capture = new SystemCapture(endpoint) { WaveFormat = AudioFormat };
                capture.DataAvailable += (_, packet) => PushSystem(packet.Buffer, packet.BytesRecorded);
                capture.StartRecording();
            }
            var info = Command(args.ToArray());
            info.RedirectStandardInput = true;
            var process = encoder = Process.Start(info) ?? throw new IOException("Не удалось запустить захват.");
            process.ErrorDataReceived += (_, error) => { if (!string.IsNullOrWhiteSpace(error.Data)) Error = error.Data; };
            process.BeginErrorReadLine();
            process.BeginOutputReadLine();
            startedAt = Environment.TickCount64;
            var stream = process.StandardInput.BaseStream;
            try { SetMicrophone(microphone); }
            catch (Exception error) { App.Diagnostics?.Error(DiagnosticArea.Application, error); }
            pump = Task.Run(async () =>
            {
                byte[] silence = new byte[7680];
                byte[] microphoneSamples = [], packed = [], applicationSamples = [];
                using var clock = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
                int missed = 0;
                try
                {
                    while (await clock.WaitForNextTickAsync(token))
                    {
                        bool available = false;
                        while (packets.Reader.TryRead(out var packet))
                        {
                            int length = PackAudioTracks(packet, ref microphoneSamples, ref packed, ref applicationSamples);
                            await stream.WriteAsync(packed.AsMemory(0, length), token);
                            available = true;
                        }
                        if (available) missed = 0;
                        else if (ApplicationCaptureEnabled || ++missed >= 3)
                        {
                            int length = PackAudioTracks(silence, ref microphoneSamples, ref packed, ref applicationSamples);
                            await stream.WriteAsync(packed.AsMemory(0, length), token);
                        }
                    }
                }
                catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { }
            }, token);
        }
        catch
        {
            await StopAsync();
            throw;
        }
    }

    private async Task MonitorApplicationsAsync(CancellationToken token)
    {
        var slots = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var inputs = new Dictionary<(int Slot, uint Pid), ApplicationInput>();
        using var clock = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        try
        {
            do
            {
                token.ThrowIfCancellationRequested();
                var active = new HashSet<(int Slot, uint Pid)>();
                try
                {
                    var sessions = ApplicationAudioMixer.ListActiveSessionsAcrossOutputs();
                    foreach (var session in sessions)
                    {
                        if (session.ProcessIds.All(pid => pid == Environment.ProcessId)) continue;
                        if (!slots.TryGetValue(session.SessionKey, out int slot))
                        {
                            if (slots.Count == applicationTracks.Length)
                            {
                                Volatile.Write(ref applicationCapacityExceeded, 1);
                                continue;
                            }
                            slots.Add(session.SessionKey, slot = slots.Count);
                            Volatile.Write(ref applicationTracks[slot], new ApplicationTrack(ApplicationTrackName(session)));
                        }
                        foreach (uint pid in session.ProcessIds)
                            if (pid != Environment.ProcessId) active.Add((slot, pid));
                    }
                }
                catch (Exception error) when (error is COMException or InvalidOperationException)
                {
                    App.Diagnostics?.Error(DiagnosticArea.Application, error);
                    continue;
                }

                foreach (var (key, input) in inputs.ToArray())
                {
                    if (active.Contains(key) && !input.Capture.IsCompleted) continue;
                    input.Stop.Cancel();
                    inputs.Remove(key);
                    QueueInputCleanup(input);
                }
                int available = ApplicationCaptureLimit - inputs.Count;
                if (active.Count > ApplicationCaptureLimit) Volatile.Write(ref applicationCapacityExceeded, 1);
                foreach (var key in active.Where(key => !inputs.ContainsKey(key)).Take(Math.Max(0, available)))
                {
                    var buffer = new BufferedWaveProvider(AudioFormat, TimeSpan.FromMilliseconds(200)) { DiscardOnBufferOverflow = true };
                    var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
                    var task = CaptureApplicationAsync((int)key.Pid, buffer, stop.Token);
                    inputs.Add(key, new ApplicationInput(buffer, task, stop));
                }
                foreach (var slot in slots.Values)
                    Volatile.Write(ref applicationTracks[slot]!.Inputs, inputs.Where(entry => entry.Key.Slot == slot).Select(entry => entry.Value).ToArray());
            }
            while (await clock.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            foreach (var input in inputs.Values)
            {
                input.Stop.Cancel();
                QueueInputCleanup(input);
            }
        }

        void QueueInputCleanup(ApplicationInput input)
        {
            var cleanup = CloseInputAsync(input);
            applicationCleanup = applicationCleanup is { IsCompleted: false } previous
                ? Task.WhenAll(previous, cleanup) : cleanup;
        }

        static async Task CloseInputAsync(ApplicationInput input)
        {
            try { await input.Capture; }
            finally { input.Stop.Dispose(); }
        }
    }

    private static string ApplicationTrackName(ApplicationAudioSession session)
    {
        if (string.IsNullOrEmpty(session.ExecutablePath)) return session.DisplayName;
        if (session.ExecutablePath.Split(Path.DirectorySeparatorChar).Contains("YandexBrowser", StringComparer.OrdinalIgnoreCase))
            return "Яндекс Браузер";
        try
        {
            var product = FileVersionInfo.GetVersionInfo(session.ExecutablePath).ProductName;
            return string.IsNullOrWhiteSpace(product) ? session.DisplayName : product;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return session.DisplayName;
        }
    }

    private async Task CaptureApplicationAsync(int pid, BufferedWaveProvider buffer, CancellationToken token)
    {
        using var output = new PacketSink((bytes, count) => buffer.AddSamples(bytes, 0, count));
        try { await ProcessAudioCapture.CaptureAsync(pid, output, token, static () => { }, format: AudioFormat); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { App.Diagnostics?.Error(DiagnosticArea.Application, error); }
    }

    private sealed class PacketSink(Action<byte[], int> receive) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => receive(buffer.AsSpan(offset, count).ToArray(), count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (MemoryMarshal.TryGetArray(buffer, out var array) && array.Offset == 0) receive(array.Array!, array.Count);
            else receive(buffer.ToArray(), buffer.Length);
            return ValueTask.CompletedTask;
        }
    }

    internal void RefreshSegments()
    {
        if (spool == null) return;
        try
        {
            using var index = new FileStream(Path.Combine(spool, SegmentIndex), FileMode.Open,
                FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(index);
            var completed = new List<Segment>();
            while (reader.ReadLine() is { } line)
            {
                var fields = line.Split(',');
                if (fields.Length != 3 ||
                    !double.TryParse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double from) ||
                    !double.TryParse(fields[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double to) ||
                    !double.IsFinite(to - from) || to <= from) continue;
                completed.Add(new Segment(fields[0], to - from));
            }
            if (completed.Count == 0) return;
            segments = completed.ToArray();
            if (latestSegment != segments[^1].Name)
            {
                latestSegment = segments[^1].Name;
                lastSegmentAt = Environment.TickCount64;
            }
        }
        catch (IOException) { }
    }

    private Segment[] SelectSegments()
    {
        var result = new List<Segment>();
        double duration = 0;
        for (int i = segments.Length - 1; i >= 0; i--)
        {
            var segment = segments[i];
            if (result.Count > 0 && duration + segment.Duration > limit + .12) break;
            result.Add(segment);
            duration += segment.Duration;
        }
        result.Reverse();
        return result.ToArray();
    }

    internal void Trim()
    {
        RefreshSegments();
        var first = SelectSegments().FirstOrDefault();
        if (spool == null || first == null) return;
        foreach (var path in Directory.EnumerateFiles(spool, "*.ts"))
        {
            if (string.CompareOrdinal(Path.GetFileName(path), first.Name) >= 0) continue;
            try { File.Delete(path); }
            catch (IOException) { }
        }
    }

    internal async Task<(string Path, double Duration)> SaveAsync()
    {
        RefreshSegments();
        var files = SelectSegments();
        if (files.Length == 0) throw new InvalidOperationException("Подожди, пока запишется первый фрагмент.");
        string library = Library;
        Directory.CreateDirectory(library);
        string name = "Откат " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss-fff");
        string target = Path.Combine(library, name + ".mp4");
        string pending = Path.Combine(library, name + ".partial.mp4");
        string list = Path.Combine(spool!, "save-list.txt");
        await File.WriteAllLinesAsync(list, files.SelectMany(file => new[]
        {
            "file " + file.Name, "duration " + file.Duration.ToString("F6", CultureInfo.InvariantCulture)
        }));
        try
        {
            var args = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-f", "concat",
                "-i", list, "-map", "0:v:0", "-map", "0:a:0", "-map", "0:a:1",
                "-metadata:s:a:0", ApplicationCaptureEnabled ? "handler_name=System (silent)" : "handler_name=System audio", "-metadata:s:a:1", "handler_name=Microphone",
                "-disposition:a:0", "default", "-disposition:a:1", "0" };
            int audioIndex = 2;
            for (int slot = 0; slot < applicationTracks.Length; slot++)
            {
                var app = Volatile.Read(ref applicationTracks[slot]);
                if (app == null) continue;
                args.AddRange(["-map", $"0:a:{slot + 2}", $"-metadata:s:a:{audioIndex}",
                    $"handler_name={app.Name}", $"-disposition:a:{audioIndex}", "0"]);
                audioIndex++;
            }
            args.AddRange(["-c", "copy", "-movflags", "+faststart", pending]);
            using var tool = Process.Start(Command(args.ToArray()))!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            try
            {
                string error = await tool.StandardError.ReadToEndAsync(timeout.Token);
                await tool.WaitForExitAsync(timeout.Token);
                if (tool.ExitCode != 0) throw new IOException(error.Trim());
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                if (!tool.HasExited) { tool.Kill(entireProcessTree: true); await tool.WaitForExitAsync(); }
                throw new IOException("Сохранение заняло больше двух минут. Попробуйте ещё раз.");
            }
            using var probe = Process.Start(Command("-hide_banner", "-nostdin", "-i", pending,
                "-map", "0:v:0", "-frames:v", "1", "-f", "null", "-"))!;
            string metadata;
            try
            {
                metadata = await probe.StandardError.ReadToEndAsync(timeout.Token);
                await probe.WaitForExitAsync(timeout.Token);
            }
            finally { if (!probe.HasExited) { probe.Kill(entireProcessTree: true); await probe.WaitForExitAsync(); } }
            var duration = System.Text.RegularExpressions.Regex.Match(metadata, @"Duration: (\d+:\d+:\d+\.\d+)");
            if (probe.ExitCode != 0 || !duration.Success ||
                !TimeSpan.TryParse(duration.Groups[1].Value, CultureInfo.InvariantCulture, out var length) || length.TotalSeconds <= 0)
                throw new IOException("Сохранённый клип не прошёл проверку.");
            File.Move(pending, target);
            return (target, length.TotalSeconds);
        }
        finally
        {
            if (File.Exists(pending)) File.Delete(pending);
            if (File.Exists(list)) File.Delete(list);
        }
    }

    internal async Task StopAsync()
    {
        lifetime?.Cancel();
        if (encoder is { HasExited: false }) encoder.Kill(entireProcessTree: true);
        if (pump != null) await pump;
        if (applicationMonitor != null) await applicationMonitor;
        if (applicationCleanup != null) await Task.WhenAny(applicationCleanup, Task.Delay(2000));
        applicationMonitor = applicationCleanup = null;
        Array.Clear(applicationTracks);
        SetMicrophone(null);
        capture?.Dispose(); capture = null;
        endpoint?.Dispose(); endpoint = null;
        devices?.Dispose(); devices = null;
        if (encoder != null) { await encoder.WaitForExitAsync(); encoder.Dispose(); encoder = null; }
        lifetime?.Dispose(); lifetime = null; pump = null;
        ClearSpool();
    }

    private void ClearSpool()
    {
        segments = [];
        lastSegmentAt = 0;
        latestSegment = null;
        if (spool == null) return;
        try
        {
            foreach (string file in Directory.GetFiles(spool)) File.Delete(file);
            Directory.Delete(spool);
            spool = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        if (encoder is { HasExited: false }) encoder.Kill(entireProcessTree: true);
        lifetime?.Cancel();
        SetMicrophone(null);
        capture?.Dispose();
        encoder?.WaitForExit(1500);
        encoder?.Dispose();
        endpoint?.Dispose();
        devices?.Dispose();
        lifetime?.Dispose();
        ClearSpool();
    }
}
