using MultiTunnelDL.Core;

// Seal before touching storage, configuration, engines or any user-provided argument.
OfflineTestGuard.Seal();
var cases = new Dictionary<string, Func<string, Task>>(StringComparer.Ordinal)
{
    ["http-range-integrity"] = RangeIntegrityChecks.Run,
    ["playlist"] = _ => Sync(PlaylistChecks.Run),
    ["dns-boundary"] = _ => Sync(OfflinePolicies.DnsBoundary),
    ["ftp-resume"] = FeatureBatchChecks.CheckFtpResume,
    ["redirects"] = _ => FeatureBatchChecks.CheckDownloadHeaders(),
    ["webseeds"] = _ => FeatureBatchChecks.CheckHttpSeeds(),
    ["pex"] = _ => FeatureBatchChecks.CheckPex(),
    ["parallel-search"] = _ => FeatureBatchChecks.CheckParallelSearch(),
    ["bandwidth"] = OfflinePolicies.Bandwidth,
    ["budget-weights"] = BandwidthChecks.Distribution,
    ["budget-windows"] = BandwidthChecks.BudgetWindow,
    ["budget-settings"] = BandwidthChecks.Persist,
    ["budget-opennap"] = BandwidthChecks.OpenNapBudget,
    ["gopeed-store"] = _ => GopeedStoreChecks.Run(),
    ["tunnel-rules"] = _ => Sync(OfflinePolicies.TunnelRules),
    ["saved-status"] = OfflinePolicies.SavedStatus,
    ["adapter-policy"] = _ => Sync(OfflinePolicies.VerifyAdapterPolicy),
    ["adapter-ip-family"] = _ => Sync(AdapterIpFamilyChecks.Run),
    ["telegram-captures"] = _ => Sync(OfflinePolicies.VerifyTelegram),
    ["ftps-passive"] = _ => OfflinePolicies.PassiveFtp(),
    ["nzb-indexer-review"] = NzbLoopbackOfflineChecks.Run,
    ["nzb-indexer-search"] = NzbIndexerSearchOfflineChecks.Run,
    ["usenet-article-probe"] = _ => UsenetPar2Checks.CheckArticleProbe(),
    ["usenet-fill"] = UsenetPar2Checks.CheckNamedFillOffline,
    ["external-nzb-handoff"] = ExternalNzbOfflineChecks.Run,
    ["nzb-rules-and-archive"] = UsenetPar2Checks.CheckRulesAndArchivesOffline,
    ["par2"] = UsenetPar2Checks.Run,
    ["automatic-extraction"] = UsenetPar2Checks.CheckAutomaticExtraction,
    ["archive"] = ArchiveChecks.Run,
    ["categories"] = ContentCategoryChecks.Run,
    ["browser-capture"] = LinkCollectorOfflineChecks.RunBrowserCapture,
    ["search-workflow"] = SearchWorkflowOfflineChecks.Run,
    ["builtin-plugins"] = BuiltinPluginOfflineChecks.Run,
    ["content-identity"] = ContentIdentityOfflineChecks.Run,
    ["content-metadata"] = ContentMetadataOfflineChecks.Run,
    ["app-references"] = AppReferenceOfflineChecks.Run,
    ["legacy-discovery"] = LegacyDiscoveryChecks.Run,
    ["nzb-feeds"] = NzbFeedChecks.Run,
    ["local-users"] = LocalUserChecks.Run,
    ["profile-fido"] = ProfileFidoChecks.Run,
    ["file-reviews"] = ReviewChecks.Run,
    ["file-reports"] = ReviewChecks.Reports,
    ["release-review"] = ReviewChecks.Release,
    ["ed2k-lists"] = ReviewChecks.Contacts,
    ["network-permissions"] = ReviewChecks.Permissions,
    ["content-export"] = ReviewChecks.Exports,
    ["recovery-preparation"] = ReviewChecks.Recovery,
    ["sharing-rules"] = ReviewChecks.Rules,
    ["sharing-activity"] = ReviewChecks.ActivityHistory,
    ["posting-simulation"] = ReviewChecks.PostingFlow,
    ["sharing-stop"] = ReviewChecks.StopShares,
    ["content-candidates"] = ReviewChecks.CandidateLookup,
    ["local-ranges"] = ReviewChecks.LocalRangeFlow,
    ["decoded-ranges"] = ReviewChecks.DecodedRanges,
    ["legacy-ranges"] = ReviewChecks.LegacyRanges,
    ["network-actions"] = ReviewChecks.Actions,
    ["peer-ingress"] = ReviewChecks.Ingress,
    ["ed2k-roles"] = ReviewChecks.Roles,
    ["connection-inventory"] = ReviewChecks.Inventory,
    ["content-package"] = ContentPackageOfflineChecks.Run,
    ["package-slots"] = ContentPackageOfflineChecks.RunSlots,
    ["extension-package"] = ExtensionPackageOfflineChecks.Run,
    ["biglybt-templates"] = BiglyBtTemplateOfflineChecks.Run,
    ["adaptive-routing"] = AdaptiveRoutingOfflineChecks.Run,
    ["app-gateway-revocation"] = _ => AppGatewayOfflineChecks.Run(),
    ["torrent-https"] = TorrentMultipathOfflineChecks.Direct,
    ["piece-race"] = TorrentMultipathOfflineChecks.Race,
    ["piece-commit"] = TorrentMultipathOfflineChecks.ReservationConflicts,
    ["torrent-multipath"] = TorrentMultipathOfflineChecks.Run,
    ["torrent-client-workflows"] = _ => TorrentClientWorkflowChecks.Run(),
    ["legacy-transfers"] = LegacyTransfersMemoryChecks.Run,
    ["acceptance-matrix"] = ReviewChecks.AcceptanceMatrix,
    ["action-list"] = ReviewChecks.ActionList,
    ["media-bridge"] = ReviewChecks.BridgeHistory,
    ["service-details"] = ReviewChecks.ServiceDetails,
    ["notice-inbox"] = ReviewChecks.AlertHistory,
    ["notice-mail"] = ReviewChecks.AlertMail,
    ["local-vision"] = ReviewChecks.Vision,
    ["wave-preview"] = ReviewChecks.WaveReader,
    ["media-tracks"] = ReviewChecks.TextTracks,
    ["media-export"] = ReviewChecks.MediaExport,
    ["community-rooms"] = LegacyTransfersMemoryChecks.Community,
    ["matrix-isolation"] = LegacyTransfersMemoryChecks.MatrixPolicy,
    ["i2p-seed-receipts"] = I2pSeedFixtureChecks.RunSeedReceiptLifecycle,
    ["i2p-tracker-stop"] = I2pSeedFixtureChecks.RunTrackerRetryAfter,
    ["i2p-peer-attempts"] = I2pPeerAttemptOfflineChecks.Run,
    ["leak-report"] = _ => LeakReportChecks.Run(),
    ["provider-files"] = _ => ProviderFileChecks.Run(),
    ["hoster-catalog"] = _ => HosterCatalogChecks.Run()
};
foreach (var name in new[] { "tunnel-start", "utp", "gopeed-redirects", "domain-filters", "ed2k-file",
    "ed2k-collections", "shell-formats", "npvs", "youtube-intake" })
    cases.Add(name, path => LocalRegressionChecks.Run(path, name));
