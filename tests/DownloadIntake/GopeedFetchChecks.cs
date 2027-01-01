using System.Net;
using MultiTunnelDL.Core;

internal static class GopeedFetchChecks
{
    internal static async Task Run()
    {
        using var handler = new RedirectFixture();
        using var client = new HttpClient(handler);
        var headers = new Dictionary<string, string> { ["X-Fixture"] = "bound" };
        var reply = await GopeedFetch.Read(client, new Uri("https://test.invalid/a/start"),
            HttpMethod.Get, headers, default);
        if (reply is not { Status: 200, Url: "https://test.invalid/done", Body: "ok" } ||
            !handler.Requests.SequenceEqual(["/a/start", "/final", "/done"]))
            throw new IOException("Same-origin redirects did not return the final file.");

        foreach (var target in new[] { "https://else.invalid/", "http://test.invalid/", "https://test.invalid:8443/" })
        {
            handler.Requests.Clear();
            handler.Redirect = target;
            try
            {
                await GopeedFetch.Read(client, new Uri("https://test.invalid/start"), HttpMethod.Get, headers, default);
                throw new InvalidOperationException("The plugin fetched a redirect outside its permitted origin.");
            }
            catch (FormatException) { }
            if (!handler.Requests.SequenceEqual(["/start"])) throw new IOException("A disallowed redirect reached the HTTP handler.");
        }

        handler.Requests.Clear();
        handler.Redirect = "/start";
        try
        {
            await GopeedFetch.Read(client, new Uri("https://test.invalid/start"), HttpMethod.Get, headers, default);
            throw new InvalidOperationException("A redirect cycle completed.");
        }
        catch (IOException) { }
        if (!handler.Requests.SequenceEqual(["/start"])) throw new IOException("A redirect cycle was requested twice.");
    }

    private sealed class RedirectFixture : HttpMessageHandler
    {
        internal List<string> Requests { get; } = [];
        internal string? Redirect { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Requests.Add(path);
            if (!request.Options.TryGetValue(Transport.NoRedirect, out bool manual) || !manual ||
                request.Headers.GetValues("X-Fixture").Single() != "bound")
                throw new IOException("The bound plugin request lost its restrictions.");
            if (path == "/done") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PermanentRedirect)
            {
                Headers = { Location = new Uri(Redirect ?? (path == "/final" ? "/done" : "../final"), UriKind.RelativeOrAbsolute) }
            });
        }
    }
}
