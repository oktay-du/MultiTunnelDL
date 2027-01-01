using System.Net;
using System.Text;
using System.Text.Json;
using MultiTunnelDL.Core;

internal static class ProviderFileChecks
{
    internal static async Task Run()
    {
        var source = new Uri("https://files.invalid/fixture.bin");
        var fake = new Fixture();
        using var http = new HttpClient(fake);
        const string secret = "fixture-token";
        Account AccountFor(string provider) => new(provider, provider, "fixture-route", secret, "", [], "auto", 2, true, "");

        var debrid = AccountFor("debrid-link");
        var account = await AccountProviders.Discover(debrid, http, CancellationToken.None);
        Assert(account.Plan == "premium" && account.PremiumUntil > DateTimeOffset.UtcNow &&
            account.Domains.SequenceEqual(["files.invalid"]), "Debrid-Link reads the confirmed plan and eligible domains");
        var listed = await AccountProviders.CheckFile(debrid, http, source, CancellationToken.None);
        var missing = await AccountProviders.CheckFile(debrid, http, new Uri(source, "unlisted.bin"), CancellationToken.None);
        Assert(listed is { Status: "available", Name: "fixture.bin", Length: 412 } && missing.Status == "unknown" &&
            fake.ListCalls == 1 && fake.AddCalls == 0, "Debrid-Link preview reuses history and never adds links");
        await Reject("password-required", () => AccountProviders.PrepareProviderFile(debrid, http, source, null, CancellationToken.None));
        var generated = await AccountProviders.PrepareProviderFile(debrid, http, source, "sample-pass", CancellationToken.None);
        Assert(generated.File is { Name: "fixture.bin", Length: 412 } && generated.Target?.Host == "dl.example.invalid",
            "Debrid-Link preparation reads the valid target and provider metadata");
        await Reject("unavailable", () => AccountProviders.PrepareProviderFile(debrid, http,
            new Uri(source, "removed.bin"), null, CancellationToken.None));
        await Reject("authentication", () => AccountProviders.Discover(debrid with { Secret = "expired-fixture" }, http, CancellationToken.None));

        var premiumize = AccountFor("premiumize");
        var hit = await AccountProviders.CheckFile(premiumize, http, source, CancellationToken.None);
        var miss = await AccountProviders.CheckFile(premiumize, http, new Uri(source, "unlisted.bin"), CancellationToken.None);
        Assert(hit is { Status: "available", Name: "fixture.bin", Length: 12345678901 } && miss.Status == "unknown",
            "Premiumize reads filename and numeric-string size; a cache miss does not mean offline");
        var direct = await AccountProviders.PrepareProviderFile(premiumize, http, source, null, CancellationToken.None);
        Assert(direct.File is { Status: "available", Name: "fixture.bin", Length: 412 } && direct.Target is not null,
            "Premiumize prepares a single file using directdl");

        var fichier = AccountFor("1fichier");
        var fichierSource = new Uri("https://1fichier.com/?fixture");
        Assert(await AccountProviders.CheckFile(fichier, http, fichierSource, CancellationToken.None) is
            { Status: "password-required", Name: "fixture.bin", Length: 412 }, "1fichier preserves metadata on a password-marked file");
        await Reject("password-required", () => AccountProviders.CheckFile(fichier, http,
            new Uri("https://1fichier.com/?locked"), CancellationToken.None));
        await Reject("unavailable", () => AccountProviders.CheckFile(fichier, http,
            new Uri("https://1fichier.com/?removed"), CancellationToken.None));
        var cooldown = debrid with { Secret = "rate-fixture" };
        await Reject("rate-limited", () => AccountProviders.CheckFile(cooldown, http, source, default));
        await Reject("rate-limited", () => AccountProviders.CheckFile(cooldown, http, source, default));
        Assert(fake.RateCalls == 1, "A cached Debrid-Link lookup honors its provider Retry-After.");
        using var unavailable = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        unavailable.Headers.RetryAfter = new(TimeSpan.FromMinutes(2));
        var maintenance = ProviderFailureException.Http(unavailable, accountApi: true);
        Assert(maintenance is { Code: "provider-unavailable", HttpStatus: 503, RetryAt: { } next } &&
            next > DateTimeOffset.UtcNow.AddMinutes(1), "An HTTP 503 Retry-After becomes a provider cooldown.");
        var blocked = AccountFor("premiumize") with { ProviderCooldown = maintenance, LastFailure = new("authentication", "fixture") };
        var isolated = new Fixture();
        using var alternateTransport = new HttpClient(isolated);
        Assert(blocked.ActiveProviderCooldown(DateTimeOffset.UtcNow) == maintenance &&
            blocked.ActiveProviderCooldown(DateTimeOffset.UtcNow.AddMinutes(3)) is null && blocked.LastFailure?.Code == "authentication",
            "A provider cooldown can expire without clearing the separate authentication result.");
        await Reject("provider-unavailable", () => AccountProviders.CheckFile(blocked, alternateTransport, source, default));
        await Reject("provider-unavailable", () => AccountProviders.PrepareProviderFile(blocked, alternateTransport, source, null, default));
        Assert(isolated.TotalCalls == 0, "Account-wide cooldown blocks file checks and link preparation on a fresh transport.");

        await Reject("provider-response", () => AccountProviders.CheckFile(premiumize with { Secret = "malformed-fixture" }, http, source, default));

        var k2s = AccountFor("keep2share") with { User = "fixture-user" };
        var firstHandler = new SessionFixture("route-one", expireOnce: true);
        var secondHandler = new SessionFixture("route-two", expireOnce: false);
        using var first = new HttpClient(firstHandler);
        using var second = new HttpClient(secondHandler);
        Assert((await AccountProviders.Discover(k2s, first, default)).Plan == "free" &&
            (await AccountProviders.Discover(k2s, first, default)).Plan == "free" &&
            (await AccountProviders.Discover(k2s, second, default)).Plan == "free" &&
            firstHandler.Logins == 2 && secondHandler.Logins == 1,
            "Provider sessions renew a rejected token once and remain isolated by transport.");
        Console.WriteLine("Account and file status, route-specific sessions, malformed responses and provider cooldown verified.");
    }

