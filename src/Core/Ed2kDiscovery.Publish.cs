using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace MultiTunnelDL.Core;

internal static partial class Ed2kDiscovery
{
    private const byte OfferFiles = 0x15, CallbackRequested = 0x35, Reject = 0x05;
    private const uint FirstHighId = 1u << 24;

    internal static async Task PublishLowId(IPEndPoint server, byte[] user, Ed2kShare[] shares,
        Func<IPEndPoint, CancellationToken, Task<Stream>> dial, Action<uint> offered,
        Action<IPEndPoint, byte[]?> callback, CancellationToken token)
    {
        using var connect = CancellationTokenSource.CreateLinkedTokenSource(token);
        connect.CancelAfter(TimeSpan.FromSeconds(20));
        await using var wire = await dial(server, connect.Token);
        await wire.WriteAsync(Frame(Login, BuildLogin(user, publication: true)), connect.Token);
        var (id, serverFlags) = await ReadLowId(wire, connect.Token);
        foreach (var batch in shares.Chunk(40))
            await wire.WriteAsync(Frame(OfferFiles, BuildFileOffer(batch, serverFlags)), connect.Token);
        offered(id);

        using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
        var receive = Listen();
        var keepAlive = KeepAlive();
        try { await await Task.WhenAny(receive, keepAlive); }
        finally
        {
            await session.CancelAsync();
            try { await Task.WhenAll(receive, keepAlive); }
            catch (Exception error) when (error is OperationCanceledException or IOException or
                System.Net.Sockets.SocketException or InvalidDataException) { }
        }

        async Task Listen()
        {
            while (true)
            {
                var (opcode, body) = await ReadServerPacket(wire, session.Token);
                if (opcode == Reject)
                    throw new IOException(I18n.Diagnostic("The eD2k server has refused the sharing connection.", "aeced123ab28"));
                if (opcode == ClientId && (body.Length < 4 || BinaryPrimitives.ReadUInt32LittleEndian(body) != id))
                    throw new IOException(I18n.Diagnostic("The client ID of the eD2k share has changed.", "fe02dbe3d81e"));
                if (opcode == CallbackRequested && ReadCallback(body) is { } request)
                    callback(request.Peer, request.UserHash);
            }
        }

        async Task KeepAlive()
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(4));
            while (await timer.WaitForNextTickAsync(session.Token))
                await wire.WriteAsync(Frame(OfferFiles, new byte[4]), session.Token);
        }
    }

    private static async Task<(uint Id, uint Flags)> ReadLowId(Stream wire, CancellationToken token)
    {
        for (int packet = 0; packet < 32; packet++)
        {
            var (opcode, body) = await ReadServerPacket(wire, token);
            if (opcode == Reject) throw new IOException(I18n.Diagnostic("The eD2k server has refused to register.", "16c7b62acdf3"));
            if (opcode != ClientId || body.Length < 4) continue;
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(body);
            if (id is 0 or >= FirstHighId)
                throw new IOException(I18n.Diagnostic("The eD2k server has not assigned a lowID for callback mode.", "ecd6eac35f58"));
            return (id, body.Length >= 8 ? BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(4)) : 0);
        }
        throw new IOException(I18n.Diagnostic("The eD2k server has not assigned a client ID.", "8d1946f6335a"));
    }

    private static (IPEndPoint Peer, byte[]? UserHash)? ReadCallback(byte[] body)
    {
        if (body.Length is not (6 or 23) || body.Length == 23 && (body[6] & 4) != 0) return null;
        var peer = new IPEndPoint(new IPAddress(body.AsSpan(0, 4)),
            BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(4)));
        return PublicEndpoint(peer) && peer.Port != 53 ? (peer, body.Length == 23 ? body[7..23] : null) : null;
    }

    private static byte[] BuildFileOffer(Ed2kShare[] shares, uint serverFlags)
    {
        bool completeMarker = (serverFlags & 1) != 0;
        bool unicode = (serverFlags & 0x10) != 0;
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write((uint)shares.Length);
        foreach (var share in shares)
        {
            writer.Write(Convert.FromHexString(share.Digest));
            writer.Write(completeMarker ? 0xfbfbfbfbu : 0u);
            writer.Write((ushort)(completeMarker ? 0xfbfb : 0));
            writer.Write(2u);
            byte[] name = (unicode ? Encoding.UTF8 : Encoding.Latin1).GetBytes(share.Name);
            writer.Write((byte)2);
            writer.Write((ushort)1);
            writer.Write((byte)1); // Filename.
            writer.Write((ushort)name.Length);
            writer.Write(name);
            writer.Write((byte)3);
            writer.Write((ushort)1);
            writer.Write((byte)2); // File size.
            writer.Write(checked((uint)share.Size));
        }
        if (bytes.Length >= MaxPacket) throw new FormatException(I18n.Diagnostic("The eD2k share list is too large for a server package.", "ac795566e42a"));
        return bytes.ToArray();
    }
}
