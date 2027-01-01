using System.Net;
using System.Net.Security;

namespace MultiTunnelDL.Core;

/// <summary>Explicit origin opt-in for anonymous, single-file HTTPS downloads only.</summary>
internal static class HttpCertificateExceptions
{
    internal static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        if (value.Length > 8192) throw new FormatException(I18n.Diagnostic("The list of HTTPS targets is too long.", "3565ababe8ba"));
        var origins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in value.Split(['\r','\n',','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!raw.StartsWith("https://",StringComparison.OrdinalIgnoreCase) ||
                raw.IndexOfAny(['*','?','#','\\','@','%']) >= 0 || raw.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ||
                raw[8..].TrimEnd('/').Contains('/') || !Uri.TryCreate(raw, UriKind.Absolute, out var target) ||
                !Engine.IsPublicHttpsAddress(target) || target.Port <= 0 || target.IdnHost.EndsWith('.') ||
                target.IdnHost.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) ||
                target.IdnHost.EndsWith(".home.arpa", StringComparison.OrdinalIgnoreCase))
                throw new FormatException(I18n.Diagnostic("Enter an exact HTTPS host and optional port, such as https://files.example:8443. Paths and wildcards are not allowed.", "5bccddf82873"));
            origins.Add(Origin(target));
        }
        if (origins.Count is < 1 or > 64) throw new FormatException(I18n.Diagnostic("Please enter 1 to 64 HTTPS destinations.", "bb139ffe8f34"));
        return string.Join("\n", origins.Order(StringComparer.OrdinalIgnoreCase));
    }

    private static string Origin(Uri uri) =>
        new UriBuilder(Uri.UriSchemeHttps, uri.IdnHost, uri.Port).Uri.GetLeftPart(UriPartial.Authority);

    internal static bool Applies(string? origins, DownloadItem job, Uri url, bool authenticated)
        => !string.IsNullOrEmpty(origins) && !authenticated && job.Kind == "http" && job.AccountName == null &&
            job.Plugin == null && job.Builtin == null && url.Scheme == Uri.UriSchemeHttps &&
            url.UserInfo.Length == 0 && string.IsNullOrEmpty(url.Query) && Engine.IsPublicHttpsAddress(url) &&
            origins.Split('\n').Contains(Origin(url),StringComparer.OrdinalIgnoreCase);

    // Dedicated handler, never shared with a session, another destination or the proxy's own TLS.
    internal static HttpClient Client(Uri origin, Func<string,int,CancellationToken,Task<Stream>> dial)
    {
        if (!Engine.IsPublicHttpsAddress(origin)) throw new FormatException(I18n.Diagnostic("Invalid HTTPS target.", "4476687989f2"));
        var tls = Transport.TlsOptions();
        tls.AllowTlsResume = false;
        tls.RemoteCertificateValidationCallback = (_, cert, _, errors) =>
            cert != null && (errors & ~(SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch)) == 0;
        var sockets = new SocketsHttpHandler
        {
            UseCookies = false, UseProxy = false, AllowAutoRedirect = false, SslOptions = tls,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            ConnectCallback = (ctx,ct) =>
            {
                if (!ctx.DnsEndPoint.Host.Equals(origin.IdnHost.Trim('[',']'), StringComparison.OrdinalIgnoreCase) ||
                    ctx.DnsEndPoint.Port != origin.Port)
                    throw new IOException(I18n.Diagnostic("Deviating TLS target blocked.", "28006ef68d29"));
                // The already selected transport opens the stream, including any proxy and tunnel hops.
                return new ValueTask<Stream>(dial(origin.IdnHost,origin.Port,ct));
            }
        };
        return new HttpClient(new ExactFile(origin, sockets)) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private sealed class ExactFile(Uri origin, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method != HttpMethod.Get || request.RequestUri?.AbsoluteUri != origin.AbsoluteUri ||
                request.Content != null || request.Headers.Any(h => h.Key != "User-Agent"))
                throw new IOException(I18n.Diagnostic("TLS exception allowed only for the selected file without login data.", "ffdd9e0746bc"));
            request.Version = HttpVersion.Version11;
            request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
            var reply = await base.SendAsync(request,token).ConfigureAwait(false);
            if ((int)reply.StatusCode is >= 300 and <= 399)
            {
                reply.Dispose();
                throw new IOException(I18n.Diagnostic("Redirects are blocked while a TLS exception is active. Check the final destination separately.", "ad576f0aae30"));
            }
            return reply;
        }
    }
}
