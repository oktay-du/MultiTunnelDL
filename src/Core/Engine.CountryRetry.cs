namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    public static IReadOnlyList<string> RouteRetryModes { get; } = ["legacy", "countries", "off"];

    public static string[] ParseRetryCountries(string input) =>
        input.Split([',', ' ', '\r', '\n', '\t'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(RouteRegions.ValidateCountry).Where(country => country.Length != 0).Distinct().ToArray();

    private static string RetryCountry(Profile? profile)
    {
        if (profile is null || profile.Id == LauncherWindowsVpn || profile.Type == "tor") return "";
        if (!string.IsNullOrEmpty(profile.Country)) return profile.Country;
        if (profile.Type == Transport.ChainProfileType)
            return RetryCountry(Transport.ReadChain(profile)[^1]);
        return RouteRegions.Infer(profile.Name);
    }

    private bool CanUseCountryRetry(DownloadItem job) => job.Recording==null && !job.PublicMovie && job.MediaRouteCountry==null && state.Settings.AutomaticIpSwitches && state.Settings.RouteRetryMode == "countries" &&
        job.CountryRetriesTaken < state.Settings.RouteRetryLimit && job.AccountName is null &&
        job.AppliedHosterRule is null && HosterRuleFor(job.Host) is null &&
        job.RequiredRoute != DirectRoute && SeparateExitNeeded(job);

    private IEnumerable<Profile> CountryAlternatives(DownloadItem job, IEnumerable<Profile?> routes, string? previousCountry = null)
    {
        if (!CanUseCountryRetry(job)) return [];
        var preferred = state.Settings.RouteRetryCountries.Skip(job.CountryRetryCursor)
            .Where(country => country != previousCountry);
        var triedExits = state.Profiles.Where(profile => job.TriedRoutes.Contains(profile.Id))
            .Select(UsageExit).OfType<string>().ToHashSet();
        var allowed = routes.OfType<Profile>().Where(profile => RetryCountry(profile).Length != 0 && Suitable(job, profile) &&
            (UsageExit(profile) is not string ip || !triedExits.Contains(ip))).ToArray();
        return preferred.SelectMany(country =>
            PreferIndependentDownloadExits(allowed.Where(profile => RetryCountry(profile) == country), job).OfType<Profile>());
    }

    private bool QueueCountryRetry(DownloadItem job, Transfer transfer, bool networkFailure, DownloadFailure? failure)
    {
        if (!CanUseCountryRetry(job)) return false;
        if (!networkFailure && failure?.HttpStatus is not (403 or 408 or 451 or >= 500)) return false;
        var current = state.Profiles.Find(profile => profile.Id == transfer.ProfileId);
        var previousCountry = RetryCountry(current);
        var preview = job with
        {
            CountryRetryActive = true,
            TriedRoutes = [.. job.TriedRoutes, transfer.ProfileId]
        };
        var alternative = CountryAlternatives(preview, DownloadCandidates(), previousCountry)
            .FirstOrDefault(profile => transfer.ExitAddress is null || UsageExit(profile) != transfer.ExitAddress);
        if (alternative is null) return false;

        job.CountryRetryActive = true;
        job.TriedRoutes = preview.TriedRoutes;
        job.CountryRetryCursor = Array.IndexOf(state.Settings.RouteRetryCountries, RetryCountry(alternative));
        RecordDecision(job, "country-retry", $"Next allowed VPN output: {RetryCountry(alternative).ToUpperInvariant()}.", alternative.Id);
        return true;
    }

    private void CountCountryRetry(DownloadItem job, Profile? profile)
    {
        if (!job.CountryRetryActive || profile is null) return;
        int index = Array.IndexOf(state.Settings.RouteRetryCountries, RetryCountry(profile));
        job.CountryRetryCursor = Math.Max(job.CountryRetryCursor, index + 1);
        job.CountryRetriesTaken++;
    }
}
