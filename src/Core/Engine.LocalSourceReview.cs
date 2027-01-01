using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record LocalSourceReview(string Format, string Sha256, int Records, int Rejected, int Duplicates,
    int Limited, string[] Addresses)
{
    public string Summary => $"{Format} · {Records} Entries · {Addresses.Length} usable · " +
        $"{Duplicates} doubled · {Rejected} rejected · {Limited} above the border";
}

public sealed partial class Engine
{
    // Read a file the user explicitly selected. Never resolve a name or contact a peer during review.
    internal static async Task<byte[]> ReadLocalSourceBytes(string path, CancellationToken token, int limit = 1024 * 1024)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new FormatException(I18n.Diagnostic("Please select a local source file.", "31109334238b"));
        var full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows())
        {
            if (full.StartsWith(@"\\", StringComparison.Ordinal) || full.Length < 4 ||
                full.AsSpan(2).Contains(':') || new DriveInfo(full[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram))
                throw new FormatException(I18n.Diagnostic("The preview only supports local files.", "b8ea7a9aa4ba"));
            var cursor = full[..3];
            foreach (var part in full[3..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                cursor = Path.Combine(cursor, part);
                if ((File.GetAttributes(cursor) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                    throw new FormatException(I18n.Diagnostic("Please select a locally available file without redirection.", "224b8d2048e5"));
            }
        }
        await using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        long length = stream.Length;
        if (length > limit) throw new IOException($"{I18n.Diagnostic("The source file is larger than", "1ef4aa0a1bc2")} {limit / 1048576} MiB.");
        var data = new byte[checked((int)length)];
        await stream.ReadExactlyAsync(data, token).ConfigureAwait(false);
        if (stream.Length != length) throw new IOException(I18n.Diagnostic("The source file was changed when it was read in.", "0900bc338000"));
        return data;
    }

    public static async Task<LocalSourceReview> ReviewLocalSourceFile(string path, CancellationToken token = default) =>
        ReviewLocalSources(Path.GetFileName(path), await ReadLocalSourceBytes(path, token).ConfigureAwait(false));

    public static LocalSourceReview ReviewLocalSources(string file, byte[] data)
    {
        if (data.Length is 0 or > 1048576) throw new FormatException(I18n.Diagnostic("The file is empty or larger than 1 MiB.", "3b8e66da5aa8"));
        var hash = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        var suffix = Path.GetExtension(file).ToLowerInvariant();
        if(Path.GetFileName(file).Equals("DHTnodes.dat",StringComparison.OrdinalIgnoreCase))
        {
            var ares=AresDht.ReadNodeFile(data);
            return new(AresDht.FileFormat,hash,ares.Received,ares.Rejected,ares.Duplicates,0,
                ares.Nodes.Select(item=>item.Udp).ToArray());
        }
        if(Path.GetFileName(file).Equals("MDHTnodes.dat",StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("MDHTnodes.dat is part of the BitTorrent DHT, using the mainline source lists for this purpose.", "37d939fc2bb4"));
        var format = suffix switch
        {
            ".met" => "eD2k · server.met",
            ".dat" => "Kad · nodes.dat",
            ".json" => "Kad · Apocalipse",
            ".txt" => "BitTorrent · Tracker list",
            _ => throw new FormatException(I18n.Diagnostic("Expect to be .met, .dat, .json or .txt.", "c3cc14c27495"))
        };
        var entries = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int count = 0, rejected = 0, repeated = 0, over = 0;
        void Record(string? value)
        {
            if (++count > 50000) throw new FormatException(I18n.Diagnostic("A maximum of 50,000 records per source file.", "18b073736500"));
            if (value is null) rejected++;
            else if (!seen.Add(value)) repeated++;
            else if (entries.Count >= (suffix == ".txt" ? 3000 : 16)) over++;
            else entries.Add(value);
        }
        if (suffix is ".dat" or ".met")
        {
            try
            {
                if (suffix == ".dat") Ed2kDiscovery.ReadNodesFile(data, Record);
                else Ed2kDiscovery.ReadServerFile(data, Record);
            }
            catch (EndOfStreamException) { throw new FormatException(I18n.Diagnostic("The server list is cut off.", "9c481a9b3e65")); }
        }
        else if (suffix == ".json")
        {
            try
            {
                using var json = JsonDocument.Parse(data.AsMemory(data.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0),
                    new JsonDocumentOptions { MaxDepth = 10 });
                if (json.RootElement.ValueKind != JsonValueKind.Array || json.RootElement.GetArrayLength() == 0)
                    throw new FormatException(I18n.Diagnostic("A list of Kad contacts with host and udp_port is expected.", "3fd3b6f77dbe"));
                foreach (var row in json.RootElement.EnumerateArray())
                {
                    if (row.ValueKind != JsonValueKind.Object ||
                        !row.TryGetProperty("host", out var address) || address.ValueKind != JsonValueKind.String ||
                        !row.TryGetProperty("udp_port", out var number) || number.ValueKind != JsonValueKind.Number ||
                        !number.TryGetUInt16(out var port) || port is 0 or 53 ||
                        row.EnumerateObject().Count(x => x.Name is "host" or "udp_port") != 2 ||
                        address.GetString() is not { } literal || !IPAddress.TryParse(literal, out var ip) ||
                        ip.AddressFamily != AddressFamily.InterNetwork || ip.ToString() != literal || !IsPublicTrackerAddress(ip))
                        Record(null);
                    else Record(new IPEndPoint(ip, port).ToString());
                }
            }
            catch (JsonException) { throw new FormatException(I18n.Diagnostic("The Kad contact list contains invalid JSON.", "aa59a2191ea0")); }
        }
        else
        {
            string text;
            try { text = new UTF8Encoding(false, true).GetString(data); }
            catch (DecoderFallbackException) { throw new FormatException(I18n.Diagnostic("The tracker list must use UTF-8.", "96c79fcecff7")); }
            using var reader = new StringReader(text.TrimStart('\uFEFF'));
            while (reader.ReadLine() is { } raw)
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';')) continue;
                Record(TrackerFromText(line));
            }
        }
        return new(format, hash, count, rejected, repeated, over, entries.ToArray());
    }

    internal static string? TrackerFromText(string line)
    {
        if (line.Length is 0 or > 2048 || line.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) ||
            c is '\\' or '?' or '#' or '%' or '@') || !Uri.TryCreate(line, UriKind.Absolute, out var uri) ||
            uri.Port is < 1 or > 65535 || !IsPublicTrackerLiteral(line)) return null;
        int slash = line.IndexOf('/', line.IndexOf("://", StringComparison.Ordinal) + 3);
        string path = slash < 0 ? "" : line[slash..];
        if (path is not ("/announce" or "/announce.php") && !(uri.Scheme == "udp" && path is "" or "/")) return null;
        return uri.AbsoluteUri;
    }

    // Preserve confirmed entries and never promote a local text candidate to a verified tracker.
    public int KeepLocalTrackerCandidates(IEnumerable<string> selected)
    {
        var safe = selected.Take(3001).ToArray();
        if (safe.Length > 3000 || safe.Any(s => string.IsNullOrEmpty(s) || TrackerFromText(s) != s))
            throw new FormatException(I18n.Diagnostic("The selection includes invalid trackers or is too large.", "639613ee3aff"));
        lock (gate)
        {
            var old = state.TorrentTrackerLibrary;
            var known = old.Select(x => x.Address).ToHashSet(StringComparer.Ordinal);
            var add = safe.Where(known.Add).Take(Math.Max(0, 4096 - old.Count)).ToArray();
            if (add.Length == 0) return 0;
            var updated = MergeTrackerLibrary(old, add, "Tracker source · Local text file · unchecked",
                DateTimeOffset.UtcNow, validated: false);
            state.TorrentTrackerLibrary = updated;
            try { Storage.Save(state); }
            catch { state.TorrentTrackerLibrary = old; throw; }
            torrentPolicyCache = null;
            return updated.Count - old.Count;
        }
    }
}
