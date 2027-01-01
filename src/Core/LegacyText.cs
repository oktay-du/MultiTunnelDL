using System.Text;

namespace MultiTunnelDL.Core;

internal static class LegacyText
{
    private static readonly Encoding Ansi = CodePagesEncodingProvider.Instance.GetEncoding(1252) ?? Encoding.Latin1;
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

    internal static string Decode(ReadOnlySpan<byte> bytes, Encoding? fallback = null)
    {
        if (bytes.StartsWith(Encoding.UTF8.Preamble))
        {
            try { return StrictUtf8.GetString(bytes[3..]); }
            catch (DecoderFallbackException error)
            { throw new FormatException(I18n.Diagnostic("The file contains invalid UTF-8 characters.", "45ce7dd881a9"), error); }
        }
        if (bytes.StartsWith(Encoding.Unicode.Preamble)) return Encoding.Unicode.GetString(bytes[2..]);
        if (bytes.StartsWith(Encoding.BigEndianUnicode.Preamble)) return Encoding.BigEndianUnicode.GetString(bytes[2..]);
        try { return StrictUtf8.GetString(bytes); }
        catch (DecoderFallbackException) { return (fallback ?? Ansi).GetString(bytes); }
    }
}
