using System.Net;
using System.Buffers.Binary;
using System.Text;

namespace MultiTunnelDL.Core;

internal static partial class Torrent
{
    private static byte[] PeerExchangeHandshake() => [20, 0, .. "d1:md6:ut_pexi2eee"u8];

    internal sealed class PeerExchangeSession(PeerExchangeCandidates candidates, IPEndPoint? endpoint,
        IPAddress? incomingAddress = null) : IDisposable
    {
        private readonly object source = new();
        private DateTimeOffset nextReceive;
        private DateTimeOffset nextPublish;
        private byte remoteId;
        private IPEndPoint[] published = [];
        private IPEndPoint? incomingPeer;
        private ushort remotePort;
        internal bool Negotiated => remoteId != 0;

        internal async Task Process(byte[] frame, Func<byte[], Task> send)
        {
            var now = DateTimeOffset.UtcNow;
            if (frame is [20, 0, _, ..])
            {
                var (extension, port) = ReadPeerExchangeHandshake(frame);
                if (extension is byte id && id != remoteId)
                {
                    published = [];
                    remoteId = id;
                }
                if (port is ushort value) remotePort = value;
                UpdateIncomingPeer();
            }
            else if (remoteId != 0 && frame is [20, 2, _, ..] && now >= nextReceive)
            {
                nextReceive = now.AddMinutes(1);
                candidates.Receive(frame, source, endpoint ?? incomingPeer);
            }
            if (remoteId == 0 || now < nextPublish) return;
            var peers = candidates.Advertisement(endpoint ?? incomingPeer);
            var added = peers.Except(published).ToArray();
            var dropped = published.Except(peers).ToArray();
            if (added.Length + dropped.Length == 0) return;
            await send(EncodePeerExchange(remoteId, added, dropped));
            published = peers;
            nextPublish = now.AddMinutes(1);
        }

        private void UpdateIncomingPeer()
        {
            if (incomingAddress is null || !Engine.IsPublicTrackerAddress(incomingAddress)) return;
            var address = remoteId != 0 && remotePort != 0 ? new IPEndPoint(incomingAddress, remotePort) : null;
            if (Equals(address, incomingPeer)) return;
            Dispose();
            incomingPeer = address;
            if (incomingPeer is not null) candidates.Add(incomingPeer);
        }

        public void Dispose()
        {
            if (incomingPeer is null) return;
            candidates.Remove(incomingPeer);
            incomingPeer = null;
        }
    }

    internal sealed class PeerExchangeCandidates(int limit)
    {
        private readonly object gate = new();
        private readonly HashSet<IPEndPoint> seen = [];
        private readonly Dictionary<IPEndPoint, HashSet<object>> pending = [];
        private readonly Dictionary<IPEndPoint, int> connected = [];

        internal void Receive(byte[] frame, object source, IPEndPoint? announcer = null)
        {
            var dropped = ReadPeerExchange(frame, dropped: true);
            var added = ReadPeerExchange(frame);
            lock (gate)
            {
                foreach (var endpoint in dropped)
                {
                    if (pending.TryGetValue(endpoint, out var sources) && sources.Remove(source) && sources.Count == 0)
                        pending.Remove(endpoint);
                }
                foreach (var endpoint in added)
                {
                    if (endpoint.Equals(announcer) || seen.Contains(endpoint) || connected.ContainsKey(endpoint)) continue;
                    if (!pending.TryGetValue(endpoint, out var sources))
                    {
                        if (seen.Count + pending.Count >= limit) continue;
                        pending[endpoint] = sources = [];
                    }
                    if (sources.Count < 32) sources.Add(source);
                }
            }
        }

        internal IPEndPoint[] Collect(int count = int.MaxValue)
        {
            lock (gate)
            {
                var result = pending.Keys.Take(count).ToArray();
                foreach (var peer in result)
                {
                    pending.Remove(peer);
                    seen.Add(peer);
                }
                return result;
            }
        }

        internal void Add(IPEndPoint endpoint)
        {
            if (endpoint.Port == 0 || !Engine.IsPublicTrackerAddress(endpoint.Address)) return;
            lock (gate)
            {
                connected[endpoint] = connected.GetValueOrDefault(endpoint) + 1;
                pending.Remove(endpoint);
            }
        }

