using System.Net;

namespace MultiTunnelDL.Core;

internal static partial class Ed2kDiscovery
{
    private const byte Kad2PublishSource = 0x44, Kad2PublishReply = 0x4b;

    internal static async Task<int> PublishKadFile(Ed2kShare share, byte[] user, IPEndPoint ingress, IPEndPoint[] seeds,
        Func<IPEndPoint, CancellationToken, Task<Transport.IProxyDatagrams>> udp, CancellationToken token)
    {
        if (!PublicEndpoint(ingress)) throw new IOException(I18n.Diagnostic("Kad needs a confirmed public IPv4 reception sport.", "8a3054b2065f"));
        var target = KadHash(Convert.FromHexString(share.Digest));
        var contacts = await FindKadContacts(seeds, udp, target, 0x04, token);
        var primary = contacts.Where(contact => contact.Version >= 4).DistinctBy(contact => contact.Endpoint.Address).Take(3);
        var request = BuildKadSourceOffer(target, KadHash(user), (ushort)ingress.Port, checked((uint)share.Size));
        var results = await Task.WhenAll(primary.Select(contact => TryQuery(async ct =>
        {
            var reply = await Exchange(udp, contact.Endpoint, request, Kad2PublishReply, 2, target, ct);
            if (reply.Length is not (19 or 20) || reply[18] > 100) return [];
            var found = await Exchange(udp, contact.Endpoint, KadSourceQuery(target, share.Size), SourcesReply, 18, target, ct);
            return KadPeers(found).Where(peer => peer.Equals(ingress)).ToArray();
        }, token)));
        return results.Count(result => result.Length > 0);
    }

    private static byte[] BuildKadSourceOffer(byte[] target, byte[] source, ushort port, uint size)
    {
        using var packet = new MemoryStream(58);
        using var writer = new BinaryWriter(packet);
        writer.Write(Kad);
        writer.Write(Kad2PublishSource);
        writer.Write(target);
        writer.Write(source);
        writer.Write((byte)3);
        Tag(0x09, 0xff);
        writer.Write((byte)1); // Directly reachable TCP source.
        Tag(0x08, 0xfd);
        writer.Write(port);
        Tag(0x03, 0x02);
        writer.Write(size);
        return packet.ToArray();

        void Tag(byte type, byte name)
        {
            writer.Write(type);
            writer.Write((ushort)1);
            writer.Write(name);
        }
    }
}
