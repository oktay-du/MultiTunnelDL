using System.Globalization;
using System.Net.Http.Headers;

namespace MultiTunnelDL.Core;

public sealed record HosterRule(string Domain, string[] Accounts, bool AllowGuest, bool RequireVerified, string? GuestRoute);
public sealed record HosterRuleView(string Domain, string[] Accounts, bool AllowGuest, bool RequireVerified, string? GuestRoute,
    int? ParallelPerRoute);
public sealed record DownloadFailure(string Code, string Message, int? HttpStatus = null, DateTimeOffset? RetryAt = null)
{
    public FtpChannelIssue? Ftp { get; init; }
}
public sealed record DownloadRouteEvent(DateTimeOffset At, string Code, string Detail, string? Route, string? Account);
public sealed record DownloadDecision(string Id, string Host, string State, string Code, string Detail, string? Account,
    string? Provider, string? Tariff, string? Rule, string? RouteId, string? Route, string? ExitAddress,
    string LimitHost, int RouteLimit, int? RouteInUse, int? AccountLimit, int AccountInUse, int QueueLimit, int QueueInUse,
    DateTimeOffset? RetryAt, DownloadFailure? Failure, DownloadRouteEvent[] History);

internal sealed class ProviderFailureException(DownloadFailure failure) : IOException(failure.Message)
{
    public DownloadFailure Failure { get; } = failure;

    internal static bool HasCooldown(HttpResponseMessage response) =>
        (int)response.StatusCode == 429 || (int)response.StatusCode == 503 && response.Headers.RetryAfter is not null;

    internal static DownloadFailure Http(HttpResponseMessage response, bool accountApi, bool signedLink = false)
    {
        int status = (int)response.StatusCode;
        return status switch
        {
            429 => new("rate-limited", "HTTP 429 · The provider limits further requests.", status, RetryTime(response.Headers.RetryAfter)),
            503 when response.Headers.RetryAfter is { } cooldown => new("provider-unavailable", "HTTP 503 · The provider specifies a waiting time.", status, RetryTime(cooldown)),
            401 or 403 when signedLink => new("signed-link-rejected", "The temporary download link was rejected and will be retrieved at the next attempt.", status),
            401 when accountApi => new("authentication", "The provider has refused registration (HTTP 401).", status),
            403 => new("access-denied", "The provider refuses access (HTTP 403).", status),
            401 => new("login-required", "The file requires a login (HTTP 401).", status),
            404 or 410 => new("unavailable", $"The file or interface is not available (HTTP) {status}).", status),
            >= 500 => new("provider-unavailable", $"The provider reports a server error (HTTP) {status}).", status),
            _ => new("http-error", $"The provider reports HTTP {status}.", status)
        };
    }

    private static DateTimeOffset RetryTime(RetryConditionHeaderValue? header)
    {
        var now = DateTimeOffset.UtcNow;
        if (header?.Date is DateTimeOffset date)
            return date < now.AddSeconds(1) ? now.AddSeconds(1) : date;
        var seconds = Math.Max(1, header?.Delta?.TotalSeconds ?? 60);
        return now.AddSeconds(seconds);
    }
}

public sealed partial class Engine
{
    private sealed record AccountChoice(Account? Account, string[] Avoid, string Code, string? Rule = null, string? GuestRoute = null);

    public HosterRuleView[] HosterRules()
    {
        lock (gate) return HosterRuleViews(state);
    }

    internal static HosterRuleView[] SavedHosterRules() => HosterRuleViews(Storage.Read());

    private static HosterRuleView[] HosterRuleViews(State state) => state.HosterRules.OrderBy(rule => rule.Domain)
        .Select(rule => HosterRuleViewOf(state.Settings, rule)).ToArray();

    public HosterRuleView SaveHosterRule(string domain, IEnumerable<string> accounts, bool allowGuest, bool requireVerified,
        string? guestRoute = null, int? parallelPerRoute = null)
    {
        lock (gate)
        {
            var rule = ValidateHosterRule(domain, accounts, allowGuest, requireVerified, guestRoute, parallelPerRoute);
            state.HosterRules.RemoveAll(item => item.Domain == rule.Domain);
            state.HosterRules.Add(rule);
            if (parallelPerRoute is int limit) state.Settings.HostLimits[rule.Domain] = limit;
            else state.Settings.HostLimits.Remove(rule.Domain);
            Storage.Save(state);
            return HosterRuleViewOf(state.Settings, rule);
        }
    }