    private static async Task Reject(string code, Func<Task> call)
    {
        try { await call(); }
        catch (ProviderFailureException error) when (error.Failure.Code == code) { return; }
        throw new InvalidOperationException($"Expected provider status {code}.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class SessionFixture(string route, bool expireOnce) : HttpMessageHandler
    {
        internal int Logins { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Assert(request.Options.TryGetValue(Transport.NoRedirect, out bool blocked) && blocked, "Provider sessions cannot follow redirects.");
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            if (path.EndsWith("/login", StringComparison.Ordinal))
            {
                Logins++;
                Assert(body.RootElement.GetProperty("username").GetString() == "fixture-user", "The expected account is logged in.");
                return Reply(HttpStatusCode.OK, JsonSerializer.Serialize(new { status = "success", auth_token = $"{route}-{Logins}" }));
            }
            Assert(path.EndsWith("/accountInfo", StringComparison.Ordinal) &&
                body.RootElement.GetProperty("auth_token").GetString() == $"{route}-{Logins}", "Only the transport's session token is accepted.");
            return expireOnce && Logins == 1
                ? Reply(HttpStatusCode.Unauthorized, """{"status":"error","errorCode":10}""")
                : Reply(HttpStatusCode.OK, """{"status":"success"}""");
        }
    }

    private static HttpResponseMessage Reply(HttpStatusCode status, string value) =>
        new(status) { Content = new StringContent(value, Encoding.UTF8, "application/json") };

    private sealed class Fixture : HttpMessageHandler
    {
        internal int TotalCalls { get; private set; }
        internal int ListCalls { get; private set; }
        internal int AddCalls { get; private set; }
        internal int RateCalls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            TotalCalls++;
            var path = request.RequestUri!.AbsolutePath;
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(token);
            Assert(request.Headers.Authorization?.Scheme == "Bearer" &&
                request.Options.TryGetValue(Transport.NoRedirect, out bool blocked) && blocked,
                "The API token stays in a Bearer header without following redirects");
            if (request.Headers.Authorization?.Parameter == "expired-fixture")
                return Json("""{"success":false,"error":"badToken"}""", HttpStatusCode.Unauthorized);
            if (request.Headers.Authorization?.Parameter == "rate-fixture")
            {
                RateCalls++;
                var limited = Json("{}", HttpStatusCode.TooManyRequests);
                limited.Headers.RetryAfter = new(TimeSpan.FromMinutes(2));
                return limited;
            }
            if (request.Headers.Authorization?.Parameter == "malformed-fixture")
                return Json("Fixture text returned in a non-JSON success body.");
            Assert(request.Headers.Authorization?.Parameter == "fixture-token", "Only the selected fixture credential is sent");
            switch (path)
            {
                case "/api/v2/account/infos":
                    Assert(request.Method == HttpMethod.Get, "Debrid-Link account lookup is read-only");
                    return Json("""{"success":true,"value":{"accountType":1,"premiumLeft":2400}}""");
                case "/api/v2/downloader/hosts":
                    Assert(request.Method == HttpMethod.Get, "Debrid-Link host lookup is read-only");
                    return Json("""{"success":true,"value":[{"status":1,"domains":["files.invalid"]},{"status":0,"domains":["down.invalid"]}]}""");
                case "/api/v2/downloader/list":
                    Assert(request.Method == HttpMethod.Get, "Debrid-Link preview is read-only");
                    ListCalls++;
                    return Json("""{"success":true,"value":[{"url":"https://files.invalid/fixture.bin","name":"fixture.bin","size":412,"downloadUrl":"https://dl.example.invalid/fixture"}]}""");
                case "/api/v2/downloader/add":
                    Assert(request.Method == HttpMethod.Post && request.Content?.Headers.ContentType?.MediaType == "application/json",
                        "Debrid-Link preparation uses documented JSON");
                    AddCalls++;
                    using (var json = JsonDocument.Parse(body))
                    {
                        var url = json.RootElement.GetProperty("url").GetString()!;
                        if (url.EndsWith("removed.bin", StringComparison.Ordinal))
                            return Json("""{"success":false,"error":"fileNotFound"}""", HttpStatusCode.BadRequest);
                        if (!json.RootElement.TryGetProperty("password", out var password) || password.GetString() != "sample-pass")
                            return Json("""{"success":false,"error":"badFilePassword"}""", HttpStatusCode.BadRequest);
                    }
                    return Json("""{"success":true,"value":{"id":"sample","name":"fixture.bin","size":412,"downloadUrl":"https://dl.example.invalid/fixture"}}""");
                case "/api/cache/check":
                    Assert(body.StartsWith("items%5B%5D=", StringComparison.OrdinalIgnoreCase), "Premiumize cache uses the documented form field");
                    return Json(body.Contains("unlisted.bin", StringComparison.Ordinal) ? """{"status":"success","response":[false]}""" :
                        """{"status":"success","response":[true],"filename":["some/folder/fixture.bin"],"filesize":["12345678901"]}""");
                case "/api/transfer/directdl":
                    Assert(body.StartsWith("src=", StringComparison.Ordinal), "Premiumize directdl receives the original source");
                    return Json("""{"status":"success","content":[{"path":"folder/fixture.bin","size":412,"link":"https://dl.example.invalid/fixture"}]}""");
                case "/v1/file/info.cgi":
                    Assert(request.Method == HttpMethod.Post, "1fichier uses its metadata endpoint");
                    if (body.Contains("?locked", StringComparison.Ordinal))
                        return Json("""{"status":"KO","message":"Password not provided. Resource not allowed."}""", HttpStatusCode.Forbidden);
                    if (body.Contains("?removed", StringComparison.Ordinal))
                        return Json("""{"status":"KO","message":"Resource not found #469"}""", HttpStatusCode.NotFound);
                    return Json("""{"filename":"fixture.bin","size":412,"pass":1,"content_type":"application/octet-stream"}""");
                default: throw new InvalidOperationException($"Unexpected provider endpoint {path}");
            }
        }
        private static HttpResponseMessage Json(string value, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(value, Encoding.UTF8, "application/json") };
    }
}
