using System.Buffers.Binary;
using System.IO.Compression;
using MultiTunnelDL.Core;

internal static class AresLinkChecks
{
    internal static void Run()
    {
        if (AresLink.Preview("ARLNK://Chatroom:rooms.example:4567|Dokumente%20und%20Filme") is not
            { Kind: "chatroom", Format: "plain", Name: "Dokumente und Filme", Endpoint: "rooms.example:4567", Size: null })
            throw new InvalidOperationException("The Ares plain room link must retain its port and decoded room name.");

        byte[] room =
        [
            .. new byte[20], .. "CHATCHANNEL\0"u8, 192, 0, 2, 12, 0xd7, 0x11, 192, 168, 0, 6,
            .. "Filme und Serien\0Testthema\0"u8
        ];
        if (AresLink.Preview(Pack(room)) is not
            { Kind: "chatroom", Format: "binary", Name: "Filme und Serien", Endpoint: "192.0.2.12:4567",
                AlternateEndpoint: "192.168.0.6:4567", Topic: "Testthema" })
            throw new InvalidOperationException("The binary room link must preserve the address, alternate address, name, and topic.");

        var size = new byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(size, 4294967296);
        byte[] hash = Enumerable.Repeat((byte)0x7b, 20).ToArray();
        byte[] file =
        [
            .. "0000000000000000"u8, 0, 0, 0, 0, .. "Bibliothek und Bücher.pdf\0"u8,
            4, .. "Documents\0"u8, 6, .. "German\0"u8, 7, 192, 0, 2, 30, 0xd7, 0x11,
            8, .. hash, 9, .. size
        ];
        var decoded = AresLink.Preview(Pack(file));
        if (decoded is not { Kind: "file", Name: "Bibliothek und Bücher.pdf", Size: 4294967296,
                Genre: "Documents", Language: "German", LegacyMd5: null, Sources: ["192.0.2.30:4567"] } ||
            decoded.Sha1 != Convert.ToHexStringLower(hash))
            throw new InvalidOperationException("Binary Ares file links must retain UTF-8 text, SHA-1, 64-bit length, and source hints.");

        foreach (string invalid in new[] { "arlnk://chatroom:example.com:0|Bücher", "arlnk://AAAA",
            Pack([.. file, 8, .. Enumerable.Repeat((byte)1, 20)]), Pack(new byte[16385]), Pack(file, truncate: true) })
        {
            try { _ = AresLink.Preview(invalid); }
            catch (FormatException) { continue; }
            throw new InvalidOperationException("Ares link metadata must reject malformed, ambiguous and oversized input.");
        }
    }

    private static string Pack(byte[] data, bool truncate = false)
    {
        using var compressed = new MemoryStream();
        using (var zip = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true)) zip.Write(data);
        byte[] payload = compressed.ToArray();
        if (truncate) payload = payload[..^2];
        ushort key = 28435;
        for (int position = 0; position < payload.Length; position++)
        {
            byte encoded = (byte)(payload[position] ^ (key >> 8));
            payload[position] = encoded;
            key = unchecked((ushort)((encoded + key) * 23219 + 36126));
        }
        return "arlnk://" + Convert.ToBase64String(payload);
    }
}
