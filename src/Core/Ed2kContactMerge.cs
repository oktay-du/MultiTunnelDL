using System.Net;
using System.Net.Sockets;

namespace MultiTunnelDL.Core;

public sealed record Ed2kContactMerge(string[] Addresses, int Added, int Invalid, int Duplicates, int Excess)
{
    public const int Capacity = 16;

    public static Ed2kContactMerge Create(string saved, IEnumerable<string?> incoming, bool kad)
    {
        // Do not discard a malformed line in an editor or truncate a pre-existing list.
        var original = Ed2kDiscovery.Endpoints(saved, kad ? "Kad" : "eD2k").Select(e => e.ToString()).ToList();
        var seen = new HashSet<string>(original, StringComparer.Ordinal);
        int invalid = 0, duplicates = 0, excess = 0, added = 0;
        foreach (string? item in incoming)
        {
            var address = item?.Trim();
            if (string.IsNullOrEmpty(address) || !IPEndPoint.TryParse(address, out var endpoint) || endpoint.AddressFamily != AddressFamily.InterNetwork ||
                endpoint.Port == 0 || kad && endpoint.Port == 53 || endpoint.ToString() != address ||
                !Engine.IsPublicTrackerAddress(endpoint.Address))
            {
                invalid++;
                continue;
            }
            if (!seen.Add(address)) { duplicates++; continue; }
            if (original.Count >= Capacity) { excess++; continue; }
            original.Add(address);
            added++;
        }
        return new([.. original], added, invalid, duplicates, excess);
    }

    internal static Ed2kContactMerge Decode(byte[] data, bool kad)
    {
        List<string?> candidates = [];
        if (kad) Ed2kDiscovery.ReadNodesFile(data, candidates.Add);
        else Ed2kDiscovery.ReadServerFile(data, candidates.Add);
        var result = Create("", candidates, kad);
        if (result.Added == 0)
            throw new FormatException(I18n.Diagnostic("No usable public contacts. The previous selection is retained.", "611b5bf15d3f"));
        return result;
    }

    internal static async Task<Ed2kBootstrapLists> Load(bool servers, bool kad, Func<string,Task<byte[]>> read)
    {
        if (!servers && !kad) throw new ArgumentException(I18n.Diagnostic("Select at least one list.", "0da7323324e0"));
        var tcp = servers ? Decode(await read("server.met"), false) : null;
        var udp = kad ? Decode(await read("nodes.dat"), true) : null;
        return new(tcp?.Addresses ?? [], udp?.Addresses ?? []) { TcpReview=tcp, KadReview=udp };
    }
}
