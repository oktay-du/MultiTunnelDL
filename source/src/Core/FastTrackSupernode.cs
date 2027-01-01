using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record FastTrackConnection(string Endpoint, string Network, uint CipherMode, string? Route = null,
    bool Pong = false, FastTrackNodeOffer[]? ReportedNodes = null)
{
    public DateTimeOffset? EstablishedAt { get; init; }
    public string? RouteId { get; init; }
    public string? RouteName { get; init; }
}
public sealed record FastTrackSearchReport(FastTrackConnection Connection, FastTrackPeerFile[] Files, bool Completed,
    bool Limited, string Detail);

internal sealed class FastTrackSupernode(Stream peer, FastTrackCodec codec)
{
    private readonly byte[] buffer = new byte[4096];
    private readonly Dictionary<string, FastTrackNodeOffer> nodes = new(StringComparer.Ordinal);
    private uint sendState = FastTrackWire.InitialHeaderState, receiveState = FastTrackWire.InitialHeaderState;
    private int buffered, position;
    private bool pong;
    internal FastTrackConnection Connection { get; private set; } = new("", "", 0);

    internal void RecordRoute(RouteServiceChoice route) => Connection = Connection with { RouteId = route.Id, RouteName = route.Name };

    internal FastTrackConnection Report() => Connection with
    {
        Pong = pong,
        ReportedNodes = [.. nodes.Values.OrderBy(node => node.MinutesAgo).ThenBy(node => node.Endpoint, StringComparer.Ordinal)]
    };

    internal static async Task<FastTrackSupernode> Connect(Stream stream, FastTrackCodec codec, IPEndPoint endpoint,
        string nickname, string route, CancellationToken token)
    {
        uint seed = BinaryPrimitives.ReadUInt32LittleEndian(RandomNumberGenerator.GetBytes(4));
        uint encoded = await codec.Offer(seed, token);
        byte[] greeting = new byte[12];
        BinaryPrimitives.WriteUInt32BigEndian(greeting, 0xfa00b62b);
        BinaryPrimitives.WriteUInt32BigEndian(greeting.AsSpan(4), seed);
        BinaryPrimitives.WriteUInt32BigEndian(greeting.AsSpan(8), encoded);
        await stream.WriteAsync(greeting, token);
        byte[] response = new byte[8];
        await stream.ReadExactlyAsync(response, token);
        uint mode = await codec.Accept(BinaryPrimitives.ReadUInt32BigEndian(response),
            BinaryPrimitives.ReadUInt32BigEndian(response.AsSpan(4)), token);
        var session = new FastTrackSupernode(stream, codec);
        await session.Send("KaZaA\0"u8.ToArray(), token);
        string network = await session.ReadNetworkName(token);
        if (!network.Equals("KaZaA", StringComparison.OrdinalIgnoreCase) &&
            !network.Equals("FileShare", StringComparison.OrdinalIgnoreCase))
            throw new IOException(I18n.Diagnostic("The converse has not reported a KaZaA-compatible FastTrack network.", "30a86c44e0af"));
        session.Connection = new(endpoint.ToString(), network, mode, route) { EstablishedAt = DateTimeOffset.UtcNow };
        // Keep the IPv4 address and inbound TCP port at zero for an outbound-only leaf.
        byte[] node = [0, 0, 0, 0, 0, 0, 0x60, 0, .. Encoding.ASCII.GetBytes(nickname)];
        await session.SendMessage(FastTrackWire.NodeInfo, node, token);
        return session;
    }

