using System.Globalization;

namespace MultiTunnelDL.Core;

internal static class EpgHelper
{
    private static readonly string[] Formats = ["yyyyMMddHHmmss zzz", "yyyyMMddHHmm zzz", "yyyyMMddHH zzz"];

    internal static bool TryParseTimestamp(string? value, out DateTimeOffset stamp)
    {
        stamp=default;
        if(string.IsNullOrWhiteSpace(value) || value.Length>48)return false;
        var parts=value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(parts.Length is <1 or >2)return false;
        var offset=parts.Length==1 || parts[1] is "UTC" or "GMT" or "Z"?"+00:00":parts[1];
        if(offset.Length==5 && offset[0] is '+' or '-')offset=offset.Insert(3,":");
        return DateTimeOffset.TryParseExact(parts[0]+" "+offset,Formats,CultureInfo.InvariantCulture,
            DateTimeStyles.None,out stamp);
    }
}