foreach (var name in new[] { "handoffs", "dash", "hls", "api", "tor" })
    cases.Add(name, path => MediaAndHandoffsMemoryChecks.Run(path, name));
foreach (var name in new[] { "gnutella", "winmx", "ares", "fasttrack", "overlay" })
    cases.Add(name, path => LegacyAdaptersMemoryChecks.Run(path, name));

cases.Add("dispatch", _ => Sync(CheckArguments));

if (args is ["--list"])
{
    Console.WriteLine(string.Join(Environment.NewLine, cases.Keys));
    return 0;
}

// No input path is ever opened. In particular, an old switch plus a UNC path must not touch SMB.
string[] ResolveCases(string[] input) => input switch
{
    [] or ["--offline"] => cases.Keys.ToArray(),
    ["--case", var key] when cases.ContainsKey(key) => [key],
    ["--ftps-offline-only"] => ["ftps-passive"],
    ["--task-api-offline-only"] => ["api"],
    ["--adaptive-capacity-only"] => ["adaptive-routing"],
    ["--routing-safety-only"] => ["adapter-policy", "tunnel-start", "app-gateway-revocation"],
    [var flag] when flag.StartsWith("--", StringComparison.Ordinal) && flag.EndsWith("-only", StringComparison.Ordinal)
        && flag.Length > 7 && cases.ContainsKey(flag[2..^5]) => [flag[2..^5]],
    _ => []
};
void CheckArguments()
{
    string[][] refused = [
        ["--unknown"], ["--loopback-http-only"], ["--task-api-loopback-only"], ["--app-wfp-relay-only"],
        ["--app-tun-kernel-lab"], ["--telegram-lent-public-page"], ["--windows-process-dns-udp-lab"],
        ["--local-files"], ["--case"], ["--case", "unknown"], ["--offline", "extra"],
        ["--case", "ftps-passive", "extra"], ["--case", @"\\unused.invalid\share"]
    ];
    if (refused.Any(input => ResolveCases(input).Length != 0) ||
        !ResolveCases([]).SequenceEqual(cases.Keys) || !ResolveCases(["--offline"]).SequenceEqual(cases.Keys) ||
        ResolveCases(["--ftps-offline-only"]) is not ["ftps-passive"] ||
        cases.Keys.Any(key => !ResolveCases(["--case", key]).SequenceEqual([key])))
        throw new InvalidOperationException("Uncertain argument selection in the offline test program.");
}

