using System.Buffers.Binary;
using System.Text;

namespace MultiTunnelDL.Core;

internal static class Ed2kCollection
{
    internal static DownloadInput[] Read(byte[] data)
    {
        if (data.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(data) is 1 or 2)
        {
            try { return Ed2kDiscovery.ReadBinaryCollection(data); }
            catch (InvalidDataException error) { throw new FormatException(I18n.Diagnostic("The eMule collection contains invalid metadata.", "2772909cdadc"), error); }
        }
        using var input = new StreamReader(new MemoryStream(data, writable: false), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var links = input.ReadToEnd().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.StartsWith("ed2k://|file|", StringComparison.OrdinalIgnoreCase)).Take(501).ToArray();
        if (links.Length is < 1 or > 500) throw new FormatException(I18n.Diagnostic("An eMule collection needs 1 to 500 file links.", "650b7400dd1f"));
        return links.Select(link => new DownloadInput(link, Kind: "ed2k")).ToArray();
    }
}
