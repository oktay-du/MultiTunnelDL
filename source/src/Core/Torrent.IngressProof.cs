using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal static partial class Torrent
{
    internal static async Task ProveIncomingPeer(Func<CancellationToken, Task<Stream>> accept, Transport observer,
        IPEndPoint endpoint, CancellationToken token)
    {
        byte[] hash = RandomNumberGenerator.GetBytes(20);
        byte[] payload = RandomNumberGenerator.GetBytes(64);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var listen = Answer();
        try
        {
            await using var peer = await Peer.Connect(observer, endpoint, hash, RandomNumberGenerator.GetBytes(20), false, stop.Token);
            await peer.Send([2], stop.Token);
            byte[] received = new byte[payload.Length];
            await peer.Download(0, received, stop.Token, pacer: null, requestWindow: 1);
            if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(received), SHA256.HashData(payload)))
                throw new IOException(I18n.Diagnostic("The bit checksum of the BitTorrent counter-sample is not correct.", "3f306465637f"));
        }
        catch
        {
            await stop.CancelAsync();
            try { await listen; }
            catch (Exception error) when (IsNetwork(error)) { }
            throw;
        }
        await listen;

        async Task Answer()
        {
            var stream = await accept(stop.Token);
            byte[] handshake = new byte[68];
            await stream.ReadExactlyAsync(handshake, stop.Token);
            if (handshake[0] != 19 || !handshake.AsSpan(1, 19).SequenceEqual("BitTorrent protocol"u8) ||
                !handshake.AsSpan(28, 20).SequenceEqual(hash))
                throw new IOException(I18n.Diagnostic("Wrong BitTorrent handshake on the receiving port.", "78557fe3964f"));
            RandomNumberGenerator.Fill(handshake.AsSpan(48, 20));
            await stream.WriteAsync(handshake, stop.Token);
            await stream.WriteAsync(new byte[] { 0, 0, 0, 2, 5, 128 }, stop.Token);
            byte[] interested = new byte[5];
            await stream.ReadExactlyAsync(interested, stop.Token);
            if (interested is not [0, 0, 0, 1, 2]) throw new IOException(I18n.Diagnostic("Unexpected BitTorrent request.", "690a090bf324"));
            await stream.WriteAsync(new byte[] { 0, 0, 0, 1, 1 }, stop.Token);
            byte[] request = new byte[17];
            await stream.ReadExactlyAsync(request, stop.Token);
            if (BinaryPrimitives.ReadInt32BigEndian(request) != 13 || request[4] != 6 ||
                BinaryPrimitives.ReadInt64BigEndian(request.AsSpan(5)) != 0 ||
                BinaryPrimitives.ReadInt32BigEndian(request.AsSpan(13)) != payload.Length)
                throw new IOException(I18n.Diagnostic("Invalid bit request of the BitTorrent counter-sample.", "e6665142ed3d"));
            byte[] reply = new byte[13 + payload.Length];
            BinaryPrimitives.WriteInt32BigEndian(reply, reply.Length - 4);
            reply[4] = 7;
            payload.CopyTo(reply, 13);
            await stream.WriteAsync(reply, stop.Token);
        }
    }
}
