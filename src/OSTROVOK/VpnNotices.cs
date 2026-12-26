using System.Net.NetworkInformation;
using System.Windows.Threading;
using OSTROVOK.Services;

namespace OSTROVOK;

public partial class MainWindow
{
    private readonly VpnConnections vpnConnections=new();
    private readonly DispatcherTimer vpnPoll=new(){Interval=TimeSpan.FromSeconds(20)};
    private readonly DispatcherTimer vpnDebounce=new(){Interval=TimeSpan.FromMilliseconds(700)};
    private bool vpnScanning;
    private void InitializeVpnNotices()
    {
        vpnPoll.Tick+=async(_,_)=>await ScanVpnAsync();
        vpnDebounce.Tick+=async(_,_)=>{vpnDebounce.Stop();await ScanVpnAsync();};
        NetworkChange.NetworkAddressChanged+=VpnNetworkChanged;
        vpnPoll.Start();_ = ScanVpnAsync();
    }
    private void VpnNetworkChanged(object? sender,EventArgs e)
    {
        if(closing||Dispatcher.HasShutdownStarted)return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{if(!closing){vpnDebounce.Stop();vpnDebounce.Start();}}));
    }
    private async Task ScanVpnAsync()
    {
        if(closing||vpnScanning)return;vpnScanning=true;
        try
        {
            var current=await Task.Run(VpnConnections.Read);
            if(!closing)ApplyVpnSnapshot(current);
        }
        catch(Exception ex) when(ex is NetworkInformationException or InvalidOperationException or UnauthorizedAccessException){App.Diagnostics?.Error(DiagnosticArea.Devices,ex);}
        finally{vpnScanning=false;}
    }
    private void ApplyVpnSnapshot(VpnConnection[] current)
    {
        var change=vpnConnections.Observe(current);
        if(change==null||!settings.VpnNotifications||closing)return;
        volumeNotice = null; bluetoothNotice = null;
        playerBanner = "";
        deviceNoticeVpn=true;deviceNoticeConnected=change.Connected;deviceNoticeName=change.Name;
        deviceNoticeTimer.Stop();deviceNoticeTimer.Interval=TimeSpan.FromSeconds(5);
        deviceNoticeActive=true;deviceNoticeTimer.Start();UpdateClipboardNoticeVisibility();
    }
    private void StopVpnNotices(){vpnPoll.Stop();vpnDebounce.Stop();NetworkChange.NetworkAddressChanged-=VpnNetworkChanged;}
}
