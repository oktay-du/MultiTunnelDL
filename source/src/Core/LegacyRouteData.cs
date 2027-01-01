using System.Net;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal static class LegacyRouteData
{
    private const int MaximumSize = 64 * 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static async Task<object> Export(string kind, string inputPath, string tag, string outputPath, CancellationToken token)
    {
        if (kind is not ("geoip" or "geosite")) throw new FormatException(I18n.Diagnostic("Select GeoIP or GeoSite.", "bd92e6a53c35"));
        if (string.IsNullOrWhiteSpace(tag)) throw new FormatException(I18n.Diagnostic("Select a specific route category.", "a0ad4ffe6fd3"));
        await using var input = File.OpenRead(inputPath);
        if (input.Length is <= 0 or > MaximumSize) throw new IOException(I18n.Diagnostic("The route file must be between 1 byte and 64 MiB in size.", "36ef136448a7"));
        var buffer = new byte[(int)input.Length];
        await input.ReadExactlyAsync(buffer, token);
        var rules = Convert(buffer, kind, tag, token);
        var alternatives = rules.Select(rule => new Dictionary<string, string[]> { [rule.Key] = rule.Value }).ToArray();
        outputPath = Path.GetFullPath(outputPath);
        var temporary = outputPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
                await JsonSerializer.SerializeAsync(output, new { version = 3, rules = alternatives }, cancellationToken: token);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, outputPath, overwrite: false);
        }
        finally { File.Delete(temporary); }
        return new { path = outputPath, kind, tag, entries = rules.Values.Sum(values => values.Length) };
    }

    private static Dictionary<string, string[]> Convert(ReadOnlySpan<byte> buffer, string kind, string tag, CancellationToken token)
    {
        var database = new Fields(buffer);
        while (database.Next(out var record, out var type))
        {
            token.ThrowIfCancellationRequested();
            if (record != 1 || type != 2) { database.Skip(type); continue; }
            var data = database.Bytes();
            var scan = new Fields(data);
            while (scan.Next(out var field, out type))
            {
                if (field == 1 && type == 2 && StrictUtf8.GetString(scan.Bytes()).Equals(tag, StringComparison.OrdinalIgnoreCase))
                    return ReadRules(data, kind, token);
                if (field != 1 || type != 2) scan.Skip(type);
            }
        }
        throw new FormatException(I18n.Diagnostic("The selected category does not exist in the route file.", "ed7b0769fa43"));
    }

    private static Dictionary<string, string[]> ReadRules(ReadOnlySpan<byte> buffer, string kind, CancellationToken token)
    {
        Dictionary<string, HashSet<string>> groups = [];
        var record = new Fields(buffer);
        while (record.Next(out var field, out var type))
        {
            token.ThrowIfCancellationRequested();
            if (kind == "geoip" && field == 3 && type == 0)
            {
                if (record.Number() != 0) throw new FormatException(I18n.Diagnostic("Inverted GeoIP categories cannot be exported as a positive address list.", "a4720bbbcab6"));
                continue;
            }
            if (field != 2 || type != 2) { record.Skip(type); continue; }
            var entry = new Fields(record.Bytes());
            ReadOnlySpan<byte> value = default;
            ulong itemType = 0;
            while (entry.Next(out var key, out var wire))
            {
                if (kind == "geoip" && key == 1 && wire == 2 || kind == "geosite" && key == 2 && wire == 2)
                    value = entry.Bytes();
                else if (kind == "geoip" && key == 2 && wire == 0 || kind == "geosite" && key == 1 && wire == 0)
                    itemType = entry.Number();
                else entry.Skip(wire);
            }
            string rule;
            string item;
            if (kind == "geoip")
            {
                if (value.Length is not (4 or 16) || itemType > (uint)(value.Length * 8))
                    throw new FormatException(I18n.Diagnostic("Invalid address range in the selected GeoIP category.", "3cfdcc78fcf7"));
                rule = "ip_cidr";
                item = FormattableString.Invariant($"{new IPAddress(value)}/{itemType}");
            }
            else
            {
                rule = itemType switch
                {
                    0 => "domain_keyword", 1 => "domain_regex", 2 => "domain_suffix", 3 => "domain",
                    _ => throw new FormatException(I18n.Diagnostic("Unknown geosite domain type.", "39434fa5f675"))
                };
                item = StrictUtf8.GetString(value);
                if (item.Length is 0 or > 4096 || item.Any(char.IsControl))
                    throw new FormatException(I18n.Diagnostic("Invalid domain value in the selected GeoSite category.", "770b10a68292"));
            }
            if (!groups.TryGetValue(rule, out var entries)) groups.Add(rule, entries = new(StringComparer.Ordinal));
            entries.Add(item);
        }
        if (groups.Count == 0) throw new FormatException(I18n.Diagnostic("The selected category is empty.", "2f15a4aca574"));
        return groups.ToDictionary(group => group.Key, group => group.Value.Order(StringComparer.Ordinal).ToArray());
    }

    private ref struct Fields(ReadOnlySpan<byte> bytes)
    {
        private ReadOnlySpan<byte> remaining = bytes;

        internal bool Next(out ulong field, out uint wire)
        {
            field = 0;
            wire = 0;
            if (remaining.IsEmpty) return false;
            var key = Number();
            field = key >> 3;
            wire = (uint)(key & 7);
            if (field == 0) throw new FormatException(I18n.Diagnostic("Invalid key in the route file.", "8a6efadc4da1"));
            return true;
        }

        internal ulong Number()
        {
            ulong value = 0;
            for (int shift = 0; shift <= 63; shift += 7)
            {
                byte part = Take(1)[0];
                if (shift == 63 && part > 1) break;
                value |= (ulong)(part & 127) << shift;
                if (part < 128) return value;
            }
            throw new FormatException(I18n.Diagnostic("Invalid integer in the route file.", "f8bcb9233565"));
        }

        internal ReadOnlySpan<byte> Bytes()
        {
            ulong length = Number();
            if (length > (uint)remaining.Length) throw new FormatException(I18n.Diagnostic("The route file is cut off.", "50745adeccee"));
            return Take((int)length);
        }

        internal void Skip(uint wire)
        {
            switch (wire)
            {
                case 0: Number(); break;
                case 1: Take(8); break;
                case 2: Bytes(); break;
                case 5: Take(4); break;
                default: throw new FormatException(I18n.Diagnostic("Unknown field encoding in the route file.", "3cd07c3b3b90"));
            }
        }

        private ReadOnlySpan<byte> Take(int length)
        {
            if (length > remaining.Length) throw new FormatException(I18n.Diagnostic("The route file is cut off.", "50745adeccee"));
            var result = remaining[..length];
            remaining = remaining[length..];
            return result;
        }
    }
}
