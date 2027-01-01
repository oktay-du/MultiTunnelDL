using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed partial class Transport
{
    private sealed partial class WindowsVpnNetwork
    {
        internal Task<IPAddress[]?> ResolveWithAdapterDns(string host, CancellationToken token, IPAddress[]? available = null)
        {
            available ??= SupportedAddresses([DnsV4, DnsV6]);
            var families = available.Select(address => address.AddressFamily).ToHashSet();
            var servers = AdapterProperties().DnsAddresses.Where(address => families.Contains(address.AddressFamily) &&
                !IPAddress.IsLoopback(address) && !address.Equals(IPAddress.Any) && !address.Equals(IPAddress.IPv6Any) &&
                !address.IsIPv4MappedToIPv6).Take(3).ToArray();
            if (servers.Length == 0) return Task.FromResult<IPAddress[]?>(null);
            return WindowsAdapterDnsAnswers(available, (kind, ct) => QueryAdapterDns(host, kind, servers, ct), token);
        }

        private async Task<IPAddress[]?> QueryAdapterDns(string host, ushort type, IPAddress[] servers, CancellationToken token)
        {
            var query = new byte[12];
            BinaryPrimitives.WriteUInt16BigEndian(query, (ushort)RandomNumberGenerator.GetInt32(65536));
            query[2] = 1; // Recursion desired.
            query[5] = 1; // One question.
            var name = new IdnMapping().GetAscii(host);
            if (name.Length > 253) throw new IOException(I18n.Diagnostic("The DNS name is too long.", "5e22e930b234"));
            var message = new List<byte>(query);
            foreach (var label in name.Split('.'))
            {
                if (label.Length is < 1 or > 63) throw new IOException(I18n.Diagnostic("Invalid DNS name.", "ae6a9f054a9e"));
                message.Add((byte)label.Length);
                message.AddRange(Encoding.ASCII.GetBytes(label));
            }
            message.AddRange([0, 0, (byte)type, 0, 1]); // Root, record type, Internet class.
            query = message.ToArray();

            foreach (var server in servers)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromMilliseconds(900));
                try
                {
                    OfflineTestGuard.RequireLive();
                    using var socket = new Socket(server.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
                    Bind(socket, server);
                    await socket.ConnectAsync(new IPEndPoint(server, 53), timeout.Token);
                    await socket.SendAsync(query, SocketFlags.None, timeout.Token);
                    var response = new byte[512];
                    int size = await socket.ReceiveAsync(response, SocketFlags.None, timeout.Token);
                    var records = ReadDnsReply(response.AsSpan(0, size), query, type);
                    if (records is not null) return records;
                }
                catch (Exception error) when (error is SocketException or IOException || error is OperationCanceledException && !token.IsCancellationRequested) { }
            }
            return null;
        }

        private static IPAddress[]? ReadDnsReply(ReadOnlySpan<byte> response, ReadOnlySpan<byte> query, ushort type)
        {
            if (response.Length < query.Length || !response[..2].SequenceEqual(query[..2]) ||
                (response[2] & 0xfa) != 0x80 || response[4] != 0 || response[5] != 1 ||
                !Ascii.EqualsIgnoreCase(response[12..query.Length], query[12..])) return null;
            int code = response[3] & 15;
            if (code == 3) return [];
            if (code != 0) return null;
            int remaining = BinaryPrimitives.ReadUInt16BigEndian(response[6..]);
            int offset = query.Length;
            var addresses = new List<IPAddress>();
            while (remaining-- > 0)
            {
                if (!SkipDnsName(response, ref offset) || offset + 10 > response.Length) return null;
                var record = response[offset..];
                int size = BinaryPrimitives.ReadUInt16BigEndian(record[8..]);
                offset += 10;
                if (offset + size > response.Length) return null;
                if (BinaryPrimitives.ReadUInt16BigEndian(record) == type &&
                    BinaryPrimitives.ReadUInt16BigEndian(record[2..]) == 1 && size == (type == 1 ? 4 : 16))
                {
                    var address = new IPAddress(response.Slice(offset, size));
                    if (!IPAddress.IsLoopback(address) && !address.IsIPv4MappedToIPv6) addresses.Add(address);
                }
                offset += size;
            }
            return addresses.ToArray();
        }

        private static bool SkipDnsName(ReadOnlySpan<byte> data, ref int offset)
        {
            while (offset < data.Length)
            {
                int length = data[offset++];
                if (length == 0) return true;
                if ((length & 0xc0) == 0xc0)
                {
                    if (offset >= data.Length) return false;
                    int pointer = ((length & 63) << 8) | data[offset++];
                    return pointer >= 12 && pointer < offset - 2;
                }
                if (length > 63 || offset + length > data.Length) return false;
                offset += length;
            }
            return false;
        }
    }
}
