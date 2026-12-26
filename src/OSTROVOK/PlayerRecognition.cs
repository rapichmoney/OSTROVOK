using System.Threading;
using System.Windows.Controls;
using OSTROVOK.Services;

namespace OSTROVOK;

public partial class MainWindow
{
    private const string RecognitionTip = "Распознать песню · правый клик открывает историю";
    private readonly MusicRecognition recognition = new();
    private bool recognitionConsent;
    private CancellationTokenSource? recognitionCancellation;
    private byte[]? verificationRecognitionAudio;

    private void OpenRecognition(object sender, RoutedEventArgs e)
    {
        if ((IsolatedMode && verificationRecognitionAudio == null) || closing) return;
        if (recognitionCancellation != null) { recognitionCancellation.Cancel(); return; }
        if (CurrentRecognitionTrack() is { } current)
        {
            var result = new ContextMenu { PlacementTarget = RecognizeSong };
            TrackIslandMenu(result);
            result.Items.Add(new MenuItem { Header = "Из плеера", IsEnabled = false });
            result.Items.Add(SongMenuItem(current));
            var search = new MenuItem { Header = "Распознать по звуку" };
            search.Click += (_, _) => PromptRecognition();
            result.Items.Add(search);
            result.IsOpen = true;
            return;
        }
        PromptRecognition();
    }

    private IdentifiedSong? CurrentRecognitionTrack() =>
        media.Available && media.Playing && !media.IsVideo && !string.IsNullOrWhiteSpace(media.Title) &&
        !string.IsNullOrWhiteSpace(media.Artist) ? new IdentifiedSong(media.Artist, media.Title) : null;

    private void PromptRecognition()
    {
        if (recognitionConsent) { RecognizeOnce(); return; }

        var prompt = new ContextMenu { PlacementTarget = RecognizeSong, MaxWidth = 340 };
        TrackIslandMenu(prompt);
        prompt.Items.Add(new MenuItem { IsEnabled = false, Header = new TextBlock
        {
            Text = "Островок создаст отпечаток из 12 секунд общего звука Windows и отправит его в Shazam. Микрофон островок не использует.",
            MaxWidth = 265, TextWrapping = TextWrapping.Wrap
        }});
        var start = new MenuItem { Header = "Разрешить до выхода и распознать" };
        start.Click += (_, _) => { recognitionConsent = true; RecognizeOnce(); };
        prompt.Items.Add(start);
        prompt.Items.Add(new MenuItem { Header = "Отмена" });
        prompt.IsOpen = true;
    }

    private void ShowRecognitionHistory(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (IsolatedMode || closing) return;
        e.Handled = true;
        var menu = new ContextMenu { PlacementTarget = RecognizeSong, MaxWidth = 350 };
        TrackIslandMenu(menu);
        void Add(string caption, Action? action = null)
        {
            var item = new MenuItem { Header = new TextBlock { Text = caption, MaxWidth = 265, TextWrapping = TextWrapping.Wrap }, IsEnabled = action != null };
            if (action != null) item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        var history = recognition.History();
        Add(history.Length == 0 ? "За этот сеанс пока нет результатов" : "Распознано за этот сеанс");
        foreach (var song in history) menu.Items.Add(SongMenuItem(song));
        if (history.Length > 0)
            Add("Очистить историю", () => { songArt.Clear(); recognition.Clear(); });
        if (recognitionConsent)
            Add("Отозвать разрешение", () => { recognitionConsent = false; recognitionCancellation?.Cancel(); });
        menu.IsOpen = true;
    }

    private MenuItem SongMenuItem(IdentifiedSong song)
    {
        var item = new MenuItem { Header = new TextBlock { Text = song.Title + " · " + song.Artist,
            MaxWidth = 245, TextTrimming = TextTrimming.CharacterEllipsis }, ToolTip = song.Title + " · " + song.Artist };
        item.Loaded += (_, _) => ShowSongArtwork(item, song);
        foreach (bool spotify in new[] { false, true })
        {
            var search = new MenuItem { Header = spotify ? "Искать в Spotify" : "Искать в Яндекс Музыке" };
            search.Click += (_, _) => Open(song.Search(spotify));
            item.Items.Add(search);
        }
        return item;
    }

    private readonly Dictionary<Uri, System.Windows.Media.Imaging.BitmapImage> songArt = new();

    private async void ShowSongArtwork(MenuItem item, IdentifiedSong song)
    {
        if (MusicRecognition.ArtworkAddress(song.Artwork) is not Uri uri || item.Icon != null) return;
        try
        {
            if (!songArt.TryGetValue(uri, out var bitmap))
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                using var stream = new MemoryStream(await MusicRecognition.FetchArtworkAsync(uri, timeout.Token));
                if (!item.IsLoaded || closing) return;
                bitmap = new System.Windows.Media.Imaging.BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 72;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                bitmap.Freeze();
                if (songArt.Count >= 20) songArt.Clear();
                songArt[uri] = bitmap;
            }
            item.Icon = new Image { Width = 24, Height = 24, Source = bitmap, Stretch = System.Windows.Media.Stretch.UniformToFill };
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or System.Net.Http.HttpRequestException
            or NotSupportedException or InvalidOperationException or ArgumentException or InvalidDataException or FormatException)
        {
            // Search and history work even when the image host is unavailable.
        }
    }

