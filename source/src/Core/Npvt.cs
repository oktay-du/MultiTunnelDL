using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace MultiTunnelDL.Core;

/// <summary>Legacy NPVT1 decoding based on the MIT-licensed NPVT Terminal Converter.</summary>
internal static class Npvt
{
    private static readonly int[] Shift = [0, 5, 10, 15, 4, 9, 14, 3, 8, 13, 2, 7, 12, 1, 6, 11];
    private const int TableBytes = 16 * 256 * 4;
    private static readonly Lazy<byte[]> Tables = new(() =>
    {
        using var stream = typeof(Npvt).Assembly.GetManifestResourceStream("NpvtTables")
            ?? throw new InvalidOperationException(I18n.Diagnostic("NPVT1 tables are missing.", "b88c02369ff7"));
        var bytes = new byte[2 * TableBytes + 16 * 256];
        stream.ReadExactly(bytes);
        return bytes;
    });

    public static JsonArray Read(string text, string? password = null)
    {
        var parts = text[5..].Trim().TrimStart(':', '=', '-').Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 3) throw new FormatException(I18n.Diagnostic("NPVT1 expects version, profile list and share settings.", "5bb859360ce1"));
        try
        {
            var version = Decode(parts[0])?.GetValue<int>();
            if (version != 1) throw new FormatException(I18n.Diagnostic("This NPVT1 export version is not supported.", "0cd91e00b4bf"));
            var restrictions = Decode(parts[2])!.AsObject();
            VerifyLegacyRestrictions(restrictions, password);
            return Decode(parts[1])!.AsArray();
        }
        catch (Exception error) when (error is System.Text.Json.JsonException or InvalidOperationException or NullReferenceException or DecoderFallbackException)
        {
            throw new FormatException(I18n.Diagnostic("NPVT1 content could not be read.", "537403dbc9b3"));
        }
    }

    internal static async Task<string> ReadFile(Stream stream, string? password, CancellationToken token)
    {
        byte[] bytes = await Torrent.ReadBounded(stream, Profiles.MaxBytes, token);
        if (bytes.AsSpan().StartsWith("NPVS"u8)) return Npvs.Open(bytes, password);
        return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF').Trim();
    }

    internal static void VerifyLegacyRestrictions(JsonObject restrictions, string? password)
    {
        if (!HasRestrictions(restrictions)) return;
        var required = restrictions["password"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(required) || HasRestrictionsWithoutPassword(restrictions))
            throw new FormatException(I18n.Diagnostic("The NPV export is tied to a device, network, app or expiration date.", "1760e82b99ca"));
        if (password is not null && Encoding.UTF8.GetByteCount(password) <= 1024 &&
            CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(required), Encoding.UTF8.GetBytes(password))) return;
        throw new FormatException(I18n.Diagnostic("Enter the appropriate NPVT password of the sender.", "5c94dbdedab7"));
    }

    public static bool HasRestrictions(JsonObject restrictions) =>
        !string.IsNullOrWhiteSpace(restrictions["password"]?.GetValue<string>()) ||
        HasRestrictionsWithoutPassword(restrictions);

    private static bool HasRestrictionsWithoutPassword(JsonObject restrictions) =>
        !string.IsNullOrWhiteSpace(restrictions["deviceIds"]?.GetValue<string>()) ||
        !string.IsNullOrWhiteSpace(restrictions["expiryDate"]?.GetValue<string>()) ||
        restrictions["onlyMobileNetwork"]?.GetValue<bool>() == true ||
        restrictions["onlyOfficialStores"]?.GetValue<bool>() == true;

    public static JsonArray ReadOpenExport(string text)
    {
        try
        {
            var document = JsonNode.Parse(text[5..].Trim(),
                documentOptions: new System.Text.Json.JsonDocumentOptions { MaxDepth = 32 }) as JsonObject;
            if (document?["configs"] is not JsonArray { Count: > 0 and <= 2000 } records)
                throw new FormatException(I18n.Diagnostic("NPVO1 does not contain a compatible profile list.", "1922b6f2db7d"));
            DecodeFields(document);
            if (document["lockConfig"] is JsonObject restrictions && HasRestrictions(restrictions))
                throw new FormatException(I18n.Diagnostic("The NPVO1 export contains a password, device or expiration binding.", "facdbd9094cf"));
            return records;
        }
        catch (Exception error) when (error is System.Text.Json.JsonException or InvalidOperationException or DecoderFallbackException)
        {
            throw new FormatException(I18n.Diagnostic("The open NPVO1 export could not be read.", "458dbca1a482"));
        }

        static void DecodeFields(JsonNode node)
        {
            if (node is JsonObject item)
                foreach (var entry in item.ToArray()) Decode(entry.Value, value => item[entry.Key] = value);
            else if (node is JsonArray list)
                for (int index = 0; index < list.Count; index++) Decode(list[index], value => list[index] = value);
        }

        static void Decode(JsonNode? node, Action<string> replace)
        {
            if (node is JsonValue value && value.TryGetValue<string>(out var text) && text.StartsWith("npvs1:", StringComparison.Ordinal))
            {
                if (text.Length is <= 6 or > 131078) throw new FormatException(I18n.Diagnostic("Invalid NPVO1 text field.", "75b6c2840f1c"));
                replace(new UTF8Encoding(false, true).GetString(Profiles.Base64(text[6..])));
            }
            else if (node is JsonObject or JsonArray) DecodeFields(node);
        }
    }

    private static readonly HashSet<string> OpenProfileFields = new(StringComparer.Ordinal)
    {
        "configType", "configVersion", "subscriptionId", "addedTime", "remarks", "server", "serverPort", "password",
        "method", "alterId", "network", "headerType", "host", "path", "security", "sni", "alpn", "fingerPrint",
        "insecure", "flow", "publicKey", "shortId", "spiderX", "serviceName", "authority", "xhttpMode", "v2rayJson"
    };

    public static void CheckOpenProfile(JsonObject item)
    {
        if (item["v2rayProfile"] is not JsonObject profile ||
            profile.Any(field => !OpenProfileFields.Contains(field.Key) && field.Value is not null &&
                field.Value.ToString() is not ("" or "false")))
            throw new FormatException(I18n.Diagnostic("NPVO1 profile contains fields without supported Xray mapping.", "017daedf8680"));
        if (string.IsNullOrWhiteSpace(item["name"]?.ToString()) && profile["remarks"]?.ToString() is { Length: > 0 } name)
            item["name"] = name;
    }

    private static JsonNode? Decode(string data)
    {
        var clean = new string(data.Where(character => !char.IsWhiteSpace(character)).ToArray());
        byte[] encrypted = clean.Length >= 32 && clean.Length % 2 == 0 && clean.All(Uri.IsHexDigit)
            ? Convert.FromHexString(clean) : Profiles.Base64(clean);
        if (encrypted.Length < 17) throw new FormatException(I18n.Diagnostic("Invalid NPVT1 block.", "c4f5c71c8949"));
        Span<byte> counter = stackalloc byte[16];
        Span<byte> stream = stackalloc byte[16];
        encrypted.AsSpan(0, 16).CopyTo(counter);
        var body = encrypted.AsSpan(16);
        var tables = Tables.Value.AsSpan();
        for (int start = 0; start < body.Length; start += 16)
        {
            KeyStream(counter, stream, tables);
            for (int index = 0; index < Math.Min(16, body.Length - start); index++)
                body[start + index] ^= stream[index];
            for (int index = 15; index >= 0; index--)
                if (++counter[index] != 0) break;
        }
        return JsonNode.Parse(new UTF8Encoding(false, true).GetString(body).TrimEnd('\0').Trim());
    }

    private static void KeyStream(ReadOnlySpan<byte> counter, Span<byte> output, ReadOnlySpan<byte> tables)
    {
        Span<byte> state = stackalloc byte[16];
        for (int index = 0; index < 16; index++) state[index] = counter[Shift[index]];
        for (int group = 0; group < 16; group += 4)
        {
            Mix(state, tables, group);
            Mix(state, tables[TableBytes..], group);
        }
        var final = tables[(2 * TableBytes)..];
        for (int index = 0; index < 16; index++) output[index] = final[index * 256 + state[Shift[index]]];
    }

    private static void Mix(Span<byte> state, ReadOnlySpan<byte> table, int group)
    {
        uint mixed = 0;
        for (int index = group; index < group + 4; index++)
            mixed ^= BinaryPrimitives.ReadUInt32LittleEndian(table[((index * 256 + state[index]) * 4)..]);
        BinaryPrimitives.WriteUInt32BigEndian(state[group..], mixed);
    }
}
