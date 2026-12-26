using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OSTROVOK.Services;

namespace OSTROVOK;

internal static class FileConversionVerification
{
    internal static async Task RunAsync(string root, Action<string,bool,string> check)
    {
        string directory = Path.Combine(root, "conversion-fixture");
        Directory.CreateDirectory(directory);
        string source = Path.Combine(directory, "fixture.png");
        using (var file = File.Create(source))
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null,
                new byte[] { 10,20,30,255,40,50,60,255,70,80,90,255,100,110,120,255 }, 8)));
            encoder.Save(file);
        }
        byte[] before = await File.ReadAllBytesAsync(source);
        string occupied = Path.Combine(directory, "fixture.jpg");
        await File.WriteAllTextAsync(occupied, "existing");
        var format = LocalFileConversion.FormatsFor(source, false).Single(x => x.Extension == ".jpg");
        string result = await LocalFileConversion.ConvertAsync(source, directory, format, 82, null,
            new Progress<ConversionProgress>(), CancellationToken.None);
        byte[] jpeg = await File.ReadAllBytesAsync(result);
        check("file conversion writes a new JPEG and preserves source and existing destination",
            result != occupied && jpeg.Length > 10 && jpeg[0] == 255 && jpeg[1] == 216 &&
            (await File.ReadAllBytesAsync(source)).SequenceEqual(before) && await File.ReadAllTextAsync(occupied) == "existing", "");
        check("conversion offers HEIC input and gates external encoders on availability",
            LocalFileConversion.FormatsFor("test.HEIC", false).Any(x => x.Extension == ".png") &&
            LocalFileConversion.FormatsFor("test.png", true).Any(x => x.Extension == ".webp") &&
            LocalFileConversion.FormatsFor("test.mp4", false).Length == 0 &&
            LocalFileConversion.FormatsFor("test.mp4", true).Any(x => x.Extension == ".flac"), "");
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        bool cancelled = false;
        try
        {
            await LocalFileConversion.ConvertAsync(source, directory, format, 82, null,
                new Progress<ConversionProgress>(), cancel.Token);
        }
        catch (OperationCanceledException) { cancelled = true; }
        check("cancelled conversion preserves all existing files", cancelled &&
            Directory.GetFiles(directory).Length == 3 && (await File.ReadAllBytesAsync(source)).SequenceEqual(before), "");
        check("file conversion removes staging files", !Directory.EnumerateFiles(directory, ".ostrovok-*").Any(), "");
    }
}
