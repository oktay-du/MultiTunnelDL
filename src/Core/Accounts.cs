using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record Account(string Name, string Provider, string RouteId, string Secret, string User,
    string[] Domains, string Plan, int Parallel, bool Auto, string Client)
{
    public string? DetectedPlan { get; set; }
    public string[] DetectedDomains { get; set; } = [];
    public DateTimeOffset? CheckedAt { get; set; }
    public DateTimeOffset? PremiumUntil { get; set; }
    public DateTimeOffset? LastAttemptAt { get; set; }
    public DownloadFailure? LastFailure { get; set; }
    public DownloadFailure? ProviderCooldown { get; set; }

    internal DownloadFailure? ActiveProviderCooldown(DateTimeOffset now)
    {
        var newest = ProviderCooldown?.RetryAt > LastFailure?.RetryAt || LastFailure?.RetryAt is null ? ProviderCooldown : LastFailure;
        return newest?.RetryAt > now ? newest : null;
    }

    internal void CheckProviderCooldown()
    {
        if (ActiveProviderCooldown(DateTimeOffset.UtcNow) is { } cooldown) throw new ProviderFailureException(cooldown);
    }
    public Dictionary<string, DateTimeOffset> FreeUsed { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed record AccountView(string Name, string Provider, string Category, string RouteId, string[] Domains,
    string Plan, string? DetectedPlan, int Parallel, bool Auto, string Client, DateTimeOffset? CheckedAt, string[] ConfiguredDomains,
    DateTimeOffset? LastAttemptAt = null, DownloadFailure? LastFailure = null, bool Verified = false,
    string? EffectivePlan = null, DateTimeOffset? PremiumUntil = null)
{
    public DownloadFailure? ProviderCooldown { get; init; }
}

internal sealed record ProviderAccountStatus(string Plan, string[] Domains, DateTimeOffset? PremiumUntil);
internal sealed record RemoteFileStatus(string Status, string? Name = null, long? Length = null, string? MediaType = null, string? Reason = null);

internal static partial class AccountProviders
{
    public static readonly string[] Names =
        ["1fichier", "keep2share", "fileboom", "tezfiles", "http-basic", "http-cookie", "real-debrid", "alldebrid", "debrid-link", "premiumize", "usenet"];

    public static string Category(string provider) => provider switch
    {
        "1fichier" or "keep2share" or "fileboom" or "tezfiles" or "http-basic" or "http-cookie" => "Hoster",
        "usenet" => "Usenet",
        _ => "Multihoster"
    };

    public static Uri Endpoint(string provider) => new(provider switch
    {
        "1fichier" => "https://api.1fichier.com/v1/",
        "keep2share" => "https://keep2share.cc/api/v2/",
        "fileboom" => "https://fboom.me/api/v2/",
        "tezfiles" => "https://tezfiles.com/api/v2/",
        "real-debrid" => "https://api.real-debrid.com/rest/1.0/",
        "alldebrid" => "https://api.alldebrid.com/",
        "debrid-link" => "https://debrid-link.com/api/v2/",
        "premiumize" => "https://www.premiumize.me/api/",
        _ => throw new FormatException(I18n.Diagnostic("The service does not have a Discover API.", "4a8c05e832cc"))
    });

    public static bool UsesPassword(string provider) => provider == "http-basic" || UsesK2s(provider);
    public static bool UsesHostHeader(string provider) => provider is "http-basic" or "http-cookie";
    private static bool UsesK2s(string provider) => provider is "keep2share" or "fileboom" or "tezfiles";

    public static string[] NativeDomains(string provider) => provider switch
    {
        "1fichier" => ["1fichier.com"],
        "keep2share" => ["keep2share.cc", "k2s.cc", "k2share.cc", "keep2s.cc"],
        "fileboom" => ["fboom.me", "fileboom.me"],
        "tezfiles" => ["tezfiles.com"],
        _ => []
    };

    private sealed class LoginState
    {
        public SemaphoreSlim Gate { get; } = new(1);
        public string Token { get; set; } = "";
        public DateTimeOffset Expires { get; set; }
    }
    // A provider may bind login authorization to the address of this transport.
    private static readonly ConditionalWeakTable<HttpClient, ConditionalWeakTable<Account, LoginState>> Sessions = new();

    public static async Task<ProviderAccountStatus> Discover(Account account, HttpClient http, CancellationToken token)
    {
        if (account.Provider == "debrid-link") return await DiscoverDebridLink(account, http, token);
        var endpoint = Endpoint(account.Provider);
        if (UsesK2s(account.Provider))
        {
            using var info = await K2sCall(account, http, "accountInfo", null, token);
            var expiry = Expiration(info.RootElement, "account_expires");
            return new(expiry > DateTimeOffset.UtcNow ? "premium" : "free", NativeDomains(account.Provider), expiry);
        }
        using var user = await Api(http, account, new Uri(endpoint, account.Provider switch
        {
            "1fichier" => "user/info.cgi", "real-debrid" => "user", "alldebrid" => "v4/user", _ => "account/info"
        }), account.Provider == "1fichier" ? new StringContent("{}", Encoding.UTF8, "application/json") : null, token);

        if (account.Provider == "1fichier")
        {
            var type = Text(user.RootElement, "account_type");
            var expiry = Expiration(user.RootElement, "premium_until");
            var plan = type.Equals("premium", StringComparison.OrdinalIgnoreCase) || expiry > DateTimeOffset.UtcNow ? "premium" :
                type.Equals("free", StringComparison.OrdinalIgnoreCase) ? "free" : "unknown";
            return new(plan, ["1fichier.com"], expiry);
        }
        bool? premium;
        DateTimeOffset? premiumUntil;
        if (account.Provider == "real-debrid")
        {
            premium = Text(user.RootElement, "type") switch { "premium" => true, "free" => false, _ => null };
            premiumUntil = Expiration(user.RootElement, "expiration");
        }
        else if (account.Provider == "alldebrid")
        {
            var data = Property(Property(user.RootElement, "data"), "user");
            premium = Property(data, "isPremium").ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };
            premiumUntil = Expiration(data, "premiumUntil");
        }
        else
        {
            var until = Property(user.RootElement, "premium_until");
            premiumUntil = Expiration(user.RootElement, "premium_until");
            premium = until.ValueKind switch
            {
                JsonValueKind.Null => false,
                JsonValueKind.Number or JsonValueKind.String => premiumUntil > DateTimeOffset.UtcNow,
                _ => null
            };
        }

        using var hosts = await Api(http, account, new Uri(endpoint, account.Provider switch
        {
            "real-debrid" => "hosts/status", "alldebrid" => "v4.1/user/hosts", _ => "services/list"
        }), null, token);
        var domains = RecognizedHosts(account.Provider, hosts.RootElement).Distinct(StringComparer.OrdinalIgnoreCase).Take(1000).ToArray();
        return new(premium is true ? "premium" : premium is false ? "free" : "unknown", domains, premiumUntil);
    }

    internal static IEnumerable<string> RecognizedHosts(string kind, JsonElement root)
    {
        if (kind == "real-debrid" && root.ValueKind == JsonValueKind.Object)
        {
            foreach (var item in root.EnumerateObject())
            {
                var status = Text(item.Value, "status");
                if (status is not ("" or "up")) continue;
                if (Domain(item.Name) is string domain) yield return domain;
                if (Domain(Text(item.Value, "domain")) is string extra) yield return extra;
            }
        }
        if (kind == "alldebrid")
        {
            var hosts = Property(Property(root, "data"), "hosts");
            var items = hosts.ValueKind switch
            {
                JsonValueKind.Array => hosts.EnumerateArray().ToArray(),
                JsonValueKind.Object => hosts.EnumerateObject().Select(item => item.Value).ToArray(),
                _ => []
            };
            foreach (var item in items)
            {
                if (Property(item, "status").ValueKind == JsonValueKind.False) continue;
                var status = Text(item, "status");
                if (status is not ("" or "up" or "working" or "available")) continue;
                foreach (var value in Strings(Property(item, "domains")))
                    if (Domain(value) is string domain) yield return domain;
                if (Domain(Text(item, "domain")) is string main) yield return main;
            }
        }
        if (kind == "premiumize")
        {
            var aliases = Property(root, "aliases");
            foreach (var item in Strings(Property(root, "directdl")))
            {
                if (Domain(item) is string domain) yield return domain;
                foreach (var alias in Strings(Property(aliases, item)))
                    if (Domain(alias) is string extra) yield return extra;
            }
        }
    }

    public static bool SupportsFileCheck(string provider) => UsesK2s(provider) ||
        provider is "alldebrid" or "real-debrid" or "debrid-link" or "premiumize" or "1fichier";

    public static async Task<RemoteFileStatus> CheckFile(Account account, HttpClient http, Uri input, CancellationToken token)
    {
        if (account.Provider == "debrid-link") return await CheckDebridLink(account, http, input, token);
        if (account.Provider == "premiumize") return await CheckPremiumize(account, http, input, token);
        if (account.Provider == "1fichier") return await CheckOneFichier(account, http, input, token);
        if (UsesK2s(account.Provider))
        {
            var file = K2sFileId(input);
            using var response = await K2sCall(account, http, "getFilesInfo", file, token);
            var files = Property(response.RootElement, "files");
            if (files.ValueKind != JsonValueKind.Array) return new("unknown");
            var entry = files.EnumerateArray().FirstOrDefault(item => Text(item, "id") == file);
            var status = Property(entry, "is_available").ValueKind switch
            {
                JsonValueKind.True when Property(entry, "is_folder").ValueKind == JsonValueKind.True => "not-a-file",
                JsonValueKind.True => "available",
                JsonValueKind.False or JsonValueKind.Null => "unavailable",
                _ => "unknown"
            };
            return FileStatus(entry, status, "name", "size", Text(Property(entry, "extended_info"), "content_type"));
        }
        if (account.Provider == "real-debrid")
        {
            try
            {
                using var response = await Api(http, account, new Uri(Endpoint(account.Provider), "unrestrict/check"),
                    new FormUrlEncodedContent([new("link", input.AbsoluteUri)]), token);
                var status = Number(response.RootElement, "supported") == 1 ? "available" : "unknown";
                return FileStatus(response.RootElement, status, "filename", "filesize");
            }
            catch (ProviderFailureException error) when (error.Failure is { HttpStatus: 503, RetryAt: null })
            { return new("unavailable"); }
        }
        if (account.Provider == "alldebrid")
        {
            using var response = await Api(http, account, new Uri(Endpoint(account.Provider), "v4/link/infos"),
                new FormUrlEncodedContent([new("link[]", input.AbsoluteUri)]), token);
            var files = Property(Property(response.RootElement, "data"), "infos");
            if (files.ValueKind != JsonValueKind.Array || files.GetArrayLength() != 1) return new("unknown");
            var entry = files[0];
            var status = Text(Property(entry, "error"), "code") switch
            {
                "LINK_DOWN" => "unavailable",
                "LINK_PASS_PROTECTED" => "password-required",
                "LINK_TEMPORARY_UNAVAILABLE" => "temporarily-unavailable",
                "" when Text(entry, "filename").Length > 0 => "available",
                _ => "unknown"
            };
            return FileStatus(entry, status, "filename", "size");
        }
        return new("unknown");
    }

    private static RemoteFileStatus FileStatus(JsonElement entry, string status, string filename, string size, string? mediaType = null)
    {
        var name = Text(entry, filename);
        return new(status, name.Length == 0 ? null : Engine.SanitizeFileName(Path.GetFileName(name)),
            Number(entry, size) is >= 0 and var length ? length : null, string.IsNullOrEmpty(mediaType) ? null : mediaType);
    }

    private static string K2sFileId(Uri input)
    {
        var segments = input.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var file = segments.Length > 1 && segments[0] == "file" ? segments[1] : "";
        return file.Length is >= 5 and <= 80 && file.All(char.IsAsciiLetterOrDigit) ? file :
            throw new FormatException(I18n.Diagnostic("A direct single file link of the hoster with /file/... is required.", "0460398742de"));
    }

    public static async Task<Uri> Resolve(Account account, HttpClient http, string link, CancellationToken token)
    {
        var input = Engine.WebUrl(link);
        if (account.Provider == "debrid-link") return await ResolveDebridLink(account, http, input, token);
        if (UsesHostHeader(account.Provider)) return input;
        if (UsesK2s(account.Provider))
        {
            using var result = await K2sCall(account, http, "getUrl", K2sFileId(input), token);
            return DownloadTarget(Text(result.RootElement, "url"));
        }
        var endpoint = Endpoint(account.Provider);
        var (relative, content) = account.Provider switch
        {
            "1fichier" => ("download/get_token.cgi", (HttpContent)new StringContent(
                JsonSerializer.Serialize(new { url = input.AbsoluteUri }), Encoding.UTF8, "application/json")),
            "real-debrid" => ("unrestrict/link", new FormUrlEncodedContent([new("link", input.AbsoluteUri)])),
            "alldebrid" => ("v4/link/unlock", new FormUrlEncodedContent([new("link", input.AbsoluteUri)])),
            "premiumize" => ("transfer/directdl", new FormUrlEncodedContent([new("src", input.AbsoluteUri)])),
            _ => throw new FormatException(I18n.Diagnostic("No download adapter for this account.", "6bcbbe762d7d"))
        };
        using var response = await Api(http, account, new Uri(endpoint, relative), content, token);
        var data = response.RootElement;
        var resolved = account.Provider switch
        {
            "1fichier" => Text(data, "url"),
            "real-debrid" => Text(data, "download"),
            "alldebrid" => Text(Property(data, "data"), "link"),
            "premiumize" => SinglePremiumizeLink(data),
            _ => ""
        };
        if (account.Provider == "alldebrid" && resolved.Length == 0 &&
            Number(Property(data, "data"), "delayed") is > 0 and var delayed)
            resolved = await WaitForAllDebrid(account, http, endpoint, delayed, token);
        return DownloadTarget(resolved);
    }

    private static async Task<string> WaitForAllDebrid(Account account, HttpClient http, Uri endpoint, long id,
        CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        var statusEndpoint = new Uri(endpoint, "v4/link/delayed");
        var pollDelay = TimeSpan.FromSeconds(2);
        try
        {
            while (true)
            {
                await Task.Delay(pollDelay, deadline.Token);
                using var reply = await Api(http, account, statusEndpoint,
                    new FormUrlEncodedContent([new("id", id.ToString(System.Globalization.CultureInfo.InvariantCulture))]),
                    deadline.Token);
                var data = Property(reply.RootElement, "data");
                switch (Number(data, "status"))
                {
                    case 2: return Text(data, "link");
                    case 1:
                        pollDelay = TimeSpan.FromSeconds(Math.Clamp(Number(data, "time_left") ?? 3, 2, 15));
                        break;
                    default: throw new IOException(I18n.Diagnostic("AllDebrid could not provide the prepared download link.", "64934bb54773"));
                }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new IOException(I18n.Diagnostic("AllDebrid did not provide a download link within three minutes.", "f7b2d7e707ea"));
        }
    }

    private static Uri DownloadTarget(string resolved)
    {
        if (resolved.Length == 0) throw new IOException(I18n.Diagnostic("The provider did not provide an immediately usable single file link.", "1fa94f560238"));
        var target = Engine.WebUrl(resolved);
        if (Services.Local(target) || Engine.IsOnion(target.IdnHost))
            throw new IOException(I18n.Diagnostic("The provider reported an unexpected download destination.", "2d399f2cb8ee"));
        return target;
    }

    private static async Task<JsonDocument> K2sCall(Account account, HttpClient http, string path, string? file, CancellationToken token)
    {
        var session = Sessions.GetValue(http, _ => new()).GetValue(account, _ => new());
        var endpoint = Endpoint(account.Provider);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            string auth;
            await session.Gate.WaitAsync(token);
            try
            {
                if (session.Token.Length == 0 || session.Expires <= DateTimeOffset.UtcNow)
                {
                    using var login = await K2sJson(account, http, new Uri(endpoint, "login"),
                        new { username = account.User, password = account.Secret }, token);
                    session.Token = Text(login.RootElement, "auth_token");
                    if (session.Token.Length == 0) K2sError(login.RootElement);
                    session.Expires = DateTimeOffset.UtcNow.AddMinutes(15);
                }
                auth = session.Token;
            }
            finally { session.Gate.Release(); }

            object body = path == "getFilesInfo" ? new { auth_token = auth, ids = new[] { file }, extended_info = true } :
                file is null ? new { auth_token = auth } : new { auth_token = auth, file_id = file };
            var reply = await K2sJson(account, http, new Uri(endpoint, path), body, token);
            if (Text(reply.RootElement, "status") == "success") return reply;
            var code = Number(reply.RootElement, "errorCode");
            using (reply)
            {
                if (code is not (10 or 11) || attempt > 0) K2sError(reply.RootElement);
            }
            await session.Gate.WaitAsync(token);
            try { if (session.Token == auth) session.Token = ""; }
            finally { session.Gate.Release(); }
        }
        throw new ProviderFailureException(new("authentication", I18n.Diagnostic("The registration with the hoster was rejected.", "8da7ea7da7d8")));
    }

    private static async Task<JsonDocument> K2sJson(Account account, HttpClient http, Uri uri, object data, CancellationToken token)
    {
        account.CheckProviderCooldown();
        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(JsonSerializer.Serialize(data), Encoding.UTF8, "application/json")
        };
        request.Options.Set(Transport.NoRedirect, true);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (ProviderFailureException.HasCooldown(response))
            throw new ProviderFailureException(ProviderFailureException.Http(response, accountApi: true));
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        var json = await ReadProviderObject(response, stream, token);
        if (response.IsSuccessStatusCode ||
            Text(json.RootElement, "status") != "success" && Number(json.RootElement, "errorCode") is not null) return json;
        json.Dispose();
        throw new ProviderFailureException(ProviderFailureException.Http(response, accountApi: true));
    }

    private static void K2sError(JsonElement reply)
    {
        var failure = Number(reply, "errorCode") switch
        {
            30 or 31 or 33 => new DownloadFailure("verification-required", "The hoster requires additional verification."),
            41 => new("free-cooldown", "The hoster reports a waiting period for free downloads."),
            43 => new("premium-required", "The file needs a premium account."),
            10 or 11 or 70 => new("authentication", "The hoster has rejected the session or access data."),
            73 or 75 or 77 => new("access-denied", "The hoster has rejected the assigned connection."),
            _ => new("provider-rejected", "The hoster has rejected the API request.")
        };
        throw new ProviderFailureException(failure);
    }

    public static void AddHostCredential(Account account, HttpRequestMessage request, Uri location)
    {
        if (!UsesHostHeader(account.Provider)) return;
        if (location.Scheme != "https" || !account.Domains.Contains(location.IdnHost, StringComparer.OrdinalIgnoreCase))
            throw new IOException(I18n.Diagnostic("HTTP access data is limited to the specified HTTPS host.", "e1e44b16d4b0"));
        request.Options.Set(Transport.NoRedirect, true);
        if (account.Provider == "http-basic")
            request.Headers.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(account.User + ":" + account.Secret)));
        else if (!request.Headers.TryAddWithoutValidation("Cookie", account.Secret))
            throw new IOException(I18n.Diagnostic("Invalid cookie header.", "fd479c6621e3"));
    }

    private static string SinglePremiumizeLink(JsonElement data)
    {
        var content = Property(data, "content");
        if (content.ValueKind == JsonValueKind.Array)
            return content.GetArrayLength() == 1 ? Text(content[0], "link") : "";
        return Text(data, "location");
    }

    private static async Task<JsonDocument> Api(HttpClient http, Account account, Uri uri, HttpContent? body, CancellationToken token)
    {
        using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, uri) { Content = body };
        account.CheckProviderCooldown();
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", account.Secret);
        request.Options.Set(Transport.NoRedirect, true);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (!response.IsSuccessStatusCode && (account.Provider is not ("debrid-link" or "premiumize" or "1fichier") ||
            ProviderFailureException.HasCooldown(response)))
            throw new ProviderFailureException(ProviderFailureException.Http(response, accountApi: true));
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        var json = await ReadProviderObject(response, stream, token);
        var mapped = FileProviderError(account.Provider, json.RootElement);
        if (mapped is not null || !response.IsSuccessStatusCode)
        {
            json.Dispose();
            throw new ProviderFailureException(mapped is not null ? mapped with { HttpStatus = (int)response.StatusCode } :
                ProviderFailureException.Http(response, accountApi: true));
        }
        if (account.Provider == "debrid-link" && Property(json.RootElement, "success").ValueKind != JsonValueKind.True)
        {
            json.Dispose();
            throw new ProviderFailureException(new("provider-rejected", I18n.Diagnostic("Debrid-Link did not confirm the API request.", "ca2db4b0d78e")));
        }
        var status = Text(json.RootElement, "status");
        if (status.Length == 0 || (status.Equals("success", StringComparison.OrdinalIgnoreCase) ||
            status.Equals("ok", StringComparison.OrdinalIgnoreCase))) return json;
        var failure = account.Provider == "alldebrid" ? Text(Property(json.RootElement, "error"), "code") switch
        {
            "AUTH_BAD_APIKEY" or "AUTH_MISSING_APIKEY" => new DownloadFailure("authentication", "AllDebrid rejected the API key."),
            "AUTH_BLOCKED" or "AUTH_USER_BANNED" => new("access-denied", "AllDebrid has blocked access or account."),
            "LINK_DOWN" or "LINK_HOST_UNAVAILABLE" => new("unavailable", "AllDebrid reports that Link or Hoster is not available."),
            _ => null
        } : null;
        json.Dispose();
        throw new ProviderFailureException(failure ?? new("provider-rejected", I18n.Diagnostic("The account API has rejected the request. Check tariff and provider limit.", "cf615cb94ab8")));
    }

    private static async Task<JsonDocument> ReadProviderObject(HttpResponseMessage response, Stream stream, CancellationToken token)
    {
        try
        {
            var json = JsonDocument.Parse(await Torrent.ReadBounded(stream, 2 * 1024 * 1024, token));
            if (json.RootElement.ValueKind == JsonValueKind.Object) return json;
            json.Dispose();
        }
        catch (JsonException)
        {
            // Provider error bodies can contain URL or account data.
        }
        throw new ProviderFailureException(response.IsSuccessStatusCode
            ? new("provider-response", "The provider API did not provide a valid JSON response.", (int)response.StatusCode)
            : ProviderFailureException.Http(response, accountApi: true));
    }

    private static string? Domain(string domain)
    {
        domain = domain.Trim().TrimEnd('.').ToLowerInvariant();
        return domain.Contains('.') && Uri.CheckHostName(domain) == UriHostNameType.Dns ? domain : null;
    }

    private static IEnumerable<string> Strings(JsonElement element) => element.ValueKind == JsonValueKind.Array
        ? element.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!) : [];

    private static JsonElement Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    private static string Text(JsonElement element, string name) => Property(element, name) is { ValueKind: JsonValueKind.String } item
        ? item.GetString()! : "";

    private static long? Number(JsonElement element, string name) =>
        Property(element, name) is { ValueKind: JsonValueKind.Number } item && item.TryGetInt64(out var value) ? value : null;

    private static DateTimeOffset? Expiration(JsonElement element, string name)
    {
        var text = Text(element, name);
        var seconds = Number(element, name) ?? (long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null);
        if (seconds is long unix) return unix is > 0 and <= 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(unix) : null;
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed.ToUniversalTime() : null;
    }
}
