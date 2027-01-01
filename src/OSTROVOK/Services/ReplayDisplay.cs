using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace OSTROVOK.Services;

internal sealed record ReplayDisplay(int Output, string Label)
{
    public override string ToString() => Label;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OutputDesc
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        public int Left, Top, Right, Bottom, Attached, Rotation;
        public IntPtr Monitor;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public int State;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Enumerate(IntPtr self, uint index, out IntPtr item);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Describe(IntPtr self, out OutputDesc description);
    [DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(in Guid iid, out IntPtr factory);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(string name, uint index, ref DisplayDevice device, uint flags);

    private static T Method<T>(IntPtr obj, int index) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), index * IntPtr.Size));

    internal static ReplayDisplay[] EnumerateDisplays()
    {
        var results = new List<ReplayDisplay>();
        if (CreateDXGIFactory1(new Guid("770aae78-f26f-4dba-a829-253c83d1b387"), out var factory) < 0)
            return [new(0, "Основной экран")];
        try
        {
            if (Method<Enumerate>(factory, 12)(factory, 0, out var adapter) < 0)
                return [new(0, "Основной экран")];
            try
            {
                var enumerate = Method<Enumerate>(adapter, 7);
                for (uint index = 0; index < 32 && enumerate(adapter, index, out var output) >= 0; index++)
                {
                    try
                    {
                        if (Method<Describe>(output, 7)(output, out var desc) >= 0 && desc.Attached != 0)
                            results.Add(new((int)index, $"{MonitorName(desc.Name, index)} · {desc.Right-desc.Left} × {desc.Bottom-desc.Top}"));
                    }
                    finally { Marshal.Release(output); }
                }
            }
            finally { Marshal.Release(adapter); }
        }
        finally { Marshal.Release(factory); }
        return results.Count == 0 ? [new(0, "Основной экран")] : results.ToArray();
    }

    private static string MonitorName(string name, uint output)
    {
        var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        if (EnumDisplayDevices(name, 0, ref device, 1))
        {
            string[] parts = device.Id.Split('#');
            if (parts.Length >= 3 && parts[0].EndsWith("DISPLAY", StringComparison.OrdinalIgnoreCase))
            {
                using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\DISPLAY\{parts[1]}\{parts[2]}\Device Parameters");
                if (key?.GetValue("EDID") is byte[] edid && edid.Length >= 126)
                {
                    for (int offset = 54; offset + 18 <= 126; offset += 18)
                    {
                        if (edid[offset] != 0 || edid[offset + 1] != 0 || edid[offset + 2] != 0 || edid[offset + 3] != 0xfc) continue;
                        string friendly = Encoding.ASCII.GetString(edid, offset + 5, 13).Trim('\0', '\n', '\r', ' ');
                        if (friendly.Length > 0) return friendly;
                    }
                }
            }
            if (!string.IsNullOrWhiteSpace(device.Description) &&
                !device.Description.Contains("Generic", StringComparison.OrdinalIgnoreCase))
                return device.Description;
        }
        return $"Экран {output + 1}";
    }
}
