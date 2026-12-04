using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DesktopIsland;

public partial class MainWindow
{
    private int compactTextRevision;
    private bool compactCaptionStyled;
    private void UpdateCompactText(string text, bool caption = false)
    {
        bool styled=caption&&!string.IsNullOrWhiteSpace(media.Artist);
        if (CompactTrack.Text == text&&compactCaptionStyled==styled) return;
        int revision = ++compactTextRevision;
        bool animate = Motion.Enabled && !expanded && Header.IsVisible && !HasCompactNotification && CompactTrack.Text.Length > 0 && text.Length > 0 && CompactTextContent.ActualWidth > 1 && CompactTextContent.ActualHeight > 1;
        CompactTextSnapshot.BeginAnimation(OpacityProperty, null);
        CompactTextSnapshot.Visibility = Visibility.Collapsed;
        if (animate)
        {
            Motion.ClearContentMotion(CompactTextContent);
            var dpi = VisualTreeHelper.GetDpi(this);
            var image = new RenderTargetBitmap((int)Math.Ceiling(CompactTextContent.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(CompactTextContent.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            image.Render(CompactTextContent); image.Freeze();
            CompactTextSnapshot.Source = image; CompactTextSnapshot.Visibility = Visibility.Visible; CompactTextSnapshot.Opacity = 1;
        }
        CompactTrack.Text = text;compactCaptionStyled=styled;
        if(styled)
        {
            CompactTrack.Inlines.Clear();
            CompactTrack.Inlines.Add(new System.Windows.Documents.Run(media.Title));
            var artistBrush=((Brush)FindResource("Ink")).CloneCurrentValue();artistBrush.Opacity=.42;
            CompactTrack.Inlines.Add(new System.Windows.Documents.Run(" · "+media.Artist){Foreground=artistBrush});
        }
        CompactLyricFill.Visibility = Visibility.Collapsed;
        if (compactReadAlong != null) compactReadAlong.Visibility = Visibility.Collapsed; CompactTrack.Opacity = 1;
        if (animate)
        {
            // Keep both lines on one baseline; delay the incoming layer until the
            // outgoing text has faded, rather than showing two stacked rows.
            CompactTextContent.Opacity=0;
            CompactTextSnapshot.RenderTransform=Transform.Identity;
            Motion.Tween(CompactTextContent,OpacityProperty,1,240,90);
            Motion.Tween(CompactTextSnapshot, OpacityProperty, 0, 110, completed: () =>
            {
                if (revision != compactTextRevision) return;
                CompactTextSnapshot.Source = null; CompactTextSnapshot.Visibility = Visibility.Collapsed;
            });
        }
        else StopCompactTextTransition();
    }
    private void StopCompactTextTransition()
    {
        ++compactTextRevision;
        Motion.ClearContentMotion(CompactTextContent);
        CompactTextSnapshot.BeginAnimation(OpacityProperty, null);
        CompactTextSnapshot.Source = null; CompactTextSnapshot.Visibility = Visibility.Collapsed;
    }
}
