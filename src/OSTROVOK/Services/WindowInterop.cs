using System.Runtime.InteropServices;

namespace OSTROVOK.Services;

internal static class WindowInterop
{
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
    internal static void HideFromAltTab(IntPtr window)
    {
        const int extendedStyle = -20;
        long style = GetWindowLongPtr(window, extendedStyle).ToInt64();
        SetWindowLongPtr(window, extendedStyle, new IntPtr((style | 0x80L) & ~0x40000L));
        SetWindowPos(window, IntPtr.Zero, 0, 0, 0, 0, 0x37);
    }
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    internal static void SetAnimatedBounds(IntPtr window, double left, double top, double width, double height, System.Windows.DpiScale dpi)
    {
        if (window == IntPtr.Zero) return;
        SetWindowPos(window, IntPtr.Zero, (int)Math.Round(left * dpi.DpiScaleX), (int)Math.Round(top * dpi.DpiScaleY),
            (int)Math.Round(width * dpi.DpiScaleX), (int)Math.Round(height * dpi.DpiScaleY), 0x0014);
    }
    public const int ClipboardMessage = 0x031D, HotkeyMessage = 0x0312, HotkeyId = 937;
    [DllImport("user32.dll")] public static extern bool AddClipboardFormatListener(IntPtr window);
    [DllImport("user32.dll")] public static extern bool RemoveClipboardFormatListener(IntPtr window);
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    public static System.Windows.Rect WorkArea(IntPtr own)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        var monitor = MonitorFromWindow(own, 2);
        if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
        {
            var source = System.Windows.Interop.HwndSource.FromHwnd(own);
            var transform = source?.CompositionTarget?.TransformFromDevice ?? System.Windows.Media.Matrix.Identity;
            var topLeft = transform.Transform(new Point(info.Work.Left, info.Work.Top));
            var bottomRight = transform.Transform(new Point(info.Work.Right, info.Work.Bottom));
            return new System.Windows.Rect(topLeft, bottomRight);
        }
        return SystemParameters.WorkArea;
    }
    internal static System.Windows.Rect MonitorArea(IntPtr own)
    {
        var info=new MonitorInfo{Size=Marshal.SizeOf<MonitorInfo>()};
        if(GetMonitorInfo(MonitorFromWindow(own,2),ref info))
        {
            var matrix=System.Windows.Interop.HwndSource.FromHwnd(own)?.CompositionTarget?.TransformFromDevice??System.Windows.Media.Matrix.Identity;
            return new System.Windows.Rect(matrix.Transform(new Point(info.Monitor.Left,info.Monitor.Top)),matrix.Transform(new Point(info.Monitor.Right,info.Monitor.Bottom)));
        }
        return new System.Windows.Rect(0,0,SystemParameters.PrimaryScreenWidth,SystemParameters.PrimaryScreenHeight);
    }
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    internal static IntPtr CaptureForeground()
    {
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero || GetWindowThreadProcessId(foreground, out var processId) == 0) return IntPtr.Zero;
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById((int)processId);
            return IsCaptureProcess(process.ProcessName) ? foreground : IntPtr.Zero;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return IntPtr.Zero;
        }
    }

    private static bool IsCaptureProcess(string name) =>
        name.Equals("SnippingTool", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("ScreenClippingHost", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("ShareX", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Lightshot", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Flameshot", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Greenshot", StringComparison.OrdinalIgnoreCase);

    internal static bool IsTopmost(IntPtr window) => (GetWindowLongPtr(window, -20).ToInt64() & 8) != 0;

    internal static void YieldToCapture(IntPtr window, IntPtr capture)
    {
        const uint noSize = 1, noMove = 2, noActivate = 0x10, noOwnerZOrder = 0x200;
        if (window == capture || !IsAbove(window, capture)) return;
        SetWindowPos(window, capture, 0, 0, 0, 0, noSize | noMove | noActivate | noOwnerZOrder);
    }
    internal static IntPtr FullscreenTarget(IntPtr own)
    {
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero || foreground == own || IsIconic(foreground)) return IntPtr.Zero;
        GetWindowThreadProcessId(foreground, out var process);
        if (process == Environment.ProcessId || !CoversMonitor(own, foreground)) return IntPtr.Zero;
        return foreground;
    }

    internal static bool CoversMonitor(IntPtr own, IntPtr candidate)
    {
        const uint nearest = 2;
        var monitor = MonitorFromWindow(own, nearest);
        if (monitor == IntPtr.Zero || MonitorFromWindow(candidate, nearest) != monitor ||
            !GetWindowRect(candidate, out var bounds)) return false;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return false;
        var screen = info.Monitor;
        if (bounds.Left > screen.Left || bounds.Top > screen.Top ||
            bounds.Right < screen.Right || bounds.Bottom < screen.Bottom) return false;
        var name = new System.Text.StringBuilder(256);
        if (GetClassName(candidate, name, name.Capacity) == 0) return false;
        return name.ToString() is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd");
    }

    internal static bool IsAbove(IntPtr window, IntPtr other)
    {
        const uint previous = 3;
        // Bound the walk in case a window is destroyed or reordered during enumeration.
        for (int i = 0; i < 128; i++)
        {
            window = GetWindow(window, previous);
            if (window == IntPtr.Zero) return true;
            if (window == other) return false;
        }
        return true;
    }

    internal static void RaiseOverlay(IntPtr window, IntPtr target)
    {
        const uint noSize = 1, noMove = 2, noActivate = 0x10, noOwnerZOrder = 0x200;
        if (target == IntPtr.Zero || IsAbove(window, target) || GetForegroundWindow() != target) return;
        // Move only as far as the game. Other topmost windows can stay above both.
        var preceding = GetWindow(target, 3);
        if (preceding == window) return;
        var insertAfter = preceding != IntPtr.Zero && IsTopmost(preceding) ? preceding : new IntPtr(-1);
        SetWindowPos(window, insertAfter, 0, 0, 0, 0, noSize | noMove | noActivate | noOwnerZOrder);
    }

    internal delegate void ForegroundEvent(IntPtr hook, uint eventId, IntPtr hwnd,
        int objectId, int childId, uint threadId, uint eventTime);
    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module,
        ForegroundEvent callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] internal static extern bool UnhookWinEvent(IntPtr hook);
    internal static IntPtr WatchForeground(ForegroundEvent callback)
    {
        const uint foreground = 3, outOfContext = 0;
        return SetWinEventHook(foreground, foreground, IntPtr.Zero, callback, 0, 0, outOfContext);
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, System.Text.StringBuilder text, int capacity);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }
}
