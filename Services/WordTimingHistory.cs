using System.Security.Cryptography;
using System.Text;

namespace DesktopIsland.Services;

internal static class WordTimingHistory
{
    internal static bool Remember(LocalStore store,string trackKey,bool playing)
    {
        string path="timing-played/"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(trackKey)))+".json";
        if(store.Load(path,()=>false))return true;
        if(!playing)return false;
        Directory.CreateDirectory(Path.Combine(store.Root,"timing-played"));
        return store.Save(path,true);
    }
}
