using System.Diagnostics;
using System.Runtime.InteropServices;

namespace OSTROVOK.Services;

internal static class ShellInstallation
{
    internal static string InstalledFolder=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","OSTROVOK");
    internal static bool RedirectTemporaryOrLegacy(string[] args)
    {
        string? executable=Environment.ProcessPath;
        if(executable==null)return false;
        string folder=Path.GetDirectoryName(executable)!;
        bool temporary=Path.GetFullPath(folder).StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase);
        if(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar).Equals(Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar),StringComparison.OrdinalIgnoreCase))temporary=false;
        string target=Path.Combine(temporary?InstalledFolder:folder,"OSTROVOK.exe");
        if(!temporary&&!Path.GetFileName(executable).Equals("DesktopIsland.exe",StringComparison.OrdinalIgnoreCase))return false;
        try
        {
            if(temporary)
            {
                Directory.CreateDirectory(InstalledFolder);
                foreach(string file in Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories))
                {
                    if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)continue;
                    string destination=Path.Combine(InstalledFolder,Path.GetRelativePath(folder,file));
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);File.Copy(file,destination,true);
                }
            }
            if(!File.Exists(target)||Path.GetFullPath(executable).Equals(target,StringComparison.OrdinalIgnoreCase))return false;
            string packageScript=Path.Combine(Path.GetDirectoryName(target)!,"Package","Register.ps1");
            if(File.Exists(packageScript))
            {
                try
                {
                    var registration=new ProcessStartInfo("powershell.exe"){UseShellExecute=false,CreateNoWindow=true};
                    foreach(string value in new[]{"-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass","-File",packageScript,"-AppFolder",Path.GetDirectoryName(target)!})registration.ArgumentList.Add(value);
                    using var process=Process.Start(registration);process?.WaitForExit(20000);
                }
                catch(System.ComponentModel.Win32Exception error){App.Diagnostics?.Error(DiagnosticArea.Connections,error);}
            }
            var start=new ProcessStartInfo(target){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(target)!};
            foreach(string argument in args)start.ArgumentList.Add(argument);
            Process.Start(start);return true;
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){App.Diagnostics?.Error(DiagnosticArea.Storage,error);return false;}
    }
    internal static void Register(string executable,string desktop,string programs)
    {
        foreach(string folder in new[]{desktop,programs})
        {
            if(string.IsNullOrEmpty(folder))continue;
            try
            {
                Directory.CreateDirectory(folder);
                string path=Path.Combine(folder,"OSTROVOK.lnk");
                using var link=new NativeShellShortcut(path);
                if(link.TargetPath.Equals(executable,StringComparison.OrdinalIgnoreCase)&&File.Exists(path))continue;
                link.TargetPath=executable;link.WorkingDirectory=Path.GetDirectoryName(executable)!;link.IconLocation=executable+",0";
                link.Description="OSTROVOK — музыка, тексты песен, уведомления и перевод на рабочем столе";
                link.Save();
                foreach(string oldName in new[]{"Desktop Island.lnk","DesktopIsland.lnk"})
                {
                    string old=Path.Combine(folder,oldName);if(!File.Exists(old))continue;
                    using var previous=new NativeShellShortcut(old);
                    if(Path.GetDirectoryName(previous.TargetPath)?.Equals(Path.GetDirectoryName(executable),StringComparison.OrdinalIgnoreCase)==true)File.Delete(old);
                }
            }
            catch(Exception error)when(error is IOException or UnauthorizedAccessException or COMException or ArgumentException or InvalidOperationException){App.Diagnostics?.Error(DiagnosticArea.Storage,error);}
        }
    }
    internal static void RegisterCurrent()
    {
        Register(Environment.ProcessPath!,Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),Environment.GetFolderPath(Environment.SpecialFolder.Programs));
        try
        {
            using var run=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run",true);
            if(run?.GetValue("DesktopIsland") is string||run?.GetValue("OSTROVOK") is string)
            {run!.SetValue("OSTROVOK","\""+Environment.ProcessPath+"\"");run.DeleteValue("DesktopIsland",false);}
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.Security.SecurityException){App.Diagnostics?.Error(DiagnosticArea.Storage,error);}
    }
}