var selected = ResolveCases(args);
if (selected.Length == 0)
{
    Console.Error.WriteLine("Nur Offline-Prüfungen. --list | --offline | --case NAME");
    return 2;
}

var temp = Path.GetFullPath(Path.GetTempPath());
if (temp.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(Path.GetPathRoot(temp)!).DriveType != DriveType.Fixed)
    throw new IOException("Offline tests require local temporary storage.");
for (var ancestor = new DirectoryInfo(temp); ancestor is not null; ancestor = ancestor.Parent)
    if ((ancestor.Attributes & FileAttributes.ReparsePoint) != 0)
        throw new IOException("Offline tests require a local, unlinked path.");
var workspace = Directory.CreateTempSubdirectory("MultiTunnelDL-offline-");
int passed = 0;
try
{
    Environment.SetEnvironmentVariable("MULTITUNNELDL_DATA", workspace.FullName);
    if (!string.Equals(Storage.Root, workspace.FullName, StringComparison.OrdinalIgnoreCase))
        throw new IOException("Test state was initialized outside the fixture.");
    foreach (var name in selected)
    {
        try
        {
            await cases[name](workspace.FullName);
            OfflineTestGuard.Verify();
            Console.WriteLine($"PASS offline {name}");
            passed++;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"FAIL offline {name}: {e}");
            return 1;
        }
        if (passed < selected.Length) CleanWorkspace();
    }
    OfflineTestGuard.Verify();
    // Prove that even a swallowed rejection on another thread poisons the run.
    // This last check calls only our own guard and performs no system operation.
    await Task.Run(() =>
    {
        try { OfflineTestGuard.RequireLive("offline-sentinel"); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("Offline lock is not active.");
    });
    try
    {
        OfflineTestGuard.Verify();
        throw new IOException("Suppressed access attempts were not detected.");
    }
    catch (InvalidOperationException error) when (error.Message.Contains("offline-sentinel", StringComparison.Ordinal)) { }
    Console.WriteLine($"OFFLINE {passed}/{selected.Length}");
    return 0;
}
finally { CleanWorkspace(removeRoot: true); }

void CleanWorkspace(bool removeRoot = false)
{
    workspace.Refresh();
    if (!workspace.Exists || (workspace.Attributes & FileAttributes.ReparsePoint) != 0 ||
        !workspace.Name.StartsWith("MultiTunnelDL-offline-", StringComparison.Ordinal) ||
        !string.Equals(Path.TrimEndingDirectorySeparator(temp), workspace.Parent?.FullName, StringComparison.OrdinalIgnoreCase))
        throw new IOException("Invalid test folder.");
    foreach (var item in workspace.EnumerateFileSystemInfos())
    {
        if (item is DirectoryInfo sub) sub.Delete(recursive: !item.Attributes.HasFlag(FileAttributes.ReparsePoint));
        else item.Delete();
    }
    if (removeRoot) workspace.Delete();
}

static Task Sync(Action action)
{
    action();
    return Task.CompletedTask;
}
