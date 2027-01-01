using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using OSTROVOK.Services;

namespace OSTROVOK;

public partial class MainWindow
{
    private readonly GlassBackdrop backdrop = new();
    internal static bool InitializeMaterial(AppSettings state, bool hadSettings)
    {
        if (!hadSettings || !state.AdaptiveGlass) state.MaterialIntroduced=true;
        return !state.MaterialIntroduced;
    }
    private bool pendingMaterialOffer, materialOffer, previewGlass = true;
    private readonly System.Windows.Threading.DispatcherTimer offerTimeout = new() { Interval = TimeSpan.FromSeconds(18) };
    internal bool ShowingGlass => GlassVisible;
    private event Action? MaterialChanged;
    internal void AddMaterialHint(StackPanel panel)
    {
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12,
            LineHeight = 20, Margin = new Thickness(0, 8, 0, 8) };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        void Refresh()
        {
            hint.Visibility = settings.AdaptiveGlass && (backdrop.Failed || SystemParameters.HighContrast)
                ? Visibility.Visible : Visibility.Collapsed;
            hint.Text = backdrop.TransparencyDisabled
                ? "Чтобы применить Adaptive Glass, включите «Эффекты прозрачности» в Windows → Персонализация → Цвета. Пока остров использует классический материал."
                : "Системное размытие недоступно. Остров использует классический материал.";
        }
        hint.Loaded += (_, _) => { MaterialChanged += Refresh; Refresh(); };
        hint.Unloaded += (_, _) => MaterialChanged -= Refresh;
        Refresh();
        panel.Children.Add(hint);
    }
    private bool CanUseDesktopGlass => !IsolatedMode || App.ReplayPreview;
    private bool GlassVisible => settings.AdaptiveGlass && (demonstration ? previewGlass : expanded ? backdrop.Active : CanUseDesktopGlass && backdrop.CompactAvailable()) && !clipFullscreen;
    private void SyncGlass()
    {
        if (!CanUseDesktopGlass || closing || handle == IntPtr.Zero || (!backdrop.Active && !settings.AdaptiveGlass)) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        double scale = Shell.LayoutTransform.Value.M11;
        backdrop.Update(handle,expanded && settings.AdaptiveGlass && !clipFullscreen && !hiddenByFullscreen && !nativeMove,
            (int)Math.Round(ActualWidth*dpi.DpiScaleX),(int)Math.Round(ActualHeight*dpi.DpiScaleY),
            (int)Math.Round(2*Shell.CornerRadius.BottomLeft*scale*dpi.DpiScaleX),Shell.CornerRadius.TopLeft==0);
    }
    private void GlassSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var before = GlassVisible;
        SyncGlass();
        if (before != GlassVisible) ApplyShellAppearance();
    }
    private void RefreshGlassSupport()
    {
        if (closing || !CanUseDesktopGlass) return;
        backdrop.Update(handle,false,0,0,0,false);
        backdrop.Retry();
        ApplyShellAppearance();
        MaterialChanged?.Invoke();
    }
    internal static Color GlassTone(Color original, byte level, bool tinted)
    {
        // Keep a dark base even over white windows. Tint is deliberately limited.
        double neutral = (original.R + original.G + original.B) / 3d;
        byte Channel(byte c)
        {
            double chroma = tinted ? Math.Clamp((c - neutral) * 1.55, -12, 42) : 0;
            return (byte)Math.Round(level + Math.Min(12, tinted ? neutral * .17 : c * .17) + chroma);
        }
        return Color.FromArgb(175,Channel(original.R),Channel(original.G),(byte)(Channel(original.B)+2));
    }
    private void PrepareGlass(bool explicitSelection)
    {
        if (IsolatedMode || !settings.AdaptiveGlass || (settings.GlassTransparencyChecked && !explicitSelection)) return;
        if (!backdrop.PrepareTransparency()) return;
        settings.GlassTransparencyChecked = true;
        if (!explicitSelection) store.Save("settings.json",settings);
    }
    internal void ChooseGlass(bool value)
    {
        settings.AdaptiveGlass = value;
        settings.MaterialIntroduced = true;
        pendingMaterialOffer = false;
        if(materialOffer) CloseMaterialOffer();
        PrepareGlass(true);
        backdrop.Retry();
        ApplyShellAppearance();
        MaterialChanged?.Invoke();
        if (!demonstration) store.Save("settings.json",settings);
    }
    internal void PreviewMaterial(bool value,bool available)
    {
        if(!demonstration)return;
        settings.AdaptiveGlass=value;
        previewGlass=available;
        ApplyShellAppearance();
    }

    private bool OfferVisible => materialOffer && !UpdateNoticeActive && !DeviceNoticeVisible &&
        !telegramNoticeActive && !(clipboardNoticeActive && settings.ClipboardNotifications);
    private void TryMaterialOffer()
    {
        if (!pendingMaterialOffer || !PlaybackSurfaceVisible || HasCompactNotification || shellMoving ||
            draggingWindow || clipFullscreen || welcome?.IsVisible == true || preferences?.IsVisible == true) return;
        pendingMaterialOffer=false;
        materialOffer=true;
        settings.MaterialIntroduced=true;
        store.Save("settings.json",settings);
        UpdateClipboardNoticeVisibility();
        offerTimeout.Start();
    }
    private void CloseMaterialOffer()
    {
        offerTimeout.Stop();
        materialOffer=false;
        UpdateClipboardNoticeVisibility();
    }
    private void TryGlassClick(object sender,RoutedEventArgs e)
    {
        ChooseGlass(true);
        OpenPreferences(1);
    }
    private void ClassicClick(object sender,RoutedEventArgs e) => ChooseGlass(false);
    private void CloseGlassClick(object sender,RoutedEventArgs e) => CloseMaterialOffer();
    private void RenderMaterialOffer()
    {
        StopTelegramPlaneFlight();
        PolishedMotion.CancelSwap(CompactCardTitle);
        PolishedMotion.CancelSwap(CompactCardText);
        CompactCardTitle.Text=CompactCardText.Text=NoticeQueueCount.Text="";
        CompactCardAction.Visibility=CompactCardIcon.Visibility=NoticeLifetime.Visibility=Visibility.Collapsed;
        CompactCardGhostIcon.Opacity=0;
        compactNoticeSignature="adaptive-glass";
        compactNotificationWidth=430;
    }
}

