using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace OSTROVOK;

public partial class MainWindow
{
    private TextBlock[] selectionRows = [];
    private (int Row, int Offset) selectionStart;
    private Point selectionDown;
    private bool selectingLyrics;
    private string selectedLyrics = "";

    private void InitializeLineSelection()
    {
        LyricsScroll.Focusable = true;
        LyricsScroll.FocusVisualStyle = null;
        LyricsLines.PreviewMouseLeftButtonDown += (_, e) =>
        {
            ClearLineSelection();
            selectionRows = lyricViews.Count > 0 ? lyricViews.ToArray()
                : LyricsLines.Children.OfType<StackPanel>().SelectMany(p => p.Children.OfType<TextBlock>()).ToArray();
            if (selectionRows.Length == 0) return;
            selectionDown = e.GetPosition(LyricsLines);
            selectionStart = LinePoint(selectionDown);
            if (!IsActive) Activate();
            LyricsScroll.Focus();
            if (!Mouse.Capture(LyricsLines, CaptureMode.SubTree)) selectionRows = [];
        };
        LyricsLines.PreviewMouseMove += (_, e) =>
        {
            if (!LyricsLines.IsMouseCaptured || selectionRows.Length == 0 || e.LeftButton != MouseButtonState.Pressed) return;
            var point = e.GetPosition(LyricsLines);
            var delta = point - selectionDown;
            if (!selectingLyrics && Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            if (!selectingLyrics)
            {
                selectingLyrics = true;
                BeginManualLyricsScroll();
                LyricsLines.Cursor = Cursors.IBeam;
                LyricsLines.ForceCursor = true;
            }
            lyricSeekHint?.Clear();
            double y = e.GetPosition(LyricsScroll).Y;
            if (y < 0 || y > LyricsScroll.ActualHeight)
                LyricsScroll.ScrollToVerticalOffset(LyricsScroll.VerticalOffset + (y < 0 ? -18 : 18));
            DrawLineSelection(LinePoint(point));
            e.Handled = true;
        };
        LyricsLines.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!LyricsLines.IsMouseCaptured) return;
            if (selectingLyrics)
            {
                e.Handled = true;
                LyricsScroll.Focus();
            }
            LyricsLines.ReleaseMouseCapture();
        };
        LyricsLines.LostMouseCapture += (_, _) =>
        {
            selectionRows = [];
            selectingLyrics = false;
            LyricsLines.ForceCursor = false;
            LyricsLines.Cursor = null;
        };
        LyricsScroll.PreviewKeyDown += (_, e) =>
        {
            if (selectedLyrics.Length == 0) return;
            if (e.Key == Key.Escape) ClearLineSelection();
            if (e.Key != Key.C || Keyboard.Modifiers != ModifierKeys.Control) return;
            e.Handled = true;
            if (!e.IsRepeat) CopyTextEntry(new ClipboardEntry { Text = selectedLyrics });
        };
        LyricsScroll.LostKeyboardFocus += (_, _) => { if (!LyricsScroll.IsKeyboardFocusWithin) ClearLineSelection(); };
        LyricsScroll.IsVisibleChanged += (_, _) => { if (!LyricsScroll.IsVisible) ClearLineSelection(); };
    }

    private void ClearLineSelection()
    {
        if (LyricsLines.IsMouseCaptured) LyricsLines.ReleaseMouseCapture();
        selectedLyrics = "";
        SelectionPaint.Data = null;
    }

    private (int Row, int Offset) LinePoint(Point point)
    {
        for (int i = 0; i < selectionRows.Length; i++)
        {
            var view = selectionRows[i];
            var local = LyricsLines.TranslatePoint(point, view);
            if (local.Y >= view.ActualHeight && i < selectionRows.Length - 1) continue;
            var hit = view.GetPositionFromPoint(local, true);
            int index = hit == null ? 0 : new TextRange(view.ContentStart, hit).Text.Length;
            return (i, Math.Min(index, view.Text.Length));
        }
        return default;
    }

    private void DrawLineSelection((int Row, int Offset) end)
    {
        var start = selectionStart;
        if (start.CompareTo(end) > 0) (start, end) = (end, start);
        var lines = new List<string>();
        var paint = new GeometryGroup();
        for (int i = start.Row; i <= end.Row; i++)
        {
            var view = selectionRows[i];
            int a = i == start.Row ? start.Offset : 0;
            int b = i == end.Row ? end.Offset : view.Text.Length;
            lines.Add(view.Text[a..b]);
            if (a == b) continue;
            var origin = view.TranslatePoint(new Point(), LyricsLines);
            var first = view.ContentStart.GetNextContextPosition(LogicalDirection.Forward);
            if (first == null) continue;
            var cursor = first.GetPositionAtOffset(a);
            var stop = first.GetPositionAtOffset(b);
            while (cursor != null && stop != null && cursor.CompareTo(stop) < 0)
            {
                var next = cursor.GetLineStartPosition(1);
                var edge = next != null && next.CompareTo(stop) < 0 ? next : stop;
                if (edge.CompareTo(cursor) <= 0) break;
                var left = cursor.GetCharacterRect(LogicalDirection.Forward);
                var right = edge.GetCharacterRect(LogicalDirection.Backward);
                if (!left.IsEmpty && !right.IsEmpty)
                {
                    left.Union(right);
                    left.Offset(origin.X, origin.Y);
                    paint.Children.Add(new RectangleGeometry(left));
                }
                cursor = edge;
            }
        }
        SelectionPaint.Data = paint;
        selectedLyrics = string.Join(Environment.NewLine, lines);
    }
}
