using System.Threading;
using System.Windows.Controls;
using OSTROVOK.Services;

namespace OSTROVOK;

internal sealed partial class SettingsWindow
{
    private void AddRecognitionSettings(StackPanel content)
    {
        Section(content, "Распознавание песен");
        Hint(content, "Кнопка со звуковой волной в плеере открывает распознавание. По команде «Распознать песню» AudD получит до 8 секунд общего звука Windows, включая звонки и уведомления. Приложение не записывает микрофон.");
        Hint(content, "Проверьте остаток запросов в кабинете AudD. Стоимость зависит от тарифа.");
        Action(content, "Открыть кабинет AudD", island.OpenRecognitionProvider);
        var key = new PasswordBox { MaxLength = 256, Padding = new Thickness(6), Margin = new Thickness(0,8,0,0) };
        System.Windows.Automation.AutomationProperties.SetName(key, "Ключ AudD");
        Hint(content, "Ключ AudD");
        content.Children.Add(key);
        var status = new TextBlock { Text = island.Recognition.Configured ? "Ключ сохранён для текущего пользователя Windows." : "Введите ключ из кабинета AudD.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,6,0,0) };
        content.Children.Add(status);
        Action(content, "Сохранить ключ", () =>
        {
            string value = key.Password.Trim();
            if (value.Length == 0) { status.Text = "Введите ключ AudD."; return; }
            status.Text = island.Recognition.SetKey(value) ? "Ключ сохранён." : "Не удалось сохранить ключ.";
            key.Clear();
        });
        Action(content, "Удалить ключ", () =>
        {
            island.CancelRecognition();
            key.Clear();
            status.Text = island.Recognition.SetKey("") ? "Ключ удалён." : "Не удалось удалить ключ.";
        });
    }
}

public partial class MainWindow
{
    internal MusicRecognition Recognition => new(store);
    internal void OpenRecognitionProvider() => Open("https://dashboard.audd.io/");
    private CancellationTokenSource? recognitionCancellation;
    internal void CancelRecognition() => recognitionCancellation?.Cancel();

    private void OpenRecognition(object sender, RoutedEventArgs e)
    {
        if (demonstration || closing) return;
        var menu = new ContextMenu { PlacementTarget = RecognizeSong, MaxWidth = 350 };
        TrackIslandMenu(menu);
        void Add(string caption, Action? action = null)
        {
            var item = new MenuItem { Header = new TextBlock { Text = caption, MaxWidth = 265, TextWrapping = TextWrapping.Wrap }, IsEnabled = action != null };
            if (action != null) item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        if (recognitionCancellation != null)
            Add("Отменить распознавание", CancelRecognition);
        else if (Recognition.Configured)
        {
            Add("Распознать песню", RecognizeOnce);
            Add("AudD получит до 8 секунд звука всех приложений.");
        }
        else Add("Настроить распознавание в «Музыке и тексте»", () => OpenPreferences(5));

        var history = Recognition.History();
        if (history.Length > 0)
        {
            menu.Items.Add(new Separator());
            Add("История распознавания");
            foreach (var song in history)
            {
                menu.Items.Add(SongMenuItem(song));
            }
            Add("Очистить историю", () => { songArt.Clear(); if (!Recognition.Clear()) AddActivity("История", "Не удалось очистить историю."); });
        }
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
        if (recognitionCancellation != null || closing || demonstration) return;
        string key = Recognition.GetKey();
        if (key.Length == 0) { OpenPreferences(5); return; }
        using var request = new CancellationTokenSource();
        recognitionCancellation = request;
        var token = request.Token;
        RecognizeSong.ToolTip = "Слушаем звук Windows · нажмите для отмены";
        var menu = new ContextMenu { PlacementTarget = RecognizeSong };
        TrackIslandMenu(menu);
        var cancel = new MenuItem { Header = "Слушаем звук Windows · отменить" };
        cancel.Click += (_, _) => CancelRecognition();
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
            byte[] wav = await Task.Run(() => MusicRecognition.Capture(token), token);
            IdentifiedSong? result;
            try
            {
                token.ThrowIfCancellationRequested();
                cancel.Header = "Запрашиваем AudD · отменить";
                result = await MusicRecognition.IdentifyAsync(key, wav, token);
            }
            finally { Array.Clear(wav); }
            token.ThrowIfCancellationRequested();
            if (result == null) message = "Песня не найдена. Попробуйте другой фрагмент.";
            else
            {
                found = result;
                message = result.Title + " · " + result.Artist;
                if (!Recognition.Remember(result)) message += " · Не удалось сохранить в истории";
            }
        }
        catch (OperationCanceledException) { message = token.IsCancellationRequested ? "Распознавание отменено" : "AudD не ответил вовремя"; }
        catch (InvalidDataException ex) { message = ex.Message; }
        catch (System.Net.Http.HttpRequestException) { message = "Не удалось связаться с AudD. Проверьте сеть и ключ."; }
        catch (Exception) { message = "Не удалось распознать песню. Проверьте устройство вывода."; }
        finally
        {
            recognitionCancellation = null;
            RecognizeSong.ToolTip = "Распознать песню";
        }
        if (closing) return;
        AddActivity("Распознавание музыки", message, found == null || !menu.IsOpen);
        if (found != null && menu.IsOpen && RecognizeSong.IsVisible)
        {
            menu.Items.Clear();
            menu.Items.Add(SongMenuItem(found));
        }
        else menu.IsOpen = false;
    }
}