        internal void Remove(IPEndPoint endpoint)
        {
            lock (gate)
                if (connected.TryGetValue(endpoint, out int count))
                {
                    if (count == 1) connected.Remove(endpoint);
                    else connected[endpoint] = count - 1;
                }
        }

        internal IPEndPoint[] Advertisement(IPEndPoint? receiver)
        {
            lock (gate) return connected.Keys.Where(endpoint => !endpoint.Equals(receiver)).Take(50).ToArray();
        }
    }

    internal static IPEndPoint[] ReadPeerExchange(byte[] frame, bool dropped = false)
    {
        if (frame.Length is < 4 or > 4096 || frame[0] != 20 || frame[1] != 2) return [];
        try
        {
            var fields = Bencode.Parse(frame[2..]).Map;
            List<IPEndPoint> candidates = [];
            Read(dropped ? "dropped" : "added", 4);
            Read(dropped ? "dropped6" : "added6", 16);
            return candidates.Where(peer => Engine.IsPublicTrackerAddress(peer.Address))
                .Where(peer => peer.Port != 0).Distinct().Take(50).ToArray();

            void Read(string field, int addressSize)
            {
                if (fields.GetValueOrDefault(field)?.Value is not ReadOnlyMemory<byte> data ||
                    data.Length == 0 || data.Length % (addressSize + 2) != 0) return;
                var flags = fields.GetValueOrDefault(field + ".f")?.Value;
                if (flags is ReadOnlyMemory<byte> values && values.Length != data.Length / (addressSize + 2)) return;
                ParsePeers(data.Span, addressSize, candidates);
            }
        }
        catch (Exception error) when (error is FormatException or System.Text.DecoderFallbackException) { return []; }
    }

    internal static byte? PeerExchangeExtension(byte[] frame) => ReadPeerExchangeHandshake(frame).Extension;

    private static (byte? Extension, ushort? Port) ReadPeerExchangeHandshake(byte[] frame)
    {
        if (frame.Length is < 5 or > 4096 || frame[0] != 20 || frame[1] != 0) return default;
        try
        {
            var handshake = Bencode.Parse(frame[2..]).Map;
            byte? extension = handshake.GetValueOrDefault("m")?.Value is Dictionary<string, Bencode> map &&
                map.GetValueOrDefault("ut_pex")?.Value is long number && number is >= 0 and <= 255 ? (byte)number : null;
            ushort? port = handshake.GetValueOrDefault("p")?.Value is long portNumber && portNumber is >= 0 and <= 65535
                ? (ushort)portNumber : null;
            return (extension, port);
        }
        catch (Exception error) when (error is FormatException or DecoderFallbackException) { return default; }
    }

    internal static byte[] EncodePeerExchange(byte extension, IPEndPoint[] added, IPEndPoint[] dropped)
    {
        using var output = new MemoryStream();
        output.Write([20, extension, (byte)'d']);
        Write("added", added, 4);
        Write("added.f", added, 4, flags: true);
        Write("added6", added, 16);
        Write("added6.f", added, 16, flags: true);
        Write("dropped", dropped, 4);
        Write("dropped6", dropped, 16);
        output.WriteByte((byte)'e');
        return output.ToArray();

        void Write(string key, IPEndPoint[] endpoints, int addressLength, bool flags = false)
        {
            var entries = endpoints.Where(endpoint => endpoint.Address.GetAddressBytes().Length == addressLength).Take(50).ToArray();
            if (entries.Length == 0) return;
            int size = entries.Length * (flags ? 1 : addressLength + 2);
            output.Write(Encoding.ASCII.GetBytes(FormattableString.Invariant($"{key.Length}:{key}{size}:")));
            if (flags) { output.Write(new byte[size]); return; }
            Span<byte> port = stackalloc byte[2];
            foreach (var endpoint in entries)
            {
                output.Write(endpoint.Address.GetAddressBytes());
                BinaryPrimitives.WriteUInt16BigEndian(port, (ushort)endpoint.Port);
                output.Write(port);
            }
        }
    }
}
