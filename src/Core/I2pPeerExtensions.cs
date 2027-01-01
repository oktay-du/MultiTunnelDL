using System.Diagnostics;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed class I2pPeerExtensions(I2pDht? dht, Action<int> discoveredDht, I2pPeerExchange? exchange, string peer,
    ReadOnlyMemory<byte> metadata = default, DownloadPacer? upload = null, bool uploadOnly = false)
{
    internal const byte DhtId = 3;
    internal const byte PexId = 2;
    internal const byte MetadataId = 1;
    private const int MetadataBlock = 16 * 1024;
    private readonly HashSet<string> advertised = new(StringComparer.Ordinal);
    private bool sentDht;
    private bool seenDht;
    private byte remoteDht;
    private byte remotePex, remoteMetadata;
    private int metadataRequests;
    private long lastSentPex, lastReceivedPex;

    internal bool PexNegotiated => exchange is not null && remotePex != 0;

    internal byte[] Handshake()
    {
        string names = (dht is null ? "" : "7:i2p_dhti3e") + (exchange is null ? "" : "7:i2p_pexi2e") +
            (metadata.IsEmpty ? "" : "11:ut_metadatai1e");
        string size = metadata.IsEmpty ? "" : FormattableString.Invariant($"13:metadata_sizei{metadata.Length}e");
        return [20, 0, .. Encoding.ASCII.GetBytes($"d1:md{names}e{size}{(uploadOnly ? "11:upload_onlyi1e" : "")}e")];
    }

    internal void Connected() => exchange?.Connected(peer);
    internal void Disconnected() => exchange?.Disconnected(peer, PexNegotiated);

    internal async Task Process(byte[] frame, Func<byte[], Task> send, CancellationToken token = default)
    {
        if (frame.Length is >= 3 and <= 4096 && frame[0] == 20)
        {
            if (frame[1] == 0)
            {
                try
                {
                    bool previousPex = PexNegotiated;
                    var map = Bencode.Parse(frame[2..], maxNodes: 96).Map;
                    if (map.GetValueOrDefault("m")?.Value is Dictionary<string, Bencode> names)
                    {
                        remoteDht = ExtensionId(names, "i2p_dht", remoteDht);
                        remotePex = ExtensionId(names, "i2p_pex", remotePex);
                        remoteMetadata = ExtensionId(names, "ut_metadata", remoteMetadata);
                        if ((remoteDht != 0 && (remoteDht == remotePex || remoteDht == remoteMetadata)) ||
                            remotePex != 0 && remotePex == remoteMetadata)
                            remoteDht = remotePex = remoteMetadata = 0;
                        if (previousPex != PexNegotiated) exchange?.NegotiationChanged(peer, PexNegotiated);
                    }
                }
                catch (Exception error) when (error is FormatException or DecoderFallbackException) { return; }
                if (dht is { Ready: true } && remoteDht != 0 && !sentDht)
                {
                    string message = FormattableString.Invariant($"d4:porti{dht.Port}e5:rporti{dht.ReplyPort}ee");
                    await send([20, remoteDht, .. Encoding.ASCII.GetBytes(message)]);
                    sentDht = true;
                }
            }
            else if (!metadata.IsEmpty && frame[1] == MetadataId && remoteMetadata != 0)
            {
                if (MetadataResponse(frame[2..]) is { } response)
                {
                    if (upload is not null) await upload.Pace(response.Length, token);
                    await send(response);
                }
            }
            else if (dht is { Ready: true } && frame[1] == DhtId && remoteDht != 0 && !seenDht)
            {
                if (ReadPorts(frame[2..]) is not int port) return;
                seenDht = true;
                discoveredDht(port);
            }
            else if (exchange is not null && frame[1] == PexId && remotePex != 0 &&
                (lastReceivedPex == 0 || Stopwatch.GetElapsedTime(lastReceivedPex) >= TimeSpan.FromSeconds(30)) &&
                I2pPeerExchange.Read(frame[2..]) is { } delta)
            {
                exchange.Received(peer, delta);
                lastReceivedPex = Stopwatch.GetTimestamp();
            }
        }
        if (exchange is not null && remotePex != 0 &&
            (lastSentPex == 0 || Stopwatch.GetElapsedTime(lastSentPex) >= TimeSpan.FromMinutes(1)) &&
            exchange.Next(peer, advertised) is { } update)
        {
            await send([20, remotePex, .. update.Payload]);
            advertised.UnionWith(update.Added);
            advertised.ExceptWith(update.Dropped);
            lastSentPex = Stopwatch.GetTimestamp();
            exchange.Sent(update);
        }
    }

    private byte[]? MetadataResponse(byte[] payload)
    {
        if (payload.Length is < 1 or > 256) return null;
        long piece;
        try
        {
            var map = Bencode.Parse(payload, maxNodes: 24).Map;
            if (map.GetValueOrDefault("msg_type")?.Value is not 0L ||
                map.GetValueOrDefault("piece")?.Value is not long index || index < 0) return null;
            piece = index;
        }
        catch (Exception error) when (error is FormatException or DecoderFallbackException) { return null; }
        int pieces = (metadata.Length + MetadataBlock - 1) / MetadataBlock;
        if (metadataRequests >= 4 * pieces + 8) throw new IOException(I18n.Diagnostic("The I2P peer requested too many metadata blocks.", "ae5cb110fb30"));
        metadataRequests++;
        if (piece >= pieces)
            return [20, remoteMetadata, .. Encoding.ASCII.GetBytes(FormattableString.Invariant($"d8:msg_typei2e5:piecei{piece}ee"))];
        int offset = (int)piece * MetadataBlock;
        var data = metadata.Span.Slice(offset, Math.Min(MetadataBlock, metadata.Length - offset));
        string header = FormattableString.Invariant($"d8:msg_typei1e5:piecei{piece}e10:total_sizei{metadata.Length}ee");
        return [20, remoteMetadata, .. Encoding.ASCII.GetBytes(header), .. data];
    }

    internal static int? ReadPorts(byte[] payload)
    {
        if (payload.Length is < 1 or > 256) return null;
        try
        {
            var map = Bencode.Parse(payload, maxNodes: 24).Map;
            if (map.GetValueOrDefault("port")?.Value is long port and > 0 and < 65535 &&
                map.GetValueOrDefault("rport")?.Value is long reply && reply == port + 1)
                return (int)port;
        }
        catch (Exception error) when (error is FormatException or DecoderFallbackException) { }
        return null;
    }

    private static byte ExtensionId(Dictionary<string, Bencode> names, string name, byte previous) =>
        !names.TryGetValue(name, out var entry) ? previous : entry.Value is long id and > 0 and <= 255 ? (byte)id : (byte)0;
}
