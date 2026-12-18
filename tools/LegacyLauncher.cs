using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;

[assembly: AssemblyTitle("OSTROVOK")]
[assembly: AssemblyVersion("__VERSION__")]
[assembly: AssemblyFileVersion("__VERSION__")]

internal static class LegacyLauncher
{
    private static void Main(string[] args)
    {
        string folder = AppDomain.CurrentDomain.BaseDirectory;
        string arguments = "";
        Version version;
        if (args.Length == 2 && (args[0] == "--updated" || args[0] == "--update-failed")
            && Version.TryParse(args[1], out version))
            arguments = args[0] + " " + version;
        Process.Start(new ProcessStartInfo(Path.Combine(folder, "OSTROVOK.exe"), arguments)
        {
            WorkingDirectory = folder,
            UseShellExecute = false
        });
    }
}
