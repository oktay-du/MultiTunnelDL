using System.Globalization;
using System.Text;

namespace MultiTunnelDL.Core;

public static class RouteRegions
{
    public static readonly (string Code, string Name)[] LocalRegions =
    [
        ("ir", "Iran"), ("cn", "China"), ("ru", "Russia"), ("af", "Afghanistan"),
        ("id", "Indonesia"), ("tr", "Turquoise"), ("br", "Brazil"), ("de", "Germany"),
        ("en", "English"), ("gb", "United Kingdom"), ("us", "United States of America"), ("ca", "Canada"),
        ("au", "Australia"), ("ie", "Ireland"), ("nz", "New Zealand"), ("fr", "France"), ("nl", "Netherlands"),
        ("it", "Italy"), ("es", "Spain"), ("pt", "Portugal"), ("mx", "Mexico"), ("ar", "Argentina"),
        ("cl", "Chile"), ("co", "Colombia"), ("pe", "Peru"), ("uy", "Uruguay"), ("ua", "Ukraine"),
        ("jp", "Japan"), ("kr", "South Korea"), ("vn", "Vietnam"), ("no", "Norway"), ("se", "Sweden"),
        ("pl", "Poland"), ("mk", "Nordmazedonien"), ("hu", "Hungary"), ("lt", "Lithuania"), ("il", "Israel"),
        ("other", "Other")
    ];

    public static string ValidateCountry(string value)
    {
        value = value.Trim().ToLowerInvariant();
        if (value.Length == 0 || value == "auto") return "";
        if (value.Length != 2 || !value.All(char.IsAsciiLetter))
            throw new FormatException(I18n.Diagnostic("Enter a two-digit country code, e.g. de, or Auto.", "743f24966c84"));
        // Windows globalization data can omit the ISO code of Western Sahara.
        if(value=="eh")return value;
        try { return new RegionInfo(value.ToUpperInvariant()).TwoLetterISORegionName.ToLowerInvariant(); }
        catch (ArgumentException) { throw new FormatException(I18n.Diagnostic("Unknown country code.", "2a167cc527be")); }
    }

    internal static string Infer(string name)
    {
        int previous = -1;
        foreach (Rune rune in name.EnumerateRunes())
        {
            int current = rune.Value - 0x1F1E6;
            if (current is < 0 or > 25) { previous = -1; continue; }
            if (previous >= 0)
            {
                try { return ValidateCountry(string.Concat((char)('a' + previous), (char)('a' + current))); }
                catch (FormatException) { return ""; }
            }
            previous = current;
        }
        return "";
    }
}
