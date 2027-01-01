using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using MultiTunnelDL.Core;

internal static class AdapterIpFamilyChecks
{
    internal static void Run()
    {
        if (Transport.WindowsAdapterIndex(() => 7) != 7 ||
            Transport.WindowsAdapterIndex(() => throw new NetworkInformationException((int)SocketError.ProtocolNotSupported)) != 0 ||
            Transport.WindowsAdapterIndex(() => throw new NetworkInformationException((int)SocketError.ProtocolFamilyNotSupported)) != 0 ||
            Transport.WindowsAdapterIndex(() => throw new NetworkInformationException((int)SocketError.AddressFamilyNotSupported)) != 0)
            throw new InvalidOperationException("Missing IP families must leave available adapter indexes intact.");

        var permissionError = new NetworkInformationException(5);
        try
        {
            _ = Transport.WindowsAdapterIndex(() => throw permissionError);
            throw new InvalidOperationException("Unexpected Windows adapter errors must remain visible.");
        }
        catch (IOException error) when (ReferenceEquals(error.InnerException, permissionError)) { }
        var ipv6 = IPAddress.Parse("2001:db8::123");
        var ipv4 = IPAddress.Parse("192.0.2.42");
        var mixed = new[] { ipv6, ipv4 };
        var ipv4Only = Transport.AddressesForWindowsAdapter(mixed, family =>
            family == AddressFamily.InterNetwork ? 7 : throw new NetworkInformationException(10043));
        if (!ipv4Only.SequenceEqual([ipv4]) ||
            !Transport.AddressesForWindowsAdapter(mixed, _ => 7).SequenceEqual(mixed) ||
            Transport.AddressesForWindowsAdapter(mixed, _ => 0).Length != 0)
            throw new InvalidOperationException("Only addresses supported by the selected adapter may reach the dialer.");
        var result = Transport.WindowsAdapterDnsAnswers(ipv4Only, (kind, _) =>
        {
            if (kind != 1) throw new InvalidOperationException("An IPv4-only adapter requested an AAAA record.");
            return Task.FromResult<IPAddress[]?>([ipv4, ipv6]);
        }, default).GetAwaiter().GetResult();
        if (result is null || !result.SequenceEqual([ipv4]))
            throw new InvalidOperationException("The IPv4-only adapter kept an unsupported response record.");
        var partial = Transport.WindowsAdapterDnsAnswers(mixed, (kind, _) => kind == 28
            ? Task.FromException<IPAddress[]?>(new HttpRequestException("Unavailable test server."))
            : Task.FromResult<IPAddress[]?>([ipv4]), default).GetAwaiter().GetResult();
        if (partial is null || !partial.SequenceEqual([ipv4]))
            throw new InvalidOperationException("An AAAA lookup failure discarded the usable A answer.");
        Console.WriteLine("Windows adapter family detection, scoped DNS requests and surviving IPv4 records verified without opening a socket.");
    }
}
