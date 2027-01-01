using System.Net;
using System.Text.Json;
using MultiTunnelDL.Core;

internal static class BiglyBtTemplateOfflineChecks
{
    private const string Primary = "BiglyBT offline index";
    private const string Secondary = "BiglyBT occupied name";
    private const string Cookie = "fixture=template";
    private const string Magnet = "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567";

    internal static Task Run(string folder) => NzbLoopbackOfflineChecks.WithEmptyStorage(folder, Check);

    private static async Task Check(string folder)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = deadline.Token;
        string file = Path.Combine(folder, "mtdl-biglybt-templates-fixture.json");
        if (Path.Exists(file)) throw new IOException("The template fixture needs a free file name.");
        try
        {
            await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
            string original = Bundle("search");
            await File.WriteAllTextAsync(file, original, token);
            var first = await engine.ReviewBiglyBtTemplates(file, token);
            if (first is not { Entries: [{ Name: Primary, Origin: "https://index.fixture.invalid", CookieRequired: true, Availability: "new" },
                    { Name: Secondary, Availability: "new" }], Revision.Length: 64 } || engine.ListServices().Length != 0)
                throw new IOException("BiglyBT preview must expose both uncommitted templates and the sanitized origin.");
            await File.WriteAllTextAsync(file, original + "\n", token);
            await Reject<BiglyBtTemplateChangedException>(() =>
                engine.ImportReviewedBiglyBtTemplates(new(file, first.Revision, [0]), token));
            var reviewed = await engine.ReviewBiglyBtTemplates(file, token);
            engine.SaveService(Secondary, "torznab", "https://different.fixture.invalid/", "", "");
            await Reject<BiglyBtTemplateChangedException>(() =>
                engine.ImportReviewedBiglyBtTemplates(new(file, reviewed.Revision, [0]), token));
            reviewed = await engine.ReviewBiglyBtTemplates(file, token);
            if (reviewed.Entries is not [{ Availability: "new" }, { Availability: "name-conflict" }])
                throw new IOException("A newly occupied template name must invalidate the prior preview.");
            await Reject<FormatException>(() => engine.ImportReviewedBiglyBtTemplates(new(file, reviewed.Revision, [0, 1]), token));
            if (engine.ListServices() is not [{ Name: Secondary, Kind: "torznab" }])
                throw new IOException("A rejected mixed selection partially overwrote the service list.");
            var imported = await engine.ImportReviewedBiglyBtTemplates(new(file, reviewed.Revision, [0]), token);
            if (imported is not [{ Name: Primary, Kind: "biglybt-json", HasCredential: false }])
                throw new IOException("Import must commit only the explicitly selected template.");

            engine.SaveBiglyBtSearchCookie(Primary, Cookie);
            var same = await engine.ReviewBiglyBtTemplates(file, token);
            if (!same.Entries[0].CookieRetained ||
                await engine.ImportReviewedBiglyBtTemplates(new(file, same.Revision, [0]), token) is not [{ HasCredential: true }])
                throw new IOException("The exact same endpoint was unable to retain its search cookie.");

            using var fixture = new SearchFixture();
            using var http = new HttpClient(fixture);
            const string query = "C# & docs";
            var hits = await Services.Search(ConfiguredTemplate(), http, query, token);
            if (hits is not [{ Title: "Fixture release", Link: Magnet, Bytes: 123, Seeders: 7 }] || fixture.Requests != 1)
                throw new IOException("The approved template did not map the simulated Newznab-style result fields.");

            await File.WriteAllTextAsync(file, Bundle("other"), token);
            var changed = await engine.ReviewBiglyBtTemplates(file, token);
            if (changed.Entries[0].CookieRetained ||
                await engine.ImportReviewedBiglyBtTemplates(new(file, changed.Revision, [0]), token) is not [{ HasCredential: false }])
                throw new IOException("Changing the endpoint must clear its former search cookie.");
            await Reject<FormatException>(() => Services.Search(ConfiguredTemplate(), http, query, token));
            if (fixture.Requests != 1 ||
                Storage.Read().Services.First(service => service.Name == Secondary).Kind != "torznab")
                throw new IOException("An uncredentialed endpoint issued a request or replaced the conflicting service.");
            Console.WriteLine("BiglyBT templates offline: changed bytes, conflicting names, atomic selection, verified search mapping and endpoint-scoped cookie passed.");
        }
        finally { File.Delete(file); }
    }

    private static Service ConfiguredTemplate() => Storage.Read().Services.Single(service => service.Name == Primary);

    private static string Bundle(string endpoint) => $$"""
        {"vuze":{"components":[
          {"type":1,"content":{"type":2,"name":"{{Primary}}","web.search_url_format":"https://index.fixture.invalid/{{endpoint}}?q=%s",
            "web.needs_auth":true,"json.path":"Results","web.maps":[
              {"field":1,"name":"Title"},{"field":102,"name":"Link"},{"field":3,"name":"Bytes"},{"field":5,"name":"Seeds"}]} },
          {"type":1,"content":{"type":2,"name":"{{Secondary}}","web.search_url_format":"https://second.fixture.invalid/search?q=%s",
            "json.path":"Results","web.maps":[{"field":1,"name":"Title"},{"field":102,"name":"Link"}]} }
        ]} }
        """;

    private static async Task Reject<TError>(Func<Task> operation) where TError : Exception
    {
        try { await operation(); }
        catch (TError) { return; }
        throw new InvalidOperationException($"Expected the template operation to reject with {typeof(TError).Name}.");
    }

    private sealed class SearchFixture : HttpMessageHandler
    {
        internal int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (request.RequestUri?.AbsoluteUri != "https://index.fixture.invalid/search?q=C%23%20%26%20docs" ||
                request.Method != HttpMethod.Get || !request.Headers.TryGetValues("Cookie", out var cookies) ||
                cookies.SingleOrDefault() != Cookie || !request.Options.TryGetValue(Transport.NoRedirect, out bool noRedirect) || !noRedirect)
                throw new InvalidOperationException("Unexpected request from the approved BiglyBT template.");
            Requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    Results = new[] { new { Title = "Fixture release", Link = Magnet, Bytes = 123, Seeds = 7 } }
                }))
            });
        }
    }
}