internal static class MaterialSamples
{
    internal static void DrawBackground(DrawingContext dc, Rect rect)
    {
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(235,236,237)),null,rect);
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(26,28,31)),null,
            new Rect(rect.X+rect.Width/2,rect.Y,rect.Width/2,rect.Height));
    }
    // VisualBrush only contains the WPF surface. A cached, blurred test seam
    // represents the compositor in previews without sampling the desktop.
    private static readonly ImageBrush seam = BuildSeam();
    private static ImageBrush BuildSeam()
    {
        var source = new DrawingVisual();
        using (var dc=source.RenderOpen()) DrawBackground(dc,new Rect(-48,-48,192,112));
        source.Effect=new System.Windows.Media.Effects.BlurEffect { Radius=23 };
        var pixels=new System.Windows.Media.Imaging.RenderTargetBitmap(96,16,96,96,PixelFormats.Pbgra32);
        pixels.Render(source);
        pixels.Freeze();
        var brush=new ImageBrush(pixels);
        brush.Freeze();
        return brush;
    }
    internal static void DrawSample(DrawingContext dc,Rect rect,Rect island,bool glass)
    {
        DrawBackground(dc,rect);
        if(glass) dc.DrawRectangle(seam,null,new Rect(rect.X+rect.Width/2-48,island.Y,96,island.Height));
    }
    internal static FrameworkElement Picker(bool selected,Action<bool> choose)
    {
        var panel=new UniformGrid { Columns=2,Margin=new Thickness(0,8,0,8) };

        foreach(bool glass in new[]{true,false})
        {
            var stack=new StackPanel();
            var option=new RadioButton { Content=glass?"Adaptive Glass":"Классический",IsChecked=selected==glass,
                Foreground=Brushes.White,Margin=new Thickness(0,0,0,6),GroupName="Material" };

            stack.Children.Add(option);
            var sample=new Grid { Height=54,Background=new SolidColorBrush(Color.FromRgb(235,236,237)) };
            sample.ColumnDefinitions.Add(new ColumnDefinition());sample.ColumnDefinitions.Add(new ColumnDefinition());
            var dark=new Border { Background=new SolidColorBrush(Color.FromRgb(26,28,31)) };
            Grid.SetColumn(dark,1);sample.Children.Add(dark);
            var surface=new Border { CornerRadius=new CornerRadius(14),Margin=new Thickness(8,12,8,12),
                Background=new SolidColorBrush(glass?Color.FromArgb(175,22,23,26):Color.FromRgb(28,29,31)),
                Child=new TextBlock { Text="OSTROVOK",Foreground=Brushes.White,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center } };
            Grid.SetColumnSpan(surface,2);sample.Children.Add(surface);stack.Children.Add(sample);
            stack.Margin=new Thickness(0,0,8,0);
            stack.Background=Brushes.Transparent;
            sample.MouseLeftButtonUp+=(_,_)=>option.IsChecked=true;
            option.Checked+=(_,_)=>choose(glass);
            panel.Children.Add(stack);
        }
        return panel;
    }
}
