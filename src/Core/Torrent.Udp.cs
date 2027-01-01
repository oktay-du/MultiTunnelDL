using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal static partial class Torrent
{
    private static async Task AnnounceUdp(Transport transport, Uri tracker, byte[] hash, byte[] id,
        long length, List<IPEndPoint> peers, CancellationToken token, bool started = true, long downloaded = 0,
        int listenPort = 0, long uploaded = 0, bool stopped = false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(14));
        using var channel = await transport.OpenTrackerDatagrams(tracker.IdnHost, tracker.Port, timeout.Token);

        var connected = await ConnectUdpTracker(channel, timeout.Token);

        byte[] urlData = tracker.PathAndQuery is "/" ? [] : Encoding.ASCII.GetBytes(tracker.PathAndQuery);
        if (urlData.Length > 255) throw new IOException(I18n.Diagnostic("The UDP tracker URL exceeds the length limit.", "6c6a85a78292"));
        var announce = new byte[98 + (urlData.Length == 0 ? 0 : urlData.Length + 2)];
        connected.AsSpan(8, 8).CopyTo(announce);
        uint transaction = TransactionId();
        BinaryPrimitives.WriteUInt32BigEndian(announce.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt32BigEndian(announce.AsSpan(12), transaction);
        hash.CopyTo(announce, 16);
        id.CopyTo(announce, 36);
        BinaryPrimitives.WriteInt64BigEndian(announce.AsSpan(56), downloaded);
        BinaryPrimitives.WriteInt64BigEndian(announce.AsSpan(64), length);
        BinaryPrimitives.WriteInt64BigEndian(announce.AsSpan(72), uploaded);
        BinaryPrimitives.WriteUInt32BigEndian(announce.AsSpan(80), stopped ? 3u : started ? 2u : 0u);
        BinaryPrimitives.WriteUInt32BigEndian(announce.AsSpan(88), TransactionId());
        BinaryPrimitives.WriteInt32BigEndian(announce.AsSpan(92), stopped ? 0 : 50);
        BinaryPrimitives.WriteUInt16BigEndian(announce.AsSpan(96), (ushort)listenPort);
        if (urlData.Length > 0)
        {
            announce[98] = 2; // BEP 41 URLData.
            announce[99] = (byte)urlData.Length;
            urlData.CopyTo(announce, 100);
        }

        var answer = await channel.Exchange(announce, transaction, timeout.Token);
        CheckUdpTrackerReply(answer, 1, transaction, 20);
        var addressSize = tracker.HostNameType == UriHostNameType.IPv6 ? 16 : 4;
        if ((answer.Length - 20) % (addressSize + 2) != 0)
            throw new IOException(I18n.Diagnostic("The compact UDP tracker response contains invalid peer data.", "28d8b32fdc04"));
        ParsePeers(answer.AsSpan(20), addressSize, peers);
    }

    internal static async Task<byte[]> ConnectUdpTracker(Transport.ITrackerDatagrams channel, CancellationToken token)
    {
        var connect = new byte[16];
        BinaryPrimitives.WriteUInt64BigEndian(connect, 0x41727101980);
        uint transaction = TransactionId();
        BinaryPrimitives.WriteUInt32BigEndian(connect.AsSpan(12), transaction);
        var connected = await channel.Exchange(connect, transaction, token);
        CheckUdpTrackerReply(connected, 0, transaction, 16);
        return connected;
    }

    private static uint TransactionId() => BinaryPrimitives.ReadUInt32BigEndian(RandomNumberGenerator.GetBytes(4));

    private static void CheckUdpTrackerReply(byte[] data, uint action, uint transaction, int minimumLength)
    {
        if (data.Length < minimumLength || BinaryPrimitives.ReadUInt32BigEndian(data) != action ||
            BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4)) != transaction)
            throw new IOException(I18n.Diagnostic("The UDP tracker has rejected the request or provided an invalid response.", "1ce88aa2171d"));
    }
}
