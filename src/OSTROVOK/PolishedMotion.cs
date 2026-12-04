using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace DesktopIsland;

internal static class PolishedMotion
{
    // Take the current rendered value when interrupting a transition.
    internal static void Color(SolidColorBrush brush, Color target, double duration = 280)
    {
        var from = brush.Color;
        brush.BeginAnimation(SolidColorBrush.ColorProperty, null); brush.Color = target;
        if (Motion.Enabled) brush.BeginAnimation(SolidColorBrush.ColorProperty,
            new ColorAnimation(from, target, TimeSpan.FromMilliseconds(duration)) { FillBehavior = FillBehavior.Stop });
    }

    internal static void Swap(FrameworkElement element, Action change, double duration = 280, double distance = 6)
    {
        if (snapshots.TryGetValue(element, out var previous)) previous.Dispose();
        if (!Motion.Enabled || !element.IsVisible || element.ActualWidth < 1 || element.ActualHeight < 1)
        { change(); return; }
        var layer = AdornerLayer.GetAdornerLayer(element);
        if (layer != null)
        {
            var dpi = VisualTreeHelper.GetDpi(element);
            var bitmap = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(element.ActualWidth * dpi.DpiScaleX)),
                Math.Max(1, (int)Math.Ceiling(element.ActualHeight * dpi.DpiScaleY)), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            bitmap.Render(element); bitmap.Freeze();
            var lease = new SnapshotLease(element, layer, bitmap); snapshots.Add(element, lease);
            Motion.Tween(lease.Snapshot, UIElement.OpacityProperty, 0, duration >= 300 ? 120 : Math.Min(180, duration), completed: lease.Dispose);
        }
        change(); Motion.Enter(element, distance, duration);
        if (duration >= 300) Motion.Tween(element, UIElement.OpacityProperty, 1, duration - 120, 120);
    }
    internal static void FillFromBottom(FrameworkElement element, Action change)
    {
        Swap(element, change, 300, 0);
        if (!Motion.Enabled || element.ActualWidth < 1 || element.ActualHeight < 1) return;
        var clip = new RectangleGeometry(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        element.Clip = clip;
        var reveal = new RectAnimation(new Rect(0, element.ActualHeight, element.ActualWidth, 0), clip.Rect, TimeSpan.FromMilliseconds(300))
        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop };
        reveal.Completed += (_, _) => { if (ReferenceEquals(element.Clip, clip)) element.Clip = null; };
        clip.BeginAnimation(RectangleGeometry.RectProperty, reveal);
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, SnapshotLease> snapshots = new();
    internal static void CancelSwap(FrameworkElement element)
    {
        if (snapshots.TryGetValue(element, out var previous)) previous.Dispose();
        Motion.ClearContentMotion(element);
    }
    internal static int SnapshotCount(FrameworkElement element) => snapshots.TryGetValue(element, out _) ? 1 : 0;
    private sealed class SnapshotLease
    {
        private readonly FrameworkElement element;
        private readonly AdornerLayer layer;
        internal readonly Snapshot Snapshot;
        private bool disposed;
        internal SnapshotLease(FrameworkElement element, AdornerLayer layer, ImageSource bitmap)
        {
            this.element = element; this.layer = layer;
            Snapshot = new Snapshot(element, bitmap); layer.Add(Snapshot);
            element.Unloaded += Unload; element.IsVisibleChanged += Visibility;
        }
        private void Unload(object sender, RoutedEventArgs e) => Dispose();
        private void Visibility(object sender, DependencyPropertyChangedEventArgs e) { if (!element.IsVisible) Dispose(); }
        internal void Dispose()
        {
            if (disposed) return; disposed = true;
            Snapshot.BeginAnimation(UIElement.OpacityProperty, null); layer.Remove(Snapshot);
            element.Unloaded -= Unload; element.IsVisibleChanged -= Visibility;
            if (snapshots.TryGetValue(element, out var current) && ReferenceEquals(current, this)) snapshots.Remove(element);
        }
    }
    private sealed class Snapshot : Adorner
    {
        private readonly ImageSource bitmap;
        private readonly Size capturedSize;
        internal Snapshot(UIElement element, ImageSource bitmap) : base(element)
        { this.bitmap = bitmap; capturedSize = element.RenderSize; IsHitTestVisible = false; }
        protected override void OnRender(DrawingContext drawing)
        {
            drawing.PushClip(new RectangleGeometry(new Rect(AdornedElement.RenderSize)));
            drawing.DrawImage(bitmap, new Rect(capturedSize)); drawing.Pop();
        }
    }

    internal static void Menu(ContextMenu menu) => PopupMotion.Attach(menu);
}
