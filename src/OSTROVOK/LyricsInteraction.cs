using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace OSTROVOK;

public partial class MainWindow
{
    private bool manualLyricsScroll;
    private string lyricsScrollOwner = "";
    private bool collapseUntilPointerLeaves;
    private void InitializeLyricsInteraction()
    {
        InitializeLineSelection();
        LyricsScroll.AddHandler(PreviewMouseWheelEvent, new MouseWheelEventHandler(ScrollLyricsManually), true);
        LyricsScroll.AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((_, e) =>
        {
            if (IsLyricsScrollbarHit(e.OriginalSource as DependencyObject)) BeginManualLyricsScroll();
        }), true);
        LyricsScroll.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => BeginManualLyricsScroll()), true);
        LyricsScroll.PreviewKeyDown += (_, e) => { if (e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End) BeginManualLyricsScroll(); };
    }
    private bool IsLyricsScrollbarHit(DependencyObject? node)
    {
        while (node != null && node != LyricsScroll)
        {
            if (node is ScrollBar) return true;
            // WPF can promote TextBlock text to a Run after a selection.
            node = node is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }
        return false;
    }

    private void BeginManualLyricsScroll()
    {
        manualLyricsScroll = true; lyricsScrollOwner = CurrentVisualKey;
        LyricMotion.Stop(LyricsScroll); FollowLyricsButton.Visibility = Visibility.Visible;
    }
    private void ScrollLyricsManually(object sender, MouseWheelEventArgs e)
    {
        if (LyricsScroll.ScrollableHeight <= 0) return;
        BeginManualLyricsScroll();
        double step = SystemParameters.WheelScrollLines < 0 ? LyricsScroll.ViewportHeight * .8 : Math.Max(1, SystemParameters.WheelScrollLines) * 16;
        LyricsScroll.ScrollToVerticalOffset(Math.Clamp(LyricsScroll.VerticalOffset - e.Delta / 120d * step, 0, LyricsScroll.ScrollableHeight));
        e.Handled = true;
    }
    private void ResumeLyricsFollow(object sender, RoutedEventArgs e)
    {
        ClearLineSelection();
        manualLyricsScroll = false; FollowLyricsButton.Visibility = Visibility.Collapsed;
        QueueCurrentLyricScroll(true);
    }
    private void PrepareLyricsScrollForTrack()
    {
        if (lyricsScrollOwner == CurrentVisualKey && manualLyricsScroll) return;
        lyricsScrollOwner = CurrentVisualKey; manualLyricsScroll = false; FollowLyricsButton.Visibility = Visibility.Collapsed;
    }
    private void CollapseFromPlayerTab(object sender, MouseButtonEventArgs e)
    {
        if (!expanded) return;
        MinimizeIsland(); collapseUntilPointerLeaves = true; e.Handled = true;
    }
}
