using System.Net;
using MultiTunnelDL.Core;

internal static class LeakReportChecks
{
    public static async Task Run()
    {
        using var http = new HttpClient(new DiagnosticEndpoint());
        var region = await Engine.ReadExitRegion(http, default);
        if (region.State != "NL" || !region.Detail.Contains("AS64500", StringComparison.Ordinal) ||
            region.Detail.Contains("198.51.100.8", StringComparison.Ordinal))
            throw new InvalidOperationException("The region report must read network metadata without displaying a second unmasked IP.");
        var denied = await Engine.ReadService(http, "Fixture", new Uri("https://example.invalid/"), default);
        if (denied.State != "HTTP access restricted" || !denied.Detail.Contains("HTTP 403", StringComparison.Ordinal))
            throw new InvalidOperationException("An HTTP challenge must be reported as restricted reachability.");
        await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
        try { await engine.Diagnose(Engine.DirectRoute, null, default); }
        catch (FormatException) { return; }
        throw new InvalidOperationException("The leak test must refuse a direct route.");
    }

    private sealed class DiagnosticEndpoint : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!request.Options.TryGetValue(Transport.NoRedirect, out bool noRedirect) || !noRedirect)
                throw new InvalidOperationException("Diagnostic requests must opt out of redirects.");
            return Task.FromResult(request.RequestUri?.Host == "ipleak.net"
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"ip":"198.51.100.8","country_code":"NL","as_number":64500,"isp_name":"Fixture"}""")
                }
                : new HttpResponseMessage(HttpStatusCode.Forbidden));
        }
    }
}
