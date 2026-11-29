using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace DesktopIsland.Services;

internal sealed record VpnConnection(string Id,string Name);
internal sealed record VpnTransition(bool Connected,string Name);

internal sealed class VpnConnections
{
    private Dictionary<string,VpnConnection>? previous;
    internal static bool IsVpn(NetworkInterfaceType type,string description)=>
        type==NetworkInterfaceType.Tunnel&&!new[]{"teredo","isatap","6to4"}.Any(x=>description.Contains(x,StringComparison.OrdinalIgnoreCase))||
        new[]{"wireguard","wintun","sing-tun","openvpn","tap-windows","tun2socks","tailscale","vpn"}.Any(x=>description.Contains(x,StringComparison.OrdinalIgnoreCase))||
        type==NetworkInterfaceType.Ppp&&new[]{"ikev2","l2tp","pptp","sstp","vpn"}.Any(x=>description.Contains(x,StringComparison.OrdinalIgnoreCase));

    internal static VpnConnection[] Read()=>NetworkInterface.GetAllNetworkInterfaces()
        .Where(x=>x.OperationalStatus==OperationalStatus.Up&&IsVpn(x.NetworkInterfaceType,x.Description))
        .Where(x=>x.GetIPProperties().UnicastAddresses.Any(a=>a.Address.AddressFamily==AddressFamily.InterNetwork&&!a.Address.ToString().StartsWith("169.254.",StringComparison.Ordinal)))
        .Select(x=>new VpnConnection(x.Id,x.Name)).ToArray();

    internal VpnTransition? Observe(IEnumerable<VpnConnection> connections)
    {
        var current=connections.DistinctBy(x=>x.Id).ToDictionary(x=>x.Id,StringComparer.OrdinalIgnoreCase);
        if(previous==null){previous=current;return null;}
        var arrived=current.Values.Where(x=>!previous.ContainsKey(x.Id)).ToArray();
        var removed=previous?.Values.Where(x=>!current.ContainsKey(x.Id)).ToArray()??[];
        previous=current;
        if(arrived.Length>0)return new(true,string.Join(" · ",arrived.Select(x=>x.Name)));
        if(removed.Length>0)return new(false,string.Join(" · ",removed.Select(x=>x.Name)));
        return null;
    }
}
