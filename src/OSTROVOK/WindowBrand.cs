using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace DesktopIsland;

internal sealed class WindowBrand : IDisposable
{
    internal static void InitializeProcess()
    {
        string id = "rapichmoney.OSTROVOK";
        try { id = Windows.ApplicationModel.Package.Current.Id.FamilyName + "!App"; } catch (Exception ex) when (ex is InvalidOperationException or COMException) { }
        SetCurrentProcessExplicitAppUserModelID(id);
    }
    private static readonly Lazy<System.Drawing.Icon> processSmall=new(()=>ReadIcon(16));
    private static readonly Lazy<System.Drawing.Icon> processLarge=new(()=>ReadIcon(32));
    internal static IntPtr SmallIconHandle=>processSmall.Value.Handle;
    internal static IntPtr LargeIconHandle=>processLarge.Value.Handle;
    private static System.Drawing.Icon ReadIcon(int size)
    {
        using var stream=typeof(App).Assembly.GetManifestResourceStream("DesktopIsland.Assets.Brand.ostrovok.ico")!;
        using var icon=new System.Drawing.Icon(stream);return new System.Drawing.Icon(icon,size,size);
    }
    private readonly Window window;
    private bool disposed;
    private static string? taskbarIcon;
    internal static string TaskbarIconPath
    {
        get
        {
            if (taskbarIcon != null) return taskbarIcon;
            using var resource = typeof(App).Assembly.GetManifestResourceStream("DesktopIsland.Assets.Brand.ostrovok.ico")!;
            using var memory = new MemoryStream(); resource.CopyTo(memory); byte[] bytes = memory.ToArray();
            string name = "ostrovok-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))[..16] + ".ico";
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopIsland", "Brand");
            Directory.CreateDirectory(folder); string path = Path.Combine(folder, name);
            if (!File.Exists(path) || !File.ReadAllBytes(path).SequenceEqual(bytes)) File.WriteAllBytes(path, bytes);
            return taskbarIcon = path;
        }
    }
    internal WindowBrand(Window window,bool showInTaskbar=true)
    {
        this.window = window;
        window.Icon = MainWindow.BrandIcon;if(showInTaskbar)window.ShowInTaskbar = true;
        window.SourceInitialized += Apply; window.Loaded += Apply;
        window.Closing += ClearTaskbar;
        window.Closed += (_, _) => Dispose();
    }
    private void Apply(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        ApplyNativeIcons(handle);
        try { Services.TaskbarIdentity.Apply(handle, TaskbarIconPath); }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException) { }
    }
    internal static void ApplyNativeIcons(IntPtr handle)
    {
        SendMessage(handle,0x80,IntPtr.Zero,SmallIconHandle);SendMessage(handle,0x80,new IntPtr(1),LargeIconHandle);
        SetClassLongPtr(handle,-14,LargeIconHandle);SetClassLongPtr(handle,-34,SmallIconHandle);
    }
    internal static bool NativeClassIconsPresent(Window window)
    {
        var handle=new WindowInteropHelper(window).Handle;
        return handle!=IntPtr.Zero&&GetClassLongPtr(handle,-14)==LargeIconHandle&&GetClassLongPtr(handle,-34)==SmallIconHandle;
    }
    private void ClearTaskbar(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var handle = new WindowInteropHelper(window).Handle; if (handle == IntPtr.Zero) return;
        try { Services.TaskbarIdentity.Clear(handle); } catch (COMException) { }
    }
    internal static bool NativeIconsPresent(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        return handle != IntPtr.Zero && SendMessage(handle, 0x7F, IntPtr.Zero, IntPtr.Zero) != IntPtr.Zero && SendMessage(handle, 0x7F, new IntPtr(1), IntPtr.Zero) != IntPtr.Zero;
    }
    public void Dispose()
    { if (disposed) return; disposed = true; window.SourceInitialized -= Apply; window.Loaded -= Apply; window.Closing -= ClearTaskbar; }
    [DllImport("user32.dll",EntryPoint="SetClassLongPtrW")]private static extern IntPtr SetClassLongPtr(IntPtr handle,int index,IntPtr value);
    [DllImport("user32.dll",EntryPoint="GetClassLongPtrW")]private static extern IntPtr GetClassLongPtr(IntPtr handle,int index);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr handle, uint message, IntPtr parameter, IntPtr value);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
}
