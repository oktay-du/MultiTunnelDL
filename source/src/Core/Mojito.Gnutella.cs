using System.Buffers.Binary;
using System.Net;

namespace MultiTunnelDL.Core;

internal static partial class Mojito
{
    internal sealed record FileLocation(string ClientId, IPEndPoint? Endpoint, long? Size, bool Firewalled, long? AvailableBytes);

    internal static FileLocation? ReadFileLocation(Value value)
    {
        if (value.Type != AlternateLocation || value.Version > 1) return null;
        var fields = Gnutella.ReadGgepFields(value.Data, "client-id", "port", "length", "firewalled", "avail");
        if (fields is null || !fields.TryGetValue("client-id", out var client) || client.Length != 16 ||
            !fields.TryGetValue("port", out var port) || port.Length != 2 ||
            !fields.TryGetValue("firewalled", out var flag) || flag.Length != 1) return null;
        string clientId = Convert.ToHexString(client);
        if (!Gnutella.ValidPushId(clientId)) return null;

        long? size = null;
        if (fields.TryGetValue("length", out var length))
        {
            size = Gnutella.ReadSize(length);
            if (size is null) return null;
        }
        else if (value.Version == 1) return null;

        long? available = null;
        if (fields.TryGetValue("avail", out var reported))
        {
            available = Gnutella.ReadSize(reported);
            if (available is null || size is long total && available > total) return null;
        }
        if (flag[0] != 0) return new(clientId, null, size, true, available);
        var endpoint = new IPEndPoint(value.Creator.Endpoint.Address, BinaryPrimitives.ReadUInt16BigEndian(port));
        return IsPublicEndpoint(endpoint) ? new(clientId, endpoint, size, false, available) : null;
    }

    internal static IPEndPoint[] ReadProxyLocations(Value value, ReadOnlySpan<byte> expectedClient)
    {
        if (value.Version != 0) return [];
        if (value.Type == NodePushEntry)
        {
            var node = Gnutella.ReadGgepFields(value.Data, "guid", "port");
            if (node is null || !node.TryGetValue("guid", out var guid) || !guid.AsSpan().SequenceEqual(expectedClient))
                return [];
            int port = value.Creator.Endpoint.Port;
            if (node.TryGetValue("port", out var specified))
            {
                if (specified.Length != 2) return [];
                int advertised = BinaryPrimitives.ReadUInt16BigEndian(specified);
                if (advertised != 0) port = advertised;
            }
            var endpoint = new IPEndPoint(value.Creator.Endpoint.Address, port);
            return IsPublicEndpoint(endpoint) ? [endpoint] : [];
        }
        if (value.Type != PushProxies) return [];
        var fields = Gnutella.ReadGgepFields(value.Data, "client-id", "proxies");
        if (fields is null || !fields.TryGetValue("client-id", out var client) || !client.AsSpan().SequenceEqual(expectedClient) ||
            !fields.TryGetValue("proxies", out var data)) return [];

        HashSet<IPEndPoint> proxies = [];
        ReadOnlySpan<byte> wire = data;
        while (!wire.IsEmpty)
        {
            int length = wire[0];
            if (length is not (6 or 18) || length >= wire.Length) return [];
            if (length == 6 && proxies.Count < 4)
            {
                var endpoint = new IPEndPoint(new IPAddress(wire.Slice(1, 4)), BinaryPrimitives.ReadUInt16BigEndian(wire[5..]));
                if (IsPublicEndpoint(endpoint)) proxies.Add(endpoint);
            }
            wire = wire[(length + 1)..];
        }
        return [.. proxies];
    }
}
