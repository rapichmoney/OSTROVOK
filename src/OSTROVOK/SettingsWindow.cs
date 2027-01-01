using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using OSTROVOK.Services;

namespace OSTROVOK;

internal sealed partial class SettingsWindow : Window
{
    private readonly MainWindow island;
    private readonly AppSettings settings;
    private readonly ListBox navigation = new();
    private readonly WrapPanel categoryPages = new() { Margin = new Thickness(32, 16, 24, 0) };
    private readonly ContentControl page = new();
    private readonly DispatcherTimer commit = new() { Interval = TimeSpan.FromMilliseconds(140) };
    private readonly DispatcherTimer clockTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly IslandMotionPreview preview;
    private ScrollViewer? pageScroll;
    private bool initialized;
    private TextBlock? discordStatus;
    private readonly DockPanel sidebar;
    private readonly Border windowFrame;
    private readonly WindowBrand nativeBrand;
    private string paletteSignature = "";
    private readonly SolidColorBrush captionBrush = new();
    private readonly Dictionary<DependencyObject, int> colorRevisions = new();
    internal static readonly string[] AnimationStyles = ["Капля", "Пружина", "Плавно", "Волна", "Желе", "Тянучка", "Мяч", "Резинка", "Щелчок", "Пузырь"];
    // Keep page IDs stable for links from the island while ordering navigation by task.
    internal static readonly (int Id, string Title)[] SettingsPages =
    [
        (0, "Остров"), (1, "Внешний вид"), (5, "Музыка и текст"), (6, "Вкладки"),
        (7, "Уведомления"), (3, "Буфер и перевод"), (9, "Файлы и загрузки"), (2, "Погода"),
        (10, "Steam и браузер"), (8, "Discord"), (4, "Приложение"), (11, "Обновления"), (12, "Экспериментальное")
    ];
    private static readonly (string Title, int[] Pages)[] SettingsCategories =
    [
        ("Остров", [0, 1, 6, 2]),
        ("Музыка", [5, 10, 8]),
        ("Уведомления", [7]),
        ("Файлы и буфер", [9, 3]),
        ("Приложение", [4, 11]),
        ("Экспериментальное", [12])
    ];
    private int selectedPageId;
    private bool selectingCategory;

