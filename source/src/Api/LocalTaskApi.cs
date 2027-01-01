using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using MultiTunnelDL.Core;

internal static class LocalTaskApi
{
    private const int MaxRequestBytes = 65536;
    private sealed class RequestBodyException(int status, string code, string message) : Exception(message)
    {
        internal int Status { get; } = status;
        internal string Code { get; } = code;
    }
    private sealed class RequestBodyCancelled(OperationCanceledException error)
        : OperationCanceledException(error.Message, error, error.CancellationToken);
    private static readonly JsonSerializerOptions Json = new(Storage.Json)
    {
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };
    private sealed record TaskAction(string? Action, string[]? Ids);
    private sealed record QueueAction(bool? Start, string? Action, string? StopAfter);
    private sealed record LimitChange(int? DownloadLimitKiB);
    private sealed record ConflictChoice(string? Action);
    private sealed record Ed2kSharingRequest(int UploadKiB, string? Mode, int? ForwardedPort, string? ObserverRoute);
    private sealed record UploadReservationRequest(string? Id);
    private sealed record OpenNapRequest(string? Endpoint, string? Nick, string? Password, string? User, string[]? Users, string? Room);
    private sealed record OpenNapMessageRequest(string? Endpoint, string? Nick, string? Password, string? Room, string? Message);
    private sealed record OpenNapDownloadRequest(OpenNapHit? Hit, string? Destination, string? Endpoint, string? Nick,
        string? Password = null, bool RequireFullHash = false, string? ExpectedSha256 = null, string? ExpectedRevision = null);
    private sealed record OpenNapSearchRequest(string? Endpoint, string? Nick, string? Query, string? Password);
    private sealed record WsxPreviewRequest(string? Path, bool IncludeNumericAddresses = false);
    private sealed record OpenNapServerRequest(string? Id);
    private sealed record WpnStopRequest(string? Id);
    private sealed record WpnConfigure(bool? Enabled, string? Primary, string? Nickname);
    private sealed record WpnQuery(string? Query, bool Grouped = false);
    private sealed record RoomChatRequest(string? Room, string? Link, string? SessionId, string? Text, string? DeliveryId = null);
    private sealed record I2pSeedStart(string? Torrent, string? Source, int Minutes = 60, int UploadKiB = 256);
    private sealed record I2pSeedUpdate(int? Minutes, int? UploadKiB, int? RatioPercent);
    private sealed record HlsRequest(string? Link, string? Route, int? MaximumHeight, string? AudioLanguage = null,
        string? ExpectedRevision = null, string? AudioName = null);
    private sealed record DashRequest(string? Link, string? Route, int? MaximumHeight, string? Output, string? Language, int? Period,
        bool AllPeriods = false, string? ExpectedRevision = null);
    private sealed record LimeWireResumeRequest(string? Revision);
    private sealed record LimeWireRecoveryRequest(string? OriginalPath, string? FileId, string? ExpectedRevision = null);
    private sealed record LinkPreviewRequest(string? Link);
    private sealed record FastTrackQueueRequest(string? Link, string? Sha256);
    private sealed record FtpDirectoryRequest(string? Url, string? Route = null);
    private sealed record RedirectPreviewRequest(string? Link, string? Route, bool TraceStops = false, bool SameOriginOnly = false, bool RedactTarget = false);
    private sealed record LegacyFilePreviewRequest(string? Path);
    private sealed record UsenetLocalFileRequest(string? Path, string? Sha256 = null, bool Paused = false);
    private sealed record ExtensionPreviewRequest(string? Archive, string? Link, string? Route);
    private sealed record SearchRetryRequest(string[]? Sources = null);
    private sealed record CrawlImportRequest(string? Path, string? Route, string? Revision = null, int[]? Groups = null,
        string? ExpectedPlanRevision = null);
    private sealed record ArchiveWorkRequest(string? Action, string? ExpectedRevision = null);
    private sealed record SabNzbLinkRequest(string? ExternalId, string? Revision = null);
    private sealed record NzbBatchSyncRequest(string[]? TrackingIds);
    private sealed record BtSearchPreviewRequest(string? Path, string? Sha256);
    private sealed record QbitPackageRequest(string? Path, string? Sha256, string? Service);
    private sealed record BiglyBtChatRequest(string? Link, string? Network, string? Channel, int? Port, string? Revision);
    private sealed record AzureusDhtRequest(string? Network, string? Route, string? Node, string? InfoHash);
    private sealed record BiglyBtProfilePreviewRequest(string? Path, int Offset = 0, int Limit = 50, string? ExpectedProfileRevision = null);
    private sealed record FastTrackExportRequest(string? Text);
    private sealed record FastTrackImportPath(string? Path);
    private sealed record BiglyBtTemplatePath(string? Path);
    private sealed record HosterCatalogPath(string? Path);
    private sealed record FastTrackUpdate(bool? Enabled, string? Supernode, string? Nickname);
    private sealed record FastTrackQuery(string? Query, string? Category);
    private sealed record FastTrackLookup(string? Reference);
    private sealed record AresConfigure(bool? Enabled, string? Supernode, string? Nickname);
    private sealed record AresQuery(string? Query);
    private sealed record AresSourceLookup(string? Link, string? Query);
    private sealed record GnutellaUpdate(bool? Enabled, string[]? Peers, bool? UseHostVpn);
    private sealed record GnutellaPushUpdate(bool? Enabled, int? Port, string? ObserverRoute, bool? UseSocksBind);
    private sealed record GnutellaOobUpdate(bool? Enabled, int? Port, string? ObserverRoute);
    private sealed record GnutellaShareRequest(int Port, string ObserverRoute, int UploadKiB, bool Publish);
    private sealed record GnutellaSharePaths(string[] Paths);
    private sealed record GnutellaShareId(string Id);
    private sealed record MojitoUpdate(bool? Enabled, string[]? Nodes, bool? LookupForDownloads);
    private sealed record MojitoLookupRequest(string? Kind, string? Key, string? FileName);

