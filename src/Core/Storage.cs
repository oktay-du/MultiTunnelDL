using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record Profile(string Id, string Name, string Type, string Data)
{
    public string Name { get; set; } = Name;
    public string? Share { get; init; }
    public string? SourceName { get; set; }
    public bool? PublicSource { get; set; }
    public string? ImportGroup { get; set; }
    public bool ImportIndividually { get; set; }
    public bool? FreeTier { get; set; }
    public bool ExplicitQuotaReserve { get; set; }
    public string? SourceRegion { get; set; }
    public bool DisabledByRegion { get; set; }
    public string ShareExtension { get; init; } = ".txt";
    public bool Enabled { get; set; } = true;
    public bool TorrentOnly { get; set; }
    public bool QuotaReserve { get; set; }
    public DateTimeOffset? TorrentVerifiedAt { get; set; }
    public int? Latency { get; set; }
    public string Health { get; set; } = "Unchecked";
    public string? ExitAddress { get; set; }
    public DateTimeOffset? ExitCheckedAt { get; set; }
    public double? BytesPerSecond { get; set; }
    public string? Country { get; set; }
    public string? LocalProxyPassword { get; set; }
    public bool? JuicityUnderlayOverride { get; set; }
    public int? JitterMs { get; set; }
    public double? MeasuredDownload { get; set; }
    public double? MeasuredUpload { get; set; }
}
public sealed record DownloadItem(string Id, string Url, string Host)
{
    public string Kind { get; init; } = "http";
    public string? TorrentData { get; set; }
    [System.Text.Json.Serialization.JsonInclude]
    internal HttpsBinding? HttpsMirror {get;set;}
    [System.Text.Json.Serialization.JsonInclude]
    internal RangeBinding? Donor {get;set;}
    public bool TorrentPreferV2 { get; init; }
    public TorrentPeerSources? TorrentPeerSources { get; set; }
    [System.Text.Json.Serialization.JsonInclude]
    internal string[]? TrackerOverride { get; set; }
    [System.Text.Json.Serialization.JsonInclude]
    internal string[]? ObservedTrackers { get; set; }
    public TorrentFileSelection? TorrentSelection { get; init; }
    [System.Text.Json.Serialization.JsonInclude]
    internal TorrentFileList? KnownTorrentFiles { get; set; }
    public string? TorrentSecondaryRoute { get; set; }
    public long TorrentPrimaryPieceBytes { get; set; }
    public long TorrentSecondaryPieceBytes { get; set; }
    public int TorrentSeedMinutes { get; set; }
    public int TorrentSeedRatioPercent { get; set; }
    public I2pSeedRunReceipt? I2pLastSeedRun { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public I2pDownloadRun[]? I2pDownloadRuns { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public TorrentVerificationRun[]? TorrentVerificationRuns { get; set; }
    public int TorrentUploadLimitKiB { get; set; } = 256;
    public bool TorrentSeedingConfigured { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal string? SeedReviewRevision {get;set;}
    public bool TorrentNeedsUdp { get; init; }
    public TorrentDiscoveryRoute? TorrentDiscovery { get; init; }
    public bool BatchDistinctExit { get; init; }
    public bool CheckedPremiumRequired { get; init; }
    public string? Package { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string[]? MatchedPackageRules { get; init; }
    [System.Text.Json.Serialization.JsonInclude]
    internal ShareAttempt[] SharingAttempts {get;set;}=[];
    [System.Text.Json.Serialization.JsonInclude]
    internal long SharingRevision {get;set;}
    [System.Text.Json.Serialization.JsonInclude]
    internal bool SharingStopped {get;set;}
    public string? ContentCategory { get; set; }
    public string? ContentCategoryBasis { get; set; }
    public string[]? ContentTags { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SearchMedia? SearchDetails { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SearchSource { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SearchRunOrigin? SearchRunOrigin { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public BiglyBtSwarmOrigin? BiglyBtSwarm { get; set; }
    public BiglyBtProfileOrigin? BiglyBtProfile { get; set; }
    public BrowserDownloadOrigin? BrowserOrigin { get; init; }
    public FastTrackImportOrigin? FastTrackImport { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LinkIntakeReceipt? LinkIntake { get; init; }
    public string? OutputFolder { get; set; }
    public string? OutputNamePattern { get; set; }
    public int PackageIndex { get; init; }
    public int Priority { get; set; }
    public int DownloadLimitKiB { get; set; }
    public int? HttpConnections { get; init; }
    public string? DestinationPolicy { get; init; }
    public string? PendingOutputName { get; set; }
    public DateTimeOffset? NotBefore { get; set; }
    public string? Comment { get; set; }
    public string? ExpectedChecksum { get; set; }
    public FileChecksumResult? Checksum { get; set; }
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    internal ContentRecord? ContentProof { get; set; }
    [System.Text.Json.Serialization.JsonInclude]
    internal RecoveryPolicy? RecoveryOverride {get;set;}
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    internal SavedContentPackage? SelectedPackage { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int MediaPositionMs { get; set; }
    [System.Text.Json.Serialization.JsonInclude]
    internal MediaImportProof? MediaReceipt { get; set; }
    public string? MediaSubtitle { get; set; }
    public bool DisableAutomaticMediaSubtitle { get; set; }
    public string? MediaLyrics { get; set; }
    public DownloadSpeedSample[] TransferSamples { get; set; } = [];
    public TimeSpan TransferTime { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public bool OwnedOutput { get; set; }
    public bool? AutoExtractZip { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? UsenetPar2Repair { get; init; }
    public bool? AutoExtractAdditionalFormats { get; init; }
    public bool? AutoExtractSplitZip { get; init; }
    public string? ArchiveFolder { get; init; }
    [System.Text.Json.Serialization.JsonInclude]
    internal string[]? JobArchivePasswords { get; init; }
    public int? HlsMaximumHeight { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? DashOutput { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? DashLanguage { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? DashAudioSelection{get;set;}
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? DashPeriod { get; set; }
    public bool DashAllPeriods { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? DashExpectedRevision { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DashMediaInfo? DashMedia { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DashTransferAttempt? DashLastAttempt { get; set; }
    public DashTransferAttempt[]? DashAttempts { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? HlsAudioLanguage { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public BroadcastRecording? Recording { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RadioTitleMarker[]? RadioTitles { get; set; }
    public DateTimeOffset? BroadcastCaptureStarted { get; set; }
    public DateTimeOffset? BroadcastCaptureEnded { get; set; }
    public string? BroadcastCaptureClock{get;set;}
    public long BroadcastPacketGaps { get; set; }
    public RecordingMediaVerification? BroadcastVerification { get; set; }
    public bool BroadcastPartialSaved { get; set; }
    public string? BroadcastInterruption{get;set;}
    public DateTimeOffset? BroadcastInterruptedAt{get;set;}
    public bool BroadcastManualStop{get;set;}
    public string? BroadcastContinuationId{get;set;}
    public string? HlsAudioName { get; set; }
    public string? HlsSubtitleLanguage { get; set; }
    public string? HlsSubtitleName { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? HlsExpectedRevision { get; set; }
    public HlsMediaInfo? HlsMedia { get; set; }
    public HlsTransferAttempt[]? HlsAttempts { get; set; }
    public ArchiveTaskStatus? Archive { get; set; }
    public ArchiveTaskStatus[]? ArchiveHistory { get; set; }
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    internal string[]? ArchiveInputNames { get; set; }
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    internal ArchiveExtractOptions? ArchiveRunOptions { get; set; }
    public string? NzbData { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public UsenetNzbManifest? NzbManifest { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public NzbMetadataAcquisition? NzbMetadata { get; set; }
    public string? UsenetPhase { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public UsenetDownloadSource[]? UsenetSources { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public UsenetTransferMetrics? UsenetMetrics { get; set; }
    public UsenetTransferAttempt[]? UsenetAttempts { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string[]? GnutellaAlternates { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, GnutellaSearchReceipt>? GnutellaDiscoveries { get; set; }
    public AresDownloadEvidence? AresDownloadEvidence { get; set; }
    public bool? AresAllowDiscovery { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Ed2kVerificationRun[]? Ed2kVerificationRuns { get; set; }
    public GnutellaPeerAttempt[]? GnutellaPeers { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public GnutellaMojitoReceipt[]? GnutellaMojitoLookups { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public FastTrackTransferReceipt? FastTrackTransfer { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public FastTrackPeerAttempt[]? FastTrackAttempts { get; set; }
    public FastTrackPeerWait[]? FastTrackPeerWaits { get; set; }
    public int FastTrackQueueRetries { get; set; }
    public FastTrackLookupReceipt[]? FastTrackLookups { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public FastTrackRunReceipt[]? FastTrackRuns { get; set; }
    public string? ResumeTag { get; set; }
    // Null means a legacy partial. Zero explicitly marks an uncommitted new body.
    public long? HttpCommitted { get; set; }
    public bool HttpCertificateExceptionUsed { get; set; }
    private string status = "Waiting";
    public string Status
    {
        get => status;
        set => status = DownloadState.Normalize(value);
    }
    public string Route { get; set; } = "";
    public long Bytes { get; set; }
    public long? Total { get; set; }
    public string File { get; set; } = "";
    public string Error { get; set; } = "";
    public string? RequiredRoute { get; set; }
    public string? MediaRouteCountry { get; set; }
    public bool PublicMovie { get; set; }
    public string[] TriedRoutes { get; set; } = [];
    public bool AdaptiveRouting { get; set; }
    public string? AdaptiveInitialRoute { get; set; }
    public string[] AdaptiveTriedExits { get; set; } = [];
    public int AdaptiveRateLimitRetries { get; set; }
    public int MediaQueueRetries { get; set; }
    public HosterLimitEvidence? AdaptiveEvidence { get; set; }
    public bool CountryRetryActive { get; set; }
    public int CountryRetriesTaken { get; set; }
    public int CountryRetryCursor { get; set; }
    public double BytesPerSecond { get; set; }
    public string? AccountName { get; set; }
    public int? AccountLimit { get; set; }
    public string[] AvoidRoutes { get; set; } = [];
    public string? ResolvedAccountLink { get; set; }
    public DateTimeOffset? ResolvedAccountAt { get; set; }
    public string? SelectionCode { get; set; }
    public string? AppliedHosterRule { get; set; }
    public bool AutoAccountEligible { get; set; }
    public string? SelectedProvider { get; set; }
    public string? SelectedTariff { get; set; }
    public string? LastRouteId { get; set; }
    public DownloadFailure? Failure { get; set; }
    public DownloadRouteEvent[] RouteHistory { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DownloadTransportRun[]? DownloadTransportRuns { get; set; }
    [System.Text.Json.Serialization.JsonInclude]
    internal PluginJobBinding? Plugin { get; set; }
    public BuiltinPluginEvidence? Builtin { get; init; }
    public ExtensionHookRun[]? ExtensionHookRuns { get; set; }
    [System.Text.Json.Serialization.JsonInclude]
    internal int PluginRetries { get; set; }
}
public sealed record Settings
{
    public string Folder { get; set; } = DesktopPlatform.Downloads;
    public int Parallel { get; set; } = 6;
    public string CrawlJobFolder { get; set; } = "";
    public bool CrawlJobInboxBadge { get; set; }
    public bool WeeklyPauseTransfers { get; set; }
    public int PerHost { get; set; } = 1;
    public bool Direct { get; set; }
    public bool AutomaticIpSwitches { get; set; } = true;
    public string[] DirectServices { get; set; } = [];
    public bool StartAsAdministrator { get; set; }
    public string LauncherVpnProfile { get; set; } = "";
    public LauncherLayerSelection? LauncherLayers { get; set; }
    public bool LauncherDownloadPool { get; set; }
    public bool AppVpnFallback { get; set; }
    public bool UnsafeRouting { get; set; }
    public bool AllowPhysicalUnderlay { get; set; }
    public bool RequireApplicationVpn { get; set; } = true;
    public string LauncherIspAddress { get; set; } = "";
    public bool LauncherRequireHostFilter { get; set; }
    public string RouteLogging { get; set; } = "counts";
    public string ProbeUrl { get; set; } = "https://www.gstatic.com/generate_204";
    public string CorePath { get; set; } = "";
    public string XrayPath { get; set; } = "";
    public string ProtocolToolsPath { get; set; } = "";
    public string RelayProfile { get; set; } = "";
    public int SlowKiB { get; set; } = 32;
    public int DownloadLimitKiB { get; set; }
    public string FileCollision { get; set; } = "rename";
    public int HlsMaximumHeight { get; set; }
    public int HlsSegmentRetries { get; set; }
    public int HlsConnections { get; set; } = 1;
    public int HttpConnections { get; set; } = 1;
    public int HlsLiveMinutes { get; set; }
    public string HlsFfmpegPath { get; set; } = "";
    public string HttpDownloadUserAgent { get; set; } = "";
    public string HttpDownloadHeaders { get; set; } = "";
    public string HttpCertificateExceptionOrigins { get; set; } = "";
    public bool HttpUseServerFileTime { get; set; }
    public string BiglyBtJavaPath { get; set; } = "";
    public bool CrawlJobAutoQueuePaused { get; set; }
    public string TunnelDnsAddress { get; set; } = "1.1.1.1";
    public string TunnelDnsName { get; set; } = "";
    public bool HttpResume { get; set; } = true;
    public bool AutoAccounts { get; set; } = true;
    public bool ClipboardSuggestions { get; set; } = true;
    public int TorrentPeers { get; set; } = 80;
    public int TorrentRequestWindow { get; set; } = 8;
    public int TorrentAutoSeedMinutes { get; set; }
    public int TorrentAutoSeedUploadKiB { get; set; } = 256;
    public int TorrentAutoSeedRatioPercent { get; set; }
    public bool TorrentIncomingPeers { get; set; }
    public string TorrentIncomingRoute { get; set; } = "";
    public bool TorrentDht { get; set; } = true;
    public bool TorrentDhtMaintenance { get; set; } = true;
    public string LocalMainlineSeeds { get; set; } = "";
    public string LocalAzureusNode { get; set; } = "";
    public string LocalWinMxCaches { get; set; } = "";
    public string LocalAresDhtSeeds { get; set; } = "";
    public bool TorrentUdpTrackers { get; set; } = true;
    public bool TorrentPeerExchange { get; set; }
    public bool TorrentUtp { get; set; }
    public bool Ed2kDownloads { get; set; }
    public bool Ed2kUseHostVpn { get; set; }
    public BandwidthPolicy Bandwidth { get; set; } = new();
    public string[] DisabledNetworkActions { get; set; } = [];
    public Ed2kAccess Ed2kAccess {get;set;}=new();
    public string Ed2kServers { get; set; } = "";
    public bool GnutellaEnabled { get; set; }
    public bool GnutellaUseHostVpn { get; set; }
    public string GnutellaPeers { get; set; } = "";
    public GnutellaPushOptions? GnutellaPush { get; set; }
    public GnutellaMojitoOptions? GnutellaMojito { get; set; }
    public GnutellaOobOptions? GnutellaOob { get; set; }
    public WinMxWpnSettings? WinMxWpn { get; set; }
    public AresSettings? Ares { get; set; }
    public FastTrackSettings? FastTrack { get; set; }
    public string Ed2kKadNodes { get; set; } = "";
    public string[] MediaSearchSources { get; set; } = [];
    public bool FtpResume { get; set; }
    public string[] TorrentExtraTrackers { get; set; } = [];
    public int IdleServiceProbeMinutes { get; set; }
    public bool TorrentAllowWarp { get; set; } = true;
    public bool TorrentAllowPsiphon { get; set; } = true;
    public string[] TorrentFavorites { get; set; } = [];
    public string[] NzbFavorites { get; set; } = [];
    public string[] FileSharingFavorites { get; set; } = [];
    public string DefaultNzbClient { get; set; } = "";
    public bool UsenetPar2Repair { get; set; }
    public int UsenetConnections { get; set; } = 1;
    public string RoutingRegion { get; set; } = "other";
    public bool RoutingRegionConfirmed { get; set; }
    public string NativeWindowsDownloadAdapter { get; set; } = "";
    public string PreferredCountry { get; set; } = "";
    public string RouteGoal { get; set; } = "fastest";
    public string RouteRetryMode { get; set; } = "legacy";
    public string[] RouteRetryCountries { get; set; } = ["ch", "us"];
    public int RouteRetryLimit { get; set; } = 2;
    public int ProbeIntervalMinutes { get; set; } = 10;
    public int SpeedProbeIntervalMinutes { get; set; } = 60;
    public int SpeedProbeMiB { get; set; } = 2;
    public string ProtocolFilter { get; set; } = "";
    public string SubscriptionUserAgent { get; set; } = "";
    public bool SubscriptionDeviceId { get; set; }
    public Dictionary<string, int> HostLimits { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> EndpointAddresses { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
public sealed class State
{
    public DomainFilterOptions DomainFilters { get; set; } = new();
    public TunnelCheckPlan TunnelChecks { get; set; } = new();
    public Dictionary<string, TunnelExitCheck> TunnelExitChecks { get; set; } = [];
    public string? BundledTunnelFingerprint { get; set; }
    public int BrowserUpdateMinutes { get; set; }
    public BrowserCapturePolicy BrowserDownloadCapture { get; set; } = new(false, [], [".torrent", ".nzb", ".m3u8"]);
    [System.Text.Json.Serialization.JsonInclude]
    internal BrowserCaptureBookmark[] BrowserCaptureLedger { get; set; } = [];
    [System.Text.Json.Serialization.JsonInclude]
    internal DownloadQueueBatchBookmark[]? QueueBatchLedger { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LinkInspectionReceipt[]? LinkInspections { get; set; }
    public BrowserRoutingRules BrowserRouting { get; set; } = new();
    [System.Text.Json.Serialization.JsonInclude]
    internal List<SharingRule> ContentSharingRules {get;set;}=[];
    [System.Text.Json.Serialization.JsonInclude]
    internal RecoveryPolicy RecoveryDefaults {get;set;}=new();
    [System.Text.Json.Serialization.JsonInclude]
    internal List<RecoveryReceipt> RecoveryReceipts {get;set;}=[];
    public Settings Settings { get; set; } = new();
    public YouTubeOptions YouTube { get; set; } = new();
    public List<Profile> Profiles { get; set; } = [];
    public List<DownloadItem> Jobs { get; set; } = [];
    public List<Ed2kShare> Ed2kShares { get; set; } = [];
    [System.Text.Json.Serialization.JsonInclude]
    internal List<SavedSharePermit> SharePermits {get;set;}=[];
    public List<Ed2kUploadReceipt> Ed2kUploads { get; set; } = [];
    public List<Ed2kPublicationRound> Ed2kPublications { get; set; } = [];
    public List<AzureusDhtReceipt> AzureusDhtHistory { get; set; } = [];
    public List<GnutellaShare> GnutellaShares { get; set; } = [];
    public List<GnutellaUploadReceipt> GnutellaUploads { get; set; } = [];
    public List<GnutellaPublicationReceipt> GnutellaPublications { get; set; } = [];
    public List<OpenNapServerProfile> OpenNapServers { get; set; } = [];
    public List<WinMxWsxImportReceipt> WinMxWsxImports { get; set; } = [];
    public List<OpenNapUploadReceipt> OpenNapUploads { get; set; } = [];
    public List<OpenNapDownloadReceipt> OpenNapDownloads { get; set; } = [];
    public List<WinMxWpnActivity> WinMxWpnHistory { get; set; } = [];
    public List<I2pSeedHistoryEntry> I2pSeedHistory { get; set; } = [];
    public List<TorShareReceipt> TorShareHistory { get; set; } = [];
    public List<LocalSendReceipt> LocalSendHistory {get;set;}=[];
    public List<LocalSendPeerPreset> LocalSendPeers {get;set;}=[];
    public List<QuickShareReceipt> QuickShareHistory {get;set;}=[];
    public List<HuaweiShareReceipt> HuaweiShareHistory {get;set;}=[];
    public List<XiaomiQrReceipt> XiaomiQrHistory {get;set;}=[];
    public List<XiaomiLyraReceipt> XiaomiLyraHistory {get;set;}=[];
    public List<XiaomiClipboardReceipt> XiaomiClipboardHistory {get;set;}=[];
    public List<MtaShareReceipt> MtaShareHistory {get;set;}=[];
    public List<AirDropReceipt> AirDropHistory {get;set;}=[];
    [System.Text.Json.Serialization.JsonInclude]
    internal AirDropAppleIdentity? AirDropAppleIdentity {get;set;}
    [System.Text.Json.Serialization.JsonInclude]
    internal List<AirDropContact> AirDropContacts {get;set;}=[];
    [System.Text.Json.Serialization.JsonInclude]
    internal AirPlayReceiverIdentity? AirPlayReceiverIdentity {get;set;}
    [System.Text.Json.Serialization.JsonInclude]
    internal CdpIdentity? CdpIdentity {get;set;}
    public List<CdpReceipt> CdpHistory {get;set;}=[];
    public List<ObexReceipt> ObexHistory {get;set;}=[];
    [System.Text.Json.Serialization.JsonInclude]
    internal List<ObexFtpProfile> ObexFtpProfiles {get;set;}=[];
    public List<ObexFtpReceipt> ObexFtpHistory {get;set;}=[];
    public List<AppleAfcTransferReceipt> AppleAfcHistory {get;set;}=[];
    [System.Text.Json.Serialization.JsonInclude]
    internal KdeConnectIdentity? KdeConnectIdentity {get;set;}
    public List<KdeConnectPeer> KdeConnectPeers {get;set;}=[];
    public List<KdeConnectReceipt> KdeConnectHistory {get;set;}=[];
    [System.Text.Json.Serialization.JsonInclude]
    internal List<WebDavProfile> WebDavProfiles {get;set;}=[];
    public List<WebDavReceipt> WebDavHistory {get;set;}=[];
    [System.Text.Json.Serialization.JsonInclude]
    internal List<SmbProfile> SmbProfiles {get;set;}=[];
    public List<SmbReceipt> SmbHistory {get;set;}=[];
    [System.Text.Json.Serialization.JsonInclude]
    internal List<SshFileProfile> SshFileProfiles {get;set;}=[];
    public List<SshFileReceipt> SshFileHistory {get;set;}=[];
    public List<FtpShareReceipt> FtpShareHistory {get;set;}=[];
    [System.Text.Json.Serialization.JsonInclude]
    internal List<PrivateFtpProfile> PrivateFtpProfiles {get;set;}=[];
    public List<PrivateFtpReceipt> PrivateFtpHistory {get;set;}=[];
    public List<PrivateShareReceipt> SmbShareHistory {get;set;}=[];
    public List<PrivateShareReceipt> NfsShareHistory {get;set;}=[];
    public List<PrivateShareReceipt> SshShareHistory {get;set;}=[];
    public List<WebRtcMediaReceipt> WebRtcMediaHistory {get;set;}=[];
    [System.Text.Json.Serialization.JsonInclude]
    internal List<NfsProfile> NfsProfiles {get;set;}=[];
    [System.Text.Json.Serialization.JsonInclude]
    internal NfsTlsIdentity? NfsTlsIdentity {get;set;}
    public List<NfsReceipt> NfsHistory {get;set;}=[];
    [System.Text.Json.Serialization.JsonInclude]
    internal SyncthingIdentity? SyncthingIdentity {get;set;}
    public List<SyncthingReceipt> SyncthingHistory {get;set;}=[];
    public List<SyncthingFolderCheckpoint> SyncthingFolders {get;set;}=[];
    public List<WebRtcReceipt> WebRtcHistory {get;set;}=[];
    [System.Text.Json.Serialization.JsonInclude]
    internal List<PrivateMediaProfile> PrivateMediaProfiles {get;set;}=[];
    public List<DlnaSavedLibrary> DlnaSavedLibraries {get;set;}=[];
    public WeeklyQueueWindow[] WeeklyQueueWindows { get; set; } = [];
    public DownloadLinkFilter[] DownloadLinkFilters { get; set; } = [];
    public List<RouteCompletion> RouteCompletions { get; set; } = [];
    public List<HosterLimitRule> AdaptiveHostRules { get; set; } = [];
    public List<HosterLimitEvidence> AdaptiveHostSuggestions { get; set; } = [];
    public List<HosterExitCompletion> AdaptiveHostCompletions { get; set; } = [];
    public List<HosterExitPause> AdaptiveHostPauses { get; set; } = [];
    public List<HosterQuotaObservation> AdaptiveQuotaObservations { get; set; } = [];
    public Dictionary<string, string> RouteLogOverrides { get; set; } = new(StringComparer.Ordinal);
    public List<Service> Services { get; set; } = [];
    public Dictionary<string, NzbIndexerFailure> NzbIndexerWaits { get; set; } = new();
    [System.Text.Json.Serialization.JsonInclude]
    internal List<NzbGetHandoff> NzbGetHandoffs { get; set; } = [];
    [System.Text.Json.Serialization.JsonInclude]
    internal List<SabNzbHandoff> SabNzbHandoffs { get; set; } = [];
    [System.Text.Json.Serialization.JsonInclude]
    internal List<HttpDownloadSession> HttpDownloadSessions { get; set; } = [];
    public List<CrawlInboxReceipt> CrawlInboxReceipts { get; set; } = [];
    public List<GopeedManifest> GopeedManifests { get; set; } = [];
    public PluginCatalogOptions? PluginCatalog { get; set; }
    public Dictionary<string, BundledPluginSource> BundledPluginSources { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> BundledQbitPluginSources { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, GopeedSettingsOverride> GopeedSettings { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, PluginStorageData> PluginStorage { get; set; } = new(StringComparer.Ordinal);
    public List<RetiredPluginVersion> RetiredPluginVersions { get; set; } = [];
    public List<TorrentTrackerSource> TorrentTrackerSources { get; set; } = [];
    public List<TorrentRssRule> TorrentRssRules { get; set; } = [];
    public List<NzbFeedRecord> NzbFeeds { get; set; } = [];
    public Dictionary<string, string[]> TorrentRssHistory { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<SavedTorrentTracker> TorrentTrackerLibrary { get; set; } = [];
    public bool TorrentTrackerDefaultsSeeded { get; set; }
    public bool TorrentTrackerExtraSourcesSeeded { get; set; }
    public bool TorrentWebsiteCandidatesSeeded { get; set; }
    public List<AppRoute> AppRoutes { get; set; } = [];
    public List<ProfileListSource> ProfileLists { get; set; } = [];
    public List<Account> Accounts { get; set; } = [];
    public List<HosterRule> HosterRules { get; set; } = [];
    public HosterCatalogFile? HosterCatalog { get; set; }
    public HosterCatalogFile? PreviousHosterCatalog { get; set; }
    public Dictionary<string, DateTimeOffset> HostRetryAfter { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public TorSettings Tor { get; set; } = new();
    public I2pSettings I2p { get; set; } = new();
    public NewsServer? NewsServer { get; set; }
    public List<NewsFillSettings> NewsFills { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public NewsFillSettings? NewsFill { get; set; }
    public string? SubscriptionSeed { get; set; }
    public LimeWireSettings? LimeWire { get; set; }
    public List<LimeWireFile> LimeWireFiles { get; set; } = [];
    public List<LimeWireUploadReceipt> LimeWireUploadHistory { get; set; } = [];
    public string? WarpAccount { get; set; }
    public bool AmneziaRangesMigrated { get; set; }
    public bool ProbeScheduleMigrated { get; set; }
    public ArchiveExtractOptions? ArchiveOptions { get; set; }
    public List<string> ArchivePasswords { get; set; } = [];
    public bool UseSavedArchivePasswords { get; set; }
    public bool AutoExtractAdditionalArchiveFormats { get; set; }
    public bool AutoExtractSplitZip { get; set; }
    public bool AutoExtractZip { get; set; }
    public NoticePreferences Notices { get; set; } = new(["finished","failed","conflict"]);
    public List<NoticeDelivery> NoticeDeliveries { get; set; } = [];
    [System.Text.Json.Serialization.JsonInclude]
    internal NoticeAccount? MailRelay {get;set;}
    public long TaskEventSequence { get; set; }
    public List<DownloadTaskEvent> TaskEvents { get; set; } = [];
    public List<PackageRule> PackageRules { get; set; } = [];
    public List<LibraryView> LibraryViews { get; set; } = [];
    public List<SearchPreset> SearchPresets { get; set; } = [];
    public List<FtpLogin> FtpLogins { get; set; } = [];
    public string? QueueStopAfter { get; set; }
    public bool QueueHeld { get; set; }
    public List<string> DisabledPublicNzbIndexers { get; set; } = [];
    public Dictionary<string, bool> TorrentSearchPreferences { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
public static class Storage
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static string Root => LocalUsers.Root;
    private static readonly Lazy<string> Pipe = new(() =>
    {
        if (!OperatingSystem.IsWindows())
            return LocalUsers.PipeFor(Root, OfflineTestGuard.IsSealed ? "offline-test" : "unix:" + Environment.UserName);
        using var identity = WindowsIdentity.GetCurrent();
        return LocalUsers.PipeFor(Root, identity.User!.Value);
    });
    public static string Instance => Pipe.Value;

    public static FileStream? TryOwn()
    {
        Directory.CreateDirectory(LocalUsers.Home);
        FileStream ownership;
        try { ownership=new FileStream(Path.Combine(LocalUsers.Home,"engine.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None); }
        catch (IOException) { return null; }
        try
        {
            if(LocalUsers.SelectedId is {} id) _=LocalUsers.Area(LocalUsers.Home,id);
            Directory.CreateDirectory(Root);
            return ownership;
        }
        catch{ownership.Dispose();throw;}
    }

    public static State Read()
    {
        var path = Path.Combine(Root, "state.bin");
        var state = File.Exists(path)
            ? JsonSerializer.Deserialize<State>(LocalUsers.Protect(File.ReadAllBytes(path), false,"state"), Json)
                ?? throw new InvalidDataException(I18n.Diagnostic("Invalid data storage.", "1556a7adab4c"))
            : LocalUsers.EmptyState();
        for (int index = 0; index < state.Profiles.Count; index++)
        {
            var profile = state.Profiles[index];
            var type = profile.Type.StartsWith("hiddify/", StringComparison.Ordinal)
                ? Profiles.RuntimeType(profile.Type["hiddify/".Length..]) : profile.Type;
            var data = profile.Data;
            if (!state.AmneziaRangesMigrated && type == "upstream/awg" && profile.Share is string share)
            {
                try
                {
                    var imported = Profiles.Parse(share, profile.Name + profile.ShareExtension, []).SingleOrDefault();
                    if (imported?.Type == type) data = imported.Data;
                }
                catch (Exception error) when (error is FormatException or JsonException or InvalidOperationException or ArgumentException) { }
            }
            if (type != profile.Type || data != profile.Data)
                state.Profiles[index] = profile with
                {
                    Type = type, Data = data, Health = "Unchecked",
                    Latency = null, JitterMs = null, ExitAddress = null
                };
        }
        if (state.NewsFills.Count == 0 && state.NewsFill is { } legacyFill)
            state.NewsFills.Add(legacyFill with { Id = string.IsNullOrEmpty(legacyFill.Id) ? "legacy-fill" : legacyFill.Id });
        state.NewsFill = null;
        state.AmneziaRangesMigrated = true;
        if (!state.ProbeScheduleMigrated && state.Settings.ProbeIntervalMinutes == 0)
            state.Settings.ProbeIntervalMinutes = 10;
        state.ProbeScheduleMigrated = true;
        Engine.SeedTorrentTrackerSources(state);
        return state;
    }

    public static void Save(State state)
    {
        var path = Path.Combine(Root, "state.bin");
        var temporary = path + ".tmp";
        using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            file.Write(LocalUsers.Protect(JsonSerializer.SerializeToUtf8Bytes(state, Json), true,"state"));
            file.Flush(true);
        }
        File.Move(temporary, path, true);
    }

    internal static TelegramSnapshot ReadTelegramSnapshot(string channel) =>
        ReadTelegramCache<TelegramSnapshot>(channel) ?? new(null, []);

    internal static TelegramProxySnapshot? ReadTelegramProxySnapshot(string key) =>
        ReadTelegramCache<TelegramProxySnapshot>("proxy-" + key);

    private static T? ReadTelegramCache<T>(string key) where T : class
    {
        var path = Path.Combine(Root, "telegram-cache", key + ".bin");
        return File.Exists(path)
            ? JsonSerializer.Deserialize<T>(LocalUsers.Protect(File.ReadAllBytes(path), false,"telegram/"+key), Json)
                ?? throw new InvalidDataException(I18n.Diagnostic("Invalid Telegram buffer.", "bdf04f8dab5a"))
            : null;
    }

    internal static void WriteTelegramSnapshot(string channel, TelegramSnapshot snapshot) => WriteTelegramCache(channel, snapshot);

    internal static void WriteTelegramProxySnapshot(string key, TelegramProxySnapshot snapshot) =>
        WriteTelegramCache("proxy-" + key, snapshot);

    private static void WriteTelegramCache<T>(string key, T snapshot)
    {
        var directory = Path.Combine(Root, "telegram-cache");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, key + ".bin");
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                file.Write(LocalUsers.Protect(JsonSerializer.SerializeToUtf8Bytes(snapshot, Json), true,"telegram/"+key));
                file.Flush(true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal static T? ReadProtected<T>(string path) where T : class => File.Exists(path)
        ? JsonSerializer.Deserialize<T>(ProtectedRecord<T>(File.ReadAllBytes(path), false), Json)
            ?? throw new InvalidDataException(I18n.Diagnostic("Invalid delivery dates.", "e4adccd93e2c"))
        : null;

    internal static void WriteProtected<T>(string path, T value,long? maximumBytes=null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var bytes=ProtectedRecord<T>(JsonSerializer.SerializeToUtf8Bytes(value, Json), true);
                if(maximumBytes is long limit && bytes.LongLength>limit)
                    throw new IOException(I18n.Diagnostic("The stored data would exceed the configured storage limit.", "d168db023ed1"));
                file.Write(bytes);
                file.Flush(true);
            }
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { public int Length; public IntPtr Pointer; }
    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref Blob input, IntPtr description, IntPtr entropy,
        IntPtr reserved, IntPtr prompt, int flags, out Blob output);
    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref Blob input, IntPtr description, IntPtr entropy,
        IntPtr reserved, IntPtr prompt, int flags, out Blob output);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr address);

    private static byte[] ProtectedRecord<T>(byte[] data,bool encrypt)=>typeof(T)==typeof(LocalUserIndex) || typeof(T)==typeof(PausedDesktop)
        ? PlatformProtect(data,encrypt)
        : LocalUsers.Protect(data,encrypt,"record/"+typeof(T).Name);

    internal static byte[] Protect(byte[] data,bool encrypt)=>LocalUsers.Protect(data,encrypt,"link");

    private static readonly Lazy<byte[]> OfflineKey = new(() => RandomNumberGenerator.GetBytes(32));

    internal static byte[] PlatformProtect(byte[] data, bool encrypt)
    {
        if (OperatingSystem.IsLinux())
        {
            // No production profile fallback. The sealed offline suite lives for one process only.
            if (!OfflineTestGuard.IsSealed)
                throw new PlatformNotSupportedException(I18n.Diagnostic("Protected profiles are not yet available on Linux.", "844ccb879fec"));
            return UserKeySlot.Transform(OfflineKey.Value,"linux-fixture","offline-storage",data,encrypt);
        }
        var pinned = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            var input = new Blob { Length = data.Length, Pointer = pinned.AddrOfPinnedObject() };
            var ok = encrypt
                ? CryptProtectData(ref input, 0, 0, 0, 0, 1, out var output)
                : CryptUnprotectData(ref input, 0, 0, 0, 0, 1, out output);
            if (!ok) throw new System.ComponentModel.Win32Exception();
            try
            {
                var result = new byte[output.Length];
                Marshal.Copy(output.Pointer, result, 0, result.Length);
                return result;
            }
            finally { LocalFree(output.Pointer); }
        }
        finally { pinned.Free(); }
    }
}

// Normalize historical state values on input. The active UI language never
// participates in scheduling, status comparisons or serialization.
internal static class DownloadState
{
    private static readonly Lazy<Dictionary<string,string>> LegacyStates = new(() =>
        new Dictionary<string,string>(StringComparer.Ordinal)
        {
            [UiText.LegacyLabel("9dd9e4204ba3")] = "Downloading",
            [UiText.LegacyLabel("25d52d7e8665")] = "Finished",
            [UiText.LegacyLabel("cff72948cf4c")] = "Waiting",
            [UiText.LegacyLabel("538eb08f1367")] = "Skipped",
            [UiText.LegacyLabel("a55bfc47cdfe")] = "Conflict",
            [UiText.LegacyLabel("f6cc01cb7edb")] = "Error",
            [UiText.LegacyLabel("02a733f1648a")] = "Paused",
        });

    internal static string Normalize(string value) =>
        string.IsNullOrEmpty(value) ? value : LegacyStates.Value.GetValueOrDefault(value, value);
}
