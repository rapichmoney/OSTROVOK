using DesktopIsland.Services;

namespace DesktopIsland;

internal static class ShellInstallationTests
{
    internal static void Run(string root,Action<string,bool,string> check)
    {
        string desktop=Path.Combine(root,"desktop"),programs=Path.Combine(root,"programs"),exe=Environment.ProcessPath!;
        ShellInstallation.Register(exe,desktop,programs);
        foreach(string folder in new[]{desktop,programs})
        {
            string path=Path.Combine(folder,"OSTROVOK.lnk");
            using var link=new NativeShellShortcut(path);
            check("OSTROVOK shortcut resolves from "+Path.GetFileName(folder),File.Exists(path)&&link.TargetPath.Equals(exe,StringComparison.OrdinalIgnoreCase)&&link.Description.Contains("OSTROVOK"),"");
            var written=File.GetLastWriteTimeUtc(path);ShellInstallation.Register(exe,desktop,programs);
            check("shortcut setup is idempotent for "+Path.GetFileName(folder),written==File.GetLastWriteTimeUtc(path),"");
        }
        check("process product and assembly use OSTROVOK",typeof(App).Assembly.GetName().Name=="OSTROVOK"&&System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).ProductName=="OSTROVOK","");
    }
}
