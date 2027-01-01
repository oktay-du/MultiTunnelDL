using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace MultiTunnelDL.Core;

internal sealed partial class Transport
{
    internal Socket OpenWindowsVpnPeerListener(int port)
    {
        if (windowsVpn is null)
            throw new IOException(I18n.Diagnostic("The peer input requires an existing TCP port forwarding to the protected Windows VPN.", "3ad982bb5956"));
        return windowsVpn.BindForwardedPeerSocket(port, udp: false).Socket;
    }

    internal (Socket Socket, int InterfaceIndex) OpenWindowsVpnPeerDatagramListener(int port)
    {
        if (windowsVpn is null)
            throw new IOException(I18n.Diagnostic("The UDP input requires an existing port forwarding to the protected Windows VPN.", "8d97485f77e8"));
        return windowsVpn.BindForwardedPeerSocket(port, udp: true);
    }

    private sealed partial class WindowsVpnNetwork
    {
        internal (Socket Socket, int InterfaceIndex) BindForwardedPeerSocket(int port, bool udp)
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
            var properties = AdapterProperties();
            var local = properties.UnicastAddresses.FirstOrDefault(entry =>
                entry.Address.AddressFamily == AddressFamily.InterNetwork &&
                OperatingSystem.IsWindows() && entry.DuplicateAddressDetectionState == DuplicateAddressDetectionState.Preferred &&
                !IPAddress.IsLoopback(entry.Address) && !entry.Address.Equals(IPAddress.Any))?.Address
                ?? throw new IOException(I18n.Diagnostic("The protected Windows VPN adapter does not have an active IPv4 address.", "0ff2545b88b5"));
            int index = InterfaceIndex(properties, v4: true);
            OfflineTestGuard.RequireLive();
            var socket = udp
                ? new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)
                : new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                socket.ExclusiveAddressUse = true;
                Bind(socket, local);
                socket.Bind(new IPEndPoint(local, port));
                if (udp) socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.PacketInformation, true);
                else socket.Listen(8);
                return (socket, index);
            }
            catch { socket.Dispose(); throw; }
        }
    }
}
