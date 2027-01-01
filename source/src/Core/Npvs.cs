using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MultiTunnelDL.Core;

// The wire layouts follow the MIT-licensed NPVT Terminal Converter format notes and reference fixtures.
internal static class Npvs
{
    private const int MaximumBytes = 1024 * 1024;
    private const int TagSize = 16;
    private const int NonceSize = 12;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonDocumentOptions JsonOptions = new() { MaxDepth = 32 };

    internal static string Open(ReadOnlySpan<byte> data, string? password)
    {
        if (data.Length is < 91 or > MaximumBytes || !data.StartsWith("NPVS"u8))
            throw new FormatException(I18n.Diagnostic("Invalid NPVS container.", "c80761625b85"));
        int headerLength = ReadLength(data[5..], data.Length - 89);
        var header = data.Slice(9, headerLength);
        var bodyArea = data[(9 + headerLength)..];
        var nonce = bodyArea[..NonceSize];
        int bodyLength = ReadLength(bodyArea[NonceSize..], bodyArea.Length - 80);
        if (bodyLength < TagSize || bodyLength != bodyArea.Length - 80)
            throw new FormatException(I18n.Diagnostic("Invalid NPVS useful data length.", "68dca1230d0d"));
        var body = bodyArea.Slice(16, bodyLength);
        try
        {
            var profile = data[4] switch
            {
                0 or 1 => OpenLegacy(header, nonce, body, password),
                5 => OpenV5(header, nonce, body, password),
                _ => throw new FormatException(I18n.Diagnostic("This encrypted NPVS version is not supported.", "0659e9c5262b"))
            };
            if (profile["configs"] is not JsonArray { Count: > 0 and <= 2000 } entries)
                throw new FormatException(I18n.Diagnostic("The NPVS container does not contain a supported profile list.", "16039329aac4"));
            CheckPolicy(profile, ["configs"]);
            foreach (var entry in entries)
                if (entry is JsonObject row) CheckPolicy(row, ["name", "v2rayProfile"]);
            return "NPVO1\n" + profile.ToJsonString();
        }
        catch (CryptographicException)
        {
            throw new FormatException(I18n.Diagnostic("NPVS authentication failed. Check password and file.", "f3e5d025d82c"));
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or DecoderFallbackException)
        {
            throw new FormatException(I18n.Diagnostic("The NPVS structure could not be read.", "74c3ff4614df"));
        }
    }

