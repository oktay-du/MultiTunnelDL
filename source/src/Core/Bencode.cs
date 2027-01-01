using System.Globalization;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed record Bencode(object Value, int Start, int End)
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    public Dictionary<string, Bencode> Map => Value as Dictionary<string, Bencode> ?? throw Invalid();
    public List<Bencode> Items => Value as List<Bencode> ?? throw Invalid();
    public ReadOnlyMemory<byte> Bytes => Value is ReadOnlyMemory<byte> bytes ? bytes : throw Invalid();
    public string Text => Utf8.GetString(Bytes.Span);
    public long Number => Value is long number ? number : throw Invalid();

    public static Bencode Parse(byte[] bytes, bool allowTrailing = false, string binaryDictionary = "piece layers",
        bool allowBinaryKeys = false, int maxNodes = int.MaxValue)
    {
        int cursor = 0;
        var node = Read(bytes, ref cursor, 0, binaryDictionary, allowBinaryKeys, ref maxNodes);
        if (!allowTrailing && cursor != bytes.Length) throw Invalid();
        return node;
    }

    private static Bencode Read(byte[] bytes, ref int cursor, int depth, string binaryDictionary,
        bool allowBinaryKeys, ref int remainingNodes, bool binaryKeys = false)
    {
        if (depth > 32 || cursor >= bytes.Length || remainingNodes-- <= 0) throw Invalid();
        int start = cursor;
        var code = bytes[cursor];
        object value;
        if (code == (byte)'i')
        {
            cursor++;
            value = ParseNumber(bytes, ref cursor, (byte)'e');
        }
        else if (code == (byte)'l')
        {
            cursor++;
            List<Bencode> list = [];
            while (cursor < bytes.Length && bytes[cursor] != (byte)'e')
                list.Add(Read(bytes, ref cursor, depth + 1, binaryDictionary, allowBinaryKeys, ref remainingNodes));
            if (cursor++ >= bytes.Length) throw Invalid();
            value = list;
        }
        else if (code == (byte)'d')
        {
            cursor++;
            Dictionary<string, Bencode> map = new(StringComparer.Ordinal);
            while (cursor < bytes.Length && bytes[cursor] != (byte)'e')
            {
                var key = ReadString(bytes, ref cursor);
                var name = binaryKeys ? Convert.ToHexString(key.Span) : DictionaryKey(key.Span, allowBinaryKeys);
                if (!map.TryAdd(name, Read(bytes, ref cursor, depth + 1, binaryDictionary, allowBinaryKeys, ref remainingNodes,
                    depth == 0 && name == binaryDictionary))) throw Invalid();
            }
            if (cursor++ >= bytes.Length) throw Invalid();
            value = map;
        }
        else value = ReadString(bytes, ref cursor);
        return new(value, start, cursor);
    }

    private static string DictionaryKey(ReadOnlySpan<byte> key, bool allowBinaryKeys)
    {
        try { return Utf8.GetString(key); }
        catch (DecoderFallbackException) when (allowBinaryKeys) { return "\uFFFD" + Convert.ToHexString(key); }
    }

    private static ReadOnlyMemory<byte> ReadString(byte[] bytes, ref int cursor)
    {
        var count = ParseNumber(bytes, ref cursor, (byte)':');
        if (count < 0 || count > bytes.Length - cursor) throw Invalid();
        var result = bytes.AsMemory(cursor, (int)count);
        cursor += (int)count;
        return result;
    }

    private static long ParseNumber(byte[] bytes, ref int cursor, byte delimiter)
    {
        var length = bytes.AsSpan(cursor).IndexOf(delimiter);
        if (length is < 1 or > 20 ||
            !long.TryParse(bytes.AsSpan(cursor, length), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long number))
            throw Invalid();
        cursor += length + 1;
        return number;
    }

    private static FormatException Invalid() => new("Invalid Bencode data.");
}