    private HosterRule ValidateHosterRule(string domain, IEnumerable<string> accounts, bool allowGuest, bool requireVerified,
        string? guestRoute, int? parallelPerRoute)
    {
        domain = NormalizeHosterDomain(domain);
        if (parallelPerRoute is < 1 or > 32) throw new FormatException(I18n.Diagnostic("The hoster limit must be between 1 and 32.", "d20555677d80"));
        var names = accounts.Select(account => account.Trim()).Where(account => account.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (names.Length > 32 || (names.Length == 0 && !allowGuest))
            throw new FormatException(I18n.Diagnostic("Choose at least one account or allow downloads without an account.", "5fedc0135486"));
        guestRoute = string.IsNullOrWhiteSpace(guestRoute) ? null : guestRoute.Trim();
        var configured = names.Select(name => FindAccount(name) is { Provider: not "usenet" } account
            ? account.Name : throw new FormatException(I18n.Diagnostic("The rule contains an unknown or unsuitable download account.", "7cb9931c6042"))).ToArray();
        if (guestRoute is not null && (!allowGuest || !state.Profiles.Any(profile => profile.Id == guestRoute && profile.Type != "tor")))
            throw new FormatException(I18n.Diagnostic("The route for downloads without an account must be a stored VPN/proxy profile.", "51820ec5d13c"));
        return new(domain, configured, allowGuest, requireVerified, guestRoute);
    }

    public object RemoveHosterRule(string domain)
    {
        domain = NormalizeHosterDomain(domain);
        lock (gate)
        {
            var removed = state.HosterRules.RemoveAll(rule => rule.Domain == domain);
            if (removed > 0) Storage.Save(state);
            return new { removed };
        }
    }

    private static string NormalizeHosterDomain(string domain)
    {
        var value = new IdnMapping().GetAscii(domain.Trim().TrimEnd('.')).ToLowerInvariant();
        if (!value.Contains('.') || Uri.CheckHostName(value) != UriHostNameType.Dns || IsOnion(value))
            throw new FormatException(I18n.Diagnostic("Enter a full hoster domain, such as example.org.", "1738f34d1c7d"));
        return value;
    }

    private static HosterRuleView HosterRuleViewOf(Settings settings, HosterRule rule) => new(rule.Domain, [.. rule.Accounts], rule.AllowGuest,
        rule.RequireVerified, rule.GuestRoute, settings.HostLimits.TryGetValue(rule.Domain, out var limit) ? limit : null);

    private HosterRule? HosterRuleFor(string host) => state.HosterRules.Where(rule => Matches(host, rule.Domain))
        .MaxBy(rule => rule.Domain.Length);

    private static DownloadFailure? AccountBlock(Account account) => account.ActiveProviderCooldown(DateTimeOffset.UtcNow) ??
        (account.LastFailure?.Code is "authentication" or "verification-required" ? account.LastFailure : null);

    private static bool BlockedAccount(Account account) => AccountBlock(account) is not null;

    private static bool VerifiedAccount(Account account) => account.CheckedAt >= DateTimeOffset.UtcNow.AddDays(-1) &&
        account.LastFailure is null && !BlockedAccount(account) && (account.DetectedPlan != "premium" || !(account.PremiumUntil <= DateTimeOffset.UtcNow));

    private AccountChoice EvaluateAccount(string host, bool https, Profile?[] routes, bool reserve, bool verifiedPremiumOnly = false,
        string? preferredAccount = null)
    {
        var rule = HosterRuleFor(host);
        if (rule is null && !state.Settings.AutoAccounts) return new(null, [], "automatic-accounts-off");
        var profileIds = routes.OfType<Profile>().Select(profile => profile.Id).ToHashSet(StringComparer.Ordinal);
        var accounts = rule is not null ? rule.Accounts.Select(FindAccount).OfType<Account>() : state.Accounts.Where(account => account.Auto);
        var eligible = accounts.Where(account => account.Provider != "usenet" && MayUseForLink(account, host, https)).ToArray();
        // Spent free accounts count even while disconnected, so their known exit cannot be selected as a guest.
        var spent = eligible.Where(account => CurrentPlan(account) == "free" &&
            account.FreeUsed.GetValueOrDefault(FreeHost(account, host)) > DateTimeOffset.UtcNow).ToArray();
        var available = eligible.Where(account => !BlockedAccount(account) && profileIds.Contains(account.RouteId) &&
            !spent.Contains(account) && CurrentPlan(account) is not null && (rule?.RequireVerified != true || VerifiedAccount(account)) &&
            (!verifiedPremiumOnly || CurrentPlan(account) == "premium" && VerifiedAccount(account)) &&
            (preferredAccount is null || account.Name.Equals(preferredAccount, StringComparison.OrdinalIgnoreCase)));
        if (rule is null)
            available = available.OrderBy(account => CurrentPlan(account) == "free")
                .ThenBy(account => AccountProviders.Category(account.Provider) == "Multihoster")
                .ThenByDescending(account => state.Profiles.Find(profile => profile.Id == account.RouteId)?.BytesPerSecond)
                .ThenBy(account => state.Profiles.Find(profile => profile.Id == account.RouteId)?.Latency ?? int.MaxValue);
        var selected = available.FirstOrDefault();
        if (selected is not null)
        {
            if (reserve) ReserveFreeAttempt(selected, host);
            return new(selected, [], rule is null ? CurrentPlan(selected) == "free" ? "first-free-attempt" : "premium-priority" : "configured-account-order", rule?.Domain);
        }
        if (rule?.AllowGuest == false)
            return new(null, ["direct"], eligible.Any(BlockedAccount) ? "rule-account-blocked" :
                eligible.Any(account => rule.RequireVerified && !VerifiedAccount(account)) ? "rule-account-unverified" :
                spent.Length > 0 ? "rule-free-attempt-spent" : "rule-account-required", rule.Domain);
        var usedRoutes = spent.Select(account => account.RouteId).ToHashSet(StringComparer.Ordinal);
        var usedExits = state.Profiles.Where(profile => usedRoutes.Contains(profile.Id)).Select(RecentExit)
            .OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var profile in state.Profiles.Where(profile => RecentExit(profile) is string exit && usedExits.Contains(exit)))
            usedRoutes.Add(profile.Id);
        if (rule is not null || spent.Length > 0) usedRoutes.Add("direct");
        return new(null, [.. usedRoutes], spent.Length > 0 ? "free-attempt-spent" :
            rule is not null ? "configured-guest" : "no-matching-account", rule?.Domain, rule?.GuestRoute);
    }