    private static JsonObject OpenLegacy(ReadOnlySpan<byte> header, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> body, string? password)
    {
        var fields = ParseObject(header);
        CheckPolicy(fields, ["v", "appKey", "passphrase"]);
        if (fields["passphrase"] is not JsonObject pass)
            throw new FormatException(I18n.Diagnostic("This NPVS file requires the appropriate NPV app or recipient key.", "160bfd068c72"));
        if (pass["kdf"]?.GetValue<string>() != "pbkdf2-hmac-sha256")
            throw new FormatException(I18n.Diagnostic("Unknown NPVS password derivation.", "2f2845164ce9"));
        var salt = Profiles.Base64(pass["salt"]?.GetValue<string>() ?? "");
        var wrap = Profiles.Base64(pass["wrap"]?.GetValue<string>() ?? "");
        int iterations = pass["iters"]?.GetValue<int>() ?? 0;
        byte[] key = Unwrap(password, salt, wrap, iterations);
        try { return ParseSecretObject(key, nonce, body, header); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static JsonObject OpenV5(ReadOnlySpan<byte> header, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> body, string? password)
    {
        if (header.Length < 53 || header[0] != 1) throw new FormatException(I18n.Diagnostic("Invalid NPVS v5 header.", "f4cf1d34fcae"));
        if (header[50] != 1)
            throw new FormatException(I18n.Diagnostic("This NPVS v5 file requires the matching NPV app or recipient key.", "e30954ba4187"));
        int recipients = BinaryPrimitives.ReadUInt16BigEndian(header[51..]);
        if (recipients != 0) throw new FormatException(I18n.Diagnostic("This NPVS export is tied to recipients.", "9abddf48a049"));
        const int wrapStart = 53;
        const int metadataStart = wrapStart + 80;
        if (header.Length < metadataStart + 4 + TagSize)
            throw new FormatException(I18n.Diagnostic("Invalid NPVS v5 password block.", "35a42259b3a4"));
        int sealedMetadataLength = ReadLength(header[metadataStart..], header.Length - metadataStart - 4);
        if (sealedMetadataLength != header.Length - metadataStart - 4 || sealedMetadataLength < TagSize ||
            body.Length < 38 || !body.StartsWith("NPF\u0001"u8))
            throw new FormatException(I18n.Diagnostic("Invalid NPVS v5 metadata block.", "0274ff75ae73"));
        int iterations = ReadLength(header[wrapStart..], 2_000_000);
        byte[] key = Unwrap(password, header.Slice(wrapStart + 4, 16), header.Slice(wrapStart + 20, 60), iterations);
        try
        {
            byte[] metadataKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, key, 32, nonce.ToArray(), "NPVS-v5/metadata"u8.ToArray());
            try
            {
                var metadata = ParseSecretObject(metadataKey, nonce, header[(metadataStart + 4)..], header[..metadataStart]);
                CheckPolicy(metadata, []);
            }
            finally { CryptographicOperations.ZeroMemory(metadataKey); }
            return OpenFields(key, body);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static JsonObject OpenFields(byte[] key, ReadOnlySpan<byte> body)
    {
        var contentId = body[4..36];
        int count = BinaryPrimitives.ReadUInt16BigEndian(body[36..]);
        if (count is < 1 or > 8192) throw new FormatException(I18n.Diagnostic("Inadmissible number of NPVS fields.", "41739720dab4"));
        var remaining = body[38..];
        Dictionary<int, byte[]> fields = [];
        Span<byte> info = stackalloc byte[22];
        "NPV-fields-v1/field/"u8.CopyTo(info);
        Span<byte> aad = stackalloc byte[59];
        "NPV-fields-v1/record/"u8.CopyTo(aad);
        contentId.CopyTo(aad[21..]);
        Span<byte> fieldKey = stackalloc byte[32];
        Span<byte> zeroNonce = stackalloc byte[NonceSize];
        zeroNonce.Clear();
        try
        {
            for (int i = 0; i < count; i++)
            {
                if (remaining.Length < 6) throw new FormatException(I18n.Diagnostic("Cut-off NPVS field.", "0c1d6562d34d"));
                int id = BinaryPrimitives.ReadUInt16BigEndian(remaining);
                int size = BinaryPrimitives.ReadUInt16BigEndian(remaining[4..]);
                if (size < TagSize || size > remaining.Length - 6 || fields.ContainsKey(id))
                    throw new FormatException(I18n.Diagnostic("Invalid or duplicate NPVS field.", "63c5886ef418"));
                remaining[..2].CopyTo(info[20..]);
                remaining[..2].CopyTo(aad[53..]);
                BinaryPrimitives.WriteInt32BigEndian(aad[55..], size - TagSize);
                HKDF.DeriveKey(HashAlgorithmName.SHA256, key, fieldKey, contentId, info);
                fields.Add(id, Decrypt(fieldKey, zeroNonce, remaining.Slice(6, size), aad));
                remaining = remaining[(6 + size)..];
            }
            if (remaining.Length is not (0 or 32) || !fields.Remove(ushort.MaxValue, out var manifest))
                throw new FormatException(I18n.Diagnostic("NPVS field directory is missing or incorrect.", "ef42bf6867b8"));
            try
            {
                var document = ParseObject(manifest);
                RestoreFields(document, fields);
                return document;
            }
            finally { CryptographicOperations.ZeroMemory(manifest); }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(fieldKey);
            foreach (var field in fields.Values) CryptographicOperations.ZeroMemory(field);
        }
    }

    private static void RestoreFields(JsonNode node, Dictionary<int, byte[]> fields)
    {
        if (node is JsonObject obj)
            foreach (var (key, field) in obj.ToArray()) Restore(field, value => obj[key] = value);
        else if (node is JsonArray array)
            for (int i = 0; i < array.Count; i++)
            {
                int index = i;
                Restore(array[index], value => array[index] = value);
            }

        void Restore(JsonNode? field, Action<string> replace)
        {
            if (field is JsonValue value && value.TryGetValue<int>(out int id) && fields.TryGetValue(id, out var text))
            {
                string decoded = Utf8.GetString(text);
                replace(decoded.Length >= 2 && decoded[0] == '"' && decoded[^1] == '"' ?
                    JsonSerializer.Deserialize<string>(decoded) ?? "" : decoded);
            }
            else if (field is JsonObject or JsonArray) RestoreFields(field, fields);
        }
    }

    private static void CheckPolicy(JsonObject value, IReadOnlyList<string> fields)
    {
        foreach (var (name, item) in value)
        {
            if (fields.Contains(name) || item is null || item is JsonObject { Count: 0 }) continue;
            throw new FormatException(I18n.Diagnostic("The NPVS export contains additional rules or fields without a secure allocation.", "6f30f51a6451"));
        }
    }

    private static byte[] Unwrap(string? password, ReadOnlySpan<byte> salt, ReadOnlySpan<byte> wrap, int iterations)
    {
        if (salt.Length != 16 || wrap.Length != 60 || iterations is < 1 or > 2_000_000)
            throw new FormatException(I18n.Diagnostic("Invalid NPVS password parameters.", "8a311217e95a"));
        if (string.IsNullOrEmpty(password) || Encoding.UTF8.GetByteCount(password) > 1024)
            throw new FormatException(I18n.Diagnostic("Enter the sender’s NPVS password.", "4d3eab1c2396"));
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(password.AsSpan(), salt, iterations, HashAlgorithmName.SHA256, 32);
        try { return Decrypt(key, wrap[..NonceSize], wrap[NonceSize..], salt); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static JsonObject ParseSecretObject(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> sealedData, ReadOnlySpan<byte> aad)
    {
        var clear = Decrypt(key, nonce, sealedData, aad);
        try { return ParseObject(clear); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    private static JsonObject ParseObject(ReadOnlySpan<byte> data) => JsonNode.Parse(data, documentOptions: JsonOptions) as JsonObject ??
        throw new FormatException(I18n.Diagnostic("The NPVS container requires a JSON object.", "f9735800cb10"));

    private static byte[] Decrypt(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> sealedData, ReadOnlySpan<byte> aad)
    {
        using var cipher = new ChaCha20Poly1305(key);
        byte[] output = new byte[sealedData.Length - TagSize];
        cipher.Decrypt(nonce, sealedData[..^TagSize], sealedData[^TagSize..], output, aad);
        return output;
    }

    private static int ReadLength(ReadOnlySpan<byte> data, int maximum)
    {
        uint value = BinaryPrimitives.ReadUInt32BigEndian(data);
        if (maximum < 0 || value > maximum) throw new FormatException(I18n.Diagnostic("Invalid NPVS long field.", "d564d3d2683f"));
        return (int)value;
    }
}