    public static async Task Listen(int port, string credentialFile, string? webhookFile, CancellationToken stop)
    {
        OfflineTestGuard.RequireLive();
        LocalUsers.CheckApiFile(credentialFile);
        if(webhookFile!=null)LocalUsers.CheckApiFile(webhookFile);
        using var credential = File.OpenRead(credentialFile);
        if (credential.Length is < 32 or > 512) throw new FormatException(I18n.Diagnostic("The API token file must contain between 32 and 512 bytes.", "759dba7f5a2d"));
        using var reader = new StreamReader(credential, Encoding.UTF8);
        var token = (await reader.ReadToEndAsync(stop)).Trim();
        if (token.Length < 32 || token.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_' or '.' or '~')))
            throw new FormatException(I18n.Diagnostic("The API token must contain at least 32 URL-safe characters.", "8847d89d496b"));
        var bearer = SHA256.HashData(Encoding.UTF8.GetBytes("Bearer " + token));
        var address = $"http://127.0.0.1:{port}/";
        using var ownership = Storage.TryOwn() ?? throw new IOException(I18n.Diagnostic("Close MultiTunnelDL before you start the local queue API.", "40f35a3a7842"));
        var hooks = await TaskWebhooks.Read(webhookFile, port, stop);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server =>
        {
            server.Listen(IPAddress.Loopback, port, options => options.Protocols = HttpProtocols.Http1);
            server.AddServerHeader = false;
            server.Limits.MaxRequestBodySize = MaxRequestBytes;
            server.Limits.MaxConcurrentConnections = 32;
            server.Limits.MaxRequestHeadersTotalSize = 8192;
            server.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
            server.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(15);
        });
        await using var app = builder.Build();
        Engine? ready = null;
        app.Run(context =>
        {
            if (Volatile.Read(ref ready) is { } engine) return Serve(context, engine, bearer, stop);
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return Task.CompletedTask;
        });
        try
        {
            await app.StartAsync(stop);
            stop.ThrowIfCancellationRequested();
            await using var engine = new Engine(false);
            using var stopCommands = CancellationTokenSource.CreateLinkedTokenSource(stop);
            var commandListener = Task.Run(() => Commands.Listen(engine, stopCommands.Token));
            var webhookWorker = TaskWebhooks.Deliver(hooks, engine, stopCommands.Token);
            try
            {
                Volatile.Write(ref ready, engine);
                Console.WriteLine(JsonSerializer.Serialize(new Reply(true, new { address }), Storage.Json));
                await app.WaitForShutdownAsync(stop);
            }
            finally
            {
                Volatile.Write(ref ready, null);
                await stopCommands.CancelAsync();
                await Task.WhenAll(commandListener, webhookWorker);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    internal static async Task Serve(HttpContext context, Engine engine, byte[] bearer, CancellationToken stop,
        TimeSpan? operationLimit = null)
    {
        using var connection = CancellationTokenSource.CreateLinkedTokenSource(stop, context.RequestAborted);
        using var expiry = CancellationTokenSource.CreateLinkedTokenSource(connection.Token);
        expiry.CancelAfter(operationLimit ?? TimeSpan.FromSeconds(15));
        var request = context.Request;
        var response = context.Response;
        if (context.Connection.RemoteIpAddress is { } local && IPAddress.IsLoopback(local) &&
            request.Host.Host == "127.0.0.1" && request.Method == "GET" && request.Path == "/")
        {
            try { await LocalTaskWeb.Show(context, expiry.Token); }
            catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { }
            return;
        }
        int status;
        object? payload;
        try
        {
            if (context.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address) ||
                request.Host.Host != "127.0.0.1")
                (status, payload) = (403, new { error = "Only local calls are allowed." });
            else if (!CryptographicOperations.FixedTimeEquals(bearer, SHA256.HashData(
                Encoding.UTF8.GetBytes(request.Headers.Authorization.ToString()))))
            {
                response.Headers.WWWAuthenticate = "Bearer";
                (status, payload) = (401, new { error = "A valid API token is required." });
            }
            else
            {
                if (request.Method == "POST" && request.Path.StartsWithSegments("/api/v1/winmx/wpn"))
                    expiry.CancelAfter(request.Path == "/api/v1/winmx/wpn/download" ? TimeSpan.FromHours(2) :
                        request.Path == "/api/v1/winmx/wpn/verify" ? TimeSpan.FromMinutes(3) : TimeSpan.FromSeconds(45));
                if (request.Method == "POST" && request.Path is
                    { Value: "/api/v1/ares/check" or "/api/v1/ares/search" or "/api/v1/ares/resolve" or "/api/v1/fasttrack/check" or
                        "/api/v1/fasttrack/search" or "/api/v1/fasttrack/locate" or
                        "/api/v1/biglybt/profile/preview" or "/api/v1/biglybt/profile/files" or "/api/v1/biglybt/profile/queue" or "/api/v1/biglybt/profile/review" or
                        "/api/v1/azureus-dht/check" or "/api/v1/azureus-dht/lookup" or "/api/v1/azureus-dht/suggest" })
                    expiry.CancelAfter(TimeSpan.FromSeconds(45));
                if (request.Method == "POST" && request.Path.Value is "/api/v1/gnutella/shares/verify" or "/api/v1/ares/verify")
                    expiry.CancelAfter(TimeSpan.FromMinutes(10));
                if (request.Method == "POST" && request.Path == "/api/v1/fasttrack/verify")
                    expiry.CancelAfter(TimeSpan.FromMinutes(3));
                if (request.Method == "POST" && request.Path.Value is "/api/v1/content-index" or "/api/v1/content-slots"
                    or "/api/v1/content-package" or "/api/v1/content-metadata" or "/api/v1/content-grants/run")
                    expiry.CancelAfter(TimeSpan.FromMinutes(30));
                if (request.Method == "POST" && request.Path == "/api/v1/opennap/download")
                    expiry.CancelAfter(TimeSpan.FromHours(2));
                if (request.Method == "POST" && request.Path == "/api/v1/usenet/articles")
                    expiry.CancelAfter(TimeSpan.FromSeconds(40));
                if (request.Method == "POST" && request.Path == "/api/v1/ftp/directory")
                    expiry.CancelAfter(TimeSpan.FromSeconds(35));
                if (request.Method == "POST" && request.Path == "/api/v1/nzb-handoffs/submit")
                    expiry.CancelAfter(TimeSpan.FromMinutes(2));
                if (request.Method == "POST" && request.Path == "/api/v1/nzb-handoffs/sync-batch")
                    expiry.CancelAfter(TimeSpan.FromSeconds(50));
                if (request.Method == "POST" && request.Path.StartsWithSegments("/api/v1/profile-lists"))
                    expiry.CancelAfter(TimeSpan.FromSeconds(60));
                if (request.Method == "POST" && request.Path == "/api/v1/archive/extract")
                    expiry.CancelAfter(TimeSpan.FromMinutes(5));
                if (request.Method == "POST" && request.Path == "/api/v1/limewire/upload")
                    expiry.CancelAfter(TimeSpan.FromMinutes(35));
                if (request.Method == "POST" && request.Path == "/api/v1/limewire/upload/preview")
                    expiry.CancelAfter(TimeSpan.FromMinutes(5));
                if (request.Method == "POST" && request.Path == "/api/v1/limewire/recover")
                    expiry.CancelAfter(TimeSpan.FromMinutes(5));
                if (request.Method == "POST" && request.Path == "/api/v1/i2p/torrent/check")
                    expiry.CancelAfter(TimeSpan.FromMinutes(4));
                (status, payload) = await Dispatch(request, engine, expiry.Token);
            }
        }
        catch (TorrentTrackerRevisionException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "torrent_tracker_revision_changed", error.CurrentRevision }); }
        catch (DownloadQueueOperationConflictException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "queue_operation_conflict", error.OperationId }); }
        catch (DownloadQueueRevisionException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "download_queue_revision_changed", error.CurrentRevision }); }
        catch (Exception error) when (error is IDownloadQueueSelectionProblem)
        {
            var issue = (IDownloadQueueSelectionProblem)error;
            (status, payload) = (error is DownloadQueueRouteException ? 409 : 400,
                new { error = error.Message, errorCode = issue.Code, issue.Input, issue.Detail });
        }
        catch (Exception error) when (error is FormatException or JsonException or ArgumentException)
        { (status, payload) = (400, new { error = error is JsonException ? "Invalid JSON order." : error.Message }); }
        catch (OperationCanceledException) when (connection.IsCancellationRequested) { return; }
        catch (OperationCanceledException error)
        {
            (status, payload) = (408, new { error = "Time limit for the request.", errorCode = "request_timeout",
                phase = error is RequestBodyCancelled ? "request-body" : "operation" });
        }
        catch (RequestBodyException error)
        { (status, payload) = (error.Status, new { error = error.Message, errorCode = error.Code, phase = "request-body" }); }
        catch (Microsoft.AspNetCore.Http.BadHttpRequestException error) when (error.StatusCode == 413)
        { (status, payload) = (413, new { error = "The JSON request is greater than 65536 bytes.", errorCode = "request_body_too_large", phase = "request-body" }); }
        catch (LibraryViewRevisionException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "library_view_revision_changed", error.Scope, error.CurrentRevision }); }
        catch (MediaLookupChangedException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "media_lookup_changed" }); }
        catch (I2pSeedHistoryChangedException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "i2p_seed_history_changed", error.CurrentRevision }); }
        catch (LegacyRoomDeliveryConflictException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "legacy_room_delivery_conflict", error.DeliveryId }); }
        catch (HosterCatalogReviewChangedException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "hoster_catalog_review_changed", error.CurrentRevision }); }
        catch (FastTrackImportChangedException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "fasttrack_import_changed", error.CurrentSha256 }); }
        catch (OpenNapDownloadChangedException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "opennap_download_changed", error.CurrentRevision }); }
        catch (OpenNapChecksumException error)
        { (status, payload) = (422, new { error = error.Message, errorCode = "opennap_checksum_mismatch", error.Algorithm, error.Expected, error.Actual }); }
        catch (ProfileListReviewChangedException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "profile_list_review_changed", error.CurrentRevision, error.CurrentSha256 }); }
        catch (ProfileListChangedException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "profile_list_changed", error.CurrentSha256 }); }
        catch (TorSharePreviewChangedException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "tor_share_preview_changed" }); }
        catch (ArchivePreviewChangedException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "archive_preview_changed", error.CurrentRevision }); }
        catch (ArchiveRetryRevisionException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "archive_retry_revision_changed", error.CurrentRevision, error.ArchiveName }); }
        catch (AzureusDhtHistoryChangedException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "azureus_dht_history_changed", error.CurrentRevision }); }
        catch (BiglyBtTemplateChangedException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "biglybt_template_changed", error.CurrentRevision }); }
        catch (BiglyBtProfileEntryChangedException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "biglybt_profile_entry_changed", error.Index, error.CurrentRevision }); }
        catch (BiglyBtProfileSelectionChangedException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "biglybt_profile_selection_changed", error.CurrentRevision }); }
        catch (BiglyBtProfileRevisionException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "biglybt_profile_revision_changed", error.CurrentRevision }); }
        catch (BiglyBtSwarmSourceException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "biglybt_swarm_not_in_receipt" }); }
        catch (BiglyBtSwarmRevisionException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "biglybt_swarm_revision_changed" }); }
        catch (BiglyBtChatRevisionException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "biglybt_chat_revision_changed" }); }
        catch (BiglyBtChatTransferException error)
        {
            if (connection.IsCancellationRequested) return;
            (status, payload) = (error.Code == "biglybt_chat_timeout" || expiry.IsCancellationRequested ? 504 : 502,
                new { error = error.Message, errorCode = error.Code, error.Phase, error.RequestState, error.RequestSentAt });
        }
        catch (BrowserCaptureClosedException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "browser_capture_closed", error.CaptureId }); }
        catch (Ed2kUploadHistoryChangedException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "ed2k_upload_history_changed", error.CurrentRevision }); }
        catch (OpenNapUploadHistoryChangedException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "opennap_upload_history_changed", error.CurrentRevision }); }
        catch (LimeWireUploadChangedException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "limewire_upload_revision_changed" }); }
        catch (LimeWireResumeChangedException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "limewire_resume_changed" }); }
        catch (LimeWireRecoveryChangedException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "limewire_recovery_changed" }); }
        catch (LinkInspectionReferenceExpiredException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "link_inspection_reference_expired" }); }
        catch (LinkInspectionRouteChangedException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "link_inspection_route_changed" }); }
        catch (NzbHandoffConflictException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "nzb_handoff_conflict" }); }
        catch (NzbRevisionChangedException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "nzb_revision_changed" }); }
        catch (IndexerNzbReviewException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = error.Code }); }
        catch (NzbMetadataTimeoutException error)
        { (status, payload) = (504, new { error = error.Message, errorCode = NzbMetadataTimeoutException.Code, error.Phase }); }
        catch (SearchPresetRevisionException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "search_preset_revision_changed", error.CurrentRevision }); }
        catch (FtpChannelException error)
        { (status, payload) = (502, new { error = error.Message, errorCode = error.Issue.Code, ftp = error.Issue }); }
        catch (AresSourceSelectionChangedException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "ares_source_selection_changed", error.CurrentRevision }); }
        catch (WinMxWsxImportChangedException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "wsx_import_revision_changed", error.CurrentRevision }); }
        catch (WinMxWsxExportChangedException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = "wsx_export_changed", error.CurrentSha256 }); }
        catch (WinMxWpnTransferException error)
        { (status, payload) = (409, new { error = error.Message, errorCode = error.Code, error.Verification }); }
        catch (IOException)
        { (status, payload) = (409, new { error = "The operation is locked for the current order or connection state." }); }
        catch (Exception)
        { (status, payload) = (500, new { error = "The operation could not be completed." }); }
        try
        {
            response.StatusCode = status;
            response.Headers["Cache-Control"] = "no-store";
            response.Headers["X-Content-Type-Options"] = "nosniff";
            response.ContentType = "application/json; charset=utf-8";
            var data = JsonSerializer.SerializeToUtf8Bytes(payload, Storage.Json);
            response.ContentLength = data.Length;
            using var reply = CancellationTokenSource.CreateLinkedTokenSource(connection.Token);
            reply.CancelAfter(TimeSpan.FromSeconds(5));
            await response.Body.WriteAsync(data, reply.Token);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { }
    }

    private static async Task<(int Status, object Body)> SubmitExternalNzb(Engine engine, ExternalNzbRequest request, CancellationToken token)
    {
        var result = await engine.SubmitExternalNzb(request, token);
        return (result.State switch { "unconfirmed" => 202, "rejected" => 422, _ => result.Replay ? 200 : 201 }, result);
    }

    private static Task<UsenetQueueReceipt> QueueLocalNzb(Engine engine, UsenetLocalFileRequest request, CancellationToken token) =>
        engine.AddLocalNzb(request.Path ?? throw new FormatException(I18n.Diagnostic("Select a local NZB file.", "44b519b442eb")), token, request.Sha256, request.Paused);

    private static Task<UsenetArticleCheck> SampleLocalNzb(Engine engine, UsenetLocalFileRequest request, CancellationToken token) =>
        engine.CheckLocalNzbArticles(request.Path ?? throw new FormatException(I18n.Diagnostic("Select a local NZB file.", "44b519b442eb")), token, request.Sha256);

    private static Task<FtpDirectoryListing> InspectFtpDirectory(Engine engine, FtpDirectoryRequest request, CancellationToken token) =>
        engine.InspectFtpDirectory(request.Url ?? throw new FormatException(I18n.Diagnostic("Specify the folder address.", "b46c0d9aa453")),
            request.Route ?? throw new FormatException(I18n.Diagnostic("Select an FTP route.", "3f5e8a357894")), token);

    private static async Task<(int Status, object Body)> LinkSabNzb(Engine engine, string trackingId, SabNzbLinkRequest request, CancellationToken token)
    {
        var result = await engine.LinkSabNzbJob(trackingId,
            request.ExternalId ?? throw new FormatException(I18n.Diagnostic("Indicate a SABnzbd order number.", "f09bec8865fb")), token, request.Revision);
        return (result.Conflict ? 409 : 200, result);
    }

    private static async Task<object> StartI2pSeed(Engine engine, I2pSeedStart request, CancellationToken token) => new
    {
        id = await engine.SeedLocalI2pTorrent(
            request.Torrent ?? throw new FormatException(I18n.Diagnostic("Specify a local .torrent file.", "5e88250f3350")),
            request.Source ?? throw new FormatException(I18n.Diagnostic("Specify the local path of the source data.", "6d7d19e600e8")), request.Minutes, request.UploadKiB, token)
    };

    private static TorrentSeedingView UpdateI2pSeed(Engine engine, string id, I2pSeedUpdate request)
    {
        var previous = engine.I2pTorrentSeeding(id);
        return engine.ConfigureI2pTorrentSeeding(id, request.Minutes ?? previous.Minutes,
            request.UploadKiB ?? previous.UploadKiB, request.RatioPercent);
    }

    private static Task<object> QueueCrawl(Engine engine, CrawlImportRequest request, CancellationToken token) =>
        engine.QueueCrawlImport(request.Path ?? throw new FormatException(I18n.Diagnostic("Select a .crawljob file.", "4d1410a5e3c6")), request.Route,
            CrawlSelection(request), token);

    private static Task<CrawlImportPreview> PreviewCrawl(Engine engine, CrawlImportRequest request, CancellationToken token) =>
        engine.PreviewCrawlImport(request.Path ?? throw new FormatException(I18n.Diagnostic("Select a .crawljob file.", "4d1410a5e3c6")), CrawlSelection(request), token);

    private static CrawlImportSelection? CrawlSelection(CrawlImportRequest request) =>
        request.Revision is null && request.Groups is null && request.Route is null && request.ExpectedPlanRevision is null ? null :
            new(request.Revision, request.Groups, request.ExpectedPlanRevision, request.Route);

    private static Task<LinkPreview> PreviewRedirect(Engine engine, RedirectPreviewRequest request, CancellationToken token)
    {
        var link = request.Link ?? throw new FormatException(I18n.Diagnostic("Provide a link to be checked.", "ed7df2cb0f2e"));
        var route = request.Route ?? throw new FormatException(I18n.Diagnostic("Specify a route for link checking.", "61e8ddadaeb3"));
        return request.TraceStops || request.SameOriginOnly || request.RedactTarget ?
            engine.InspectLinkReport(link, route, token, request.SameOriginOnly, request.RedactTarget) :
            engine.InspectLink(link, route, token);
    }

    private static async Task<object> HandleHls(HttpRequest request, Engine engine, bool queue, CancellationToken token)
    {
        var options = await Read<HlsRequest>(request, token);
        string link = options.Link ?? throw new FormatException(I18n.Diagnostic("Specify an HLS link.", "5b36853aa25f"));
        if (!queue && options.ExpectedRevision is not null) throw new FormatException(I18n.Diagnostic("expectedRevision is only valid for single row.", "d4b460fe8f03"));
        return queue ? await engine.QueueHls(link, options.Route, options.MaximumHeight, token, options.AudioLanguage, options.ExpectedRevision, options.AudioName) :
            await engine.PreviewHls(link, options.Route ?? throw new FormatException(I18n.Diagnostic("Specify a route for the playlist preview.", "00d7c9eb3e95")),
                options.MaximumHeight, token, options.AudioLanguage, options.AudioName);
    }

    private static async Task<object> HandleDash(HttpRequest request, Engine engine, bool queue, CancellationToken token)
    {
        var options = await Read<DashRequest>(request, token);
        string link = options.Link ?? throw new FormatException(I18n.Diagnostic("Specify a DASH link.", "05061e88183c"));
        if (!queue && options.ExpectedRevision is not null) throw new FormatException(I18n.Diagnostic("expectedRevision is only valid for single row.", "d4b460fe8f03"));
        return queue ? await engine.QueueDash(link, options.Route, options.Output, options.MaximumHeight, token, options.Language,
            options.Period, options.AllPeriods, options.ExpectedRevision) :
            await engine.PreviewDash(link, options.Route ?? throw new FormatException(I18n.Diagnostic("Specify a route for the manifest preview.", "fba35e9e9817")),
                options.MaximumHeight, token, options.Output, options.Language, options.Period, options.AllPeriods);
    }

    private static async Task<ExtensionTransferPreview> PreviewExtension(Engine engine, HttpRequest request, CancellationToken token)
    {
        var input = await Read<ExtensionPreviewRequest>(request, token);
        return await engine.PreviewExtensionTransfer(input.Archive ?? throw new FormatException(I18n.Diagnostic("Select an extension archive.", "58316fac8a57")),
            input.Link ?? throw new FormatException(I18n.Diagnostic("Provide a link for the extension.", "33ffa51dabe7")), input.Route, token);
    }

    private static async Task<(int Status, object Payload)> Dispatch(HttpRequest request, Engine engine, CancellationToken token)
    {
        var path = request.Path.Value ?? "";
        return (request.Method, path) switch
        {
            ("GET", "/api/v1/tasks") => (200, engine.ListTasks(request.Query.TryGetValue("status", out var status) ? status.ToString() : "all")),
            ("GET", "/api/v1/content-categories") => (200, engine.KnownContentCategories()),
            ("GET", "/api/v1/library") => (200, engine.LibraryDownloads()),
            ("GET", "/api/v1/hoster/catalog") => (200, engine.HosterCatalog()),
            ("POST", "/api/v1/hoster/catalog/preview") => (200, await engine.ReviewHosterCatalog(
                (await Read<HosterCatalogPath>(request, token)).Path ?? throw new FormatException(I18n.Diagnostic("Select a local hoster catalog file.", "5a7167df99ca")), token)),
            ("POST", "/api/v1/hoster/catalog/import") => (201, await engine.ImportReviewedHosterCatalog(await Read<HosterCatalogUpdate>(request, token), token)),
            ("POST", "/api/v1/import/crawljob/queue") => (201, await QueueCrawl(engine, await Read<CrawlImportRequest>(request, token), token)),
            ("GET", "/api/v1/usenet/sessions") => (200, engine.UsenetSessionUsage()),
            ("POST", "/api/v1/usenet/preview") => (200, await Engine.PreviewLocalNzb(
                (await Read<LegacyFilePreviewRequest>(request, token)).Path ?? throw new FormatException(I18n.Diagnostic("Select a local NZB file.", "44b519b442eb")), token)),
            ("POST", "/api/v1/usenet/file") => (201, await QueueLocalNzb(engine, await Read<UsenetLocalFileRequest>(request, token), token)),
            ("POST", "/api/v1/usenet/articles") => (200, await SampleLocalNzb(engine, await Read<UsenetLocalFileRequest>(request, token), token)),
            ("POST", "/api/v1/import/link/inspect/routes") => (200, engine.LinkInspectionRoutes(
                (await Read<LinkPreviewRequest>(request, token)).Link ?? throw new FormatException(I18n.Diagnostic("Specify a check link.", "7cf0d6cab0f3")))),
            ("GET", "/api/v1/import/link/history") => (200, engine.LinkInspectionHistory()),
            ("GET", _) when path.StartsWith("/api/v1/import/link/history/", StringComparison.Ordinal) =>
                ResourceAction(() => engine.LinkInspectionById(path["/api/v1/import/link/history/".Length..]), "link_inspection_not_found"),
            ("POST", "/api/v1/import/link/queue") => (202, await engine.QueueInspectedLink(await Read<LinkInspectionHandoff>(request, token), token)),
            ("POST", "/api/v1/import/link/inspect") => (200, await PreviewRedirect(engine, await Read<RedirectPreviewRequest>(request, token), token)),
            ("GET", "/api/v1/browser/capture") => (200, engine.StoredBrowserDownloadCapture()),
            ("GET", "/api/v1/browser/capture/history") => (200, engine.BrowserCaptureReceipts()),
            ("GET", _) when path.StartsWith("/api/v1/browser/capture/history/", StringComparison.Ordinal) =>
                ResourceAction(() => engine.BrowserCaptureReceiptById(path["/api/v1/browser/capture/history/".Length..]), "browser_capture_not_found"),
            ("DELETE", _) when path.StartsWith("/api/v1/browser/capture/history/", StringComparison.Ordinal) =>
                ResourceAction(() => engine.DismissBrowserCapture(path["/api/v1/browser/capture/history/".Length..]), "browser_capture_not_found"),
            ("PUT", "/api/v1/browser/capture") => (200, engine.SaveBrowserDownloadCapture(await Read<BrowserCaptureUpdate>(request, token))),
            ("POST", "/api/v1/browser/capture/preview") => (200, engine.PreviewBrowserCapture(
                (await Read<LinkPreviewRequest>(request, token)).Link ?? throw new FormatException(I18n.Diagnostic("Provide a download link.", "0500c60ebf9d")))),
            ("POST", "/api/v1/import/crawljob/preview") =>
                (200, await PreviewCrawl(engine, await Read<CrawlImportRequest>(request, token), token)),
            ("POST", "/api/v1/media/hls/preview") => (200, await HandleHls(request, engine, queue: false, token)),
            ("POST", "/api/v1/media/hls/queue") => (201, await HandleHls(request, engine, queue: true, token)),
            ("POST", "/api/v1/media/dash/preview") => (200, await HandleDash(request, engine, queue: false, token)),
            ("POST", "/api/v1/media/dash/queue") => (201, await HandleDash(request, engine, queue: true, token)),
            ("POST", "/api/v1/qbittorrent/plugins/preview") => (200, await PreviewQbitPackage(await Read<QbitPackageRequest>(request, token), token)),
            ("POST", "/api/v1/qbittorrent/plugins/install") => (200, await InstallQbitPackage(engine, await Read<QbitPackageRequest>(request, token), token)),
            ("GET", "/api/v1/limewire/status") => (200, engine.LimeWireStatus()),
            ("GET", "/api/v1/limewire/transfer") => (200, new { upload = engine.LimeWireTransfer() }),
            ("GET", "/api/v1/limewire/upload/history") => (200, engine.LimeWireUploadHistory(request.Query["jobId"].FirstOrDefault())),
            ("GET", _) when path.StartsWith("/api/v1/limewire/upload/history/", StringComparison.Ordinal) =>
                ResourceAction(() => engine.LimeWireUploadReceiptById(path["/api/v1/limewire/upload/history/".Length..]), "limewire_upload_receipt_not_found"),
            ("POST", "/api/v1/limewire/upload/preview") => (200, await engine.PreviewLimeWireUpload(
                await Read<LimeWireUploadReviewInput>(request, token), token)),
            ("POST", "/api/v1/limewire/upload") => (201, await engine.UploadReviewedLimeWire(
                await Read<LimeWireUploadReviewInput>(request, token), token)),
            ("GET", "/api/v1/limewire/pending") => (200, engine.LimeWirePendingUploads()),
            ("POST", "/api/v1/limewire/resume") => (200, await engine.ResumeLimeWireUpload(
                (await Read<LimeWireResumeRequest>(request, token)).Revision ?? throw new FormatException(I18n.Diagnostic("Indicate the version of the intermediate status.", "722063463805")), token)),
            ("POST", "/api/v1/limewire/recover/preview") => (200, PreviewLimeWireRecovery(engine, await Read<LimeWireRecoveryRequest>(request, token))),
            ("POST", "/api/v1/limewire/recover") =>
                (200, await RecoverLimeWire(engine, await Read<LimeWireRecoveryRequest>(request, token), token)),
            ("GET", "/api/v1/tor/share") => (200, engine.TorShare()),
            ("GET", _) when path.StartsWith("/api/v1/tor/share/history/", StringComparison.Ordinal) =>
                ResourceAction(() => engine.TorShareReceiptById(path["/api/v1/tor/share/history/".Length..]), "tor_share_receipt_not_found"),
            ("GET", "/api/v1/tor/share/history") => (200, engine.TorShareHistory(
                request.Query.TryGetValue("jobId", out var torJob) ? torJob.ToString() : null)),
            ("POST", "/api/v1/tor/share/preview") => (200, engine.PreviewTorShare(await Read<TorShareInput>(request, token))),
            ("POST", "/api/v1/tor/share") => (202, engine.StartTorShare(await Read<TorShareInput>(request, token))),
            ("DELETE", "/api/v1/tor/share") => (200, await engine.StopTorShare(token)),
            ("GET", "/api/v1/integrations") => (200, engine.Integrations()),
            ("GET", "/api/v1/app-references") => (200, AppReferenceCatalog.Find(request.Query["q"].ToString())),
            ("GET", "/api/v1/app-options") => (200, LocalAppAudit.FindOption(request.Query["q"].ToString())),
            ("GET", "/api/v1/local-users") => (200,LocalUsers.Status()),
            ("GET", "/api/v1/local-security") => (200,LocalUsers.SecurityPolicy()),
            ("GET", "/api/v1/file-reviews") => (200,engine.FileReviewSummary()),
            ("GET", "/api/v1/nzb-feeds") => (200,engine.NzbFeedStatuses()),
            ("GET", "/api/v1/nzb-feeds/templates") => (200,NzbFeedRules.Templates()),
            ("GET", "/api/v1/app-presets") => (200, AppSettingPreset.Find(request.Query["q"].ToString())),
            ("GET", "/api/v1/content-grants") => (200,engine.ContentGrants()),
            ("POST", "/api/v1/content-grants/run") => (200,await engine.RunContentGrant((await Read<ContentGrantRequest>(request,token)).Id,token)),
            ("POST", "/api/v1/content-grants/revoke") => (200,new {removed=engine.RevokeContentGrant((await Read<ContentGrantRequest>(request,token)).Id)}),
            ("POST", "/api/v1/content-index") => (200, await engine.IndexCompletedContent(token)),
            ("POST", "/api/v1/posting-simulation") => (200,await engine.SimulatePosting(await Read<PostingSimulationRequest>(request,token),token)),
            ("POST", "/api/v1/sharing-stop") => (200,engine.ChangeSharingStop(await Read<SharingStopRequest>(request,token))),
            ("POST", "/api/v1/torrent-https") => (200,engine.TorrentHttps(await Read<TorrentHttpsRequest>(request,token))),
            ("POST", "/api/v1/task-routes") => (200,engine.TaskRoutes(await Read<TaskRouteRequest>(request,token))),
            ("POST", "/api/v1/local-ranges") => (200,engine.LocalRanges(await Read<LocalRangeRequest>(request,token))),
            ("POST", "/api/v1/sharing-status") => (200,engine.SharingStatus((await Read<ContentRequest>(request,token)).Id)),
            ("GET", "/api/v1/sharing-rules") => (200,engine.SharingRules()),
            ("POST", "/api/v1/sharing-rules") => (200,engine.ChangeSharingRule(await Read<SharingEdit>(request,token))),
            ("GET", "/api/v1/recovery-options") => (200,engine.RecoveryOptions()),
            ("POST", "/api/v1/recovery-options/review") => (200,engine.RecoveryOptions((await Read<ContentRequest>(request,token)).Id)),
            ("POST", "/api/v1/recovery-options") => (200,engine.ChangeRecoveryOptions(await Read<RecoveryUpdate>(request,token))),
            ("POST", "/api/v1/content-export") => (200,await engine.ExportContent(await Read<ContentExportRequest>(request,token),token)),
            ("POST", "/api/v1/content-package") => (200, await engine.ContentPackage(await Read<ContentPackageRequest>(request, token), token)),
            ("POST", "/api/v1/content-slots") => (200, await engine.InspectContent(await Read<ContentRequest>(request, token), token)),
            ("POST", "/api/v1/content-metadata") => (200, await engine.ReviewContentMetadata(await Read<ContentMetadataRequest>(request, token), token)),
            ("GET", "/api/v1/builtin-plugins") => (200, Engine.BuiltinPlugins()),
            ("GET", "/api/v1/builtin-plugins/routes") => (200, engine.BuiltinRoutes()),
            ("POST", "/api/v1/builtin-plugins/preview") => (200, await engine.PreviewBuiltin(await Read<BuiltinPreviewInput>(request, token), token)),
            ("POST", "/api/v1/builtin-plugins/queue") => (201, await engine.QueueBuiltin(await Read<BuiltinQueueInput>(request, token), token)),
            ("GET", "/api/v1/extensions") => (200, engine.ExtensionInventory()),
            ("GET", _) when path.StartsWith("/api/v1/extensions/", StringComparison.Ordinal) && path.EndsWith("/package-proof", StringComparison.Ordinal) =>
                await VerifyExtensionPackage(engine, path["/api/v1/extensions/".Length..^"/package-proof".Length], token),
            ("GET", "/api/v1/package-rules") => (200, engine.PackageRules()),
            ("PUT", "/api/v1/package-rules") => (200, engine.ReplacePackageRules((await Read<JsonElement>(request, token)).GetRawText())),
            ("POST", "/api/v1/package-rules/preview") => (200, await engine.PreviewPackageRuleForLink(await Read<PackageRulePreviewInput>(request, token), token)),
            ("POST", "/api/v1/ftp/directory/routes") => (200, engine.FtpDirectoryRoutes(
                (await Read<FtpDirectoryRequest>(request, token)).Url ?? throw new FormatException(I18n.Diagnostic("Specify the folder address.", "b46c0d9aa453")))),
            ("POST", "/api/v1/ftp/directory") => (200, await InspectFtpDirectory(engine, await Read<FtpDirectoryRequest>(request, token), token)),
            ("POST", "/api/v1/archive/extract") => (200, await engine.ExtractLocalArchive(await Read<ArchiveExtractInput>(request, token), token)),
            ("POST", "/api/v1/archive/preview") => (200, await engine.PreviewLocalArchive(await Read<ArchivePreviewInput>(request, token), token)),
            ("GET", "/api/v1/archive/automation") => (200, engine.ArchiveAutomation()),
            ("PATCH", "/api/v1/archive/automation") => (200, engine.UpdateArchiveAutomation(await Read<ArchiveAutomationUpdate>(request, token))),
            ("GET", "/api/v1/extensions/history") => (200, engine.ExtensionHistory()),
            ("POST", "/api/v1/extensions/preview") => (200, await PreviewExtension(engine, request, token)),
            ("POST", "/api/v1/extensions/queue") => (201, await engine.QueueExtensionTransfer(await Read<ExtensionQueueInput>(request, token), token)),
            ("GET", "/api/v1/connections/sources") => (200, engine.ConnectionSources(includeReference: false)),
            ("GET", "/api/v1/connections/routes") => (200, engine.ConnectionRoutes()),
            ("GET", "/api/v1/connections/jobs") => (200, engine.ConnectionTaskSourceRows()),
            ("GET", "/api/v1/gnutella/settings") => (200, engine.GetGnutellaSettings()),
            ("GET", "/api/v1/gnutella/status") => (200, engine.GetGnutellaStatus()),
            ("PATCH", "/api/v1/gnutella/settings") => (200, ConfigureGnutella(engine, await Read<GnutellaUpdate>(request, token))),
            ("POST", "/api/v1/gnutella/check") => (200, await engine.CheckGnutella(token)),
            ("GET", "/api/v1/gnutella/push/routes") => (200, engine.GnutellaPushObserverRoutes()),
            ("PATCH", "/api/v1/gnutella/push") => (200, ConfigureGnutellaPush(engine, await Read<GnutellaPushUpdate>(request, token))),
            ("GET", "/api/v1/gnutella/oob") => (200, engine.GetGnutellaSettings().Oob ?? new(false)),
            ("PATCH", "/api/v1/gnutella/oob") => (200, ConfigureGnutellaOob(engine, await Read<GnutellaOobUpdate>(request, token))),
            ("GET", "/api/v1/gnutella/shares/publications") => (200, engine.GnutellaPublications(new())),
            ("POST", "/api/v1/gnutella/shares/publications/query") =>
                (200, engine.GnutellaPublications(await Read<GnutellaPublicationQuery>(request, token))),
            ("GET", _) when path.StartsWith("/api/v1/gnutella/shares/publications/", StringComparison.Ordinal) =>
                ResourceAction(() => engine.GnutellaPublication(path["/api/v1/gnutella/shares/publications/".Length..]), "receipt_not_found"),
            ("GET", "/api/v1/gnutella/shares/uploads") => (200, engine.GnutellaUploads(
                checked((int)QueryLong(request, "offset", 0)), checked((int)QueryLong(request, "limit", 50)))),
            ("GET", _) when path.StartsWith("/api/v1/gnutella/shares/uploads/", StringComparison.Ordinal) =>
                ResourceAction(() => engine.GnutellaUpload(path["/api/v1/gnutella/shares/uploads/".Length..]), "receipt_not_found"),
            ("GET", "/api/v1/gnutella/shares") => (200, new { files = engine.GnutellaShares(), status = engine.GetGnutellaSharingStatus() }),
            ("POST", "/api/v1/gnutella/shares/add") => (200, await engine.AddGnutellaShares(
                (await Read<GnutellaSharePaths>(request, token)).Paths ?? throw new FormatException(I18n.Diagnostic("Specify the list of paths.", "5caf2335ae9b")), token)),
            ("POST", "/api/v1/gnutella/shares/verify") => (200, await engine.CheckGnutellaShare(
                (await Read<GnutellaShareId>(request, token)).Id, token)),
            ("POST", "/api/v1/gnutella/shares/remove") => (200, new { removed = engine.RemoveGnutellaShare((await Read<GnutellaShareId>(request, token)).Id) }),
            ("POST", "/api/v1/gnutella/shares/link") => (200, new { link = engine.GnutellaShareLink((await Read<GnutellaShareId>(request, token)).Id) }),
            ("POST", "/api/v1/gnutella/shares/start") => (200, StartGnutellaSharing(engine, await Read<GnutellaShareRequest>(request, token))),
            ("POST", "/api/v1/gnutella/shares/stop") => (200, await StopGnutellaSharing(engine)),
            ("PATCH", "/api/v1/gnutella/mojito") => (200, ConfigureMojito(engine, await Read<MojitoUpdate>(request, token))),
            ("POST", "/api/v1/gnutella/mojito/check") => (200, await engine.CheckGnutellaMojito(token)),
            ("POST", "/api/v1/gnutella/mojito/lookup") => (200, await LookupMojito(engine, await Read<MojitoLookupRequest>(request, token), token)),
            ("POST", "/api/v1/library/query") => (200, engine.LibraryDownloads(await Read<LibraryQuery>(request, token))),
            ("GET", "/api/v1/profile-lists") => (200, engine.ProfileLists()),
            ("GET", _) when path.StartsWith("/api/v1/profile-lists/", StringComparison.Ordinal) && path.EndsWith("/run", StringComparison.Ordinal) =>
                ResourceAction(() => engine.ProfileListRunReceipt(path["/api/v1/profile-lists/".Length..^"/run".Length],
                    request.Query["runId"].FirstOrDefault() ?? throw new FormatException(I18n.Diagnostic("Enter the list retrieval identifier.", "9c7dae3f7783"))), "profile_list_run_not_found"),
            ("GET", _) when path.StartsWith("/api/v1/profile-lists/", StringComparison.Ordinal) =>
                ResourceAction(() => engine.ProfileListDetails(path["/api/v1/profile-lists/".Length..]), "profile_list_not_found"),
            ("POST", "/api/v1/profile-lists/preview") => (200, await engine.PreviewProfileList(await Read<ProfileListPreviewInput>(request, token), token)),
            ("POST", "/api/v1/profile-lists/select") => (201, await engine.ImportProfileListSelection(await Read<ProfileListSelection>(request, token), token)),
            ("POST", "/api/v1/profile-lists") => (201, await AddProfileList(engine, await Read<ProfileListInput>(request, token), token)),
            ("POST", _) when path.StartsWith("/api/v1/profile-lists/", StringComparison.Ordinal) &&
                path.EndsWith("/refresh", StringComparison.Ordinal) =>
                (200, await engine.UpdateProfileList(path["/api/v1/profile-lists/".Length..^"/refresh".Length], token,
                    request.Query.TryGetValue("expectedSha256", out var digest) ? digest.ToString() : null,
                    request.Query.TryGetValue("expectedRevision", out var importRevision) ? importRevision.ToString() : null)),
            ("POST", _) when path.StartsWith("/api/v1/profile-lists/", StringComparison.Ordinal) &&
                path.EndsWith("/check", StringComparison.Ordinal) =>
                (200, await engine.CheckProfileListTorrents(path["/api/v1/profile-lists/".Length..^"/check".Length], token)),
            ("POST", "/api/v1/search/media-lookup/start") => (202, engine.StartMediaLookup(await Read<MediaLookupStart>(request, token))),
            ("POST", "/api/v1/search/media-lookup/preview") =>
                PreviewMediaLookup(engine, await Read<MediaLookupInput>(request, token)),
            ("POST", "/api/v1/library/classify") => ClassifyLibrary(engine, await Read<LibraryClassificationUpdate>(request, token)),
            ("GET", "/api/v1/library/views") => (200, engine.LibraryViews()),
            ("POST", "/api/v1/library/views") => SaveLibraryView(engine, await Read<LibraryViewUpdate>(request, token)),
            ("POST", _) when path.StartsWith("/api/v1/library/views/", StringComparison.Ordinal) &&
                path.EndsWith("/query", StringComparison.Ordinal) =>
                RunLibraryView(engine, path["/api/v1/library/views/".Length..^"/query".Length], await Read<LibraryViewPage>(request, token)),
            ("DELETE", _) when path.StartsWith("/api/v1/library/views/", StringComparison.Ordinal) =>
                ResourceAction(() => engine.RemoveLibraryView(path["/api/v1/library/views/".Length..],
                    request.Query.TryGetValue("expectedRevision", out var expected) ? expected.ToString() : null), "view_not_found"),
            ("GET", "/api/v1/events") => (200, engine.TaskEvents(QueryLong(request, "after", 0), checked((int)QueryLong(request, "limit", 100)))),
            ("GET", "/api/v1/queue") => (200, engine.QueueControl()),
            ("GET", "/api/v1/nzb-handoffs") => (200, engine.ExternalNzbJobs()),
            ("GET", _) when path.StartsWith("/api/v1/nzb-handoffs/jobs/", StringComparison.Ordinal) =>
                ResourceAction(() => engine.ExternalNzbJobById(path["/api/v1/nzb-handoffs/jobs/".Length..]), "nzb_job_not_found"),
            ("GET", _) when path.StartsWith("/api/v1/nzb-handoffs/requests/", StringComparison.Ordinal) =>
                Lookup(() => engine.ExternalNzbReceipt(path["/api/v1/nzb-handoffs/requests/".Length..])),
            ("POST", "/api/v1/nzb-handoffs/submit") => await SubmitExternalNzb(engine, await Read<ExternalNzbRequest>(request, token), token),
            ("POST", "/api/v1/nzb-handoffs/sync-batch") => (200, await engine.RefreshExternalNzbJobs(
                (await Read<NzbBatchSyncRequest>(request, token)).TrackingIds ?? [], token)),
            ("GET", _) when path.StartsWith("/api/v1/media/resume/",StringComparison.Ordinal) =>
                (200,engine.MediaResume(path["/api/v1/media/resume/".Length..])),
            ("PUT", _) when path.StartsWith("/api/v1/media/resume/",StringComparison.Ordinal) =>
                (200,engine.MediaResume(path["/api/v1/media/resume/".Length..],(await Read<MediaResumeChange>(request,token)).PositionMs)),
            ("GET", "/api/v1/media/queue") => (200,engine.MediaQueue()),
            ("POST", "/api/v1/media/frame") => (200,engine.MediaAt(await Read<MediaPosition>(request,token))),
            ("POST", _) when path.StartsWith("/api/v1/media/match/",StringComparison.Ordinal) =>
                (200,engine.FindMediaTracks(path["/api/v1/media/match/".Length..],await Read<MediaCriteria>(request,token))),
            ("POST", _) when path.StartsWith("/api/v1/media/export/",StringComparison.Ordinal) =>
                (200,await engine.ExportMedia(path["/api/v1/media/export/".Length..],await Read<MediaExportRequest>(request,token),token)),
            ("POST", "/api/v1/media/bridge") => (200,engine.MediaBridge(await Read<MediaBridgeQuery>(request,token))),
            ("POST", _) when path.StartsWith("/api/v1/media/service/",StringComparison.Ordinal) =>
                (200,await engine.MediaServiceCheck(Uri.UnescapeDataString(path["/api/v1/media/service/".Length..]),token)),
            ("POST", _) when path.StartsWith("/api/v1/media/import/",StringComparison.Ordinal) =>
                (200,await engine.ConfirmMediaImport(path["/api/v1/media/import/".Length..],await Read<MediaImportRequest>(request,token),token)),
            ("GET", "/api/v1/ui-map") => (200,DesktopGuide.Map()),
            ("GET", "/api/v1/ai-privacy") => (200,AiPreferences.Load()),
            ("POST", "/api/v1/text-collection") => (200,ReadingCollection.Find(await Read<CollectionRequest>(request,token),token)),
            ("POST", "/api/v1/transcript-find") => (200,MediaTranscript.Lookup(await Read<TranscriptQuery>(request,token),token)),
            ("GET", "/api/v1/ocr-languages") => (200,await OcrSearch.Languages(token)),
            ("POST", "/api/v1/ocr-find") => (200,await OcrSearch.Find(await Read<OcrFindRequest>(request,token),token)),
            ("POST", "/api/v1/ai-compare") => (200,await LocalCompute.Compare(await Read<ComputeRequest>(request,token),token)),
            ("POST", "/api/v1/text-analysis") => (200,LocalReading.Analyze(await Read<TextAnalysisRequest>(request,token),token)),
            ("GET", "/api/v1/ai-features") => (200,LocalAssistance.Features()),
            ("POST", "/api/v1/assist") => (200,Engine.Suggest((await Read<AssistanceRequest>(request,token)).Query)),
            ("GET", "/api/v1/shortcuts") => (200,KeyboardGuide.List()),
            ("GET", _) when path.StartsWith("/api/v1/shortcuts/",StringComparison.Ordinal) =>
                (200,KeyboardGuide.List(path["/api/v1/shortcuts/".Length..])),
            ("GET", "/api/v1/actions") => (200,engine.ActionList()),
            ("GET", _) when path.StartsWith("/api/v1/actions/",StringComparison.Ordinal) =>
                (200,engine.ActionList(Uri.UnescapeDataString(path["/api/v1/actions/".Length..]))),
            ("GET", "/api/v1/notices") => (200,engine.Notices()),
            ("PUT", "/api/v1/notices") => (200,engine.ConfigureNotices(await Read<NoticePreferences>(request,token))),
            ("GET", "/api/v1/notices/mail") => (200,engine.NoticeMail()),
            ("POST", "/api/v1/notices/mail") => (200,await engine.SendNotice(await Read<NoticeMailAction>(request,token),token)),
            ("GET", "/api/v1/community") => (200,engine.Community()),
            ("POST", "/api/v1/community/home") => (200,engine.SelectCommunityHome((await Read<CommunityHomeChange>(request,token)).Room)),
            ("GET", "/api/v1/bandwidth") => (200,engine.Bandwidth()),
            ("GET", "/api/v1/bandwidth/targets") => (200,engine.BandwidthTargets()),
            ("POST", "/api/v1/bandwidth") => (200,engine.ChangeBandwidth(await Read<BandwidthChange>(request,token))),
            ("GET", "/api/v1/network-permissions") => (200,engine.NetworkActionSettings()),
            ("POST", "/api/v1/network-permissions") => (200,engine.ChangeNetworkActions(await Read<NetworkPermissionUpdate>(request,token))),
            ("GET", "/api/v1/network-actions") => (200, engine.SlotCapabilities()),
            ("GET", "/api/v1/peer-ingress") => (200, engine.PeerIngressStatus()),
            ("GET", "/api/v1/ed2k/roles") => (200, engine.Ed2kRoles()),
            ("GET", "/api/v1/ed2k/shares/publications") => (200, Ed2kPublicationHistory(engine, request)),
            ("GET", _) when path.StartsWith("/api/v1/ed2k/shares/publications/", StringComparison.Ordinal) =>
                ResourceAction(() => engine.Ed2kPublication(path["/api/v1/ed2k/shares/publications/".Length..]), "receipt_not_found"),
            ("POST", "/api/v1/ed2k/shares/verify") => (200, await engine.VerifyEd2kShare(
                (await Read<LegacyFilePreviewRequest>(request, token)).Path ?? throw new FormatException(I18n.Diagnostic("Enter a stored eD2k share.", "8098dbd50d25")), token)),
            ("GET", "/api/v1/ed2k/shares/uploads") => (200, Ed2kUploadHistory(engine, request)),
            ("GET", _) when path.StartsWith("/api/v1/ed2k/shares/uploads/", StringComparison.Ordinal) =>
                ResourceAction(() => engine.Ed2kUpload(path["/api/v1/ed2k/shares/uploads/".Length..]), "receipt_not_found"),
            ("POST", "/api/v1/ed2k/shares/uploads/cancel") => (200, new { cancelled = engine.CancelWaitingEd2kUpload(
                (await Read<UploadReservationRequest>(request, token)).Id ?? throw new FormatException(I18n.Diagnostic("Provide the waiting identifier.", "dd2f9d6b5d0c"))) }),
            ("GET", "/api/v1/ed2k/shares") => (200, new { files = engine.Ed2kShares(), status = engine.Ed2kShareStatus() }),
            ("POST", "/api/v1/ed2k/shares/start") => (200, StartEd2kSharing(engine, await Read<Ed2kSharingRequest>(request, token))),
            ("POST", "/api/v1/ed2k/shares/stop") => (200, await StopEd2kSharing(engine)),
            ("POST", "/api/v1/opennap/browse") => (200, await InspectOpenNap("browse", engine, await Read<OpenNapRequest>(request, token), token)),
            ("POST", "/api/v1/opennap/search") => (200, await SearchOpenNap(engine, await Read<OpenNapSearchRequest>(request, token), token)),
            ("GET", "/api/v1/opennap/downloads") => (200, engine.OpenNapDownloads(new())),
            ("POST", "/api/v1/opennap/downloads/query") =>
                (200, engine.OpenNapDownloads(await Read<OpenNapDownloadQuery>(request, token))),
            ("GET", _) when path.StartsWith("/api/v1/opennap/downloads/", StringComparison.Ordinal) =>
                ResourceAction(() => engine.OpenNapDownloadReport(path["/api/v1/opennap/downloads/".Length..]), "receipt_not_found"),
            ("POST", "/api/v1/opennap/download/preview") => (200, engine.PreviewOpenNapDownload(await Read<OpenNapDownloadInput>(request, token))),
            ("POST", "/api/v1/opennap/download") => (201, await DownloadOpenNap(engine, await Read<OpenNapDownloadRequest>(request, token), token)),
            ("GET", "/api/v1/opennap/servers") => (200, engine.OpenNapServers()),
            ("POST", "/api/v1/opennap/wsx/preview") => (200, await PreviewWsx(engine, await Read<WsxPreviewRequest>(request, token), token)),
            ("POST", "/api/v1/opennap/wsx/export/preview") =>
                (200, engine.PreviewWinMxWsxExport(await Read<WinMxWsxExportInput>(request, token))),
            ("POST", "/api/v1/opennap/wsx/export") =>
                (201, await engine.ExportWinMxWsx(await Read<WinMxWsxExportInput>(request, token), token)),
            ("GET", "/api/v1/opennap/wsx/history") => (200, engine.WinMxWsxImports()),
            ("POST", "/api/v1/opennap/wsx/import") => (200, await engine.ImportWinMxWsx(await Read<WinMxWsxImportRequest>(request, token), token)),
            ("POST", "/api/v1/opennap/servers/remove") => (200, new { removed = engine.RemoveOpenNapServer(
                (await Read<OpenNapServerRequest>(request, token)).Id ?? throw new FormatException(I18n.Diagnostic("Provide the server ID.", "e32e791b5501"))) }),
            ("POST", "/api/v1/opennap/servers/meta") => (200, await engine.ResolveOpenNapMetaServer(
                (await Read<OpenNapServerRequest>(request, token)).Id ?? throw new FormatException(I18n.Diagnostic("Provide the META server ID.", "5b49fdbaf623")), token)),
            ("GET", "/api/v1/winmx/wpn/status") => (200, engine.GetWinMxWpnStatus()),
            ("GET", _) when path.StartsWith("/api/v1/winmx/wpn/operations/", StringComparison.Ordinal) =>
                ResourceAction(() => engine.WinMxWpnOperation(path["/api/v1/winmx/wpn/operations/".Length..]), "wpn_operation_not_found"),
            ("POST", "/api/v1/winmx/wpn/stop") => (200, engine.StopWinMxWpnOperation((await Read<WpnStopRequest>(request, token)).Id ??
                throw new FormatException(I18n.Diagnostic("Enter the ID of the WPN operation.", "a3d04c17464a")))),
            ("GET", "/api/v1/winmx/wpn/settings") => (200, engine.GetWinMxWpnSettings()),
            ("PATCH", "/api/v1/winmx/wpn/settings") => (200, ConfigureWpn(engine, await Read<WpnConfigure>(request, token))),
            ("POST", "/api/v1/winmx/wpn/check") => (200, await engine.CheckWinMxWpn(token)),
            ("POST", "/api/v1/winmx/wpn/search") => (200, await SearchWpn(engine, await Read<WpnQuery>(request, token), token)),
            ("POST", "/api/v1/winmx/wpn/rooms") => (200, await engine.WinMxWpnRooms(token)),
            ("POST", "/api/v1/winmx/wpn/verify") =>
                (200, await Engine.VerifyWinMxWpnFile(await Read<WinMxWpnVerifyInput>(request, token), token)),
            ("POST", "/api/v1/winmx/wpn/download/preview") =>
                (200, engine.PreviewWinMxWpnDownload(await Read<WinMxWpnDownloadInput>(request, token))),
            ("POST", "/api/v1/winmx/wpn/download") =>
                (200, await engine.DownloadWinMxWpn(await Read<WinMxWpnDownloadInput>(request, token), token)),
            ("GET", "/api/v1/winmx/chat") => (200, engine.WinMxChatStatus(QueryLong(request, "after", 0), (int)QueryLong(request, "limit", 128))),
            ("POST", "/api/v1/winmx/chat/join") => (202, engine.JoinWinMxChat(
                (await Read<RoomChatRequest>(request, token)).Room ?? throw new FormatException(I18n.Diagnostic("Specify a WPN space.", "c11042fa3e8d")))),
            ("POST", "/api/v1/winmx/chat/send") => (202, QueueRoomMessage(engine.QueueWinMxChat, await Read<RoomChatRequest>(request, token))),
            ("GET", _) when path.StartsWith("/api/v1/winmx/chat/deliveries/", StringComparison.Ordinal) =>
                ResourceAction(() => engine.WinMxChatDelivery(request.Query["sessionId"].FirstOrDefault() ??
                    throw new FormatException(I18n.Diagnostic("Specify the chat connection.", "0f506b20e219")), path["/api/v1/winmx/chat/deliveries/".Length..]), "chat_delivery_not_found"),
            ("POST", "/api/v1/winmx/chat/leave") => (200, await engine.LeaveWinMxChat(
                (await Read<RoomChatRequest>(request, token)).SessionId ?? throw new FormatException(I18n.Diagnostic("Specify the WPN chat connection.", "afeb463aa0f0")))),
            ("POST", "/api/v1/ares/links/inspect") => (200, AresLink.Preview(
                (await Read<LinkPreviewRequest>(request, token)).Link ?? throw new FormatException(I18n.Diagnostic("Specify a Ares link.", "4398287a6069")))),
            ("POST", "/api/v1/biglybt/chat/preview") => (200, InspectBiglyBtChat(await Read<BiglyBtChatRequest>(request, token))),
            ("POST", "/api/v1/biglybt/chat/open") => (202, await OpenBiglyBtChat(await Read<BiglyBtChatRequest>(request, token), token)),
            ("GET", "/api/v1/i2p/torrent/settings") => (200, engine.GetI2pSettings()),
            ("PATCH", "/api/v1/i2p/torrent/settings") => (200, engine.UpdateI2pTorrentSettings(await Read<I2pTorrentSettingsUpdate>(request, token))),
            ("GET", "/api/v1/i2p/torrent/status") => (200, engine.GetI2pTorrentStatus()),
            ("POST", "/api/v1/i2p/torrent/check") => (200, await engine.CheckI2pTorrentRouter(token)),
            ("POST", "/api/v1/i2p/torrent/queue") => (200, await engine.QueueI2pTorrent(
                (await Read<LegacyFilePreviewRequest>(request, token)).Path ?? throw new FormatException(I18n.Diagnostic("Specify a local .torrent file.", "5e88250f3350")), token)),
            ("POST", "/api/v1/i2p/torrent/queue-magnet") => (200, await engine.QueueI2pMagnet(
                (await Read<LinkPreviewRequest>(request, token)).Link ?? throw new FormatException(I18n.Diagnostic("Specify an I2P magnet link.", "e8b2564df846")), token)),
            ("GET", "/api/v1/i2p/torrent/seeds") => (200, engine.I2pTorrentSeeds()),
            ("GET", _) when path.StartsWith("/api/v1/i2p/torrent/seed-history/", StringComparison.Ordinal) =>
                ResourceAction(() => engine.I2pSeedReceipt(path["/api/v1/i2p/torrent/seed-history/".Length..]), "i2p_seed_run_not_found"),
            ("GET", "/api/v1/i2p/torrent/seed-history") => (200, engine.QueryI2pSeedHistory(new(
                request.Query["taskId"].FirstOrDefault(), checked((int)QueryLong(request, "offset", 0)),
                checked((int)QueryLong(request, "limit", 50)), request.Query["origin"].FirstOrDefault(),
                request.Query["outcome"].FirstOrDefault(), request.Query["expectedRevision"].FirstOrDefault()))),
            ("POST", "/api/v1/i2p/torrent/seeds") => (202, await StartI2pSeed(engine, await Read<I2pSeedStart>(request, token), token)),
            ("GET", _) when path.StartsWith("/api/v1/i2p/torrent/seeds/", StringComparison.Ordinal) =>
                Lookup(() => engine.I2pTorrentSeeding(path["/api/v1/i2p/torrent/seeds/".Length..])),
            ("PATCH", _) when path.StartsWith("/api/v1/i2p/torrent/seeds/", StringComparison.Ordinal) =>
                (200, UpdateI2pSeed(engine, path["/api/v1/i2p/torrent/seeds/".Length..], await Read<I2pSeedUpdate>(request, token))),
            ("DELETE", _) when path.StartsWith("/api/v1/i2p/torrent/seeds/", StringComparison.Ordinal) =>
                (200, new { stopped = engine.StopLocalI2pTorrentSeed(path["/api/v1/i2p/torrent/seeds/".Length..]) }),
            ("GET", "/api/v1/azureus-dht/routes") => (200, engine.AzureusDhtRoutes()),
            ("GET", "/api/v1/azureus-dht/history") => (200, AzureusDhtHistoryPage(engine, request)),
            ("GET", _) when path.StartsWith("/api/v1/azureus-dht/history/", StringComparison.Ordinal) && path.EndsWith("/suggestions", StringComparison.Ordinal) =>
                ResourceAction(() => engine.BiglyBtStoredSuggestions(new(path["/api/v1/azureus-dht/history/".Length..^"/suggestions".Length],
                    checked((int)QueryLong(request, "offset", 0)), checked((int)QueryLong(request, "limit", 25)),
                    request.Query["swarmNetwork"].FirstOrDefault())), "dht_suggestions_not_found"),
            ("GET", _) when path.StartsWith("/api/v1/azureus-dht/history/", StringComparison.Ordinal) =>
                ResourceAction(() => engine.AzureusDhtReceipt(path["/api/v1/azureus-dht/history/".Length..]), "dht_receipt_not_found"),
            ("POST", "/api/v1/azureus-dht/check") => (200, await QueryAzureusDht(engine, await Read<AzureusDhtRequest>(request, token), false, token)),
            ("POST", "/api/v1/azureus-dht/lookup") => (200, await QueryAzureusDht(engine, await Read<AzureusDhtRequest>(request, token), true, token)),
            ("POST", "/api/v1/azureus-dht/suggest") => (200, await SuggestBiglyBt(engine, await Read<AzureusDhtRequest>(request, token), token)),
            ("POST", "/api/v1/biglybt/swarm/preview") =>
                (200, engine.ReviewBiglyBtSwarm(await Read<BiglyBtSwarmSelection>(request, token))),
            ("POST", "/api/v1/biglybt/swarm/queue") =>
                (200, await engine.QueueBiglyBtSwarm(await Read<BiglyBtSwarmSelection>(request, token), token)),
            ("POST", "/api/v1/biglybt/swarm/batch/preview") =>
                (200, engine.ReviewBiglyBtSwarmBatch(await Read<BiglyBtSwarmBatchInput>(request, token))),
            ("POST", "/api/v1/biglybt/swarm/batch/queue") =>
                (200, await engine.QueueBiglyBtSwarmBatch(await Read<BiglyBtSwarmBatchInput>(request, token), token)),
            ("POST", "/api/v1/biglybt/profile/preview") => (200, await PreviewBiglyBt(await Read<BiglyBtProfilePreviewRequest>(request, token), token)),
            ("POST", "/api/v1/biglybt/profile/files") => (200, await Engine.PreviewBiglyBtProfileFiles(await Read<BiglyBtProfileFileInput>(request, token), token)),
            ("POST", "/api/v1/biglybt/profile/review") => (200, await Engine.ReviewBiglyBtProfileSelection(
                await Read<BiglyBtProfileQueueInput>(request, token), token)),
            ("POST", "/api/v1/biglybt/profile/queue") => (200, await engine.QueueBiglyBtProfile(await Read<BiglyBtProfileQueueInput>(request, token), token)),
            ("GET", "/api/v1/fasttrack/settings") => (200, engine.GetFastTrackSettings()),
            ("PATCH", "/api/v1/fasttrack/settings") => (200, ConfigureFastTrack(engine, await Read<FastTrackUpdate>(request, token))),
            ("POST", "/api/v1/fasttrack/queue") => (200, await QueueFastTrack(engine, await Read<FastTrackQueueRequest>(request, token), token)),
            ("POST", "/api/v1/fasttrack/verify") => (200, await Engine.VerifyFastTrackFile(await Read<FastTrackVerifyInput>(request, token), token)),
            ("GET", "/api/v1/fasttrack/status") => (200, engine.GetFastTrackStatus()),
            ("POST", "/api/v1/fasttrack/check") => (200, await engine.CheckFastTrack(token)),
            ("POST", "/api/v1/fasttrack/search") => (200, await SearchFastTrack(engine, await Read<FastTrackQuery>(request, token), token)),
            ("POST", "/api/v1/fasttrack/locate") => (200, await engine.LocateFastTrack(
                (await Read<FastTrackLookup>(request, token)).Reference ?? throw new FormatException(I18n.Diagnostic("Provide a FastTrack identifier or a KaZaA link.", "cb845ecfd21e")), token)),
            ("POST", "/api/v1/fasttrack/links/inspect") => (200, FastTrackLink.Preview(
                (await Read<LinkPreviewRequest>(request, token)).Link ?? throw new FormatException(I18n.Diagnostic("Specify a FastTrack link.", "7b239b26faa3")))),
            ("POST", "/api/v1/fasttrack/import/preview") => (200, await Engine.PreviewFastTrackImport(
                (await Read<FastTrackImportPath>(request, token)).Path ?? throw new FormatException(I18n.Diagnostic("Select a local FastTrack file.", "2494b0e65f30")), token)),
            ("POST", "/api/v1/fasttrack/import/queue") => (201, await engine.QueueFastTrackImport(await Read<FastTrackImportInput>(request, token), token)),
            ("POST", "/api/v1/fasttrack/exports/inspect") => (200, FastTrackLink.PreviewExport(
                (await Read<FastTrackExportRequest>(request, token)).Text ?? throw new FormatException(I18n.Diagnostic("Specify a K-Sig export.", "0097344d1c14")))),
            ("POST", "/api/v1/fasttrack/exports/inspect-file") => (200, await FastTrackLink.PreviewExportFile(
                (await Read<LegacyFilePreviewRequest>(request, token)).Path ?? throw new FormatException(I18n.Diagnostic("Provide a K-Sig export file.", "b604a7fb2858")), token)),
            ("POST", "/api/v1/fasttrack/dat/inspect") => (200, await FastTrackDat.PreviewFile(
                (await Read<LegacyFilePreviewRequest>(request, token)).Path ?? throw new FormatException(I18n.Diagnostic("Specify a local KaZaA DAT file.", "22bc90e3ba39")), token)),
            ("POST", "/api/v1/fasttrack/ip-filter/inspect") => (200, await LegacyIpFilter.PreviewFile(
                (await Read<LegacyFilePreviewRequest>(request, token)).Path ?? throw new FormatException(I18n.Diagnostic("Provide a local IP list.", "9f2ae214f333")), token)),
            ("POST", "/api/v1/fasttrack/files/identify") => (200, await FastTrackIdentity.ReadFile(
                (await Read<LegacyFilePreviewRequest>(request, token)).Path ?? throw new FormatException(I18n.Diagnostic("Specify a local file.", "89257115b4ee")), token)),
            ("GET", "/api/v1/ares/settings") => (200, engine.GetAresSettings()),
            ("PATCH", "/api/v1/ares/settings") => (200, ConfigureAres(engine, await Read<AresConfigure>(request, token))),
            ("POST", "/api/v1/ares/check") => (200, await engine.CheckAresSupernode(token)),
            ("POST", "/api/v1/ares/search") => (200, await engine.SearchAres(
                (await Read<AresQuery>(request, token)).Query ?? throw new FormatException(I18n.Diagnostic("Specify a Ares search term.", "241db6ae62f8")), token)),
            ("POST", "/api/v1/ares/resolve") => (200, await FindAresFileSources(engine, await Read<AresSourceLookup>(request, token), token)),
            ("POST", "/api/v1/ares/links/select-sources") => (200, Engine.SelectAresSources(await Read<AresSourceSelection>(request, token))),
            ("POST", "/api/v1/ares/links/queue-selected") => (201, await engine.QueueAresSourceSelection(await Read<AresSourceSelection>(request, token), token)),
            ("POST", "/api/v1/ares/verify") => (200, await Engine.VerifyAresFile(await Read<AresFileVerifyInput>(request, token), token)),
            ("GET", "/api/v1/ares/chat") => (200, engine.AresChatStatus(QueryLong(request, "after", 0), (int)QueryLong(request, "limit", 128))),
            ("POST", "/api/v1/ares/chat/join") => (202, engine.JoinAresChat(
                (await Read<RoomChatRequest>(request, token)).Link ?? throw new FormatException(I18n.Diagnostic("Specify a Ares space link.", "1ea862bfd19f")))),
            ("POST", "/api/v1/ares/chat/send") => (202, QueueRoomMessage(engine.QueueAresChat, await Read<RoomChatRequest>(request, token))),
            ("GET", _) when path.StartsWith("/api/v1/ares/chat/deliveries/", StringComparison.Ordinal) =>
                ResourceAction(() => engine.AresChatDelivery(request.Query["sessionId"].FirstOrDefault() ??
                    throw new FormatException(I18n.Diagnostic("Specify the chat connection.", "0f506b20e219")), path["/api/v1/ares/chat/deliveries/".Length..]), "chat_delivery_not_found"),
            ("POST", "/api/v1/ares/chat/leave") => (200, await engine.LeaveAresChat(
                (await Read<RoomChatRequest>(request, token)).SessionId ?? throw new FormatException(I18n.Diagnostic("Specify the Ares chat connection.", "4a04fd7c9679")))),
            ("GET", "/api/v1/opennap/server") => (200, new { status = engine.OpenNapView() }),
            ("POST", "/api/v1/opennap/server/uploads/query") =>
                (200, engine.QueryOpenNapUploads(await Read<OpenNapUploadQuery>(request, token))),
            ("GET", "/api/v1/opennap/server/uploads") => (200, engine.OpenNapUploads(
                checked((int)QueryLong(request, "offset", 0)), checked((int)QueryLong(request, "limit", 50)))),
            ("GET", _) when path.StartsWith("/api/v1/opennap/server/uploads/", StringComparison.Ordinal) =>
                ResourceAction(() => engine.OpenNapUpload(path["/api/v1/opennap/server/uploads/".Length..]), "receipt_not_found"),
            ("POST", "/api/v1/opennap/server/uploads/stop") => (200, new { stopRequested = engine.StopOpenNapUpload(
                (await Read<UploadReservationRequest>(request, token)).Id ?? throw new FormatException(I18n.Diagnostic("Indicate an active upload identifier.", "9c731e39b130"))) }),
            ("POST", "/api/v1/opennap/server/uploads/cancel") => (200, new { cancelled = engine.CancelOpenNapReservation(
                (await Read<UploadReservationRequest>(request, token)).Id ?? throw new FormatException(I18n.Diagnostic("Enter the reservation identification code.", "95b8d81cee4c"))) }),
            ("PUT", "/api/v1/opennap/server/upload-options") =>
                (200, engine.ChangeOpenNapUploadOptions(await Read<OpenNapUploadOptions>(request, token))),
            ("POST", "/api/v1/opennap/presence") => (200, await InspectOpenNap("presence", engine, await Read<OpenNapRequest>(request, token), token)),
            ("POST", "/api/v1/opennap/send") => (200, await SendOpenNap(engine, await Read<OpenNapMessageRequest>(request, token), token)),
            ("POST", "/api/v1/opennap/rooms") => (200, await InspectOpenNap("rooms", engine, await Read<OpenNapRequest>(request, token), token)),
            ("GET", "/api/v1/search/presets") => (200, engine.SearchPresets()),
            ("POST", "/api/v1/search/presets") => SaveSearchPreset(engine, await Read<SearchPresetUpdate>(request, token)),
            ("DELETE", _) when path.StartsWith("/api/v1/search/presets/", StringComparison.Ordinal) =>
                ResourceAction(() => engine.RemoveSearchPreset(path["/api/v1/search/presets/".Length..],
                    request.Query["revision"].FirstOrDefault()), "search_preset_not_found"),
            ("POST", _) when path.StartsWith("/api/v1/search/presets/", StringComparison.Ordinal) && path.EndsWith("/start", StringComparison.Ordinal) =>
                StartSearchPreset(engine, path["/api/v1/search/presets/".Length..^"/start".Length], await Read<SearchPresetStart>(request, token)),
            ("GET", "/api/v1/search/runs") => (200, engine.SearchRuns()),
            ("POST", "/api/v1/search/runs") => (202, engine.StartSearchRun(await Read<SearchQuery>(request, token))),
            ("POST", "/api/v1/biglybt/templates/preview") => (200, await engine.ReviewBiglyBtTemplates(
                (await Read<BiglyBtTemplatePath>(request, token)).Path ?? throw new FormatException(I18n.Diagnostic("Select a BiglyBT template file.", "644c2e1a6e13")), token)),
            ("POST", "/api/v1/biglybt/templates/import") => (201, await engine.ImportReviewedBiglyBtTemplates(
                await Read<BiglyBtTemplateImportInput>(request, token), token)),
            ("POST", "/api/v1/search/runs/legacy-plan") => await TransferSearchRunLegacy(engine, await Read<SearchRunLegacyInput>(request, token), false, token),
            ("POST", "/api/v1/search/runs/legacy-download") => await TransferSearchRunLegacy(engine, await Read<SearchRunLegacyInput>(request, token), true, token),
            ("POST", "/api/v1/search/runs/plan") => await TransferSearchRun(engine, await Read<SearchRunTransferInput>(request, token), false, token),
            ("POST", "/api/v1/search/runs/queue") => await TransferSearchRun(engine, await Read<SearchRunTransferInput>(request, token), true, token),
            ("GET", _) when path.StartsWith("/api/v1/search/runs/", StringComparison.Ordinal) && path.EndsWith("/hit", StringComparison.Ordinal) =>
                ReadSearchRunHit(engine, request, path["/api/v1/search/runs/".Length..^"/hit".Length]),
            ("GET", _) when path.StartsWith("/api/v1/search/runs/", StringComparison.Ordinal) =>
                ReadSearchRun(engine, request, path["/api/v1/search/runs/".Length..]),
            ("POST", _) when path.StartsWith("/api/v1/search/runs/", StringComparison.Ordinal) && path.EndsWith("/stop", StringComparison.Ordinal) =>
                (200, await engine.StopSearchRun(path["/api/v1/search/runs/".Length..^"/stop".Length])),
            ("POST", _) when path.StartsWith("/api/v1/search/runs/", StringComparison.Ordinal) && path.EndsWith("/retry", StringComparison.Ordinal) =>
                (202, engine.RetrySearchRun(path["/api/v1/search/runs/".Length..^"/retry".Length],
                    request.ContentLength is null or 0 ? null : (await Read<SearchRetryRequest>(request, token)).Sources)),
            ("GET", "/api/v1/search/templates") => (200, engine.BtSearchTemplates()),
            ("GET", "/api/v1/search/templates/routes") => (200, engine.BtSearchRoutes()),
            ("POST", "/api/v1/search/templates/preview") => (200, await PreviewBtSearch(await Read<BtSearchPreviewRequest>(request, token), token)),
            ("POST", "/api/v1/search/templates/install") => (200, await engine.InstallReviewedBtSearch(await Read<BtSearchInstall>(request, token), token)),
            ("GET", "/api/v1/search/sources") => (200, engine.SearchSources()),
            ("POST", "/api/v1/search/text-preview") => (200, SearchText.Preview((await Read<SearchTextRequest>(request, token)).Text)),
            ("POST", "/api/v1/search") => (200, await engine.SearchFiltered(await Read<SearchQuery>(request, token), token)),
            ("POST", "/api/v1/search/plan") => (200, await engine.PlanSearchDownload(await Read<SearchTransferInput>(request, token), token)),
            ("POST", "/api/v1/search/queue") => (201, await engine.QueueSearchDownload(await Read<SearchTransferInput>(request, token), token)),
            ("POST", _) when path.StartsWith("/api/v1/nzb-handoffs/", StringComparison.Ordinal) &&
                path.EndsWith("/sab-id-preview", StringComparison.Ordinal) =>
                (200, await engine.PreviewSabNzbLink(path["/api/v1/nzb-handoffs/".Length..^"/sab-id-preview".Length],
                    (await Read<SabNzbLinkRequest>(request, token)).ExternalId ?? throw new FormatException(I18n.Diagnostic("Indicate a SABnzbd order number.", "f09bec8865fb")), token)),
            ("POST", _) when path.StartsWith("/api/v1/nzb-handoffs/", StringComparison.Ordinal) &&
                path.EndsWith("/sab-id", StringComparison.Ordinal) =>
                await LinkSabNzb(engine, path["/api/v1/nzb-handoffs/".Length..^"/sab-id".Length], await Read<SabNzbLinkRequest>(request, token), token),
            ("POST", _) when path.StartsWith("/api/v1/nzb-handoffs/", StringComparison.Ordinal) &&
                path.EndsWith("/sync", StringComparison.Ordinal) =>
                (200, await engine.RefreshExternalNzbJob(path["/api/v1/nzb-handoffs/".Length..^"/sync".Length], token)),
            ("GET", "/api/v1/limits") => (200, new { downloadLimitKiB = engine.DownloadLimitKiB(),
                activeDownloadLimitKiB = engine.ActiveDownloadLimitKiB() }),
            ("PATCH", "/api/v1/limits") => (200, new { downloadLimitKiB = engine.SetDownloadLimitKiB(await ReadLimit(request, token)) }),
            ("GET", _) when path.StartsWith("/api/v1/tasks/", StringComparison.Ordinal) && path.EndsWith("/archive/attempt", StringComparison.Ordinal) =>
                ResourceAction(() => engine.ArchiveAttemptReceipt(path["/api/v1/tasks/".Length..^"/archive/attempt".Length],
                    request.Query["attemptId"].FirstOrDefault() ?? throw new FormatException(I18n.Diagnostic("Enter the unpacking test identifier.", "19ea6faf231d"))), "archive_attempt_not_found"),
            ("GET", _) when path.StartsWith("/api/v1/tasks/", StringComparison.Ordinal) && path.EndsWith("/archive/plan", StringComparison.Ordinal) =>
                Lookup(() => engine.PreviewArchiveWork(path["/api/v1/tasks/".Length..^"/archive/plan".Length])),
            ("GET", _) when path.StartsWith("/api/v1/tasks/", StringComparison.Ordinal) && path.EndsWith("/archive", StringComparison.Ordinal) =>
                Lookup(() => engine.ArchiveWorkStatus(path["/api/v1/tasks/".Length..^"/archive".Length])),
            ("POST", _) when path.StartsWith("/api/v1/tasks/", StringComparison.Ordinal) && path.EndsWith("/archive", StringComparison.Ordinal) =>
                (200, ChangeArchiveTask(engine, path["/api/v1/tasks/".Length..^"/archive".Length], await Read<ArchiveWorkRequest>(request, token))),
            ("GET", _) when path.StartsWith("/api/v1/tasks/", StringComparison.Ordinal) && path.EndsWith("/transport", StringComparison.Ordinal) =>
                ResourceAction(() => engine.DownloadTransportReceipt(path["/api/v1/tasks/".Length..^"/transport".Length],
                    request.Query["runId"].FirstOrDefault() ?? throw new FormatException(I18n.Diagnostic("Enter the transport test identifier.", "a0aac9b6fa96"))), "task_transport_not_found"),
            ("GET", _) when path.StartsWith("/api/v1/tasks/", StringComparison.Ordinal) && path.EndsWith("/usenet-attempt", StringComparison.Ordinal) =>
                ResourceAction(() => engine.UsenetAttemptReceipt(path["/api/v1/tasks/".Length..^"/usenet-attempt".Length],
                    request.Query["attemptId"].FirstOrDefault() ?? throw new FormatException(I18n.Diagnostic("Enter the NZB attempt identifier.", "f8d0c8f01168"))), "usenet_attempt_not_found"),
            ("GET", _) when path.StartsWith("/api/v1/tasks/", StringComparison.Ordinal) && path.EndsWith("/statistics", StringComparison.Ordinal) =>
                Lookup(() => engine.TaskStatistics(path["/api/v1/tasks/".Length..^"/statistics".Length])),
            ("GET", _) when path.StartsWith("/api/v1/tasks/", StringComparison.Ordinal) && path.EndsWith("/torrent-trackers", StringComparison.Ordinal) =>
                Lookup(() => engine.ReviewTaskTrackers(path["/api/v1/tasks/".Length..^"/torrent-trackers".Length])),
            (var method, _) when method is "POST" or "PATCH" && path.StartsWith("/api/v1/tasks/", StringComparison.Ordinal) &&
                path.EndsWith("/torrent-trackers", StringComparison.Ordinal) =>
                (200, engine.ReviewTaskTrackers(path["/api/v1/tasks/".Length..^"/torrent-trackers".Length],
                    await Read<TorrentTrackerReviewInput>(request, token), apply: method == "PATCH")),
            ("GET", _) when path.StartsWith("/api/v1/tasks/", StringComparison.Ordinal) && path.EndsWith("/torrent-verification", StringComparison.Ordinal) =>
                ResourceAction(() => engine.TorrentVerificationReceipt(path["/api/v1/tasks/".Length..^"/torrent-verification".Length],
                    request.Query["runId"].FirstOrDefault() ?? throw new FormatException(I18n.Diagnostic("Provide the torrent test run identifier.", "bfdd2df84790"))), "torrent_verification_not_found"),
            ("GET", _) when path.StartsWith("/api/v1/tasks/", StringComparison.Ordinal) && path.EndsWith("/torrent-diagnostics", StringComparison.Ordinal) =>
                Lookup(() => engine.TorrentDiagnosticStatus(path["/api/v1/tasks/".Length..^"/torrent-diagnostics".Length])),
            ("GET", _) when path.StartsWith("/api/v1/tasks/", StringComparison.Ordinal) && path.EndsWith("/torrent-files", StringComparison.Ordinal) =>
                Lookup(() => engine.TorrentFileStatuses(path["/api/v1/tasks/".Length..^"/torrent-files".Length])),
            ("GET", _) when path.StartsWith("/api/v1/tasks/", StringComparison.Ordinal) && path.EndsWith("/torrent-incoming", StringComparison.Ordinal) =>
                Lookup(() => engine.TorrentIncomingStatus(path["/api/v1/tasks/".Length..^"/torrent-incoming".Length])),
            ("GET", _) when path.StartsWith("/api/v1/tasks/", StringComparison.Ordinal) && path.EndsWith("/hls-run", StringComparison.Ordinal) =>
                ResourceAction(() => engine.HlsRun(path["/api/v1/tasks/".Length..^"/hls-run".Length],
                    request.Query["runId"].FirstOrDefault() ?? throw new FormatException(I18n.Diagnostic("Indicate the HLS mileage indicator.", "01d90d1fd4b3"))), "receipt_not_found"),
            ("GET", _) when path.StartsWith("/api/v1/tasks/", StringComparison.Ordinal) && path.EndsWith("/i2p-download", StringComparison.Ordinal) =>
                ResourceAction(() => engine.I2pTorrentDownloadReceipt(path["/api/v1/tasks/".Length..^"/i2p-download".Length],
                    request.Query["runId"].FirstOrDefault() ?? throw new FormatException(I18n.Diagnostic("Enter the I2P download run identifier.", "7877eae42144"))), "i2p_download_not_found"),
            ("GET", _) when path.StartsWith("/api/v1/tasks/", StringComparison.Ordinal) && path.EndsWith("/fasttrack-transfer", StringComparison.Ordinal) =>
                ResourceAction(() => engine.FastTrackRun(path["/api/v1/tasks/".Length..^"/fasttrack-transfer".Length],
                    request.Query["runId"].FirstOrDefault() ?? throw new FormatException(I18n.Diagnostic("Enter the identifier of the FastTrack transfer.", "3cad800ce86a"))), "fasttrack_transfer_not_found"),
            ("GET", _) when path.StartsWith("/api/v1/tasks/", StringComparison.Ordinal) && path.EndsWith("/ares-transfer", StringComparison.Ordinal) =>
                ResourceAction(() => engine.AresRunReceipt(path["/api/v1/tasks/".Length..^"/ares-transfer".Length],
                    request.Query["runId"].FirstOrDefault() ?? throw new FormatException(I18n.Diagnostic("Enter the Ares transfer identifier.", "0fca74df3305"))), "ares_transfer_not_found"),
            ("GET", _) when path.StartsWith("/api/v1/tasks/", StringComparison.Ordinal) && path.EndsWith("/gnutella-transfer", StringComparison.Ordinal) =>
                ResourceAction(() => engine.GnutellaRunReceipt(path["/api/v1/tasks/".Length..^"/gnutella-transfer".Length],
                    request.Query["runId"].FirstOrDefault() ?? throw new FormatException(I18n.Diagnostic("Enter the Gnutella transfer identifier.", "979ad4553369"))), "gnutella_transfer_not_found"),
            ("GET", _) when path.StartsWith("/api/v1/tasks/", StringComparison.Ordinal) && path.EndsWith("/ed2k/verification", StringComparison.Ordinal) =>
                ResourceAction(() => engine.Ed2kVerificationReceipt(path["/api/v1/tasks/".Length..^"/ed2k/verification".Length],
                    request.Query["runId"].FirstOrDefault() ?? throw new FormatException(I18n.Diagnostic("Indicate the eD2k test run identifier.", "27c77c2539ed"))), "ed2k_verification_not_found"),
            ("GET", _) when path.StartsWith("/api/v1/tasks/", StringComparison.Ordinal) && path.EndsWith("/ed2k", StringComparison.Ordinal) =>
                Lookup(() => engine.Ed2kDiagnosticStatus(path["/api/v1/tasks/".Length..^"/ed2k".Length])),
            ("GET", _) when path.StartsWith("/api/v1/tasks/", StringComparison.Ordinal) && path.EndsWith("/media-sidecars", StringComparison.Ordinal) =>
                Lookup(() => engine.MediaSidecars(path["/api/v1/tasks/".Length..^"/media-sidecars".Length])),
            ("GET", _) when path.StartsWith("/api/v1/tasks/batches/", StringComparison.Ordinal) =>
                ResourceAction(() => engine.QueueBatchReceipt(path["/api/v1/tasks/batches/".Length..]), "queue_batch_not_found"),
            ("GET", _) when path.StartsWith("/api/v1/tasks/", StringComparison.Ordinal) =>
                Lookup(() => engine.TaskDetails(path["/api/v1/tasks/".Length..])),
            ("PATCH", _) when path.StartsWith("/api/v1/tasks/", StringComparison.Ordinal) && path.EndsWith("/limits", StringComparison.Ordinal) =>
                await SetLimit(engine, path["/api/v1/tasks/".Length..^"/limits".Length], request, token),
            ("PATCH", _) when path.StartsWith("/api/v1/tasks/", StringComparison.Ordinal) && path.EndsWith("/media-sidecars", StringComparison.Ordinal) =>
                (200, engine.UpdateMediaSidecar(path["/api/v1/tasks/".Length..^"/media-sidecars".Length], await Read<TaskMediaSidecarUpdate>(request, token))),
            ("PATCH", _) when path.StartsWith("/api/v1/tasks/", StringComparison.Ordinal) && path.EndsWith("/classification", StringComparison.Ordinal) =>
                (200, engine.SetTaskClassification(path["/api/v1/tasks/".Length..^"/classification".Length], await Read<TaskClassification>(request, token))),
            ("POST", _) when path.StartsWith("/api/v1/tasks/", StringComparison.Ordinal) && path.EndsWith("/conflict", StringComparison.Ordinal) =>
                await Resolve(engine, path["/api/v1/tasks/".Length..^"/conflict".Length], request, token),
            ("POST", "/api/v1/tasks/preview") => (200, await engine.QueueDownloadLinks(await Read<DownloadQueueLinksInput>(request, token), preview: true, token)),
            ("POST", "/api/v1/tasks") => await QueueLinkBatch(engine, await Read<DownloadQueueLinksInput>(request, token), token),
            ("POST", "/api/v1/actions") => (200, Apply(engine, await Read<TaskAction>(request, token))),
            ("POST", "/api/v1/queue") => (200, ApplyQueue(engine, await Read<QueueAction>(request, token))),
            _ => (404, new { error = "Unknown API endpoint." })
        };
    }

    private static async Task<(int, object)> QueueLinkBatch(Engine engine, DownloadQueueLinksInput request, CancellationToken token)
    {
        var result = await engine.QueueDownloadLinks(request, preview: false, token);
        return (result is DownloadQueueBatchReceipt { Replayed: true } ? 200 : 201, result);
    }

    private static object ApplyQueue(Engine engine, QueueAction request) => request switch
    {
        { Start: bool start, Action: null, StopAfter: null } => engine.Queue(start),
        { Start: null, Action: "pause-active", StopAfter: null } => engine.PauseActiveQueue(),
        { Start: null, Action: "stop-after", StopAfter: { Length: > 0 } id } => engine.StopAfterTask(id == "off" ? null : id),
        _ => throw new FormatException(I18n.Diagnostic("Enter Start or use Action with Pause-active or Stop-after.", "5b4b5e69ad9d"))
    };

    private static Ed2kSharingStatus StartEd2kSharing(Engine engine, Ed2kSharingRequest input)
    {
        switch (input)
        {
            case { Mode: "kad", ForwardedPort: int port, ObserverRoute: string route }:
                engine.StartEd2kKadSharing(input.UploadKiB, port, route);
                break;
            case { Mode: null or "direct" or "server", ForwardedPort: null, ObserverRoute: null }:
                engine.StartEd2kSharing(input.UploadKiB, input.Mode == "server");
                break;
            default:
                throw new FormatException(I18n.Diagnostic("Select direct or server. The mode kad requires forwardedPort and observerRoute.", "15cbab3ae9ae"));
        }
        return engine.Ed2kShareStatus();
    }

    private static async Task<Ed2kSharingStatus> StopEd2kSharing(Engine engine)
    {
        await engine.StopEd2kSharing();
        return engine.Ed2kShareStatus();
    }

    private static async Task<object> InspectOpenNap(string operation, Engine engine, OpenNapRequest input, CancellationToken token)
    {
        if (input.Endpoint is not { Length: > 0 } endpoint || input.Nick is not { Length: > 0 } nick)
            throw new FormatException(I18n.Diagnostic("Provide the OpenNap endpoint and login name.", "98f4b754e896"));
        string password = input.Password ?? "";
        return (operation, input) switch
        {
            ("browse", { User: string user, Users: null, Room: null }) => await engine.BrowseOpenNap(endpoint, nick, password, user, token),
            ("presence", { User: null, Room: null, Users: { Length: > 0 and <= 20 } users }) when users.All(user => user is not null) =>
                await engine.OpenNapPresenceSnapshot(endpoint, nick, password, users, token),
            ("rooms", { User: null, Users: null, Room: null }) => await engine.OpenNapRooms(endpoint, nick, password, token),
            ("rooms", { User: null, Users: null, Room: string room }) => await engine.OpenNapRoomMembers(endpoint, nick, password, room, token),
            _ => throw new FormatException(I18n.Diagnostic("For browse, specify a user and for presence, specify a list of users.", "789012cbd713"))
        };
    }

    private static Task<OpenNapDownload> DownloadOpenNap(Engine engine, OpenNapDownloadRequest request, CancellationToken token) =>
        engine.DownloadSelectedOpenNap(new(request.Hit, request.Destination, request.Endpoint, request.Nick, request.RequireFullHash,
            request.ExpectedSha256, request.ExpectedRevision), token, request.Password);

    private static Task<OpenNapHit[]> SearchOpenNap(Engine engine, OpenNapSearchRequest request, CancellationToken token) =>
        engine.SearchOpenNap(request.Endpoint ?? throw new FormatException(I18n.Diagnostic("Specify the OpenNap server address.", "6cef91dd7add")),
            request.Nick ?? throw new FormatException(I18n.Diagnostic("Provide the OpenNap name.", "89f3db88931d")), request.Password,
            request.Query ?? throw new FormatException(I18n.Diagnostic("Specify a search term.", "a1697ada327e")), token);

    private static Task<WinMxWsxPreview> PreviewWsx(Engine engine, WsxPreviewRequest request, CancellationToken token) =>
        engine.PreviewWinMxWsx(request.Path ?? throw new FormatException(I18n.Diagnostic("Specify a local WSX file path.", "54dfa948f651")),
            request.IncludeNumericAddresses, token);

    private static WinMxWpnSettings ConfigureWpn(Engine engine, WpnConfigure request) => engine.SetWinMxWpnSettings(
        request.Enabled ?? throw new FormatException(I18n.Diagnostic("Enter enabled for WinMX WPN.", "0e80844d8c86")), request.Primary, request.Nickname);

    private static LegacyRoomDelivery QueueRoomMessage(Func<string, string, string?, LegacyRoomDelivery> enqueue, RoomChatRequest request) =>
        enqueue(request.SessionId ?? throw new FormatException(I18n.Diagnostic("Specify the chat connection.", "0f506b20e219")),
            request.Text ?? throw new FormatException(I18n.Diagnostic("Specify a chat message.", "9e36d4853e9b")), request.DeliveryId);

    private static BiglyBtChatLink PreviewBiglyBtChat(BiglyBtChatRequest request) => request.Link is string link
        ? BiglyBtChat.Parse(link) : BiglyBtChat.Create(request.Network ?? throw new FormatException(I18n.Diagnostic("Specify the chat network.", "649e2006bde1")),
            request.Channel ?? throw new FormatException(I18n.Diagnostic("Provide the channel name.", "b5277036e0f1")));

    private static BiglyBtChatPreview InspectBiglyBtChat(BiglyBtChatRequest request) =>
        BiglyBtChat.Preview(PreviewBiglyBtChat(request), request.Port ?? BiglyBtChat.DefaultPort);

    private static Task<BiglyBtChatHandoff> OpenBiglyBtChat(BiglyBtChatRequest request, CancellationToken token) =>
        BiglyBtChat.Open(PreviewBiglyBtChat(request).ChatUri, request.Port ?? BiglyBtChat.DefaultPort, token, request.Revision);

    private static Task<AzureusDhtResult> QueryAzureusDht(Engine engine, AzureusDhtRequest request, bool lookup, CancellationToken token) =>
        engine.QueryAzureusDht(request.Network ?? throw new FormatException(I18n.Diagnostic("Azureus or BiglyBT for the DHT network.", "dc4254d2adc6")),
            request.Route ?? throw new FormatException(I18n.Diagnostic("Specify the protected route.", "c38300cd58b1")),
            request.Node ?? throw new FormatException(I18n.Diagnostic("Specify the address and port of the DHT node.", "9421ea84b892")),
            lookup ? request.InfoHash ?? throw new FormatException(I18n.Diagnostic("Specify a torrent infohash.", "a45c2c58452a")) : null, token);

    private static Task<AzureusDhtResult> SuggestBiglyBt(Engine engine, AzureusDhtRequest request, CancellationToken token) =>
        engine.SuggestBiglyBtSwarms(request.Network ?? throw new FormatException(I18n.Diagnostic("Azureus or BiglyBT for the DHT network.", "dc4254d2adc6")),
            request.Route ?? throw new FormatException(I18n.Diagnostic("Specify the protected route.", "c38300cd58b1")),
            request.Node ?? throw new FormatException(I18n.Diagnostic("Specify the address and port of the DHT node.", "9421ea84b892")),
            request.InfoHash ?? throw new FormatException(I18n.Diagnostic("Provide a public torrent infohash.", "eae354477554")), token);

    private static Task<BiglyBtProfilePreview> PreviewBiglyBt(BiglyBtProfilePreviewRequest request, CancellationToken token) =>
        Engine.PreviewBiglyBtProfile(request.Path ?? throw new FormatException(I18n.Diagnostic("Specify a profile file.", "b7bb2b3ab231")), request.Offset, request.Limit, token, request.ExpectedProfileRevision);

    private static FastTrackSettings ConfigureFastTrack(Engine engine, FastTrackUpdate request) =>
        engine.SetFastTrackSettings(request.Enabled ?? engine.GetFastTrackSettings().Enabled, request.Supernode, request.Nickname);

    private static Task<FastTrackSearchReport> SearchFastTrack(Engine engine, FastTrackQuery request, CancellationToken token) =>
        engine.SearchFastTrack(request.Query ?? throw new FormatException(I18n.Diagnostic("Specify a FastTrack search term.", "eca4c95bd658")), request.Category, token);

    private static AresSettings ConfigureAres(Engine engine, AresConfigure request) => engine.SetAresSettings(
        request.Enabled ?? throw new FormatException(I18n.Diagnostic("Enter enabled for Ares.", "946a2d551cd9")), request.Supernode, request.Nickname);

    private static async Task<object> SearchWpn(Engine engine, WpnQuery request, CancellationToken token)
    {
        var query = request.Query ?? throw new FormatException(I18n.Diagnostic("Specify a WPN search term.", "46eb80df95f8"));
        return request.Grouped ? await engine.SearchWinMxWpnGroups(query, token) : await engine.SearchWinMxWpn(query, token);
    }

    private static Task<object> QueueFastTrack(Engine engine, FastTrackQueueRequest request, CancellationToken token) =>
        engine.QueueFastTrack(request.Link ?? throw new FormatException(I18n.Diagnostic("Provide a FastTrack link or identifier.", "286eb316fbbf")), token, sha256: request.Sha256);

    private static Task<AresFileSourcesLookup> FindAresFileSources(Engine engine, AresSourceLookup request, CancellationToken token) =>
        engine.FindAresFileSources(request.Link ?? throw new FormatException(I18n.Diagnostic("Select a Ares file link.", "1e526f4da592")), request.Query, token);

    private static GnutellaSharingStatus StartGnutellaSharing(Engine engine, GnutellaShareRequest request) =>
        engine.StartGnutellaSharing(request.Port, request.ObserverRoute, request.UploadKiB, request.Publish);

    private static async Task<GnutellaSharingStatus> StopGnutellaSharing(Engine engine)
    {
        await engine.StopGnutellaSharing();
        return engine.GetGnutellaSharingStatus();
    }

    private static GnutellaSettings ConfigureGnutella(Engine engine, GnutellaUpdate request)
    {
        if (request.Enabled is not bool enabled || request.Peers is null)
            throw new FormatException(I18n.Diagnostic("Enter enabled and the list of peers.", "9e858348f25e"));
        return engine.SetGnutellaSettings(enabled, request.Peers, useHostVpn: request.UseHostVpn);
    }

    private static GnutellaSettings ConfigureGnutellaPush(Engine engine, GnutellaPushUpdate request)
    {
        if (request.Enabled is not bool enabled)
            throw new FormatException(I18n.Diagnostic("Enter enabled for Gnutella Push.", "7515cb1a6772"));
        return engine.SetGnutellaPush(enabled, request.Port, request.ObserverRoute, request.UseSocksBind);
    }

    private static GnutellaSettings ConfigureGnutellaOob(Engine engine, GnutellaOobUpdate request) =>
        engine.SetGnutellaOob(request.Enabled ?? throw new FormatException(I18n.Diagnostic("Enter enabled for Gnutella Out-of-Band.", "69511cd76636")),
            request.Port, request.ObserverRoute);

    private static GnutellaSettings ConfigureMojito(Engine engine, MojitoUpdate request) =>
        engine.SetGnutellaMojito(request.Enabled, request.Nodes, request.LookupForDownloads);

    private static Task<GnutellaMojitoLookup> LookupMojito(Engine engine, MojitoLookupRequest request, CancellationToken token) =>
        !string.IsNullOrWhiteSpace(request.Kind) && !string.IsNullOrWhiteSpace(request.Key)
            ? engine.LookupGnutellaMojito(request.Kind, request.Key, token, request.FileName)
            : throw new FormatException(I18n.Diagnostic("Enter child and key for the Mojito search.", "a6f186b9588c"));

    private static ArchiveTaskView ChangeArchiveTask(Engine engine, string id, ArchiveWorkRequest request) =>
        engine.ChangeArchiveWork(id, request.Action ?? throw new FormatException(I18n.Diagnostic("Specify an archive action.", "32f94a616f26")),
            expectedRevision: request.ExpectedRevision);

    private static async Task<int> ReadLimit(HttpRequest request, CancellationToken token) =>
        (await Read<LimitChange>(request, token)).DownloadLimitKiB ??
            throw new FormatException(I18n.Diagnostic("Enter downloadLimitKiB as a whole number.", "2ea2396c319a"));

    private static async Task<(int, object)> SetLimit(Engine engine, string id, HttpRequest request, CancellationToken token)
    {
        int limit = await ReadLimit(request, token);
        return (200, new { downloadLimitKiB = engine.SetTaskDownloadLimitKiB(id, limit) });
    }

    private static async Task<(int, object)> Resolve(Engine engine, string id, HttpRequest request, CancellationToken token)
    {
        var action = (await Read<ConflictChoice>(request, token)).Action;
        if (action is not ("rename" or "skip")) throw new FormatException(I18n.Diagnostic("The API supports rename or skip.", "6c62a2870acc"));
        return (200, await engine.ResolveDestinationConflict(id, action, token));
    }

    private static long QueryLong(HttpRequest request, string name, long fallback)
    {
        if (!request.Query.TryGetValue(name, out var text)) return fallback;
        return long.TryParse(text.ToString(), out var number) && number >= 0 &&
            (name != "limit" || number <= 250) ? number : throw new FormatException($"{I18n.Diagnostic("Invalid numeric value for", "c3e108138829")} {name}.");
    }

    private static Task<OpenNapMessageReceipt> SendOpenNap(Engine engine, OpenNapMessageRequest input, CancellationToken token) =>
        engine.SendOpenNapRoomMessage(input.Endpoint ?? "", input.Nick ?? "", input.Password ?? "", input.Room ?? "",
            input.Message ?? "", token);

    private static AzureusDhtHistory AzureusDhtHistoryPage(Engine engine, HttpRequest request)
    {
        long offset = QueryLong(request, "offset", 0);
        var limit = QueryLong(request, "limit", 25);
        if (offset > int.MaxValue || limit is < 1 or > 64) throw new FormatException(I18n.Diagnostic("Invalid start index or page size for the DHT history.", "87ea6e740913"));
        return engine.AzureusDhtReceipts(new AzureusDhtHistoryQuery((int)offset, (int)limit, request.Query["network"].FirstOrDefault(),
            request.Query["kind"].FirstOrDefault(), request.Query["outcome"].FirstOrDefault(), request.Query["expectedRevision"].FirstOrDefault()));
    }

    private static Ed2kPublicationPage Ed2kPublicationHistory(Engine engine, HttpRequest request)
    {
        long offset = QueryLong(request, "offset", 0);
        long limit = QueryLong(request, "limit", 16);
        if (offset > int.MaxValue || limit > 16) throw new FormatException(I18n.Diagnostic("Enter a valid start index and a limit up to 16.", "a2b2ae3e4e80"));
        return engine.Ed2kPublicationHistory(request.Query["runId"].FirstOrDefault(), (int)offset, (int)limit);
    }

    private static Ed2kUploadPage Ed2kUploadHistory(Engine engine, HttpRequest request)
    {
        long offset = QueryLong(request, "offset", 0);
        if (offset > int.MaxValue) throw new FormatException(I18n.Diagnostic("The start index of the upload history is too large.", "2bad0ef783be"));
        return engine.QueryEd2kUploads(new((int)offset, (int)QueryLong(request, "limit", 50),
            request.Query["runId"].FirstOrDefault(), request.Query["digest"].FirstOrDefault(),
            request.Query["expectedRevision"].FirstOrDefault()));
    }

    private static Task<BtSearchPreview> PreviewBtSearch(BtSearchPreviewRequest input, CancellationToken token) =>
        Engine.PreviewBtSearch(input.Path ?? throw new FormatException(I18n.Diagnostic("Select a local search template.", "ef588fffdf98")), input.Sha256, token);

    private static (int, object) ReadSearchRunHit(Engine engine, HttpRequest request, string id)
    {
        if (!request.Query.ContainsKey("revision") || !request.Query.ContainsKey("index"))
            throw new FormatException(I18n.Diagnostic("Enter the hit and hit index.", "af327d22ac28"));
        long revision = QueryLong(request, "revision", 0);
        long index = QueryLong(request, "index", 0);
        long sourceIndex = QueryLong(request, "sourceIndex", 0);
        if (index > int.MaxValue || sourceIndex > int.MaxValue) throw new FormatException(I18n.Diagnostic("The hit or source index is too large.", "7305850a5c61"));
        try { return ResourceAction(() => engine.ReadSearchRunHit(id, revision, (int)index, (int)sourceIndex), "search_hit_not_found"); }
        catch (SearchRunRevisionException error)
        {
            return (409, new { error = error.Message, errorCode = "search_revision_unavailable", error.RequestedRevision, error.CurrentRevision });
        }
    }

    private static (int Status, object Body) SaveSearchPreset(Engine engine, SearchPresetUpdate update)
    {
        try { return (update.Id is null ? 201 : 200, engine.SaveSearchPreset(update)); }
        catch (FileNotFoundException error) { return (404, new { error = error.Message, code = "search_preset_not_found" }); }
    }

    private static (int Status, object Body) StartSearchPreset(Engine engine, string id, SearchPresetStart input)
    {
        try { return (202, engine.StartSearchPreset(id, input)); }
        catch (FileNotFoundException error) { return (404, new { error = error.Message, code = "search_preset_not_found" }); }
    }

    private static async Task<(int Status, object Body)> VerifyExtensionPackage(Engine engine, string id, CancellationToken token)
    {
        try { return (200, await engine.VerifyExtensionPackage(id, token)); }
        catch (FileNotFoundException error) { return (404, new { error = error.Message, code = "extension_not_installed" }); }
    }

    private static async Task<(int Status, object Body)> TransferSearchRun(Engine engine, SearchRunTransferInput input, bool queue, CancellationToken token)
    {
        try
        {
            return queue ? (201, await engine.QueueSearchRunDownload(input, token)) : (200, await engine.PlanSearchRunDownload(input, token));
        }
        catch (SearchRunRevisionException error)
        { return (409, new { error = error.Message, errorCode = "search_revision_unavailable", error.RequestedRevision, error.CurrentRevision }); }
        catch (FileNotFoundException error)
        { return (404, new { error = error.Message, code = "search_hit_not_found" }); }
    }

    private static async Task<(int Status, object Body)> TransferSearchRunLegacy(Engine engine, SearchRunLegacyInput input, bool download, CancellationToken token)
    {
        try
        {
            return download ? (201, await engine.DownloadSearchRunLegacy(input, token)) : (200, engine.PlanSearchRunLegacy(input));
        }
        catch (SearchRunLegacyChangedException error)
        { return (409, new { error = error.Message, errorCode = "search_legacy_review_changed", error.CurrentRevision }); }
        catch (SearchRunRevisionException error)
        { return (409, new { error = error.Message, errorCode = "search_revision_unavailable", error.RequestedRevision, error.CurrentRevision }); }
        catch (FileNotFoundException error)
        { return (404, new { error = error.Message, code = "search_hit_not_found" }); }
    }

    private static (int, object) ReadSearchRun(Engine engine, HttpRequest request, string id)
    {
        long offset = QueryLong(request, "offset", 0);
        int limit = (int)QueryLong(request, "limit", 100);
        if (limit == 0) throw new FormatException(I18n.Diagnostic("The hit limit must be between 1 and 250.", "da200de713c6"));
        if (offset > int.MaxValue) throw new FormatException(I18n.Diagnostic("The starting index of the hit list is too large.", "dd08131a7ae0"));
        long? revision = request.Query.ContainsKey("revision") ? QueryLong(request, "revision", 0) : null;
        try { return Lookup(() => engine.SearchRunResults(id, (int)offset, limit, revision)); }
        catch (SearchRunRevisionException error)
        {
            return (409, new { error = error.Message, errorCode = "search_revision_unavailable", error.RequestedRevision, error.CurrentRevision });
        }
    }

    private static LimeWireRecoveryPreview PreviewLimeWireRecovery(Engine engine, LimeWireRecoveryRequest input) =>
        engine.PreviewLimeWireRecovery(input.OriginalPath ?? throw new FormatException(I18n.Diagnostic("Give the original local path.", "df66d03c124b")),
            input.FileId ?? throw new FormatException(I18n.Diagnostic("Select a cloud file.", "d822b343b336")));

    private static Task<LimeWireFile> RecoverLimeWire(Engine engine, LimeWireRecoveryRequest input, CancellationToken token) =>
        engine.RecoverLimeWireUpload(input.OriginalPath ?? throw new FormatException(I18n.Diagnostic("Give the original local path.", "df66d03c124b")),
            input.FileId ?? throw new FormatException(I18n.Diagnostic("Select the cloud file ID.", "cf3babd433ea")), token, input.ExpectedRevision);

    private static Task<ProfileListUpdate> AddProfileList(Engine engine, ProfileListInput input, CancellationToken token) =>
        engine.AddProfileList(input.Location ?? throw new FormatException(I18n.Diagnostic("Enter a profile file or HTTPS source.", "e7f5c880142a")),
            input.Route, token, input.Label, input.ExpectedSha256, input.ExpectedRevision);

    private static (int, object) ClassifyLibrary(Engine engine, LibraryClassificationUpdate update)
    {
        try { return ResourceAction(() => engine.ClassifyLibraryDownloads(update), "task_not_found"); }
        catch (LibraryClassificationConflictException error)
        {
            return (409, new { error = error.Message, errorCode = "library_revision_stale", error.CurrentRevision, error.MissingId });
        }
    }

    private static (int, object) PreviewMediaLookup(Engine engine, MediaLookupInput input) =>
        ResourceAction(() => engine.PreviewMediaLookup(input), "search_source_not_found");

    private static (int, object) SaveLibraryView(Engine engine, LibraryViewUpdate update) =>
        ResourceAction(() => engine.SaveLibraryView(update), "view_not_found");

    private static (int, object) RunLibraryView(Engine engine, string id, LibraryViewPage page) =>
        ResourceAction(() => engine.RunLibraryView(id, page), "view_not_found");

    private static (int, object) ResourceAction(Func<object> run, string code)
    {
        try { return (200, run()); }
        catch (FileNotFoundException error) { return (404, new { error = error.Message, code }); }
    }

    private static (int, object) Lookup(Func<object> get)
    {
        try { return (200, get()); }
        catch (FormatException error) { return (404, new { error = error.Message }); }
    }

    private static TaskBatchResult Apply(Engine engine, TaskAction action) =>
        action is { Action: string verb, Ids: { Length: > 0 and <= 500 } ids } && ids.All(id => !string.IsNullOrWhiteSpace(id))
            ? engine.TaskBatchAction(ids, verb) : throw new FormatException(I18n.Diagnostic("Enter action and 1 to 500 valid job IDs.", "f6cd14f9f528"));

    private static Task<QbitPackagePreview> PreviewQbitPackage(QbitPackageRequest request, CancellationToken token) =>
        Engine.PreviewQbitPythonPackage(request.Path ?? throw new FormatException(I18n.Diagnostic("Select a local plugin file.", "0c69c54afb56")), request.Sha256, token);

    private static Task<QbitPackageImportResult> InstallQbitPackage(Engine engine, QbitPackageRequest request, CancellationToken token) =>
        engine.InstallQbitPythonPackage(request.Service ?? throw new FormatException(I18n.Diagnostic("Select a qBittorrent service.", "ac7d0369fc65")),
            request.Path ?? throw new FormatException(I18n.Diagnostic("Select a local plugin file.", "0c69c54afb56")), token,
            request.Sha256 ?? throw new FormatException("Specify the expected SHA-256 checksum."));

    private static async Task<T> Read<T>(HttpRequest request, CancellationToken token)
    {
        if (request.ContentType?.Split(';', 2)[0].Trim().Equals("application/json", StringComparison.OrdinalIgnoreCase) != true)
            throw new RequestBodyException(415, "request_body_media_type", I18n.Diagnostic("The request requires application/json.", "479599b65d13"));
        if (request.ContentLength > MaxRequestBytes) throw TooLarge();
        if (request.ContentLength < 0) throw new RequestBodyException(400, "request_body_incomplete", I18n.Diagnostic("Invalid length of the JSON request.", "2f9ae27177b0"));
        var data = new byte[request.ContentLength is long length ? (int)length : MaxRequestBytes + 1];
        try
        {
            int count = 0;
            try
            {
                if (request.ContentLength is not null)
                {
                    await request.Body.ReadExactlyAsync(data, token);
                    count = data.Length;
                }
                else
                {
                    while (count < data.Length)
                    {
                        int read = await request.Body.ReadAsync(data.AsMemory(count), token);
                        if (read == 0) break;
                        count += read;
                    }
                }
            }
            catch (OperationCanceledException error) when (token.IsCancellationRequested) { throw new RequestBodyCancelled(error); }
            catch (EndOfStreamException)
            { throw new RequestBodyException(400, "request_body_incomplete", I18n.Diagnostic("The JSON request was terminated prematurely.", "3276510d0032")); }
            catch (Microsoft.AspNetCore.Http.BadHttpRequestException error) when (error.StatusCode == 400)
            { throw new RequestBodyException(400, "request_body_incomplete", I18n.Diagnostic("The JSON request was terminated prematurely.", "3276510d0032")); }
            if (count > MaxRequestBytes) throw TooLarge();
            if (count == 0) throw new RequestBodyException(400, "request_body_missing", I18n.Diagnostic("The JSON request is empty.", "c6aa78d9e0d3"));
            return JsonSerializer.Deserialize<T>(data.AsSpan(0, count), Json) ?? throw new JsonException();
        }
        finally { CryptographicOperations.ZeroMemory(data); }

        static RequestBodyException TooLarge() => new(413, "request_body_too_large", "The JSON request is greater than 65536 bytes.");
    }
}
