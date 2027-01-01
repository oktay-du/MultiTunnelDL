using System.Buffers.Binary;
using System.ComponentModel;
using System.Net;
using System.Runtime.InteropServices;

internal static class WindowsApplicationDns
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Settings
    {
        public uint Version;
        public ulong Flags;
    }

    [DllImport("dnsapi.dll", ExactSpelling = true)]
    private static extern uint DnsSetApplicationSettings(uint count, byte[] servers, in Settings settings);

    [DllImport("dnsapi.dll", ExactSpelling = true)]
    private static extern uint DnsGetApplicationSettings(out uint count, out IntPtr servers, ref Settings settings);

    [DllImport("dnsapi.dll", ExactSpelling = true)]
    private static extern void DnsFreeCustomServers(ref uint count, ref IntPtr servers);

    internal static void UseExclusiveIpv4Resolver(IPAddress address, ushort port = 0)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) || IntPtr.Size != 8)
            throw new PlatformNotSupportedException("This Windows DNS configuration requires 64-bit Windows 11.");
        // DNS_CUSTOM_SERVER on x64, followed by its union containing sockaddr_in.
        var server = new byte[56];
        BinaryPrimitives.WriteUInt32LittleEndian(server, 1); // DNS_CUSTOM_SERVER_TYPE_UDP
        BinaryPrimitives.WriteUInt16LittleEndian(server.AsSpan(24), 2); // AF_INET
        BinaryPrimitives.WriteUInt16BigEndian(server.AsSpan(26), port);
        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            throw new ArgumentException("An IPv4 resolver is required.", nameof(address));
        address.GetAddressBytes().CopyTo(server, 28);
        Check(DnsSetApplicationSettings(1, server, new Settings { Version = 1, Flags = 1 }));
    }

    internal static bool HasExclusiveResolver()
    {
        var settings = new Settings { Version = 1 };
        uint result = DnsGetApplicationSettings(out uint count, out var servers, ref settings);
        try
        {
            Check(result);
            return count == 1 && (settings.Flags & 1) != 0;
        }
        finally { if (servers != IntPtr.Zero) DnsFreeCustomServers(ref count, ref servers); }
    }

    private static void Check(uint status)
    {
        if (status != 0) throw new Win32Exception(unchecked((int)status));
    }
}
