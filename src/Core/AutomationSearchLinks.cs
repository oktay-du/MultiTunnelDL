using System.ComponentModel;
using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal static class AutomationSearchLinks
{
    private const string Prefix = "multitunneldl-search:";
    private const string Purpose = "search-result-v1";
    private static readonly HashSet<string> SecretParameters = new(StringComparer.OrdinalIgnoreCase)
    {
        "api", "apikey", "api_key", "access_token", "token", "key", "passkey", "password", "auth",
        "authkey", "rsskey", "signature", "sig", "x-amz-signature", "x-amz-credential"
    };
    private sealed record Reference(string Purpose, string Source, string Kind, string Link, DateTimeOffset ExpiresAt);

    internal static SearchResults Protect(SearchResults result) =>
        result with { Hits = result.Hits.Select(ProtectHit).ToArray() };

    internal static string Resolve(string link, string? source, string kind)
    {
        if (!link.StartsWith(Prefix, StringComparison.Ordinal)) return link;
        if (link.Length > 65536 || string.IsNullOrWhiteSpace(source))
            throw new FormatException(I18n.Diagnostic("Enter the search reference together with its search provider.", "7c6fd6c7d730"));
        try
        {
            var payload = Storage.Protect(Convert.FromBase64String(link[Prefix.Length..]), false);
            try
            {
                var reference = JsonSerializer.Deserialize<Reference>(payload, Storage.Json);
                if (reference is null || reference.Purpose != Purpose || reference.ExpiresAt <= DateTimeOffset.UtcNow ||
                    !string.Equals(reference.Source, source, StringComparison.OrdinalIgnoreCase) ||
                    reference.Kind != kind || string.IsNullOrWhiteSpace(reference.Link))
                    throw new FormatException();
                return reference.Link;
            }
            finally { CryptographicOperations.ZeroMemory(payload); }
        }
        catch (Exception error) when (error is FormatException or JsonException or Win32Exception)
        { throw new FormatException(I18n.Diagnostic("The search reference has expired or belongs to another search provider or hit type.", "ac78fc299c93"), error); }
    }

    internal static string Display(string link, string kind) =>
        SensitiveUri(link, kind) is { } address ? address.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped) : link;

    internal static SearchHit ProtectHit(SearchHit hit) => ProtectHit(hit, false);

    internal static SearchHit ProtectHit(SearchHit hit, bool force)
    {
        var alternate = hit.OtherSources?.Select(ProtectHit).ToArray();
        var address = SensitiveUri(hit.Link, hit.Kind);
        if (!force && address is null) return hit with { OtherSources = alternate };
        var reference = new Reference(Purpose, hit.Source, hit.Kind, hit.Link, DateTimeOffset.UtcNow.AddHours(8));
        var data = JsonSerializer.SerializeToUtf8Bytes(reference, Storage.Json);
        try
        {
            return hit with
            {
                Link = Prefix + Convert.ToBase64String(Storage.Protect(data, true)),
                LinkHost = address?.IdnHost ?? hit.LinkHost,
                OtherSources = alternate
            };
        }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    private static Uri? SensitiveUri(string link, string kind)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https")) return null;
        return address.UserInfo.Length > 0 || address.Query.Length > 0 && (kind is "nzb" or "usenet" ||
            address.Query.TrimStart('?').Split('&').Any(value => SecretParameters.Contains(Uri.UnescapeDataString(value.Split('=', 2)[0]))))
            ? address : null;
    }
}