    public SettingsWindow(MainWindow island, AppSettings settings)
    {
        this.island = island; this.settings = settings;
        Icon = MainWindow.BrandIcon;
        nativeBrand = new WindowBrand(this);
        preview = new IslandMotionPreview(island);
        Title = "Настройки OSTROVOK"; Width = 860; Height = 680; MinWidth = 720; MinHeight = 520;
        var work = Services.WindowInterop.WorkArea(new System.Windows.Interop.WindowInteropHelper(island).Handle);
        Width = Math.Min(Width, work.Width); Height = Math.Min(Height, work.Height); MinWidth = Math.Min(MinWidth, work.Width); MinHeight = Math.Min(MinHeight, work.Height);
        WindowStartupLocation = WindowStartupLocation.CenterScreen; Background = new SolidColorBrush(Color.FromRgb(20, 22, 25));
        Owner = island; Topmost = island.Topmost;
        WindowStyle = WindowStyle.SingleBorderWindow; ResizeMode = ResizeMode.CanResize;
        SourceInitialized += (_, _) =>
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            int dark = 1, border = unchecked((int)0xFFFFFFFE);
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
            DwmSetWindowAttribute(hwnd, 34, ref border, sizeof(int));
            ApplyNativeCaptionPalette();
        };
        Foreground = Brushes.White; FontFamily = new FontFamily("Segoe UI");
        var root = new Grid(); root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) }); root.ColumnDefinitions.Add(new ColumnDefinition());
        sidebar = new DockPanel { Margin = new Thickness(0, 0, 1, 0) };
        var brand = new StackPanel { Margin = new Thickness(20, 24, 10, 24) };
        brand.Children.Add(new TextBlock { Text = "OSTROVOK", FontSize = 19, FontWeight = FontWeights.SemiBold });
        BuildSidebar(brand);
        navigation.Margin = new Thickness(10, 0, 10, 0);
        navigation.SelectionChanged += (_, _) =>
        {
            if (!selectingCategory && navigation.SelectedIndex >= 0)
                SelectPage(SettingsCategories[navigation.SelectedIndex].Pages[0]);
        };
        sidebar.Children.Add(navigation); root.Children.Add(sidebar);
        var scroll = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(32, 24, 24, 24) };
        pageScroll = scroll;
        scroll.Resources[SystemParameters.VerticalScrollBarWidthKey] = 10d;
        var details = new DockPanel();
        DockPanel.SetDock(categoryPages, Dock.Top);
        details.Children.Add(categoryPages);
        details.Children.Add(scroll);
        Grid.SetColumn(details, 1); root.Children.Add(details);
        windowFrame = new Border { BorderThickness = new Thickness(1), Child = root }; Content = windowFrame;
        captionBrush.Changed += (_, _) => ApplyNativeCaptionPalette();
        ApplyIslandPalette();
        commit.Tick += (_, _) => { commit.Stop(); island.ApplyPreferences(); };
        clockTimer.Tick += (_, _) => { RefreshBluetoothSettings(); RefreshLocalSendSettings(); RefreshUpdateDot(); preview.Refresh();if (discordStatus != null) discordStatus.Text = island.DiscordPresenceStatus; }; clockTimer.Start();
        island.WeatherCitiesUpdated += RefreshWeatherCities;
        StateChanged += (_, _) => island.RefreshSettingsLayer();
        Closed += (_, _) => { preview.Dispose();island.WeatherCitiesUpdated -= RefreshWeatherCities; commit.Stop(); clockTimer.Stop(); island.ApplyPreferences(); };
        initialized = true; SelectPage(0);
    }
    private void ApplyNativeCaptionPalette()
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var color = captionBrush.Color;
        int caption = color.R | color.G << 8 | color.B << 16;
        int ink = 0xF1F1F1;
        DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int));
        DwmSetWindowAttribute(hwnd, 36, ref ink, sizeof(int));
    }
    internal void ApplyIslandPalette()
    {
        var palette = island.SettingsPalette;
        FontFamily = island.FontFamily;
        string signature = palette.ToString();
        if (signature == paletteSignature) return;
        paletteSignature = signature;
        static Color Mix(Color a, Color b, double fraction) => Color.FromRgb((byte)(a.R * (1 - fraction) + b.R * fraction), (byte)(a.G * (1 - fraction) + b.G * fraction), (byte)(a.B * (1 - fraction) + b.B * fraction));
        Color top = Mix(palette.Top, palette.Bottom, .18);
        if (Background is not LinearGradientBrush background)
        { background = new LinearGradientBrush(top, palette.Bottom, new Point(0, 0), new Point(0, 1)); Background = windowFrame.Background = background; }
        ThemeColor(background.GradientStops[0], GradientStop.ColorProperty, top);
        ThemeColor(background.GradientStops[1], GradientStop.ColorProperty, palette.Bottom);
        ThemeColor(captionBrush, SolidColorBrush.ColorProperty, top);
        sidebar.Background = Paint("Sidebar", Mix(palette.Top, palette.Bottom, .35));
        windowFrame.BorderBrush = Paint("WindowRim", palette.Rim);
        foreach(var (key,color) in ControlPalette.Colors(palette))Paint(key,color);
        Paint("Muted", Color.FromRgb(215, 217, 221));
        Paint("Secondary", Color.FromRgb(230, 232, 235));
        var contrast = ControlContrast.For([palette.Top, palette.Bottom]);
        Paint("SliderRail", contrast.Rail); Paint("SliderInk", contrast.Ink); Paint("SliderRim", contrast.Rim);
        preview.Refresh();
    }
    private SolidColorBrush Paint(string key, Color color)
    {
        if (!Resources.Contains(key) || Resources[key] is not SolidColorBrush brush || brush.IsFrozen)
        { var created = new SolidColorBrush(color); Resources[key] = created; return created; }
        ThemeColor(brush, SolidColorBrush.ColorProperty, color); return brush;
    }
    private void ThemeColor(Animatable target, DependencyProperty property, Color color)
    {
        Color from = (Color)target.GetValue(property);
        int revision = colorRevisions.TryGetValue(target, out int old) ? old + 1 : 1; colorRevisions[target] = revision;
        if (!IsVisible || !Motion.Enabled) { target.BeginAnimation(property, null); target.SetValue(property, color); return; }
        target.SetValue(property, from);
        var animation = new ColorAnimation(from, color, TimeSpan.FromMilliseconds(420)) { FillBehavior = FillBehavior.HoldEnd, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
        animation.Completed += (_, _) => { if (colorRevisions[target] == revision) { target.SetValue(property, color); target.BeginAnimation(property, null); } };
        target.BeginAnimation(property, animation, HandoffBehavior.SnapshotAndReplace);
    }
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    internal void SelectPage(int id)
    {
        ClearQuery();
        int category = Array.FindIndex(SettingsCategories, entry => entry.Pages.Contains(id));
        if (category < 0) { id = 0; category = 0; }
        selectedPageId = id;
        selectingCategory = true;
        try { navigation.SelectedIndex = category; }
        finally { selectingCategory = false; }
        BuildPage();
    }
    private void Changed() { if (!initialized) return; commit.Stop(); commit.Start(); UpdatePreview(); }
    private void UpdatePreview() { preview.Configure(settings.AnimationStyle, settings.Radius, settings.AnimationSpeed, settings.SpringStrength); }
    private void BuildPage()
    {
        ClearQuery();
        BuildCategoryPages();
        var content = CreateSection(selectedPageId);
        PolishedMotion.Swap(page, () => { page.Content = content; pageScroll?.ScrollToTop(); }, 320, 5);
    }

    private StackPanel CreateSection(int pageId, bool indexing = false)
    {
        bluetoothSettingsStatus = null;
        localSendSettingsStatus = null;
        weatherCitiesPanel = null;
        discordStatus = null;
        var content = new StackPanel();
        string title = SettingsPages.First(x => x.Id == pageId).Title;
        content.Children.Add(new TextBlock { Text = title, FontSize = 26, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 24) });
        switch (pageId)
        {
            case 12:
                Section(content, "Мгновенный повтор");
                if (!indexing) island.AttachReplaySettings(content);
                break;
            case 0:
                Section(content, "Открытие и закрепление");
                Choice(content, "Как открывать остров", settings.ExpandOnClick ? "Кликом" : "Наведением", ["Наведением", "Кликом"], x => settings.ExpandOnClick = x == "Кликом");
                Choice(content, "При раскрытии открывать", settings.OpeningTab, ["Последняя вкладка", "Плеер, если играет музыка", "Всегда первая вкладка"], x => settings.OpeningTab = x);
                Section(content, "Сворачивание");
                Choice(content, "После сворачивания", settings.MiniMode ? "Только часы" : "Мини-остров",
                    ["Мини-остров", "Только часы"], x => settings.MiniMode = x == "Только часы");
                var delays = new Dictionary<string, int> { ["0,15 с"] = 150, ["0,45 с"] = 450, ["1 с"] = 1000, ["2 с"] = 2000, ["5 с"] = 5000 };
                Choice(content, "Задержка после ухода курсора", delays.FirstOrDefault(d => d.Value == settings.CollapseDelayMs).Key ?? "0,45 с",
                    delays.Keys.ToArray(), x => settings.CollapseDelayMs = delays[x]);
                Toggle(content, "Сворачивать только вручную", settings.Pinned, x => settings.Pinned = x);
                Toggle(content, "По кнопке сворачивания скрывать в трей", settings.MinimizeToTray, x => settings.MinimizeToTray = x);
                Toggle(content, "Запускать со скрытым островом", settings.StartHidden, x => settings.StartHidden = x);
                Action(content, "Скрыть остров сейчас", () => island.HideAnimated());
                Hint(content, "OSTROVOK продолжит работать в фоне. Вернуть остров можно через значок в трее или Ctrl + Alt + Пробел.");
                Section(content, "Содержимое мини-острова");
                Toggle(content, "Раскладка и Caps Lock", settings.ShowKeyboard, x => settings.ShowKeyboard = x);
                Toggle(content, "Дата или заряд батареи", settings.ShowDateOrBattery, x => settings.ShowDateOrBattery = x);
                Toggle(content, "Температура рядом с часами", settings.ShowWeather, x => settings.ShowWeather = x);
                Section(content, "Положение и видимость");
                Toggle(content, "Открепить от верхнего края", settings.Detached, x => settings.Detached = x);
                Toggle(content, "Поверх других окон", settings.Topmost, x => settings.Topmost = x);
                Toggle(content, "Поверх полноэкранных приложений", !settings.HideInFullscreen, x => settings.HideInFullscreen = !x);
                Hint(content, "Для игр выберите в игре режим «Окно без рамки». Оверлей появляется на экране с островком.");
                Hint(content, "Перетаскивайте за часы или пустое место верхней панели. Ctrl + Alt + Пробел скрывает и показывает остров. Escape сворачивает его.");
                break;
            case 1:
                Choice(content, "Материал", settings.AdaptiveGlass ? "Adaptive Glass" : "Классический",
                    ["Adaptive Glass", "Классический"], value => island.ChooseGlass(value == "Adaptive Glass"));
                if (!indexing) island.AddMaterialHint(content);
                Section(content, "Предпросмотр");
                if (!indexing && preview.Parent is Panel oldParent) oldParent.Children.Remove(preview);
                if (!indexing) { content.Children.Add(preview); UpdatePreview(); }
                Hint(content, settings.ExpandOnClick ? "Нажмите на предпросмотр, чтобы раскрыть остров." : "Наведите курсор на предпросмотр, чтобы раскрыть остров.");
                Section(content, "Цвет и шрифт");
                Toggle(content, "Цвет острова по обложке", settings.ArtworkTint, x => settings.ArtworkTint = x);
                Toggle(content, "Свечение рамки свёрнутого острова", settings.IdleGlow, x => settings.IdleGlow = x);
                Choice(content, "Шрифт острова", settings.InterfaceFont, ["Segoe UI", "Aminahs Schoolbook Sans Serif Bd"], x => settings.InterfaceFont = x);
                Hint(content, "Aminahs Schoolbook встроен в приложение. Установка в Windows не требуется.");
                Section(content, "Размер и форма");
                Scale(content, "Размер свёрнутого", settings.CompactScale, 75, 150, "%", x => settings.CompactScale = x);
                Scale(content, "Размер раскрытого", settings.ExpandedScale, 80, 150, "%", x => settings.ExpandedScale = x);
                Scale(content, "Скругление", settings.Radius, 0, 40, " px", x => settings.Radius = x);
                Section(content, "Анимация");
                Toggle(content, "Меньше анимаций", settings.ReducedMotion, x => settings.ReducedMotion = x);
                var animationStart = content.Children.Count;
                Choice(content, "Раскрытие", settings.AnimationStyle, AnimationStyles, x => settings.AnimationStyle = x);
                Scale(content, "Темп переходов", settings.AnimationSpeed, 70, 140, "%", x => settings.AnimationSpeed = x);
                Scale(content, "Упругость", settings.SpringStrength, 0, 100, "%", x => settings.SpringStrength = x);
                Choice(content, "Скрытие", settings.HideStyle, ["Капля вверх", "Схлопывание", "Растворение", "Без анимации"], x => settings.HideStyle = x);
                Action(content, "Повторить предпросмотр", () => { UpdatePreview(); preview.Play(); });
                BindDependents(content, animationStart, true);
                Hint(content, "«Меньше анимаций» отключает переходы OSTROVOK.");
                break;
            case 5:
                Section(content, "Воспроизведение");
                Hint(content, string.Join(Environment.NewLine, island.PlaybackHotkeyLabels));
                Hint(content, "Источник воспроизведения");
                var players = new ComboBox { ItemsSource = island.PlaybackSources, DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedValue = island.PlaybackSource, Margin = new Thickness(0, 8, 0, 12) };
                System.Windows.Automation.AutomationProperties.SetName(players, "Источник воспроизведения");
                players.SelectionChanged += async (_, _) => { if (players.SelectedValue is string id) await island.SelectPlaybackSourceAsync(id); };
                content.Children.Add(players);
                Action(content, "Настройки звука Windows", island.OpenWindowsSoundSettings);
                Section(content, "Подключения плееров");
                var connect = new Button { Content = "Подключить Яндекс Музыку", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 6) };
                var connectStatus = new TextBlock { Text = "Используется локальный порт 127.0.0.1:9226. Первое подключение перезапустит плеер. Аккаунт остаётся в Яндекс Музыке.", Foreground = (Brush)FindResource("Muted"), FontSize = 11, TextWrapping = TextWrapping.Wrap };
                connect.Click += async (_, _) => { connect.IsEnabled = false; try { connectStatus.Text = await island.ConnectYandexAsync(); } catch (Exception) { connectStatus.Text = "Не удалось подключиться. Откройте окно плеера и повторите."; } finally { connect.IsEnabled = true; } };
                content.Children.Add(connect); content.Children.Add(connectStatus);
                Action(content, island.YouTubeConnectionAction, async () => { await island.ToggleYouTubeConnectionAsync(); BuildPage(); });
                Section(content, "Текст песни");
                Toggle(content, "Автоматически искать текст", settings.LyricsEnabled, x => settings.LyricsEnabled = x);
                Toggle(content, "Использовать текст из Яндекс Музыки", settings.YandexLyricsEnabled, x => settings.YandexLyricsEnabled = x);
                Toggle(content, "Строка песни на свёрнутом острове", settings.LyricsOnCompact, x => settings.LyricsOnCompact = x);
                Hint(content, "Поиск начинается в Яндекс Музыке, затем используются LRCLIB и lrcmux. Во внешние источники отправляются данные песни, без паролей и токенов.");
                Section(content, "Подсветка слов");
                Toggle(content, "Показывать подключение плеера", settings.PlayerConnectionNotices, x => settings.PlayerConnectionNotices = x);
                Toggle(content, "Read Along — выделять текущее слово", settings.ReadAlong, x => settings.ReadAlong = x);
                var wordsStart = content.Children.Count;
                Hint(content, "Если есть только таймкоды строк, время слов рассчитывается приблизительно.");
                Hint(content, island.ReadAlongTimingStatus);
                Scale(content, "Сдвиг слов Read Along", settings.ReadAlongAdjustment * 1000, -1000, 1000, " мс", x => settings.ReadAlongAdjustment = x / 1000);
                BindDependents(content, wordsStart, false);
                Scale(content, "Сдвиг строк", settings.LyricsAdjustment * 10, -100, 100, " × 0,1 с", x => settings.LyricsAdjustment = x / 10);
                Hint(content, "Сдвиг строк: плюс — показывать раньше, минус — позже.");
                Section(content, "Ручные действия с текстом");
                Action(content, "Искать текст текущей песни заново", island.RetryCurrentLyrics);
                Action(content, "Открыть файл LRC для текущей песни", island.OpenCurrentLyricsFile);
                break;
            case 6:
                Section(content, "Разделы острова");
                Hint(content, "Скрытие убирает вкладку и её пункт меню. Файлы и заметки сохраняются. Плеер и настройки доступны всегда.");
                foreach (var tab in MainWindow.CustomTabs)
                {
                    int id = tab.Id;
                    Toggle(content, tab.Title, !settings.HiddenTabs.Contains(id), enabled =>
                    { settings.HiddenTabs = Services.DisplayLayout.NormalizeHidden(enabled ? settings.HiddenTabs.Where(x => x != id) : settings.HiddenTabs.Append(id)); });
                }
                Action(content, "Показать все вкладки", () => { settings.HiddenTabs = []; Changed(); BuildPage(); });
                break;
            case 10:
                Section(content,"Локальная страница плеера");
                Toggle(content,"Показывать плеер в браузере",settings.BrowserOverlayEnabled,x=>settings.BrowserOverlayEnabled=x);
                var overlayStart = content.Children.Count;
                Hint(content,island.BrowserOverlayStatus);
                Action(content,"Открыть страницу плеера",()=>{island.OpenBrowserOverlay(false);BuildPage();});
                Action(content,"Скопировать ссылку для Steam",()=>{island.OpenBrowserOverlay(true);BuildPage();});
                Section(content,"Оверлей Steam");
                Hint(content,"В браузере оверлея Steam откройте "+island.BrowserOverlayAddress+" и закрепите окно. OSTROVOK должен оставаться запущенным. Звук воспроизводится в исходном плеере.");
                Hint(content,"Страница доступна только на этом ПК. На неё передаются сведения о песне, обложка и текст; буфер обмена, сообщения и заметки недоступны.");
                BindDependents(content, overlayStart, false);
                break;
            case 2: WeatherPage(content); break;
            case 7: NotificationPage(content); break;
            case 3:
                Section(content, "Буфер обмена");
                Toggle(content, "Сохранять историю скопированного текста", settings.ClipboardEnabled, x => { island.SetPrivacyOptions(x, settings.DownloadsEnabled); });
                var clipboardStart = content.Children.Count;
                Hint(content, "До 50 записей в памяти. При закрытии приложения история удаляется. Уже скопированный текст при включении не считывается.");
                Section(content, "Перевод");
                Toggle(content, "Автоматически переводить иностранный текст на русский", settings.AutoTranslateClipboard, x => settings.AutoTranslateClipboard = x);
                Toggle(content, "Вставлять перевод после двойного Ctrl+C", settings.AutoPasteDoubleCopy, x => settings.AutoPasteDoubleCopy = x);
                Hint(content, "Двойное Ctrl+C переводит выделенный текст с русского на английский или с английского на русский.");
                Hint(content, "Автовставка работает в исходном редактируемом поле. При смене окна, выделения или буфера перевод остаётся для ручной вставки.");
                Hint(content, "Текст отправляется в Google Translate или MyMemory. Обычное копирование оставляет оригинал в буфере. После перевода с английского покажем перевод следующего русского текста. Чтобы скопировать перевод, нажмите Ctrl+C дважды. Оригиналы доступны в истории; предел — 4 000 символов.");
                BindDependents(content, clipboardStart, false);
                break;
            case 9:
                Section(content, "Папка загрузок");
                Toggle(content, "Отслеживать новые файлы в папке", settings.DownloadsEnabled, x => { island.SetPrivacyOptions(settings.ClipboardEnabled, x); });
                var downloadStart = content.Children.Count;
                Hint(content, string.IsNullOrEmpty(settings.DownloadFolder) ? "Папка не выбрана" : settings.DownloadFolder);
                Action(content, "Выбрать папку", () => { island.ChooseDownloads(); BuildPage(); });
                BindDependents(content, downloadStart, false);
                AddLocalSendSettings(content);
                Section(content, "Файлы и данные OSTROVOK"); Action(content, "Открыть папку данных", island.ShowDataFolder);
                break;
            case 8:
                Section(content, "Статус в Discord");
                Toggle(content, "Показывать OSTROVOK в Discord", settings.DiscordPresenceEnabled, x => settings.DiscordPresenceEnabled = x);
                var discordStart = content.Children.Count;
                Toggle(content, "Показывать песню и исполнителя", settings.DiscordShowTrack, x => settings.DiscordShowTrack = x);
                Toggle(content, "Показывать как приложение", settings.DiscordApplicationActivity, x => settings.DiscordApplicationActivity = x);
                Section(content, "Подключение Discord");
                content.Children.Add(new TextBlock { Text = "Application ID приложения Discord", Margin = new Thickness(0, 12, 0, 8) });
                var discordId = new TextBox { Text = settings.DiscordApplicationId, MaxLength = 20, Margin = new Thickness(0, 0, 0, 8) };
                System.Windows.Automation.AutomationProperties.SetName(discordId, "Discord Application ID");
                discordId.TextChanged += (_, _) => { settings.DiscordApplicationId = discordId.Text.Trim(); Changed(); }; content.Children.Add(discordId);
                discordStatus = new TextBlock { Text = island.DiscordPresenceStatus, Foreground = (Brush)FindResource("Secondary"), TextWrapping = TextWrapping.Wrap };
                content.Children.Add(discordStatus);
                Hint(content, "Нужен запущенный Discord. Буфер обмена, заметки и уведомления в статус не передаются.");
                BindDependents(content, discordStart, false);
                break;
            case 11:
                Toggle(content, "Проверять обновления на GitHub", settings.CheckUpdates, x => settings.CheckUpdates = x);
                Hint(content, island.UpdateStatus);
                Action(content, "Проверить обновления", async () => { await island.CheckAppUpdatesAsync(true); BuildPage(); });
                if (island.UpdateStatus.StartsWith("Доступна", StringComparison.Ordinal)) Action(content, "Скачать и установить", async () => await island.InstallAppUpdateAsync());
                break;
            case 4:
                Section(content, "Запуск с Windows");
                Toggle(content, "Запускать при входе в Windows", island.AutostartEnabled, island.SetAutostart);
                Section(content, "Подключения");
                Toggle(content, "Автоматически проверять подключения", settings.AutoSetup, x => settings.AutoSetup = x);
                Hint(content, island.ConnectionSummary);
                Action(content, "Проверить подключения", async () => { await island.AutoConnectAsync(true); BuildPage(); });
                Section(content, "Устройства");
                AddBluetoothSettings(content);
                Toggle(content, "Заряд геймпада", settings.ShowGamepadBattery, x => settings.ShowGamepadBattery = x);
                Hint(content, "Поддерживаются XInput-геймпады. Windows передаёт уровень заряда, а не точный процент; USB-устройства могут не передавать заряд.");
                Section(content, "Активные операции");
                Toggle(content, "Показывать операции на свёрнутом острове", settings.CompactLiveActivities, x => settings.CompactLiveActivities = x);
                Toggle(content, "Загрузки в списке операций", settings.DownloadActivities, x => settings.DownloadActivities = x);
                Toggle(content, "Обновления в списке операций", settings.UpdateActivities, x => settings.UpdateActivities = x);
                AddActivitySettings(content);
                Section(content, "Журнал и сбои");
                Hint(content, "Журнал работы и отчёты о сбоях сохраняются только на этом ПК. Автоотправки нет.");
                Action(content, "Открыть папку журналов", island.ShowDiagnosticsFolder);
                Section(content, "О приложении"); Hint(content, "OSTROVOK " + typeof(App).Assembly.GetName().Version!.ToString(3) + " · Windows x64");
                Action(content, "Знакомство с OSTROVOK", () => { Hide(); island.ShowWelcome(); });
                Action(content, "Показать остров", island.PreviewIsland);
                break;
        }
        return content;
    }
    private void Toggle(StackPanel parent, string text, bool value, Action<bool> set)
    {
        var check = new CheckBox { Content = text, Style = (Style)System.Windows.Application.Current.FindResource("SettingsSwitch"), IsChecked = value };
        check.Click += (_, _) => { set(check.IsChecked == true); Changed(); }; parent.Children.Add(check);
    }
    private void Choice(StackPanel parent, string label, string value, string[] values, Action<string> set)
    {
        parent.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 12, 0, 8) });
        var select = new ComboBox { ItemsSource = values, SelectedItem = values.Contains(value) ? value : values[0], Margin = new Thickness(0, 0, 0, 8) };
        select.SelectionChanged += (_, _) => { if (select.SelectedItem is string option) { set(option); Changed(); } }; parent.Children.Add(select);
    }
    private void Scale(StackPanel parent, string label, double value, double min, double max, string unit, Action<double> set)
    {
        var row = new DockPanel { Margin = new Thickness(0, 16, 0, 4) };
        var number = new TextBlock { Text = $"{value:0}{unit}", Foreground = (Brush)FindResource("Secondary"), HorizontalAlignment = HorizontalAlignment.Right };
        row.Children.Add(new TextBlock { Text = label }); row.Children.Add(number); parent.Children.Add(row);
        var slider = new Slider { Minimum = min, Maximum = max, Value = value, TickFrequency = 1, IsSnapToTickEnabled = true };
        slider.ValueChanged += (_, _) => { set(slider.Value); number.Text = $"{slider.Value:0}{unit}"; Changed(); }; parent.Children.Add(slider);
    }
    private void Section(StackPanel parent, string text) => parent.Children.Add(new TextBlock { Text = text, Foreground = (Brush)FindResource("Secondary"), FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 24, 0, 8) });
    private void Hint(StackPanel parent, string text) => parent.Children.Add(new TextBlock { Text = text, Foreground = (Brush)FindResource("Muted"), TextWrapping = TextWrapping.Wrap, FontSize = 12, LineHeight = 20, Margin = new Thickness(0, 8, 0, 8) });
    private static void Action(StackPanel parent, string text, Action action)
    {
        var button = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 4) };
        button.Click += (_, _) => action(); parent.Children.Add(button);
    }
}
