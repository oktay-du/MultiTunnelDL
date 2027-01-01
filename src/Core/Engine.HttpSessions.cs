namespace MultiTunnelDL.Core;

internal sealed record HttpDownloadSession(string Origin, string Cookie)
{
    internal static readonly HttpRequestOptionsKey<HttpDownloadSession> Option = new("MultiTunnelDL.DownloadSession");

    internal bool Matches(Uri address) => address.Scheme == "https" && address.HostNameType == UriHostNameType.Dns &&
        OriginOf(address).Equals(Origin, StringComparison.OrdinalIgnoreCase);

    internal void Apply(HttpRequestMessage request)
    {
        if (request.RequestUri is not { IsAbsoluteUri: true } address || !Matches(address) ||
            request.Headers.Contains("Cookie") || request.Headers.Authorization is not null) return;
        request.Headers.Add("Cookie", Cookie);
        request.Options.Set(Option, this);
    }

    internal static string ValidateCookie(string input)
    {
        if (input.Length > 4096 || input.Any(character => character is < ' ' or > '~'))
            throw new FormatException(I18n.Diagnostic("Cookie data must contain printable characters and must not exceed 4096 characters.", "86a65af263f3"));
        var pairs = input.Split(';', StringSplitOptions.TrimEntries);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in pairs)
        {
            int separator = pair.IndexOf('=');
            if (separator <= 0) throw InvalidCookie();
            var name = pair[..separator];
            var value = pair[(separator + 1)..].AsSpan();
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"') value = value[1..^1];
            if (!name.All(character => char.IsAsciiLetterOrDigit(character) || "!#$%&'*+-.^`|~_".Contains(character)) ||
                !names.Add(name)) throw InvalidCookie();
            foreach (var character in value)
                if (character is ' ' or '"' or ',' or ';' or '\\') throw InvalidCookie();
        }
        return string.Join("; ", pairs);

        static FormatException InvalidCookie() => new("Enter the cookie in the format name=value; name2=valu2.");
    }

    internal static string ValidateOrigin(string input)
    {
        var uri = Engine.WebUrl(input);
        string host = uri.IdnHost.TrimEnd('.');
        if (uri.Scheme != "https" || uri.HostNameType != UriHostNameType.Dns ||
            !host.Contains('.') || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) || Engine.IsOnion(host) ||
            uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new FormatException(I18n.Diagnostic("Enter an HTTPS address with a host and optional port, for example https://download.example", "6bb75af1f3e5"));
        return OriginOf(uri);
    }

    private static string OriginOf(Uri uri) => new UriBuilder(uri.Scheme, uri.IdnHost, uri.Port).Uri.GetLeftPart(UriPartial.Authority);
}

public sealed partial class Engine
{
    public string[] HttpDownloadSessionOrigins()
    {
        lock (gate) return state.HttpDownloadSessions.Select(item => item.Origin).Order().ToArray();
    }

    public void SaveHttpDownloadSession(string address, string cookie)
    {
        string origin = HttpDownloadSession.ValidateOrigin(address);
        string value = HttpDownloadSession.ValidateCookie(cookie);
        lock (gate)
        {
            var previous = state.HttpDownloadSessions;
            if (previous.Count >= 40 && previous.All(item => !item.Origin.Equals(origin, StringComparison.OrdinalIgnoreCase)))
                throw new FormatException(I18n.Diagnostic("Up to 40 HTTP sessions can be stored.", "90b6df949387"));
            state.HttpDownloadSessions = [.. previous.Where(item => !item.Origin.Equals(origin, StringComparison.OrdinalIgnoreCase)),
                new(origin, value)];
            try { Storage.Save(state); }
            catch { state.HttpDownloadSessions = previous; throw; }
        }
    }

    public bool RemoveHttpDownloadSession(string address)
    {
        string origin = HttpDownloadSession.ValidateOrigin(address);
        lock (gate)
        {
            var previous = state.HttpDownloadSessions;
            var remaining = previous.Where(item => !item.Origin.Equals(origin, StringComparison.OrdinalIgnoreCase)).ToList();
            if (remaining.Count == previous.Count) return false;
            state.HttpDownloadSessions = remaining;
            try { Storage.Save(state); }
            catch { state.HttpDownloadSessions = previous; throw; }
            return true;
        }
    }

    private HttpDownloadSession? DownloadSessionFor(Uri address) =>
        state.HttpDownloadSessions.FirstOrDefault(item => item.Matches(address));
}
