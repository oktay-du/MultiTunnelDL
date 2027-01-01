using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal static partial class AccountProviders
{
    private sealed record PreparedLink(string Source, RemoteFileStatus Metadata, Uri? Target, DateTimeOffset CreatedAt);
    internal sealed record ProviderPreparation(RemoteFileStatus File, Uri? Target, string? Id = null);

    private sealed class DebridLinkHistory
    {
        internal SemaphoreSlim Gate { get; } = new(1);
        internal DateTimeOffset RefreshAt { get; set; }
        internal PreparedLink[] Items { get; set; } = [];
        internal DownloadFailure? Error { get; set; }
    }

    // A cached response belongs to the account credentials and to the actual HTTP transport.
    private static readonly ConditionalWeakTable<HttpClient, ConditionalWeakTable<Account, DebridLinkHistory>> DebridHistories = new();

    private static DebridLinkHistory History(Account account, HttpClient http) =>
        DebridHistories.GetValue(http, _ => new()).GetValue(account, _ => new());

    private static async Task<ProviderAccountStatus> DiscoverDebridLink(Account account, HttpClient http, CancellationToken token)
    {
        var endpoint = Endpoint(account.Provider);
        using var user = await Api(http, account, new Uri(endpoint, "account/infos"), null, token);
        var info = Property(user.RootElement, "value");
        var type = Number(info, "accountType");
        var plan = type switch { 0 => "free", 1 or 2 => "premium", _ => "unknown" };
        DateTimeOffset? expiration = type == 1 && Number(info, "premiumLeft") is > 0 and <= 3155760000 and var seconds
            ? DateTimeOffset.UtcNow.AddSeconds(seconds) : null;
        using var hosts = await Api(http, account, new Uri(endpoint, "downloader/hosts?keys=name,type,status,isFree,domains"), null, token);
        var entries = Property(hosts.RootElement, "value");
        var domains = entries.ValueKind == JsonValueKind.Array ? entries.EnumerateArray()
            .Where(item => Number(item, "status") is >= 1 && (type != 0 || Flag(item, "isFree")))
            .SelectMany(item => Strings(Property(item, "domains")))
            .Select(Domain).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Take(1000).ToArray() : [];
        return new(plan, domains, expiration);
    }

    private static async Task<RemoteFileStatus> CheckDebridLink(Account account, HttpClient http, Uri source, CancellationToken token)
    {
        var history = History(account, http);
        await history.Gate.WaitAsync(token);
        try
        {
            if (history.RefreshAt <= DateTimeOffset.UtcNow)
            {
                try
                {
                    using var reply = await Api(http, account, new Uri(Endpoint(account.Provider), "downloader/list?perPage=100"), null, token);
                    var files = Property(reply.RootElement, "value");
                    if (files.ValueKind != JsonValueKind.Array) throw new IOException(I18n.Diagnostic("Debrid-Link did not provide a valid link list.", "66a5df63b575"));
                    history.Items = files.EnumerateArray().Select(DebridFile).ToArray();
                    history.Error = null;
                    history.RefreshAt = DateTimeOffset.UtcNow.AddSeconds(45);
                }
                catch (ProviderFailureException error)
                {
                    history.Error = error.Failure;
                    history.RefreshAt = error.Failure.RetryAt ?? DateTimeOffset.UtcNow.AddSeconds(15);
                }
            }
            if (history.Error is { } failure) throw new ProviderFailureException(failure);
            return history.Items.Where(item => item.Source == source.AbsoluteUri)
                .OrderByDescending(item => item.Target is not null).ThenByDescending(item => item.CreatedAt)
                .FirstOrDefault()?.Metadata ?? new("unknown", Reason:
                    "Debrid-Link does not have an entry for this URL in the current link list. A detailed check is possible via \"Prepare provider link\".");
        }
        finally { history.Gate.Release(); }
    }

    private static PreparedLink DebridFile(JsonElement item)
    {
        var link = Text(item, "downloadUrl");
        var status = Flag(item, "expired") ? "unknown" :
            Flag(item, "isProcessing") ? "temporarily-unavailable" : link.Length > 0 ? "available" : "unknown";
        Uri? target = null;
        if (status == "available" && Uri.TryCreate(link, UriKind.Absolute, out var location) &&
            location.Scheme is "http" or "https" && location.UserInfo.Length == 0 &&
            !Services.Local(location) && !Engine.IsOnion(location.IdnHost))
            target = location;
        if (status == "available" && target is null) status = "unknown";
        var reason = Flag(item, "expired") ? "The stored debrid link has expired." :
            Flag(item, "isProcessing") ? "Debrid-Link prepares the file." : null;
        var source = Text(item, "url");
        if (Uri.TryCreate(source, UriKind.Absolute, out var normalized)) source = normalized.AbsoluteUri;
        return new(source, FileStatus(item, status, "name", "size") with { Reason = reason }, target,
            Expiration(item, "created") ?? DateTimeOffset.MinValue);
    }

    internal static bool CanPrepareLink(string provider) => provider is "debrid-link" or "premiumize";

    internal static Task<ProviderPreparation> PrepareProviderFile(
        Account account, HttpClient http, Uri source, string? password, CancellationToken token) => account.Provider switch
    {
        "debrid-link" => GenerateDebridLink(account, http, source, token, password),
        "premiumize" => GeneratePremiumize(account, http, source, token),
        _ => throw new FormatException(I18n.Diagnostic("This account does not support preparation here.", "160858342dfc"))
    };

    private static async Task<ProviderPreparation> GenerateDebridLink(
        Account account, HttpClient http, Uri source, CancellationToken token, string? password = null)
    {
        var body = string.IsNullOrEmpty(password) ? JsonSerializer.Serialize(new { url = source.AbsoluteUri }) :
            JsonSerializer.Serialize(new { url = source.AbsoluteUri, password });
        using var reply = await Api(http, account, new Uri(Endpoint(account.Provider), "downloader/add"),
            new StringContent(body, Encoding.UTF8, "application/json"), token);
        var value = Property(reply.RootElement, "value");
        if (value.ValueKind == JsonValueKind.Array)
        {
            if (value.GetArrayLength() != 1) return new(new("not-a-file", Reason: "Debrid-Link reports a link with several files."), null);
            value = value[0];
        }
        var file = DebridFile(value);
        var history = History(account, http);
        await history.Gate.WaitAsync(token);
        try { history.RefreshAt = default; }
        finally { history.Gate.Release(); }
        return new(file.Metadata, file.Target, Text(value, "id"));
    }

    private static async Task<Uri> ResolveDebridLink(Account account, HttpClient http, Uri source, CancellationToken token)
    {
        var prepared = await GenerateDebridLink(account, http, source, token);
        if (prepared.Target is { } target) return target;
        if (prepared.File.Status == "temporarily-unavailable" && prepared.Id is { Length: > 0 and <= 120 } id)
        {
            var location = new Uri(Endpoint(account.Provider), "downloader/list?ids=" + Uri.EscapeDataString(id));
            for (int attempt = 0; attempt < 10; attempt++)
            {
                await Task.Delay(TimeSpan.FromSeconds(3), token);
                using var reply = await Api(http, account, location, null, token);
                var items = Property(reply.RootElement, "value");
                if (items.ValueKind != JsonValueKind.Array) break;
                var entry = items.EnumerateArray().FirstOrDefault(item => Text(item, "id") == id);
                if (entry.ValueKind == JsonValueKind.Undefined) break;
                var file = DebridFile(entry);
                if (file.Target is { } completed) return completed;
                if (file.Metadata.Status != "temporarily-unavailable") break;
            }
        }
        throw new IOException(prepared.File.Reason ?? "Debrid-Link did not provide a usable single file link.");
    }

    private static async Task<RemoteFileStatus> CheckPremiumize(Account account, HttpClient http, Uri source, CancellationToken token)
    {
        using var reply = await Api(http, account, new Uri(Endpoint(account.Provider), "cache/check"),
            new FormUrlEncodedContent([new("items[]", source.AbsoluteUri)]), token);
        var data = reply.RootElement;
        if (First(data, "response").ValueKind != JsonValueKind.True)
            return new("unknown", Reason: "Premiumize doesn't confirm a cache hit, which says nothing about the condition of the hoster.");
        var name = First(data, "filename");
        var length = First(data, "filesize");
        return new("available", name.ValueKind == JsonValueKind.String ? CleanName(name.GetString()) : null,
            LengthValue(length));

        static JsonElement First(JsonElement parent, string property) =>
            Property(parent, property) is { ValueKind: JsonValueKind.Array } array && array.GetArrayLength() == 1 ? array[0] : default;
    }

    private static async Task<ProviderPreparation> GeneratePremiumize(Account account, HttpClient http, Uri source, CancellationToken token)
    {
        using var reply = await Api(http, account, new Uri(Endpoint(account.Provider), "transfer/directdl"),
            new FormUrlEncodedContent([new("src", source.AbsoluteUri)]), token);
        var files = Property(reply.RootElement, "content");
        if (files.ValueKind != JsonValueKind.Array || files.GetArrayLength() == 0) return new(new("unknown"), null);
        if (files.GetArrayLength() != 1) return new(new("not-a-file", Reason: "Premiumize reports a link with multiple files."), null);
        return new(FileStatus(files[0], "available", "path", "size"), DownloadTarget(Text(files[0], "link")));
    }

    private static async Task<RemoteFileStatus> CheckOneFichier(Account account, HttpClient http, Uri source, CancellationToken token)
    {
        using var reply = await Api(http, account, new Uri(Endpoint(account.Provider), "file/info.cgi"),
            new StringContent(JsonSerializer.Serialize(new { url = source.AbsoluteUri }), Encoding.UTF8, "application/json"), token);
        var file = reply.RootElement;
        var status = Flag(file, "pass") ? "password-required" :
            Flag(Property(file, "acl"), "premium") && account.DetectedPlan == "free" ? "premium-required" :
            Text(file, "filename").Length > 0 ? "available" : "unknown";
        return FileStatus(file, status, "filename", "size", Text(file, "content_type"));
    }

    private static bool Flag(JsonElement item, string name) =>
        Property(item, name).ValueKind == JsonValueKind.True || Number(item, name) == 1;

    private static string? CleanName(string? path) => string.IsNullOrWhiteSpace(path) ?
        null : Engine.SanitizeFileName(Path.GetFileName(path));

    private static long? LengthValue(JsonElement value) =>
        (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ||
         value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out number))
        && number >= 0 ? number : null;

    private static DownloadFailure? FileProviderError(string provider, JsonElement data)
    {
        if (provider == "debrid-link")
            return Text(data, "error") switch
            {
                "badToken" => new("authentication", "Debrid-Link rejected the API key."),
                "badFilePassword" => new("password-required", "Debrid-Link requires the file password."),
                "fileNotFound" => new("unavailable", "Debrid-Link reports that the file is missing."),
                "fileNotAvailable" or "maintenanceHost" or "freeServerOverload" => new("temporarily-unavailable", "Debrid-Link reports that the hoster or file is temporarily unavailable."),
                "floodDetected" => new("rate-limited", "Debrid-Link limits further requests."),
                "maxLink" or "maxLinkHost" or "maxData" or "maxDataHost" => new("provider-limit", "The daily limit for Debrid-Link has been reached."),
                "notFreeHost" => new("premium-required", "Debrid-Link required for this hoster premium."),
                "unverifiedEmail" => new("verification-required", "Debrid-Link requires a confirmed email address."),
                "hostNotValid" => new("unsupported-hoster", "Debrid-Link does not support this hoster."),
                _ => null
            };
        if (provider == "premiumize")
            return Text(data, "code") switch
            {
                "authentication_failed" => new("authentication", "Premiumize has rejected the API key."),
                "permission_denied" => new("access-denied", "Premiumize has refused access."),
                "not_found" => new("unavailable", "Premiumize reports that the file is missing."),
                "rate_limit_reached" => new("rate-limited", "Premiumize limits further requests."),
                "service_limit_reached" or "account_limit_reached" => new("provider-limit", "A Premiumize limit is reached."),
                "service_down" => new("temporarily-unavailable", "Premiumize does not currently reach the hoster."),
                "service_unsupported" => new("unsupported-hoster", "Premiumize does not support this hoster."),
                _ => null
            };
        if (provider != "1fichier") return null;
        var message = Text(data, "message");
        if (message.Contains("Invalid password", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Password not provided", StringComparison.OrdinalIgnoreCase))
            return new("password-required", "1fichier requires the file password.");
        if (message.Contains("Resource not found", StringComparison.OrdinalIgnoreCase))
            return new("unavailable", "1fichier reports that the file is missing.");
        if (message.Contains("Invalid API key", StringComparison.OrdinalIgnoreCase))
            return new("authentication", "1fichier has rejected the API key.");
        return null;
    }
}
