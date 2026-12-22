using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OSTROVOK.Services;

namespace OSTROVOK;

internal sealed class WelcomeWindow : Window
{
    private readonly MainWindow island;
    private readonly AppSettings settings;
    private readonly WindowBrand brand;
    private readonly WelcomeScene scene = new();
    private readonly Border stage;
    private readonly ContentControl body = new() { VerticalContentAlignment = VerticalAlignment.Top };
    private readonly Grid columns = new();
    private readonly Button back = new() { Content = "Назад" }, next = new();
    private readonly List<Button> steps = [];
    private readonly Dictionary<int, CheckBox> toolChecks = [];
    private CheckBox? readAlongCheck;
    private FrameworkElement? presets;
    private readonly SolidColorBrush windowColor=new(Color.FromRgb(30,31,33)),stageColor=new(Color.FromRgb(40,42,44)),cardColor=new(Color.FromRgb(41,43,46));
    private readonly TextBlock progress = new() { FontSize = 12, Foreground = Muted };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, LineHeight = 18, Foreground = Muted, Margin = new Thickness(0, 12, 0, 0) };
    private bool disposed;
    private int revision;
    internal int Step { get; private set; }
    internal WelcomeScene Scene => scene;
    internal bool VerifyFrozenPaletteResources()
    {
        foreach(string key in new[]{"ControlSurface","Line","InputSurface","SwitchOff"}){var brush=new SolidColorBrush(Colors.DimGray);brush.Freeze();Resources[key]=brush;}
        ApplyPalette((Colors.DarkSlateGray,Colors.DimGray,Color.FromRgb(20,22,25),Colors.Gray));
        return new[]{"ControlSurface","Line","InputSurface","SwitchOff"}.All(key=>Resources[key] is SolidColorBrush brush&&!brush.IsFrozen);
    }
    internal static readonly string[] Titles = ["Остров, который всегда рядом", "Музыка без переключения окон", "Сообщения в одном месте", "Скопировать, перевести, сохранить", "Оставьте нужные инструменты"];
    private static readonly Brush Ink = Paint(240, 242, 244), Muted = Paint(166, 174, 182), Surface = Paint(40, 42, 44), Line = Paint(62, 66, 70), Accent = Paint(113, 200, 229);
    private static SolidColorBrush Paint(byte r, byte g, byte b) { var brush = new SolidColorBrush(Color.FromRgb(r, g, b)); brush.Freeze(); return brush; }
    private static Color Mix(Color a,Color b,double t)=>Color.FromRgb((byte)(a.R+(b.R-a.R)*t),(byte)(a.G+(b.G-a.G)*t),(byte)(a.B+(b.B-a.B)*t));
    private void ApplyPalette((Color Top,Color Middle,Color Bottom,Color Rim) palette)
    {
        PolishedMotion.Color(windowColor,Mix(palette.Top,palette.Bottom,.55),850);
        PolishedMotion.Color(stageColor,Mix(palette.Top,palette.Bottom,.25),850);
        PolishedMotion.Color(cardColor,Mix(palette.Top,palette.Bottom,.4),850);
        foreach(var entry in new[]{("ControlSurface",Mix(palette.Top,palette.Bottom,.35)),("Line",palette.Rim),("InputSurface",palette.Bottom),("SwitchOff",palette.Middle)})
        {
            var brush=Resources[entry.Item1] as SolidColorBrush;
            if(brush==null||brush.IsFrozen){var writable=new SolidColorBrush(brush?.Color??entry.Item2);PolishedMotion.Color(writable,entry.Item2,850);Resources[entry.Item1]=writable;}
            else PolishedMotion.Color(brush,entry.Item2,850);
        }
    }
    private void ApplyCaption()
    {
        var hwnd=new System.Windows.Interop.WindowInteropHelper(this).Handle;if(hwnd==IntPtr.Zero)return;
        var c=windowColor.Color;int color=c.R|c.G<<8|c.B<<16,ink=0xF1F1F1;DwmSetWindowAttribute(hwnd,35,ref color,4);DwmSetWindowAttribute(hwnd,36,ref ink,4);
    }
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr handle,int property,ref int value,int length);

    internal WelcomeWindow(MainWindow island, AppSettings settings)
    {
        this.island = island; this.settings = settings;
        scene.Attach(island);
        scene.ReadAlong = settings.ReadAlong;
        scene.MediaAvailabilityChanged += available => { if(presets!=null)presets.Visibility=available?Visibility.Collapsed:Visibility.Visible; };
        scene.ReadAlongDemonstrated += value => { if(readAlongCheck!=null)readAlongCheck.IsChecked=value; };
        scene.PaletteChanged += ApplyPalette;
        scene.ExternalBounds = name =>
        {
            CheckBox? check=name=="ReadAlongToggle"?readAlongCheck:name.StartsWith("tool-toggle:")&&int.TryParse(name.AsSpan(12),out int id)?toolChecks.GetValueOrDefault(id):null;
            return check!=null&&check.IsVisible?check.TransformToVisual(scene).TransformBounds(new Rect(check.ActualWidth-42,(check.ActualHeight-24)/2,42,24)):null;
        };
        scene.ToolDemonstrated+=(id,enabled)=>{if(toolChecks.TryGetValue(id,out var check))check.IsChecked=enabled;};
        scene.SetTools(MainWindow.CustomTabs.Where(x => !settings.HiddenTabs.Contains(x.Id)).Select(x => x.Id));
        Title = "Знакомство с OSTROVOK"; Owner = island; Topmost = island.Topmost;
        WindowStyle=WindowStyle.None;
        System.Windows.Shell.WindowChrome.SetWindowChrome(this,new System.Windows.Shell.WindowChrome{CaptionHeight=30,ResizeBorderThickness=new Thickness(6),GlassFrameThickness=new Thickness(0),CornerRadius=new CornerRadius(0),UseAeroCaptionButtons=false});
        brand = new WindowBrand(this);
        Background = windowColor; Foreground = Ink; FontFamily = InterfaceFonts.Resolve(InterfaceFonts.Aminahs);
        SourceInitialized += (_,_) => { int dark=1;DwmSetWindowAttribute(new System.Windows.Interop.WindowInteropHelper(this).Handle,20,ref dark,4);ApplyCaption(); };
        windowColor.Changed += (_,_) => ApplyCaption();
        var area = WindowInterop.WorkArea(new System.Windows.Interop.WindowInteropHelper(island).Handle);
        Width = Math.Min(1160, Math.Max(320, area.Width - 24)); Height = Math.Min(900, Math.Max(320, area.Height - 24));
        MinWidth = Math.Min(720, Width); MinHeight = Math.Min(480, Height);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var root = new Grid(); root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) }); root.RowDefinitions.Add(new RowDefinition()); root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var caption=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        foreach(var command in new[]{("Свернуть","M 3,12 L 17,12",(Action)(()=>WindowState=WindowState.Minimized)),("Развернуть","M 3,3 L 17,3 L 17,17 L 3,17 Z",(Action)(()=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized)),("Закрыть","M 4,4 L 16,16 M 16,4 L 4,16",(Action)Close)})
        {
            var glyph=new System.Windows.Shapes.Path{Data=Geometry.Parse(command.Item2),Stroke=Ink,StrokeThickness=1.2,Width=12,Height=12,Stretch=Stretch.Uniform};
            var button=new Button{Content=glyph,Width=44,Height=30,Padding=new Thickness(0),BorderThickness=new Thickness(0),Background=Brushes.Transparent,ToolTip=command.Item1};
            System.Windows.Automation.AutomationProperties.SetName(button,command.Item1);System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(button,true);button.Click+=(_,_)=>command.Item3();caption.Children.Add(button);
        }
        root.Children.Add(caption);
        var header = new DockPanel { Margin = new Thickness(28, 26, 28, 0), VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
        header.Children.Add(new Image { Source = MainWindow.BrandIcon, Width = 28, Height = 28, Margin = new Thickness(0, 0, 10, 0) });
        var identity = new StackPanel(); identity.Children.Add(new TextBlock { Text = "OSTROVOK", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Ink }); identity.Children.Add(new TextBlock { Text = "Знакомство с островом", FontSize = 11, Foreground = Muted }); header.Children.Add(identity);
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(.54, GridUnitType.Star) }); columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(.46, GridUnitType.Star) });
        var stageContent = new Grid(); scene.Margin = new Thickness(0, 60, 0, 0); stageContent.Children.Add(scene); stageContent.Children.Add(header);
        stage = new Border { Background = stageColor, BorderBrush = Line, BorderThickness = new Thickness(0, 0, 1, 0), Child = stageContent }; columns.Children.Add(stage);
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = body, Padding = new Thickness(44, 60, 36, 24) };
        Grid.SetColumn(scroll, 1); columns.Children.Add(scroll); Grid.SetRow(columns, 1); root.Children.Add(columns);
        var footer = new Grid { Margin = new Thickness(28, 18, 28, 22) }; footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); footer.ColumnDefinitions.Add(new ColumnDefinition()); footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var pages = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < 5; i++)
        {
            int step = i;
            var button = new Button { Width = 24, Height = 28, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0), ToolTip = Titles[i] };
            System.Windows.Automation.AutomationProperties.SetName(button, "Шаг " + (i + 1));
            button.Click += (_, _) => GoTo(step); steps.Add(button); pages.Children.Add(button);
        }
        pages.Children.Add(progress); progress.Margin = new Thickness(8, 0, 0, 0); progress.VerticalAlignment = VerticalAlignment.Center; footer.Children.Add(pages);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        back.Click += (_, _) => GoTo(Step - 1); back.Margin = new Thickness(0, 0, 8, 0); actions.Children.Add(back);
        var later = new Button { Content = "Позже", Margin = new Thickness(0, 0, 8, 0) }; later.Click += (_, _) => Close(); actions.Children.Add(later);
        next.Style = (Style)FindResource("Primary"); next.Background = Accent; next.Foreground = Paint(21, 23, 26); next.MinWidth = 104;
        next.Click += (_, _) => { if (Step < 4) GoTo(Step + 1); else { island.CompleteWelcome(); Close(); } }; actions.Children.Add(next);
        Grid.SetColumn(actions, 2); footer.Children.Add(actions); Grid.SetRow(footer, 2); root.Children.Add(footer);
        var pointerOverlay=new WelcomePointerOverlay();Grid.SetRowSpan(pointerOverlay,3);root.Children.Add(pointerOverlay);
        scene.PointerFrame=(point,visible,click,pulse,down)=>
        {
            Rect bounds=scene.PointerMayLeaveScene?new Rect(root.RenderSize):stage.TransformToVisual(root).TransformBounds(new Rect(stage.RenderSize));
            pointerOverlay.Update(scene.TranslatePoint(point,root),visible,scene.TranslatePoint(click,root),pulse,down,bounds);
        };
        Content = root;
        Activated += (_, _) => scene.Active = WindowState != WindowState.Minimized;
        Deactivated += (_, _) => scene.Active = WindowState != WindowState.Minimized;
        StateChanged += (_, _) => scene.Active = IsActive && WindowState != WindowState.Minimized;
        SizeChanged += (_, _) => { bool narrow = ActualWidth < 790; stage.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible; columns.ColumnDefinitions[0].Width = narrow ? new GridLength(0) : new GridLength(.54, GridUnitType.Star); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
        Closed += (_, _) => { disposed = true; ++revision; PolishedMotion.CancelSwap(body); scene.Dispose(); brand.Dispose(); };
        GoTo(Math.Clamp(settings.WelcomeStep, 0, 4), false);
    }

    internal void GoTo(int step, bool animate = true)
    {
        if (disposed || step is < 0 or > 4) return;
        if (status.Parent is Panel oldParent) oldParent.Children.Remove(status);
        Step = step; ++revision;
        toolChecks.Clear();
        readAlongCheck = null;presets=null;
        island.SaveWelcomeStep(step); scene.SetStep(step); status.Text = "";
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
        panel.Children.Add(new TextBlock { Text = Titles[step], FontSize = 27, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16), Foreground = Ink });
        switch (step)
        {
            case 0:
                Copy(panel, "Музыка, сообщения и инструменты у края экрана. Нажмите на остров, чтобы раскрыть его. Зажмите и потяните, чтобы переместить.");
                Feature(panel, "Раскройте и закрепите", "Курсор слева показывает наведение и нажатие. Попробуйте повторить это в сценке.", "M 3,9 L 3,3 L 9,3 M 15,3 L 21,3 L 21,9 M 21,15 L 21,21 L 15,21 M 9,21 L 3,21 L 3,15");
                Feature(panel, "Выберите место и размер", "Перемещайте настоящий остров за верхнюю ручку. Потяните край, чтобы изменить размер.", "M 12,2 L 12,22 M 2,12 L 22,12 M 8,6 L 12,2 L 16,6 M 8,18 L 12,22 L 16,18 M 6,8 L 2,12 L 6,16 M 18,8 L 22,12 L 18,16");
                Action(panel, "Попробовать настоящий остров", () => { island.WelcomePractice(); status.Text = "Остров раскрыт у края экрана. Вернуться к гайду можно через его окно."; }, "WelcomePractice", true);
                Hint(panel, "Ctrl + Alt + Пробел — скрыть или показать. Escape — свернуть. Двойное нажатие на вкладку плеера тоже сворачивает остров.");
                break;
            case 1:
                Copy(panel, "Название, обложка, управление и строки песни находятся в острове. Музыка получает приоритет перед видео YouTube.");
                var lyricsCard = Group(panel);
                readAlongCheck=Toggle(lyricsCard, "Подсветка слов Read Along", settings.ReadAlong, value => { island.WelcomeSetReadAlong(value); scene.ReadAlong = value; });
                System.Windows.Automation.AutomationProperties.SetAutomationId(readAlongCheck,"WelcomeReadAlong");
                lyricsCard.MouseEnter+=(_,_)=>scene.PlayFeature("readalong");
                scene.ReadAlong = settings.ReadAlong;
                Hint(lyricsCard, "Точность зависит от таймкодов источника. Если есть только метки строк, подсветка слов приблизительная.");
                ((FrameworkElement)panel.Children[1]).MouseEnter+=(_,_)=>scene.PlayFeature("volume");
                var presetPanel=new StackPanel{Visibility=scene.HasCustomMedia?Visibility.Collapsed:Visibility.Visible};presets=presetPanel;
                Hint(presetPanel,"Включите свою песню — текущий момент и текст появятся в примере.");
                Action(presetPanel, "Показать GTA VI → REVENGE", scene.ShowTransition, "WelcomeReplay");panel.Children.Add(presetPanel);
                break;
            case 2:
                Copy(panel, "Telegram, VK и Discord могут показывать сообщения в острове. Общая лента доступна через «Разделы → Уведомления».");
                ActionAsync(panel, "Подключить уведомления Windows", island.ConnectTelegramNotificationsAsync, "WelcomeConnectNotifications");
                Hint(panel, island.WelcomeNotificationsConnected ? "Приём уведомлений Windows подключён." : "Нужно разрешение Windows. Аккаунты и токены в OSTROVOK не вводятся.");
                var notificationsCard = Group(panel);
                foreach (var source in NotificationSources.All)
                {
                    string id = source.Id;
                    Toggle(notificationsCard, source.Name, settings.NotificationSources.Contains(id), value => { island.SetNotificationSource(id, value); scene.SetNotificationSource(id); }, NotificationBrandIcons.Get(id));
                }
                Hint(panel, "Для веб-версий используется браузер по умолчанию в Windows. Старые сообщения из центра уведомлений не повторяются.");
                notificationsCard.MouseEnter+=(_,_)=>scene.PlayFeature("notifications");
                break;
            case 3:
                Copy(panel, "Двойное Ctrl+C переводит выделенный русский или английский текст. Перевод можно оставить в буфере или сразу вставлять обратно.");
                var clipboardCard = Group(panel);
                clipboardCard.MouseEnter+=(_,_)=>scene.PlayFeature("clipboard");
                Toggle(clipboardCard, "Перевод и история буфера", settings.ClipboardEnabled, island.WelcomeSetClipboard);
                Hint(clipboardCard, "Включите, чтобы переводить по двойному Ctrl+C. История нового текста хранится до закрытия приложения.");
                Toggle(clipboardCard, "Сразу вставлять перевод", settings.AutoPasteDoubleCopy, value => { settings.AutoPasteDoubleCopy = value; island.ApplyPreferences(); });
                Action(panel, "Показать перевод в сценке", scene.PlayTranslation, "WelcomeTranslateDemo");
                Hint(panel, "Сценка использует тестовый текст и не читает ваш буфер. В работе текст для перевода отправляется в Google Translate или MyMemory; история хранится в памяти до закрытия приложения.");
                Feature(panel,"Полка файлов","Перетащите файл на остров. На полке останется ссылка, оригинал останется в своей папке.","M 3,3 L 14,3 L 21,10 L 21,23 L 3,23 Z M 14,3 L 14,10 L 21,10","shelf");
                break;
            case 4:
                Copy(panel, "Оставьте те вкладки, которыми пользуетесь. Их можно вернуть в настройках в любой момент.");
                var tools = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 4, 0, 8) };
                foreach (var (id, name) in MainWindow.CustomTabs)
                {
                    int tab = id;
                    var tile = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
                    toolChecks[id] = Toggle(tile, name, !settings.HiddenTabs.Contains(id), value => { island.WelcomeSetTab(tab, value); scene.SetTools(MainWindow.CustomTabs.Where(x => !settings.HiddenTabs.Contains(x.Id)).Select(x => x.Id)); }); tools.Children.Add(tile);
                }
                panel.Children.Add(tools);
                scene.SetTools(MainWindow.CustomTabs.Where(x => !settings.HiddenTabs.Contains(x.Id)).Select(x => x.Id));
                Section(panel, "Материал острова");
                panel.Children.Add(MaterialSamples.Picker(settings.AdaptiveGlass, glass =>
                {
                    island.ChooseGlass(glass);
                    scene.SetMaterial(glass);
                }));
                island.AddMaterialHint(panel);
                Section(panel, "На этом компьютере");
                var fonts = new ComboBox { ItemsSource = new[] { "Segoe UI", InterfaceFonts.Aminahs }, SelectedItem = settings.InterfaceFont, Margin = new Thickness(0, 8, 0, 10) };
                System.Windows.Automation.AutomationProperties.SetName(fonts, "Шрифт острова"); fonts.SelectionChanged += (_, _) => { if (fonts.SelectedItem is string name) { island.WelcomeSetFont(name); scene.SetFont(name); } }; panel.Children.Add(fonts);
                Toggle(panel, "Запускать вместе с Windows", island.AutostartEnabled, island.SetAutostart);
                Action(panel, "Добавить город для погоды", () => island.WelcomeOpenSettings(2), "WelcomeWeather");
                Hint(panel, "Знакомство можно открыть снова: Настройки → Приложение или меню значка в трее.");
                break;
        }
        panel.Children.Add(status);
        if (animate && IsLoaded) PolishedMotion.Swap(body, () => body.Content = panel, 520, 0);
        else { PolishedMotion.CancelSwap(body); body.Content = panel; }
        if (body.Parent is ScrollViewer scroll) scroll.ScrollToTop();
        back.IsEnabled = step > 0; next.Content = step == 4 ? "Начать работу" : "Далее"; progress.Text = (step + 1) + " / 5";
        for (int i = 0; i < steps.Count; i++) steps[i].Content = new System.Windows.Shapes.Ellipse { Width = i == step ? 8 : 5, Height = i == step ? 8 : 5, Fill = i == step ? Accent : Muted };
    }

    private static void Copy(StackPanel panel, string text) => panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 23, Foreground = Ink, Margin = new Thickness(0, 0, 0, 12) });
    private static void Hint(StackPanel panel, string text) => panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, LineHeight = 19, Foreground = Muted, Margin = new Thickness(0, 6, 0, 8) });
    private static void Section(StackPanel panel, string text) => panel.Children.Add(new TextBlock { Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Ink, Margin = new Thickness(0, 18, 0, 4) });
    private StackPanel Group(StackPanel panel)
    {
        var content = new StackPanel(); panel.Children.Add(new Border { Background = cardColor, CornerRadius = new CornerRadius(6), Padding = new Thickness(14, 4, 14, 10), Margin = new Thickness(0, 8, 0, 12), Child = content }); return content;
    }
    private void Feature(StackPanel panel, string title, string text, string icon,string? feature=null)
    {
        var grid = new Grid(); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) }); grid.ColumnDefinitions.Add(new ColumnDefinition());
        var glyph = new System.Windows.Shapes.Path { Data = Geometry.Parse(icon), Stroke = Accent, StrokeThickness = 1.5, Width = 20, Height = 20, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0), HorizontalAlignment = HorizontalAlignment.Left }; grid.Children.Add(glyph);
        var words = new StackPanel(); words.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Ink, Margin = new Thickness(0, 0, 0, 4) }); words.Children.Add(new TextBlock { Text = text, FontSize = 12, LineHeight = 19, Foreground = Muted, TextWrapping = TextWrapping.Wrap }); Grid.SetColumn(words, 1); grid.Children.Add(words);
        var card=new Border { Background = cardColor, CornerRadius = new CornerRadius(6), Padding = new Thickness(14), Margin = new Thickness(0, 2, 0, 10), Child = grid,Cursor=Cursors.Hand };
        card.MouseEnter+=(_,_)=>scene.PlayFeature(feature??(title.StartsWith("Выберите")?"resize":"expand"));panel.Children.Add(card);
    }
    private static void Action(StackPanel panel, string text, Action action, string id, bool primary = false)
    {
        var button = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 8), Padding = new Thickness(12, 9, 12, 9) };
        if (primary) { button.Style = (Style)Application.Current.FindResource("Primary"); button.Background = Accent; }
        System.Windows.Automation.AutomationProperties.SetAutomationId(button, id); button.Click += (_, _) => action(); panel.Children.Add(button);
    }
    private void ActionAsync(StackPanel panel, string text, Func<Task<string>> action, string id)
    {
        var button = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 8), Style = (Style)Application.Current.FindResource("Primary"), Background = Accent };
        System.Windows.Automation.AutomationProperties.SetAutomationId(button, id);
        button.Click += async (_, _) =>
        {
            int token = revision; button.IsEnabled = false;
            try { if (!App.VerificationMode) { string result = await action(); if (!disposed && token == revision) status.Text = result; } else status.Text = "В режиме проверки подключение не запрашивается."; }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.ExternalException or UnauthorizedAccessException or IOException) { if (!disposed && token == revision) status.Text = "Подключение не завершено. Повторите его в настройках уведомлений."; }
            finally { if (!disposed) button.IsEnabled = true; }
        };
        panel.Children.Add(button);
    }
    private static CheckBox Toggle(StackPanel panel, string text, bool value, Action<bool> change, ImageSource? icon = null)
    {
        var check = new CheckBox { IsChecked = value, Style = (Style)Application.Current.FindResource("SettingsSwitch"), MinHeight = 44, Content = text };
        System.Windows.Automation.AutomationProperties.SetName(check, text);
        if (icon != null)
        {
            check.Tag = "NotificationSource"; var label = new StackPanel { Orientation = Orientation.Horizontal };
            label.Children.Add(new Image { Source = icon, Width = 22, Height = 22, Margin = new Thickness(0, 0, 10, 0) }); label.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center }); check.Content = label;
        }
        check.Click += (_, _) => change(check.IsChecked == true); panel.Children.Add(check); return check;
    }
}
