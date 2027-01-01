namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed record Dispatch(string Code, string Detail, Profile? Profile = null, int? InUse = null, DateTimeOffset? RetryAt = null,
        bool LocalUsenet = false,bool LocalTuner=false)
    {
        internal bool Ready => Code == "ready";
    }

    private static void ApplyAccountChoice(DownloadItem job, AccountChoice choice)
    {
        job.SelectionCode = choice.Code;
        job.AppliedHosterRule = choice.Rule;
        job.RequiredRoute = choice.Account?.RouteId ?? choice.GuestRoute;
        job.AccountName = choice.Account?.Name;
        job.SelectedProvider = choice.Account?.Provider;
        job.SelectedTariff = choice.Account is null ? null : CurrentPlan(choice.Account);
        job.AccountLimit = choice.Account is { } account ? EffectiveAccountLimit(account) : null;
        job.AvoidRoutes = choice.Avoid;
    }

    private AccountChoice? PendingChoice(DownloadItem job, Profile?[] routes, bool reserve)
    {
        if(job.PublicMovie)return null;
        if (job.CountryRetryActive) return null;
        if (job.BatchDistinctExit)
            return job.Kind == "http" && !IsOverlayHost(job.Host) && job.RequiredRoute is null && job.AccountName is null
                ? IntakeAccount(job, routes) : null;
        if (job.Kind != "http" || IsOverlayHost(job.Host) || job.AccountName is not null ||
            (!job.AutoAccountEligible && (job.SelectionCode is not null || job.RequiredRoute is not null || HosterRuleFor(job.Host) is null)))
            return null;
        return EvaluateAccount(job.Host, job.Url.StartsWith("https:", StringComparison.OrdinalIgnoreCase), routes, reserve);
    }

    private static int EffectiveAccountLimit(Account account) => CurrentPlan(account) == "free" ? 1 : account.Parallel;
    private string LimitHostFor(DownloadItem job) => job.Kind == "usenet" ? state.NewsServer?.Host ?? "usenet" : job.Host;
    private (string Host, int Limit) DispatchLimit(DownloadItem job, int? accountLimit) =>
        job.BatchDistinctExit && job.Kind is "torrent" or "usenet" or "nzb"
            ? (LimitHostFor(job), state.Settings.Parallel)
            : AdaptiveTask(job) ? AdaptiveDispatchLimit(job) : Rule(LimitHostFor(job), accountLimit);

    private (string Host, int Limit) AdaptiveDispatchLimit(DownloadItem job)
    {
        var (host, limit) = Rule(job.Host);
        var learned = state.AdaptiveHostRules.Find(rule => rule.Host == UsageHost(host));
        int parallel = Math.Min(learned is { Parallel: > 0 } ? learned.Parallel : 10,
            learned is { BandwidthParallel: > 0 } ? learned.BandwidthParallel : 100);
        return (host, state.Settings.HostLimits.ContainsKey(host) ? Math.Min(limit, parallel) : parallel);
    }
    private int UsedByAccount(string? name) => name is null ? 0 : running.Values.Count(transfer =>
        name.Equals(transfer.AccountName, StringComparison.OrdinalIgnoreCase));

    private int UsedOnRoute(string host, Profile? profile)
    {
        var id = UsageProfile(profile?.Id ?? DirectRoute);
        var exit = UsageExit(profile);
        return running.Values.Count(transfer => UsageHost(transfer.Host) == UsageHost(host) &&
            ((transfer.LogProfileId ?? transfer.ProfileId) == id || exit is not null && transfer.ExitAddress == exit ||
                state.Settings.LauncherDownloadPool && (exit is null || transfer.ExitAddress is null)));
    }

    private Dispatch DecideDispatch(DownloadItem job, Profile?[] routes, string host, int limit, Account? account, int? accountLimit)
    {
        if (job.Kind == "usenet" && MatchesStagingName(job, job.File) && Usenet.HasCompletedOutput(job.File))
            return new("ready", "Resume Usenet output locally based on the test document.", LocalUsenet: true);
        if (!NetworkPermits(state.Settings,ContentNetwork(job.Kind,job.Url),"fetch"))
            return new("network-action-disabled","Data retrieval blocked under network functions.");
        if(TunerConfig.IsKind(job.Kind))
        {
            if(offlineFixture)return new("tuner-offline","Real home network reception is turned off in the offline engine.");
            if(job.Recording is not {} rec || rec.Route!=TunerConfig.Route || job.RequiredRoute!=TunerConfig.Route)
                return new("tuner-route-required","The recording requires your explicitly stored home network connection.");
            try
            {
                var target=TvLibrary.TunerEndpoint(rec.Source,rec.Station);
                if(target.Address.AbsoluteUri!=job.Url || target.Address.IdnHost!=job.Host || target.Kind!=job.Kind ||
                    rec.TunerStamp!=null && rec.TunerStamp!=target.Stamp)
                    return new("tuner-changed","The address of the home network tuner has been changed.");
                int capacity=TvLibrary.TunerCapacity(target.Device);
                if(TunerConfig.RecordingInUse(target.Device) || state.Jobs.Count(item=>running.ContainsKey(item.Id) &&
                    item.Recording?.Route==TunerConfig.Route && RecordingManager.TunerDevice(item)==target.Device.ToString())>=capacity)
                    return new("tuner-busy","Wait for a free home tuner.");
                return new("ready","Recording via the explicitly selected home network tuner.",LocalTuner:true);
            }
            catch(Exception e) when(e is FormatException or IOException or UnauthorizedAccessException)
            {return new("tuner-unavailable","The stored home network source is not available.");}
        }
        if(job.Recording is {} internetRecording)
        {
            try
            {
                var capacity=TvLibrary.ProviderCapacity(internetRecording.Source);
                if(capacity!=null && (ReceptionCapacity.RecordingsFull(capacity) || state.Jobs.Count(item=>
                    running.ContainsKey(item.Id) && item.Recording is {} active && active.Route!=TunerConfig.Route &&
                    TvLibrary.ProviderCapacity(active.Source)?.Key==capacity.Key)>=capacity.Limit))
                    return new("provider-reception-busy","Wait for a free reception place at the provider.");
            }
            catch(Exception error) when(error is FormatException or IOException or UnauthorizedAccessException)
            {return new("provider-reception-unavailable","The stored reception capacity is not available.");}
        }
        if (job.Kind == "ed2k")
        {
            if (!Ed2kAccess.CanDownload(state.Settings))
                return new("ed2k-disabled", "Activate eD2k under Settings → eD2k.");
            if (Ed2kVpnCandidate() is not { } ed2kRoute)
                return new("ed2k-vpn-waiting", "eD2k is waiting for the configured protected VPN route.");
            if (Ed2kAccess.UsesKad(state.Settings) && !Ed2kSupportsKad(ed2kRoute))
                return new("ed2k-kad-udp-required", "Kad needs protected UDP on the launcher VPN.");
            routes = [ed2kRoute];
        }
        if (job.Kind == "gnutella")
        {
            if (!state.Settings.GnutellaEnabled)
                return new("gnutella-disabled", "Activate Gnutella under Settings → Gnutella.");
            if (GnutellaVpnCandidate() is not { } gnutellaRoute)
                return new("gnutella-vpn-waiting", GnutellaVpnWaiting);
            var primary = Gnutella.Parse(job.Url);
            if (primary.PushId is not null && !Gnutella.FileAlternates(primary, job.GnutellaAlternates ?? [], requireMatch: false)
                .Any(candidate => candidate.PushId is null))
            {
                if (state.Settings.GnutellaPush is not { Enabled: true } push)
                    return new("gnutella-push-disabled", "Activate Gnutella Push and select the receiving route.");
                if (!GnutellaPushUsable(gnutellaRoute.Id))
                    return new("gnutella-push-ingress-required", push.UseSocksBind
                        ? "For this push hit, a protected app VPN with SOCKS5-BIND is necessary."
                        : "This push hit requires Windows VPN, port forwarding and a second VPN route.");
                if (!GnutellaPushDiscoveryConfigured())
                    return new("gnutella-push-discovery-required", "Save Ultrapeers or activate Mojito for downloads.");
                if (push.UseSocksBind && gnutellaBindRejectedRoute == gnutellaRoute.Id)
                    return new("gnutella-push-bind-rejected", "The app VPN endpoint reported SOCKS5 BIND as unsupported.");
            }
            routes = [gnutellaRoute];
        }
        if (job.Kind == "ares")
        {
            if (state.Settings.Ares?.Enabled != true)
                return new("ares-disabled", "Activate Ares in the connection overview.");
            if (AresVpnCandidate() is not { } aresRoute)
                return new("ares-vpn-waiting", "The Ares order is waiting for a protected legacy route.");
            routes = [aresRoute];
        }
        if (job.Kind == "fasttrack")
        {
            if (job.Failure is { Code: "fasttrack-peer-busy", RetryAt: { } retry } && retry > DateTimeOffset.UtcNow)
                return new(job.Failure.Code, job.Failure.Message, RetryAt: retry);
            if (state.Settings.FastTrack is not { Enabled: true } settings)
                return new("fasttrack-disabled", "Activate FastTrack in the connection overview.");
            if (FastTrackSource.Parse(job.Url).Peers.Length == 0 &&
                (settings.Supernode.Length == 0 || !FastTrackCodec.Available))
                return new("fasttrack-node-required", "For FastTrack sources, a supernode and the FastTrack codec are required.");
            if (FastTrackVpnCandidate() is not { } fastTrackRoute)
                return new("fasttrack-vpn-waiting", "The FastTrack job is waiting for a protected VPN route.");
            routes = [fastTrackRoute];
        }
        if (job.Kind == I2pTorrentKind)
        {
            if (!state.I2p.TorrentEnabled)
                return new("i2p-torrent-disabled", "Activate I2P torrents under Settings → I2P.");
            routes = [i2pTorrentProfile];
        }
        if (job.SelectionCode?.StartsWith("rule-", StringComparison.Ordinal) == true && job.AccountName is null)
            return new(job.SelectionCode, ChoiceText(job.SelectionCode));
        if (job.AccountName is not null)
        {
            if (account is null || !BoundToRoute(job, account, job.RequiredRoute) ||
                (job.SelectedProvider is not null && account.Provider != job.SelectedProvider) ||
                !MayUseForLink(account, job.Host, job.Url.StartsWith("https:", StringComparison.OrdinalIgnoreCase)))
                return new("account-binding-changed", "Account, host or fixed route have been changed.");
            if (AccountBlock(account) is { } blocked)
                return new(blocked.RetryAt > DateTimeOffset.UtcNow ? "account-cooldown" : "account-needs-login",
                    blocked.Message, RetryAt: blocked.RetryAt);
            if ((job.CheckedPremiumRequired || job.BatchDistinctExit) && (!VerifiedAccount(account) || CurrentPlan(account) != "premium"))
                return new("premium-recheck", "The Premium account must be successfully checked again.");
            if (job.AppliedHosterRule is string rule &&
                state.HosterRules.Any(item => item.Domain == rule && item.RequireVerified) && !VerifiedAccount(account))
                return new("rule-account-unverified", ChoiceText("rule-account-unverified"));
            if (CurrentPlan(account) == "free" && (job.SelectedTariff == "premium" || (job.SelectedTariff is null && job.AccountLimit != 1)))
                return new("account-plan-changed", "The account is now free, and the premium allocation that has been saved must be reconfirmed.");
        }
        if (hostBackoff.TryGetValue(host, out var until) && until > DateTimeOffset.UtcNow)
            return new("host-cooldown", "This hoster has requested a pause after HTTP 429.", RetryAt: until);

        if (job.Kind == "usenet" && ConfiguredNewsLauncher() is { } newsRoute && !routes.Contains(newsRoute))
            routes = [newsRoute, .. routes];

        Dispatch? full = null;
        Dispatch? underlayWait = null;
        var now = DateTimeOffset.UtcNow;
        bool adaptive = AdaptiveTask(job);
        if (adaptive && job.NotBefore > now)
            return new("adaptive-retry-wait", "The adaptive task is waiting for the next possible attempt.", RetryAt: job.NotBefore);
        var occupied = UsedByAccount(job.AccountName);
        IEnumerable<Profile?> ordered = job.RequiredRoute == DirectRoute || CanUseDefaultDirectNews(job) ? [null] :
            job.BatchDistinctExit ? BatchOrder(job, routes) : OrderForDestination(routes, job.Host);
        if (!job.BatchDistinctExit && job.RequiredRoute is null && SeparateExitNeeded(job) && account is null)
            ordered = PreferLessUsed(routes, ordered, host);
        if (adaptive)
            ordered = AdaptiveRouteOrder(job, routes, now);
        else if (job.CountryRetryActive)
        {
            var alternatives = CountryAlternatives(job, routes).ToArray();
            if (alternatives.Length == 0)
                return new("country-retry-waiting", "In the remaining succession of countries, no approved exit is currently available.");
            ordered = alternatives.Where(profile => RetryCountry(profile) == RetryCountry(alternatives[0]));
        }
        else if (job.RequiredRoute is null && account is null)
        {
            ordered = PreferIndependentDownloadExits(ordered.Where(profile => Suitable(job, profile)), job)
                .OrderBy(profile => profile is null);
        }
        foreach (var profile in ordered)
        {
            if (!Suitable(job, profile)) continue;
            if (profile is not null && !allowLocalTestProxy && !TunnelRouteReady(profile))
            {
                underlayWait ??= new("host-underlay-unavailable", "The order is waiting for a protected connection for this route.");
                if (!adaptive) return underlayWait;
                continue;
            }
            var used = UsedOnRoute(host, profile);
            if (adaptive && profile is not null)
            {
                var ip = UsageExit(profile);
                var availableAt = AdaptiveAvailableAt(UsageHost(host), ip, now, used);
                if (availableAt is DateTimeOffset next)
                {
                    if (full is null || full.RetryAt is null || next < full.RetryAt)
                        full = new("adaptive-exit-wait", "This output IP is waiting for its hoster time window.", profile, used, next);
                    continue;
                }
            }
            if (accountLimit is int cap && occupied >= cap)
                return new("account-limit", "All simultaneous downloads for this account are occupied.", profile, used);
            if (running.Count >= state.Settings.Parallel)
                return new("queue-limit", "The queue has reached its global parallelism limit.", profile, used);
            if (used >= limit || !adaptive && limit == 1 && job.BatchDistinctExit && profile is not null && job.AccountName is null &&
                SeparateExitNeeded(job) && !HasDistinctFreeExit(host, profile))
            {
                full ??= new("host-route-limit", "The hoster limit for this route or source IP is occupied.", profile, used);
                continue;
            }
            var detail = profile is null ? "The host VPN and its filters determine the output." :
                full is not null ? "An earlier exit is at the hoster limit. The order uses the next approved tunnel." :
                job.TriedRoutes.Length > 0 ? "After a change of route, this tunnel is available for the next attempt." :
                job.RequiredRoute is not null ? "The fixed connection is ready." :
                ChoiceText(job.SelectionCode);
            return new("ready", detail, profile, used);
        }
        if ((full ?? underlayWait) is { } waiting) return waiting;
        if (job.RequiredRoute is string id)
        {
            if (id == DirectRoute) return new("direct-not-allowed", "The release without additional tunnels is missing for this service.");
            var profile = state.Profiles.Find(item => item.Id == id);
            var detail = profile is null ? "The fixed connection is missing." :
                !profile.Enabled ? "The permanently assigned connection is deactivated." :
                job.AvoidRoutes.Contains(id) ? "On this route, the free attempt for this hoster is already taken." :
                Reason(profile) is string reason ? reason : "The fixed connection is currently not allowed or unreachable.";
            return new("pinned-route-unavailable", detail, profile);
        }
        if (job.Kind == "usenet" && state.NewsServer is null)
            return new("news-server-required", "NCB is waiting for the news server under Settings → NCB.");
        return new("no-route", job.SelectionCode == "free-attempt-spent" ? ChoiceText(job.SelectionCode) :
            "There is no suitable connection available. The job is waiting.");
    }

    public DownloadDecision JobDecision(string id)
    {
        lock (gate)
        {
            var job = state.Jobs.Find(item => item.Id == id) ?? throw new FormatException(I18n.Diagnostic("Unknown download ID.", "0299654def61"));
            var inspected = job;
            var routes = job.Status == "Waiting" ? DownloadCandidates(includeI2p: IsI2p(job.Host)).ToArray() : [];
            if (job.Status == "Waiting" && PendingChoice(job, routes, reserve: false) is { } choice)
            {
                inspected = job with { };
                ApplyAccountChoice(inspected, choice);
            }
            var account = FindAccount(inspected.AccountName);
            int? accountLimit = account is null ? inspected.AccountLimit : EffectiveAccountLimit(account);
            var (host, limit) = DispatchLimit(job, accountLimit);
            running.TryGetValue(id, out var active);
            Dispatch decision = job.Status switch
            {
                "Waiting" => DecideDispatch(inspected, routes, host, limit, account, accountLimit),
                "Downloading" => new("running", job.RouteHistory.LastOrDefault(item => item.Code == "started")?.Detail ??
                    "The download runs on the assigned connection."),
                "Finished" => new("finished", "The download is complete."),
                "Paused" => new("paused", job.Error.Length > 0 ? job.Error : "The download is paused."),
                _ => new(job.Failure?.Code ?? "failed", job.Failure?.Message ?? job.Error, RetryAt: job.Failure?.RetryAt)
            };
            if (!started && decision.Ready) decision = decision with { Code = "queue-paused", Detail = "The queue is paused. " + decision.Detail };
            var profileId = decision.Profile?.Id ?? active?.ProfileId ??
                (job.Status == "Waiting" ? inspected.RequiredRoute ?? (decision.InUse is not null ? "direct" : null) : job.LastRouteId ?? job.RequiredRoute);
            var profile = decision.Profile ?? state.Profiles.Find(item => item.Id == profileId);
            var displayRoute = profile?.Name ?? (profileId == DirectRoute ? DirectName : job.Route.Length > 0 ? job.Route : null);
            return new(job.Id, job.Host, job.Status, decision.Code, decision.Detail, inspected.AccountName,
                inspected.SelectedProvider ?? account?.Provider, inspected.SelectedTariff ?? (account is null ? null : CurrentPlan(account)),
                inspected.AppliedHosterRule, profileId, displayRoute, RecentExit(profile), active?.Host ?? host, active?.RouteLimit ?? limit,
                decision.InUse ?? (active is null ? null : UsedOnRoute(active.Host, profile)), active?.AccountLimit ?? accountLimit,
                UsedByAccount(inspected.AccountName), state.Settings.Parallel, running.Count, decision.RetryAt, job.Failure,
                [.. job.RouteHistory]);
        }
    }

    private Dispatch WaitingDispatch(DownloadItem job, Profile?[] routes)
    {
        if (PendingChoice(job, routes, reserve: false) is { } choice)
        {
            job = job with { };
            ApplyAccountChoice(job, choice);
        }
        var account = FindAccount(job.AccountName);
        int? accountLimit = account is null ? job.AccountLimit : EffectiveAccountLimit(account);
        var (host, limit) = DispatchLimit(job, accountLimit);
        return DecideDispatch(job, routes, host, limit, account, accountLimit);
    }

    private static void RecordDecision(DownloadItem job, string code, string detail, string? route = null)
    {
        var item = new DownloadRouteEvent(DateTimeOffset.UtcNow, code, detail, route, job.AccountName);
        job.RouteHistory = [.. job.RouteHistory.TakeLast(11), item];
    }
}
