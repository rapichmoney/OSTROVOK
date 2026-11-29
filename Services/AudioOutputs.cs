using System.Runtime.InteropServices;

namespace DesktopIsland.Services;

internal sealed record AudioOutput(string Id,string Name,bool Selected);

internal static class AudioOutputs
{
    internal static Task<AudioOutput[]> ListAsync()=>Task.Run(()=>
    {
        using var enumeration=new NAudio.CoreAudioApi.MMDeviceEnumerator();
        string? currentId=null;
        try{using var current=enumeration.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render,NAudio.CoreAudioApi.Role.Multimedia);currentId=current.ID;}
        catch(COMException){ }
        var result=new List<AudioOutput>();
        foreach(var endpoint in enumeration.EnumerateAudioEndPoints(NAudio.CoreAudioApi.DataFlow.Render,NAudio.CoreAudioApi.DeviceState.Active))
        {
            using(endpoint)result.Add(new(endpoint.ID,endpoint.FriendlyName,endpoint.ID==currentId));
        }
        return result.OrderByDescending(x=>x.Selected).ThenBy(x=>x.Name).ToArray();
    });

    internal static bool Select(string id)
    {
        object? policy=null;
        try
        {
            using var enumeration=new NAudio.CoreAudioApi.MMDeviceEnumerator();
            using var console=enumeration.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render,NAudio.CoreAudioApi.Role.Console);
            using var multimedia=enumeration.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render,NAudio.CoreAudioApi.Role.Multimedia);
            policy=Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9"))!);
            var config=(IPolicyConfig)policy!;
            try{Marshal.ThrowExceptionForHR(config.SetDefaultEndpoint(id,0));Marshal.ThrowExceptionForHR(config.SetDefaultEndpoint(id,1));}
            catch(COMException){config.SetDefaultEndpoint(console.ID,0);config.SetDefaultEndpoint(multimedia.ID,1);throw;}
            return true;
        }
        catch(Exception ex) when(ex is COMException or InvalidCastException){return false;}
        finally{if(policy!=null&&Marshal.IsComObject(policy))Marshal.ReleaseComObject(policy);}
    }

    [ComImport,Guid("F8679F50-850A-41CF-9C72-430F290290C8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig]int GetMixFormat(IntPtr device,IntPtr format);
        [PreserveSig]int GetDeviceFormat(IntPtr device,int def,IntPtr format);
        [PreserveSig]int ResetDeviceFormat(IntPtr device);
        [PreserveSig]int SetDeviceFormat(IntPtr device,IntPtr endpoint,IntPtr mix);
        [PreserveSig]int GetProcessingPeriod(IntPtr device,int def,IntPtr period,IntPtr minimum);
        [PreserveSig]int SetProcessingPeriod(IntPtr device,IntPtr period);
        [PreserveSig]int GetShareMode(IntPtr device,IntPtr mode);
        [PreserveSig]int SetShareMode(IntPtr device,IntPtr mode);
        [PreserveSig]int GetPropertyValue(IntPtr device,IntPtr key,IntPtr value);
        [PreserveSig]int SetPropertyValue(IntPtr device,IntPtr key,IntPtr value);
        [PreserveSig]int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)]string id,int role);
        [PreserveSig]int SetEndpointVisibility(IntPtr device,int visible);
    }
}
