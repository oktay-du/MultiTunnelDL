using System.Buffers.Binary;

namespace MultiTunnelDL.Core;

internal static class DlnaImageHeader
{
    internal static void Validate(ReadOnlySpan<byte> data,string mime)
    {
        (long Width,long Height) dimensions=mime.ToLowerInvariant() switch
        {
            "image/jpeg" or "image/jpg"=>Jpeg(data),
            "image/png"=>Png(data),
            "image/bmp" or "image/x-ms-bmp"=>Bmp(data),
            _=>throw new FormatException(I18n.Diagnostic("Unknown DLNA image format.", "e46b5ee8247f"))
        };
        if(dimensions.Width is <1 or >16384||dimensions.Height is <1 or >16384||dimensions.Width*dimensions.Height>40_000_000)
            throw new FormatException(I18n.Diagnostic("Image dimensions exceed the local display limit.", "58889c627b37"));
    }
    private static (long,long) Png(ReadOnlySpan<byte> bytes)
    {
        ReadOnlySpan<byte> signature=[137,80,78,71,13,10,26,10];
        if(bytes.Length<33||!bytes[..8].SequenceEqual(signature)||BinaryPrimitives.ReadUInt32BigEndian(bytes[8..])!=13||
            !bytes.Slice(12,4).SequenceEqual("IHDR"u8))throw new FormatException(I18n.Diagnostic("Invalid PNG head.", "72ce5207f790"));
        return (BinaryPrimitives.ReadUInt32BigEndian(bytes[16..]),BinaryPrimitives.ReadUInt32BigEndian(bytes[20..]));
    }
    private static (long,long) Bmp(ReadOnlySpan<byte> bytes)
    {
        if(bytes.Length<26||!bytes[..2].SequenceEqual("BM"u8))throw new FormatException(I18n.Diagnostic("Invalid BMP head.", "e6b2991e925b"));
        uint dib=BinaryPrimitives.ReadUInt32LittleEndian(bytes[14..]);
        if(dib==12)return (BinaryPrimitives.ReadUInt16LittleEndian(bytes[18..]),BinaryPrimitives.ReadUInt16LittleEndian(bytes[20..]));
        if(dib<40||dib>(uint)bytes.Length-14)throw new FormatException(I18n.Diagnostic("Invalid BMP information header.", "cef7103202fa"));
        return (BinaryPrimitives.ReadInt32LittleEndian(bytes[18..]),Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(bytes[22..])));
    }
    private static (long,long) Jpeg(ReadOnlySpan<byte> bytes)
    {
        if(bytes.Length<4||bytes[0]!=255||bytes[1]!=216)throw new FormatException(I18n.Diagnostic("Invalid JPEG head.", "dd74e4f840e7"));
        int position=2;
        for(int segment=0;segment<4096&&position<bytes.Length;segment++)
        {
            if(bytes[position++]!=255)break;
            while(position<bytes.Length&&bytes[position]==255)position++;
            if(position>=bytes.Length)break;
            byte marker=bytes[position++];
            if(marker is 217 or 218 or 0)break;
            if(marker is 1 or >=208 and <=215)continue;
            if(position>bytes.Length-2)break;
            int length=BinaryPrimitives.ReadUInt16BigEndian(bytes[position..]);
            if(length<2||length>bytes.Length-position)break;
            if(marker is 192 or 193 or 194 or 195 or 197 or 198 or 199 or 201 or 202 or 203 or 205 or 206 or 207)
            {
                if(length<8)break;
                return (BinaryPrimitives.ReadUInt16BigEndian(bytes[(position+5)..]),BinaryPrimitives.ReadUInt16BigEndian(bytes[(position+3)..]));
            }
            position+=length;
        }
        throw new FormatException(I18n.Diagnostic("JPEG does not contain a valid picture frame.", "b39a958d7400"));
    }
}
