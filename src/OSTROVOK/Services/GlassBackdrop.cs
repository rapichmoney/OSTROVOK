using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace OSTROVOK.Services;

// The compositor samples the backdrop. No screen pixels enter the process.
internal sealed class GlassBackdrop
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Accent { internal int State, Flags; internal uint Color; internal int Animation; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Attribute { internal int Id; internal IntPtr Data; internal nuint Size; }
    [DllImport("user32.dll")] private static extern bool SetWindowCompositionAttribute(IntPtr hwnd, ref Attribute attribute);
    [DllImport("dwmapi.dll")] private static extern int DwmIsCompositionEnabled(out bool enabled);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int x,int y,int right,int bottom,int w,int h);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int x,int y,int right,int bottom);
    [DllImport("gdi32.dll")] private static extern int CombineRgn(IntPtr dest,IntPtr first,IntPtr second,int mode);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);

    [StructLayout(LayoutKind.Sequential)]
    private struct BlurMask { internal uint Flags; internal int Enabled; internal IntPtr Region; internal int Transition; }
    [DllImport("dwmapi.dll")] private static extern int DwmEnableBlurBehindWindow(IntPtr hwnd, ref BlurMask mask);
    [DllImport("gdi32.dll")] private static extern bool PtInRegion(IntPtr region,int x,int y);

    private static bool ApplyMask(IntPtr hwnd, IntPtr region)
    {
        var mask = region == IntPtr.Zero ? new BlurMask { Flags = 1 }
            : new BlurMask { Flags = 3, Enabled = 1, Region = region };
        return DwmEnableBlurBehindWindow(hwnd,ref mask) >= 0;
    }

    private static IntPtr CreateMask(int width,int height,int diameter,bool docked)
    {
        // Keep blur one physical pixel inside the antialiased edge.
        var region = CreateRoundRectRgn(1,1,width,height,Math.Max(1,diameter-2),Math.Max(1,diameter-2));
        if (region == IntPtr.Zero || !docked) return region;
        var top = CreateRectRgn(1,0,width-1,diameter/2+1);
        try
        {
            if (top != IntPtr.Zero && CombineRgn(region,region,top,2) != 0) return region;
            DeleteObject(region);
            return IntPtr.Zero;
        }
        finally { if (top != IntPtr.Zero) DeleteObject(top); }
    }

    internal static bool VerifyMask(int scale, bool docked)
    {
        int width=544*scale/100,height=(docked?320:44)*scale/100;
        var mask=CreateMask(width,height,44*scale/100,docked);
        if(mask==IntPtr.Zero) return false;
        try
        {
            return PtInRegion(mask,width/2,height/2) && PtInRegion(mask,2,2)==docked &&
                PtInRegion(mask,width-3,2)==docked && !PtInRegion(mask,2,height-3) &&
                !PtInRegion(mask,width-3,height-3) && !PtInRegion(mask,0,height/2);
        }
        finally { DeleteObject(mask); }
    }

    private (int W,int H,int D,bool Docked) bounds;
    internal bool Active { get; private set; }
    internal bool Failed { get; private set; }
    private bool? compactAvailable;
    internal bool CompactAvailable()
    {
        if (compactAvailable is bool available) return available;
        try { compactAvailable = Supported(); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException
            or IOException or DllNotFoundException or EntryPointNotFoundException) { compactAvailable=false; }
        Failed = !compactAvailable.Value;
        return compactAvailable.Value;
    }
    internal void Retry() { compactAvailable=null; Failed = false; TransparencyDisabled = false; }
    internal bool TransparencyDisabled { get; private set; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint message, IntPtr wParam,
        string lParam, uint flags, uint timeout, out IntPtr result);

    // Only on first use or explicit selection. Never write from a composition callback.
    internal bool PrepareTransparency()
    {
        Retry();
        try
        {
            if (Supported()) return true;
            if (!TransparencyDisabled) return false;
            using var key = Registry.CurrentUser.OpenSubKey(Personalize, writable:true);
            if (key?.GetValue("EnableTransparency") is not 0) return false;
            key.SetValue("EnableTransparency", 1, RegistryValueKind.DWord);
            key.Flush();
            if (key.GetValue("EnableTransparency") is not 1) return false;
            TransparencyDisabled = false;
            _ = Task.Run(() => SendMessageTimeout(new IntPtr(0xffff), 0x001A, IntPtr.Zero,
                "ImmersiveColorSet", 2, 200, out _));
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException
            or IOException or DllNotFoundException or EntryPointNotFoundException) { return false; }
    }
    private const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private bool Supported()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10,0,17763) || SystemParameters.HighContrast ||
            SystemParameters.IsRemoteSession || DwmIsCompositionEnabled(out bool enabled) != 0 || !enabled) return false;
        using var key = Registry.CurrentUser.OpenSubKey(Personalize);
        TransparencyDisabled = key?.GetValue("EnableTransparency") is 0;
        return !TransparencyDisabled;
    }
    private static bool AccentOn(IntPtr hwnd, bool enabled)
    {
        var policy = new Accent { State = enabled ? 3 : 0 };
        var data = new Attribute { Id = 19, Size = (nuint)Marshal.SizeOf<Accent>() };
        data.Data = Marshal.AllocHGlobal((int)data.Size);
        try
        {
            Marshal.StructureToPtr(policy,data.Data,false);
            return SetWindowCompositionAttribute(hwnd,ref data);
        }
        finally { Marshal.FreeHGlobal(data.Data); }
    }
    internal void Update(IntPtr hwnd, bool enabled, int width, int height, int diameter, bool docked)
    {
        if (hwnd == IntPtr.Zero) return;
        if (!enabled)
        {
            if (Active) { ApplyMask(hwnd,IntPtr.Zero); AccentOn(hwnd,false); SetWindowRgn(hwnd,IntPtr.Zero,true); }
            Active=false; bounds=default;
            return;
        }
        if (Failed || width < 1 || height < 1) return;
        diameter = Math.Clamp(diameter,0,Math.Min(width,height));
        var target = (width,height,diameter,docked);
        if (Active && bounds == target) return;
        try
        {
            if (!Active && (!Supported() || !AccentOn(hwnd,true))) { Failed=true; return; }
            Active=true;
            var region = CreateRoundRectRgn(0,0,width+1,height+1,diameter,diameter);
            try
            {
                if (region==IntPtr.Zero) { Failed=true; return; }
                if (docked && diameter>0)
                {
                    var top=CreateRectRgn(0,0,width,diameter/2+1);
                    try { if (top==IntPtr.Zero || CombineRgn(region,region,top,2)==0) { Failed=true; return; } }
                    finally { if(top!=IntPtr.Zero)DeleteObject(top); }
                }
                if(SetWindowRgn(hwnd,region,true)==0) { Failed=true; return; }
                region=IntPtr.Zero; // Windows owns the region after success.
                // The window region clips WPF but the compositor needs its own blur region.
                var mask = CreateMask(width,height,diameter,docked);
                try
                {
                    if (mask == IntPtr.Zero || !ApplyMask(hwnd,mask)) { Failed=true; return; }
                }
                finally { if (mask != IntPtr.Zero) DeleteObject(mask); }
                bounds=target;
            }
            finally { if(region!=IntPtr.Zero)DeleteObject(region); }
        }
        catch(Exception ex) when(ex is EntryPointNotFoundException or DllNotFoundException or UnauthorizedAccessException or System.Security.SecurityException or IOException)
        { Failed=true; }
        finally { if(Failed && Active)Update(hwnd,false,0,0,0,false); }
    }
}
