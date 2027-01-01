using System.Globalization;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    public static IReadOnlyList<string> SupportedAccounts => AccountProviders.Names;

    public AccountView[] Accounts()
    {
        lock (gate) return state.Accounts.Select(View).ToArray();
    }

    internal static AccountView[] SavedAccounts() => Storage.Read().Accounts.Select(View).ToArray();

    public AccountView SaveAccount(string name, string provider, string route, string credential, string username,
        IEnumerable<string> hosts, string plan, int parallel, bool auto, string client)
    {
        name = name.Trim();
        if (name.Length is 0 or > 80 || !AccountProviders.Names.Contains(provider) ||
            plan is not ("auto" or "premium" or "free") || parallel is < 1 or > 32)
            throw new FormatException(I18n.Diagnostic("Check account name, type, rate and parallelism limit.", "3fba7fbd8106"));
        var domains = hosts.Select(value => value.Trim()).Where(value => value.Length > 0)
            .Select(value => new IdnMapping().GetAscii(value.TrimEnd('.')).ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (domains.Any(domain => Uri.CheckHostName(domain) != UriHostNameType.Dns || !domain.Contains('.')))
            throw new FormatException(I18n.Diagnostic("For accounts, please provide full hostnames.", "077ca1b1561f"));

        lock (gate)
        {
            var prior = FindAccount(name);
            var old = prior?.Provider == provider ? prior : null;
            if (provider == "usenet")
            {
                var service = state.Services.FirstOrDefault(service => service.Name == client);
                if (service?.Kind is not ("sabnzbd" or "nzbget"))
                    throw new FormatException(I18n.Diagnostic("A Usenet account must point to a SABnzbd or NCBGet service that has been set up.", "b7c667ba416e"));
                route = "";
                credential = "";
            }
            else
            {
                if (!state.Profiles.Any(profile => profile.Id == route && profile.Type != "tor"))
                    throw new FormatException(I18n.Diagnostic("For the account, select an existing VPN or proxy connection.", "5f2868f8486c"));
                if (credential.Length == 0) credential = old?.Secret ?? "";
                if (username.Length == 0) username = old?.User ?? "";
                if (credential.Length == 0) throw new FormatException(I18n.Diagnostic("An account needs an API key or password.", "90db341958ca"));
                if (AccountProviders.UsesPassword(provider) && username.Length == 0)
                    throw new FormatException(I18n.Diagnostic("For this provider, the username is required.", "4a0cb83df3c1"));
                if (provider == "http-basic" && (domains.Length == 0 || username.Length == 0 || username.Contains(':') || plan == "auto"))
                    throw new FormatException(I18n.Diagnostic("HTTP Basic requires users, exact HTTPS hosts and a manually set plan.", "ca7c6de7bced"));
                if (provider == "http-cookie" && (domains.Length == 0 || plan == "auto" || credential.Length > 8192 ||
                    !credential.Contains('=') || credential.Any(character => char.IsControl(character) || character > 126)))
                    throw new FormatException(I18n.Diagnostic("HTTP cookie requires a single-line cookie header, exact HTTPS hosts and a manually set tariff.", "afe30cd372c7"));
            }
            if (prior is not null && (prior.RouteId != route || prior.Provider != provider) && state.Jobs.Any(job =>
                job.AccountName?.Equals(prior.Name, StringComparison.OrdinalIgnoreCase) == true && job.Status == "Downloading"))
                throw new FormatException(I18n.Diagnostic("The account is currently active. route or change provider after stopping.", "9551c7540f6f"));
            if (prior is not null) name = prior.Name;
            var saved = new Account(name, provider, route, credential, username, domains, plan, parallel, auto, client);
            if (old is not null && old.RouteId == route && old.Secret == credential && old.User == username)
                saved = saved with { CheckedAt = old.CheckedAt, DetectedPlan = old.DetectedPlan, DetectedDomains = old.DetectedDomains,
                    PremiumUntil = old.PremiumUntil, LastAttemptAt = old.LastAttemptAt, LastFailure = old.LastFailure, ProviderCooldown = old.ProviderCooldown, FreeUsed = old.FreeUsed };
            else if (prior is not null)
            {
                foreach (var job in state.Jobs.Where(job => job.AccountName?.Equals(prior.Name, StringComparison.OrdinalIgnoreCase) == true))
                {
                    job.ResolvedAccountLink = null;
                    job.ResolvedAccountAt = null;
                }
            }
            state.Accounts.RemoveAll(account => account.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            state.Accounts.Add(saved);
            Storage.Save(state);
            return View(saved);
        }
    }

    public object DeleteAccount(string name)
    {
        lock (gate)
        {
            if (state.Jobs.Any(job => job.AccountName?.Equals(name, StringComparison.OrdinalIgnoreCase) == true &&
                (job.Status is "Downloading" or "Waiting")))
                throw new FormatException(I18n.Diagnostic("This account is still used by waiting or active downloads.", "5064f2f0ec35"));
            if (state.HosterRules.Find(rule => rule.Accounts.Contains(name, StringComparer.OrdinalIgnoreCase)) is { } rule)
                throw new FormatException($"{I18n.Diagnostic("First, remove the account from the hosting rule for", "736e47f8f4f7")} {rule.Domain}.");
            var removed = state.Accounts.RemoveAll(account => account.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            Storage.Save(state);
            return new { removed };
        }
    }

    public async Task<AccountView> ProbeAccount(string name, CancellationToken token)
    {
        Account account;
        lock (gate)
        {
            account = FindAccount(name) ?? throw new FormatException(I18n.Diagnostic("Unknown account name.", "21062e1d941c"));
            account.CheckProviderCooldown();
        }
        if (AccountProviders.UsesHostHeader(account.Provider) || account.Provider == "usenet")
            throw new FormatException(I18n.Diagnostic("This type checks access at the first download or at the client handover.", "4d3307b20f23"));
        var endpoint = AccountProviders.Endpoint(account.Provider);
        ProviderAccountStatus result;
        try
        {
            result = await ThroughService(endpoint, (http, _, ct) => AccountProviders.Discover(account, http, ct), token,
                requiredRoute: account.RouteId, jobRoute: true);
        }
        catch (Exception error) when (error is IOException or HttpRequestException or System.Text.Json.JsonException ||
            error is OperationCanceledException && !token.IsCancellationRequested && !lifetime.IsCancellationRequested)
        {
            var failure = error is ProviderFailureException provider ? provider.Failure :
                error is OperationCanceledException ? new("timeout", "The account check has reached the time limit.") :
                error is System.Text.Json.JsonException ? new("provider-response", "The account API provided an invalid response.") :
                new("connection", "The account API is not reachable via the selected connection.");
            lock (gate)
            {
                if (ReferenceEquals(FindAccount(name), account))
                {
                    SaveAccountOutcome(account, failure);
                    Storage.Save(state);
                }
            }
            throw new ProviderFailureException(failure);
        }
        lock (gate)
        {
            if (!ReferenceEquals(FindAccount(name), account)) throw new IOException(I18n.Diagnostic("The account was changed during the audit.", "e5e0d3a5e5c3"));
            account.DetectedPlan = result.Plan;
            account.DetectedDomains = result.Domains;
            account.PremiumUntil = result.PremiumUntil;
            account.CheckedAt = DateTimeOffset.UtcNow;
            SaveAccountOutcome(account, null);
            Storage.Save(state);
            return View(account);
        }
    }

    private static AccountView View(Account account) => new(account.Name, account.Provider, AccountProviders.Category(account.Provider),
        account.RouteId, EligibleDomains(account), account.Plan, account.DetectedPlan, account.Parallel, account.Auto,
        account.Client, account.CheckedAt, account.Domains.ToArray(), account.LastAttemptAt, account.LastFailure, VerifiedAccount(account),
        CurrentPlan(account), account.PremiumUntil)
    { ProviderCooldown = account.ActiveProviderCooldown(DateTimeOffset.UtcNow) };

    private static void SaveAccountOutcome(Account account, DownloadFailure? failure)
    {
        account.LastAttemptAt = DateTimeOffset.UtcNow;
        StoreProviderCooldown(account, account.LastFailure);
        StoreProviderCooldown(account, failure);
        // A temporary provider error and an authentication decision have independent lifetimes.
        if (failure is not null && (account.LastFailure?.Code is "authentication" or "verification-required") &&
            failure.Code is not ("authentication" or "verification-required")) return;
        account.LastFailure = failure;
    }

    private static bool StoreProviderCooldown(Account account, DownloadFailure? failure)
    {
        if (failure?.RetryAt is not { } next || next <= DateTimeOffset.UtcNow || account.ProviderCooldown?.RetryAt >= next)
            return false;
        account.ProviderCooldown = failure;
        return true;
    }

    private DownloadFailure RecordProviderCooldown(Account? account, DownloadFailure failure)
    {
        if (account is null || failure.RetryAt is null) return failure;
        lock (gate)
        {
            if (!ReferenceEquals(FindAccount(account.Name), account) || !StoreProviderCooldown(account, failure)) return failure;
            try { Storage.Save(state); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            { return failure with { Message = failure.Message + " The waiting time applies in the ongoing process." }; }
            return failure;
        }
    }

    public AccountView ResetAccountCheck(string name)
    {
        lock (gate)
        {
            var account = FindAccount(name) ?? throw new FormatException(I18n.Diagnostic("Unknown account name.", "21062e1d941c"));
            if (account.ActiveProviderCooldown(DateTimeOffset.UtcNow) is not null)
                throw new FormatException(I18n.Diagnostic("The account suspension through the provider limit is still running.", "c137b5a22bb6"));
            account.LastFailure = null;
            account.ProviderCooldown = null;
            account.LastAttemptAt = null;
            account.CheckedAt = null;
            Storage.Save(state);
            return View(account);
        }
    }

    private static string[] EligibleDomains(Account account)
    {
        var native = AccountProviders.NativeDomains(account.Provider);
        if (native.Length > 0) return account.Domains.Length == 0 ? native :
            account.Domains.Where(host => native.Any(domain => Matches(host, domain))).ToArray();
        if (account.DetectedDomains.Length == 0)
            return account.CheckedAt is not null && AccountProviders.Category(account.Provider) == "Multihoster" ? [] : account.Domains;
        return account.Domains.Length == 0 ? account.DetectedDomains : account.Domains
            .Where(host => account.DetectedDomains.Any(domain => Matches(host, domain))).ToArray();
    }

    private static bool Matches(string host, string domain) => host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);

    private static bool MayUseForLink(Account account, string host, bool https) =>
        EligibleDomains(account).Any(domain => AccountProviders.UsesHostHeader(account.Provider)
            ? https && host.Equals(domain, StringComparison.OrdinalIgnoreCase) : Matches(host, domain));

    public object AddWithAccount(string name, string link)
    {
        var uri = WebUrl(link);
        lock (gate)
        {
            var account = FindAccount(name) ?? throw new FormatException(I18n.Diagnostic("Unknown account name.", "21062e1d941c"));
            if (account.Provider == "usenet" || !MayUseForLink(account, uri.IdnHost, uri.Scheme == "https"))
                throw new FormatException(I18n.Diagnostic("The link does not match the selected account.", "9e3cf15c1d1b"));
            string normalized = new UriBuilder(uri) { Fragment = "" }.Uri.AbsoluteUri;
            var existing = state.Jobs.Find(job => job.Url == normalized);
            if (existing?.AccountName == account.Name && existing.RequiredRoute == account.RouteId &&
                (existing.SelectedProvider is null || existing.SelectedProvider == account.Provider) &&
                (existing.SelectedTariff == CurrentPlan(account) || existing.SelectedTariff is null &&
                    existing.AccountLimit == EffectiveAccountLimit(account)))
                return new { assigned = existing.Id };
            if (existing?.Status is "Downloading" or "Finished")
                throw new FormatException(I18n.Diagnostic("An active or finished download cannot be placed on another account.", "8d75e804bd3a"));
            if (CurrentPlan(account) == "free" && account.FreeUsed.GetValueOrDefault(FreeHost(account, uri.IdnHost)) > DateTimeOffset.UtcNow)
                throw new FormatException(I18n.Diagnostic("The one-time attempt for this hoster is already proven.", "3f236919b301"));
            if (existing is not null)
            {
                if (existing.Kind != "http") throw new FormatException(I18n.Diagnostic("This account can take direct HTTP files.", "4ccf323b8a24"));
                ReserveFreeAttempt(account, uri.IdnHost);
                existing.Status = "Waiting";
                existing.Error = existing.Route = "";
                existing.Failure = null;
                existing.TriedRoutes = [];
                ApplyAccountChoice(existing, new(account, [], "manual-account"));
                existing.AutoAccountEligible = false;
                existing.ResolvedAccountAt = null;
                existing.ResolvedAccountLink = null;
                RecordDecision(existing, "manual-account", ChoiceText("manual-account"), existing.RequiredRoute);
                Storage.Save(state);
                return new { assigned = existing.Id };
            }
            return Enqueue([link], account.RouteId, "http", account);
        }
    }

    private static string FreeHost(Account account, string host) => EligibleDomains(account)
        .Where(domain => Matches(host, domain)).OrderBy(domain => domain.Length).FirstOrDefault() ?? host;

    private static string? CurrentPlan(Account account) => account.PremiumUntil <= DateTimeOffset.UtcNow ? "free" :
        account.DetectedPlan is "premium" or "free" ? account.DetectedPlan : account.Plan == "auto" ? null : account.Plan;

    private Account? FindAccount(string? name) => name is null ? null :
        state.Accounts.FirstOrDefault(account => account.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private string NzbClient(string name)
    {
        lock (gate)
        {
            if (name == "-") name = state.Settings.DefaultNzbClient;
            if (name == AutoNzbClient)
                return PreferredExternalNzbClient() ?? "";
            return FindAccount(name) is { Provider: "usenet" } account ? account.Client : name;
        }
    }
}
