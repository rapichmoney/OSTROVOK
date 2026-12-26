using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace OSTROVOK.Services;

internal sealed record ConversionFormat(string Name, string Extension, bool Image, bool CanSetQuality);
internal sealed record ConversionProgress(string Stage, double? Percent);

internal static class LocalFileConversion
{
    private static readonly ConversionFormat[] images =
    [
        new("PNG", ".png", true, false), new("JPG", ".jpg", true, true),
        new("HEIC", ".heic", true, false), new("WebP", ".webp", true, true)
    ];
    private static readonly ConversionFormat[] video =
    [
        new("MP4", ".mp4", false, true), new("WebM", ".webm", false, true), new("GIF", ".gif", false, false)
    ];
    private static readonly ConversionFormat[] audio =
    [
        new("MP3", ".mp3", false, true), new("WAV", ".wav", false, false), new("FLAC", ".flac", false, false)
    ];
    private static readonly HashSet<string> inputsImage = new([".heic",".heif",".jpg",".jpeg",".png",".webp",".bmp",".tif",".tiff"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> inputsVideo = new([".mp4",".webm",".mov",".m4v",".mkv",".avi",".gif"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> inputsAudio = new([".mp3",".wav",".flac",".m4a",".ogg",".opus",".aac"], StringComparer.OrdinalIgnoreCase);
    private const string AllowedDemuxers = "mov,mp4,m4a,3gp,3g2,mj2,matroska,webm,avi,gif,mp3,wav,flac,ogg,aac,png_pipe,jpeg_pipe,webp_pipe,bmp_pipe,tiff_pipe";

    internal static ConversionFormat[] FormatsFor(string path, bool ffmpegAvailable)
    {
        string extension = Path.GetExtension(path);
        if (inputsImage.Contains(extension))
            return images.Where(x => x.Extension != ".webp" || ffmpegAvailable).ToArray();
        if (!ffmpegAvailable) return [];
        if (inputsVideo.Contains(extension)) return [..video, ..audio];
        return inputsAudio.Contains(extension) ? audio : [];
    }

    internal static string? FindFfmpeg()
    {
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string root = directory.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) continue;
            try
            {
                string executable = Path.Combine(root, "ffmpeg.exe");
                if (File.Exists(executable)) return executable;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    internal static async Task<string> ConvertAsync(string input, string outputDirectory, ConversionFormat format,
        int quality, string? ffmpeg, IProgress<ConversionProgress> progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(input) || !Directory.Exists(outputDirectory) ||
            !FormatsFor(input, ffmpeg != null).Contains(format)) throw new InvalidOperationException("Формат или файл недоступен.");
        input = Path.GetFullPath(input);
        outputDirectory = Path.GetFullPath(outputDirectory);
        string temporary = Path.Combine(outputDirectory, ".ostrovok-convert-" + Guid.NewGuid().ToString("N") + format.Extension);
        using (File.Open(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        try
        {
            if (format.Image)
            {
                progress.Report(new("Читаем изображение", null));
                if (format.Extension == ".webp")
                {
                    // Decode through Windows first to honor orientation and handle HEIC sources.
                    string staging = Path.Combine(outputDirectory, ".ostrovok-image-" + Guid.NewGuid().ToString("N") + ".png");
                    using (File.Open(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
                    try
                    {
                        await ConvertImageAsync(input, staging, ".png", quality, cancellationToken);
                        await RunFfmpegAsync(ffmpeg!, staging, temporary, format, quality, progress, cancellationToken);
                    }
                    finally { TryDelete(staging); }
                }
                else
                {
                    progress.Report(new("Сохраняем изображение", null));
                    await ConvertImageAsync(input, temporary, format.Extension, quality, cancellationToken);
                }
            }
            else await RunFfmpegAsync(ffmpeg!, input, temporary, format, quality, progress, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            string stem = Path.GetFileNameWithoutExtension(input);
            if (stem.Length > 120) stem = stem[..120];
            for (int attempt = 0; attempt < 1000; attempt++)
            {
                string suffix = attempt == 0 ? "" : $" ({attempt})";
                string destination = Path.Combine(outputDirectory, stem + suffix + format.Extension);
                try { File.Move(temporary, destination, overwrite: false); return destination; }
                catch (IOException) when (File.Exists(destination) || Directory.Exists(destination)) { }
            }
            throw new IOException("Не удалось выбрать свободное имя результата.");
        }
        finally { TryDelete(temporary); }
    }

    private static async Task ConvertImageAsync(string input, string output, string extension, int quality,
        CancellationToken token)
    {
        await using var source = File.Open(input, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var randomAccess = source.AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(randomAccess).AsTask(token);
        if ((ulong)decoder.PixelWidth * decoder.PixelHeight > 60_000_000)
            throw new InvalidDataException("Слишком большое изображение. Предел — 60 мегапикселей.");
        if (decoder.FrameCount > 1)
            throw new InvalidDataException("Выберите изображение с одним кадром или используйте преобразование видео в GIF.");

        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8,
            extension is ".jpg" or ".heic" ? BitmapAlphaMode.Ignore : BitmapAlphaMode.Premultiplied,
            new BitmapTransform(), ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.ColorManageToSRgb).AsTask(token);
        await using var destination = File.Open(output, FileMode.Truncate, FileAccess.ReadWrite, FileShare.None);
        using var result = destination.AsRandomAccessStream();
        Guid encoderId = extension switch
        {
            ".jpg" => BitmapEncoder.JpegEncoderId, ".heic" => BitmapEncoder.HeifEncoderId, _ => BitmapEncoder.PngEncoderId
        };
        var options = new BitmapPropertySet();
        if (extension == ".jpg") options["ImageQuality"] = new BitmapTypedValue(Math.Clamp(quality, 1, 100) / 100f, Windows.Foundation.PropertyType.Single);
        var encoder = await BitmapEncoder.CreateAsync(encoderId, result, options).AsTask(token);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync().AsTask(token);
    }

    private static async Task RunFfmpegAsync(string executable, string input, string output,
        ConversionFormat format, int quality, IProgress<ConversionProgress> progress, CancellationToken token)
    {
        double? duration = await ProbeDurationAsync(executable, input, token);
        var info = ProcessInfo(executable);
        AddArguments(info, "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-protocol_whitelist", "file,pipe",
            "-format_whitelist", AllowedDemuxers, "-i", input, "-map_metadata", "-1", "-progress", "pipe:1", "-nostats");
        int q = Math.Clamp(quality, 1, 100);
        switch (format.Extension)
        {
            case ".mp4": AddArguments(info, "-vf", "pad=ceil(iw/2)*2:ceil(ih/2)*2", "-c:v", "libx264", "-pix_fmt", "yuv420p",
                "-crf", (37 - q * 22 / 100).ToString(CultureInfo.InvariantCulture), "-c:a", "aac", "-movflags", "+faststart"); break;
            case ".webm": AddArguments(info, "-c:v", "libvpx-vp9", "-b:v", "0", "-crf", (42 - q * 25 / 100).ToString(CultureInfo.InvariantCulture), "-c:a", "libopus"); break;
            case ".gif": AddArguments(info, "-vf", "fps=12,scale='min(720,iw)':-1:flags=lanczos", "-an"); break;
            case ".mp3": AddArguments(info, "-vn", "-c:a", "libmp3lame", "-q:a", (9 - q * 9 / 100).ToString(CultureInfo.InvariantCulture)); break;
            case ".wav": AddArguments(info, "-vn", "-c:a", "pcm_s16le"); break;
            case ".flac": AddArguments(info, "-vn", "-c:a", "flac"); break;
            case ".webp": AddArguments(info, "-frames:v", "1", "-c:v", "libwebp", "-quality", q.ToString(CultureInfo.InvariantCulture)); break;
        }
        info.ArgumentList.Add(output);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Не удалось запустить FFmpeg.");
        var errorTask = process.StandardError.ReadToEndAsync();
        progress.Report(new("Конвертация", null));
        double last = -1;
        try
        {
            while (await process.StandardOutput.ReadLineAsync(token) is string line)
            {
                if (duration is not double length || !line.StartsWith("out_time_us=", StringComparison.Ordinal) ||
                    !double.TryParse(line.AsSpan(12), NumberStyles.Float, CultureInfo.InvariantCulture, out double time)) continue;
                double percent = Math.Clamp(time / 1_000_000 / length * 100, 0, 99);
                if (percent - last < 1) continue;
                last = percent;
                progress.Report(new("Конвертация", percent));
            }
            await process.WaitForExitAsync(token);
            string error = await errorTask;
            if (process.ExitCode != 0 || !File.Exists(output) || new FileInfo(output).Length == 0)
                throw new InvalidDataException(string.IsNullOrWhiteSpace(error) ? "FFmpeg не создал файл." :
                    error.Split('\n', StringSplitOptions.RemoveEmptyEntries).First().Trim());
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
            throw;
        }
    }

    private static async Task<double?> ProbeDurationAsync(string executable, string input, CancellationToken token)
    {
        string file = Path.Combine(Path.GetDirectoryName(executable)!, "ffprobe.exe");
        if (!File.Exists(file)) return null;
        var info = ProcessInfo(file);
        AddArguments(info,"-v","error","-protocol_whitelist","file,pipe","-format_whitelist",AllowedDemuxers,
            "-show_entries","format=duration","-of","default=nw=1:nk=1",input);
        using var process = Process.Start(info);
        if (process == null) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            await errors;
            return double.TryParse(await output, NumberStyles.Float, CultureInfo.InvariantCulture, out var duration)
                && duration > 0 && double.IsFinite(duration) ? duration : null;
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static ProcessStartInfo ProcessInfo(string program) => new(program)
    {
        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
    };

    private static void AddArguments(ProcessStartInfo info, params string[] arguments)
    {
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
