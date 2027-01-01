namespace MultiTunnelDL.Core;

internal sealed class DownloadHttpHeaders
{
    internal static readonly HttpRequestOptionsKey<DownloadHttpHeaders> Option = new("MultiTunnelDL.DownloadHttpHeaders");
    private readonly Dictionary<string, Dictionary<string, string>> origins = new(StringComparer.OrdinalIgnoreCase);

    internal static DownloadHttpHeaders Parse(string? configuration)
    {
        var rules = new DownloadHttpHeaders();
        if (string.IsNullOrEmpty(configuration)) return rules;
        if (configuration.Length > 24000) throw new FormatException(I18n.Diagnostic("The list of HTTP headers is too long.", "bf5309ef0ce7"));
        var lines = configuration.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length > 40) throw new FormatException(I18n.Diagnostic("Up to 40 HTTP header rules are possible.", "d380385048ea"));
        using var validation = new HttpRequestMessage();
        for (int index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            int separator = line.IndexOf(' ');
            int colon = separator < 0 ? -1 : line.IndexOf(':', separator + 1);
            if (colon < 0) throw Invalid(index);
            var address = ParseAddress(line[..separator], index, originOnly: true);
            string name = line[(separator + 1)..colon].Trim().ToLowerInvariant();
            string value = line[(colon + 1)..].Trim();
            if (name is not ("accept" or "accept-language" or "referer" or "origin") ||
                value.Length is < 1 or > 512 || value.Any(character => character is < ' ' or > '~'))
                throw Invalid(index);
            if (name is "referer" or "origin")
            {
                var headerAddress = ParseAddress(value, index, originOnly: name == "origin");
                value = name == "origin" ? Origin(headerAddress) : headerAddress.AbsoluteUri;
            }
            try { validation.Headers.Add(name, value); }
            catch (FormatException) { throw Invalid(index); }
            validation.Headers.Clear();
            string origin = Origin(address);
            if (!rules.origins.TryGetValue(origin, out var headers)) rules.origins[origin] = headers = new();
            if (!headers.TryAdd(name, value)) throw new FormatException($"{I18n.Diagnostic("HTTP header rule", "0ec40b1b906a")} {index + 1} {I18n.Diagnostic("is duplicated.", "9feccdee1f9c")}");
        }
        return rules;
    }

    internal void Apply(HttpRequestMessage request)
    {
        if (origins.Count == 0) return;
        request.Options.Set(Option, this);
        if (request.RequestUri is not { IsAbsoluteUri: true } address ||
            !origins.TryGetValue(Origin(address), out var headers)) return;
        foreach (var (name, value) in headers)
            if (!request.Headers.Contains(name)) request.Headers.Add(name, value);
    }

    private static Uri ParseAddress(string value, int index, bool originOnly)
    {
        if (value.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)) ||
            !Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.UserInfo.Length != 0 || uri.Host.Length == 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            originOnly && uri.AbsolutePath != "/")
            throw Invalid(index);
        return uri;
    }

    private static string Origin(Uri uri) => uri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped);

    private static FormatException Invalid(int index) =>
        new($"HTTP header rule {index + 1} is invalid. Use https://host HeaderName: Value.");
}