    private static void ReserveFreeAttempt(Account account, string host)
    {
        if (CurrentPlan(account) != "free") return;
        var now = DateTimeOffset.UtcNow;
        foreach (var old in account.FreeUsed.Where(pair => pair.Value <= now).ToArray()) account.FreeUsed.Remove(old.Key);
        account.FreeUsed[FreeHost(account, host)] = now.AddDays(1);
    }

    private static string ChoiceText(string? code) => code switch
    {
        "manual-account" => "Account and fixed route were explicitly chosen.",
        "manual-route" => "The connection was explicitly chosen.",
        "premium-priority" => "Appropriate premium account selected according to the standard priority.",
        "first-free-attempt" => "The first free attempt for this hoster is reserved.",
        "configured-account-order" => "First suitable account selected from the saved order.",
        "configured-guest" => "The host rule allows a download without an account over a tunnel.",
        "free-attempt-spent" => "The free trial is taken, its route and known identical exits are excluded.",
        "rule-account-blocked" => "A suitable account needs a new registration or waits for its provider limit.",
        "rule-account-unverified" => "The host rule requires an account that has been verified within the last 24 hours.",
        "rule-free-attempt-spent" => "The free trial is done. The rule does not allow downloading without an account.",
        "rule-account-required" => "The host rule requires a suitable account with an available fixed route.",
        "automatic-accounts-off" => "Automatic standard account selection is off.",
        _ => "No account is selected for this order."
    };
}