    private async void RecognizeOnce()
    {
        if (recognitionCancellation != null || closing || (IsolatedMode && verificationRecognitionAudio == null) || !recognitionConsent) return;
        var current = CurrentRecognitionTrack();
        using var request = new CancellationTokenSource();
        recognitionCancellation = request;
        var token = request.Token;
        RecognizeSong.ToolTip = "Слушаем звук Windows · нажмите для отмены";
        var menu = new ContextMenu { PlacementTarget = RecognizeSong };
        TrackIslandMenu(menu);
        var cancel = new MenuItem { Header = "Слушаем звук Windows · отменить" };
        cancel.Click += (_, _) => request.Cancel();
        menu.Items.Add(cancel);
        IdentifiedSong? found = null;
        string message;
        try
        {
            menu.Closed += (_, _) =>
            {
                if (ReferenceEquals(request, recognitionCancellation)) request.Cancel();
            };
            await Dispatcher.InvokeAsync(() =>
            {
                if (!closing && !token.IsCancellationRequested) menu.IsOpen = true;
            }, System.Windows.Threading.DispatcherPriority.Background);
            if (!menu.IsOpen) request.Cancel();
            byte[] wav = verificationRecognitionAudio?.ToArray() ?? await Task.Run(() => MusicRecognition.Capture(token), token);
            IdentifiedSong? result;
            try
            {
                token.ThrowIfCancellationRequested();
                cancel.Header = "Ищем совпадение · отменить";
                result = await MusicRecognition.IdentifyAsync(wav, token);
            }
            finally { Array.Clear(wav); }
            token.ThrowIfCancellationRequested();
            if (result == null) message = "Песня не найдена. Попробуйте другой фрагмент.";
            else
            {
                found = result;
                message = result.Title + " · " + result.Artist;
                recognition.Remember(result);
            }
        }
        catch (OperationCanceledException) { message = token.IsCancellationRequested ? "Распознавание отменено" : "Распознавание заняло слишком много времени"; }
        catch (InvalidDataException ex) { message = ex.Message; }
        catch (System.Text.Json.JsonException) { message = "Не удалось прочитать результат распознавания."; }
        catch (Exception) { message = "Не удалось распознать песню. Проверьте устройство вывода."; }
        finally
        {
            recognitionCancellation = null;
            RecognizeSong.ToolTip = RecognitionTip;
        }
        if (closing) return;
        if (token.IsCancellationRequested) { menu.IsOpen = false; return; }
        bool fallback = found == null && current != null && media.Playing && media.Available &&
            !media.IsVideo && media.Artist == current.Artist && media.Title == current.Title;
        AddActivity("Распознавание музыки", message, !menu.IsOpen);
        if (!menu.IsOpen || !RecognizeSong.IsVisible) { menu.IsOpen = false; return; }
        menu.Items.Clear();
        if (found != null) menu.Items.Add(SongMenuItem(found));
        else
        {
            menu.Items.Add(new MenuItem { IsEnabled = false, Header = new TextBlock { Text = message,
                TextWrapping = TextWrapping.Wrap, MaxWidth = 245 } });
            if (fallback)
            {
                menu.Items.Add(new MenuItem { Header = "Из плеера", IsEnabled = false });
                menu.Items.Add(SongMenuItem(current!));
            }
        }
    }
}
