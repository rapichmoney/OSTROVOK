using System.Runtime.InteropServices;
using System.Text;

namespace DesktopIsland.Services;

internal static class DefaultNotificationBrowser
{
    private static string executable="";
    private static long checkedAt;
    internal static string Executable
    {
        get
        {
            if(Environment.TickCount64-checkedAt<30000&&checkedAt!=0)return executable;
            checkedAt=Environment.TickCount64;uint length=2048;var result=new StringBuilder((int)length);
            executable=AssocQueryString(0,2,"https","open",result,ref length)==0?result.ToString():"";
            return executable;
        }
    }
    internal static bool Matches(string appId,string displayName="")
    {
        string path=Executable.ToLowerInvariant(),identity=(appId+" "+displayName).ToLowerInvariant();
        string[] family=path.Contains("yandex")?["yandex","яндекс"]:path.Contains("msedge")?["msedge","microsoftedge","microsoft edge"]:path.Contains("chrome")?["googlechrome","google chrome","chrome"]:path.Contains("firefox")?["firefox"]:path.Contains("brave")?["brave"]:path.Contains("opera")?["opera"]:path.Contains("vivaldi")?["vivaldi"]:[];
        return family.Any(identity.Contains);
    }
    [DllImport("shlwapi.dll",CharSet=CharSet.Unicode)]private static extern int AssocQueryString(uint flags,uint kind,string association,string? verb,StringBuilder result,ref uint length);
}