    internal async Task<FastTrackConnection> Check(CancellationToken token)
    {
        await Send([FastTrackWire.Ping], token);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            for (int i = 0; i < 32; i++)
            {
                await Receive(deadline.Token);
                if (pong && nodes.Count > 0) break;
            }
        }
        catch (EndOfStreamException) { token.ThrowIfCancellationRequested(); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && deadline.IsCancellationRequested) { }
        token.ThrowIfCancellationRequested();
        return Report();
    }

    internal async Task<FastTrackSearchReport> Search(byte[] query, ushort id, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(18));
        await SendMessage(FastTrackWire.Query, query, deadline.Token);
        Dictionary<(string Hash, long Size, string? Peer), FastTrackPeerFile> found = [];
        bool completed = false, limited = false;
        string detail = "The FastTrack supernode has completed the search without a final message.";
        try
        {
            for (int messages = 0; messages < 256; messages++)
            {
                var (type, body) = await Receive(deadline.Token);
                if (type == FastTrackWire.QueryEnd && FastTrackWire.EndsSearch(body, id))
                {
                    completed = true;
                    detail = "The FastTrack supernode has completed the search.";
                    break;
                }
                if (type != FastTrackWire.QueryReply) continue;
                foreach (var file in FastTrackWire.ReadSearchReply(body, id))
                {
                    found.TryAdd((file.Hash, file.Size, file.Endpoint), file);
                    if (found.Count >= FastTrackWire.ResultLimit) break;
                }
                if (found.Count < FastTrackWire.ResultLimit) continue;
                limited = true;
                detail = "The FastTrack hit limit has been reached.";
                break;
            }
        }
        catch (EndOfStreamException) { token.ThrowIfCancellationRequested(); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && deadline.IsCancellationRequested)
        { detail = "The time limit of the FastTrack search has been reached."; }
        catch (IOException error) when (found.Count > 0 && !token.IsCancellationRequested)
        { detail = error.Message; }
        token.ThrowIfCancellationRequested();
        var byFile = found.Values.ToLookup(file => (file.Hash, file.Size));
        var files = found.Values.Select(file =>
        {
            var peers = byFile[(file.Hash, file.Size)].Select(item => item.Endpoint).OfType<string>().Select(FastTrackSource.Endpoint);
            var source = FastTrackSource.ForHit(file);
            return file with { Link = source.WithPeers(source.Peers.Concat(peers)).Link };
        }).ToArray();
        return new(Report(), files, completed, limited, detail);
    }

    private async Task<string> ReadNetworkName(CancellationToken token)
    {
        byte[] name = new byte[32];
        for (int index = 0; index < name.Length; index++)
        {
            await Read(name.AsMemory(index, 1), token);
            if (name[index] == 0 && index > 0) return Encoding.ASCII.GetString(name, 0, index);
            if (name[index] is < 32 or > 126) break;
        }
        throw new IOException(I18n.Diagnostic("The FastTrack counterpart did not provide a valid netname.", "bae2bf1853cd"));
    }

    private async Task SendMessage(ushort type, byte[] body, CancellationToken token)
    {
        ushort length = checked((ushort)body.Length);
        byte[] frame = [.. FastTrackWire.Header(sendState, type, length), .. body];
        await Send(frame, token);
        sendState = FastTrackWire.Advance(sendState, type, length);
    }

    private async Task Send(byte[] data, CancellationToken token)
    {
        await codec.Encode(data, token);
        await peer.WriteAsync(data, token);
    }

    private async Task<(ushort Type, byte[] Body)> Receive(CancellationToken token)
    {
        byte[] header = new byte[5];
        await Read(header.AsMemory(0, 1), token);
        if (header[0] == FastTrackWire.Ping)
        {
            await Send([FastTrackWire.Pong], token);
            return (ushort.MaxValue, []);
        }
        if (header[0] == FastTrackWire.Pong)
        {
            pong = true;
            return (ushort.MaxValue, []);
        }
        if (header[0] != FastTrackWire.Message)
            throw new IOException(I18n.Diagnostic("The FastTrack item sent an unexpected package type.", "4b516527d04d"));
        await Read(header.AsMemory(1, 4), token);
        var (type, length) = FastTrackWire.HeaderFields(receiveState, header.AsSpan(1));
        byte[] body = new byte[length];
        await Read(body, token);
        receiveState = FastTrackWire.Advance(receiveState, type, length);
        if (type == FastTrackWire.NodeList)
        {
            foreach (var offer in FastTrackWire.ReadNodeOffers(body, Connection.Endpoint))
                if (nodes.Count < 128 || nodes.ContainsKey(offer.Endpoint)) nodes[offer.Endpoint] = offer;
        }
        return (type, body);
    }

    private async Task Read(Memory<byte> target, CancellationToken token)
    {
        while (!target.IsEmpty)
        {
            if (position == buffered)
            {
                buffered = await peer.ReadAsync(buffer, token);
                if (buffered == 0) throw new EndOfStreamException(I18n.Diagnostic("The FastTrack connection has been terminated.", "1abca1b30e1f"));
                await codec.Decode(buffer.AsMemory(0, buffered), token);
                position = 0;
            }
            int count = Math.Min(target.Length, buffered - position);
            buffer.AsMemory(position, count).CopyTo(target);
            position += count;
            target = target[count..];
        }
    }
}
