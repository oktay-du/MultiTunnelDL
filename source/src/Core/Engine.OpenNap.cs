using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record OpenNapFederatedSearch(OpenNapHit[] Hits, string[] UnavailableServers);
public sealed record OpenNapDownloadInput(OpenNapHit? Hit, string? Destination, string? Endpoint = null, string? Nick = null,
    bool RequireFullHash = false, string? ExpectedSha256 = null, string? ExpectedRevision = null);
public sealed record OpenNapDownloadPreview(string Destination, string File, string SourceUser, long Bytes, string Md5, string Server,
    string Connection, bool RequireFullHash, string? ExpectedSha256, string Revision);
public sealed class OpenNapDownloadChangedException(string currentRevision) : IOException(I18n.Diagnostic("The selection of OpenNap retrieval has changed since the preview.", "3b7fc4f6d9dc"))
{
    public string CurrentRevision { get; } = currentRevision;
}
public sealed record OpenNapMessageReceipt(string Room, string Sender, string State, DateTimeOffset SentAt, DateTimeOffset? EchoedAt);
public sealed record OpenNapUploadPage(OpenNapUploadReceipt[] Items, int Offset, int Limit, int Total, bool HistoryWriteFailed)
{
    public string? Revision { get; init; }
    public int? NextOffset { get; init; }
}
public sealed record OpenNapUploadQuery(int Offset = 0, int Limit = 50, string? User = null, string? Outcome = null, string? ExpectedRevision = null);
public sealed class OpenNapUploadHistoryChangedException(string revision) : IOException(I18n.Diagnostic("The OpenNap upload history has changed. Get the first page again.", "326df046b5d0"))
{
    public string CurrentRevision { get; } = revision;
}

public sealed partial class Engine
{
    private const int RetainedOpenNapUploads = 128;
    private OpenNapServer? openNapServer;
    private bool openNapUploadHistoryWriteFailed;

    public OpenNapStatus OpenNapStart(string address, int serverPort, int dataPort, string password, OpenNapUploadOptions? upload = null)
    {
        RequireNetworkAction("opennap","receive");
        if (!IPAddress.TryParse(address, out var host)) throw new FormatException(I18n.Diagnostic("Enter a local IPv4 address.", "11a590a186c5"));
        lock (gate)
        {
            if (openNapServer is not null) throw new IOException(I18n.Diagnostic("The OpenNap server is already running.", "401bf31bf6d9"));
            openNapServer = new(host, serverPort, dataPort, password, upload, ServiceBudget(scheduledUploadPacer, "opennap", "local", "opennap-server"), RecordOpenNapUploads);
            return openNapServer.Status();
        }
    }

    public OpenNapStatus ChangeOpenNapUploadOptions(OpenNapUploadOptions options)
    {
        options.Validate();
        lock (gate)
        {
            var server = openNapServer ?? throw new IOException(I18n.Diagnostic("The OpenNap server is not running.", "e655148f6e2b"));
            if (delivery.Listener is not null) delivery.ConfigureListener(server.StartupPlan() with { Upload = options });
            server.ChangeUploadOptions(options);
            return server.Status();
        }
    }

    public bool OpenNapAutoStartEnabled() => delivery.Listener is not null;

    public void ConfigureOpenNapAutoStart(bool enabled)
    {
        lock (gate)
        {
            if (enabled && openNapServer is null) throw new IOException(I18n.Diagnostic("First start the desired OpenNap server.", "915e8e48ad08"));
            delivery.ConfigureListener(enabled ? openNapServer!.StartupPlan() : null);
        }
        if (enabled) InitializeDeliveryRuntime();
    }

    public OpenNapStatus? OpenNapView()
    {
        lock (gate) return openNapServer?.Status();
    }

    public bool CancelOpenNapReservation(string id)
    {
        if (!Guid.TryParseExact(id, "N", out var key)) throw new FormatException(I18n.Diagnostic("Enter the OpenNap reservation identifier.", "a0f0d10f949d"));
        lock (gate) return openNapServer?.CancelReservation(key.ToString("N")) ?? false;
    }

    public bool StopOpenNapUpload(string id)
    {
        var key = OpenNapActiveUploadKey(id);
        lock (gate) return openNapServer?.StopUpload(key) ?? false;
    }

    internal static string OpenNapActiveUploadKey(string id) => Guid.TryParseExact(id, "N", out var key) ? key.ToString("N") :
        throw new FormatException(I18n.Diagnostic("Enter the identifier of the active OpenNap upload.", "ba9da2c6e528"));

    public OpenNapUploadPage OpenNapUploads(int offset = 0, int limit = 50)
    {
        lock (gate) return ReadOpenNapUploads(state.OpenNapUploads, offset, limit, openNapUploadHistoryWriteFailed);
    }

    internal static OpenNapUploadPage SavedOpenNapUploads(int offset = 0, int limit = 50) =>
        ReadOpenNapUploads(Storage.Read().OpenNapUploads, offset, limit, false);

    public OpenNapUploadPage QueryOpenNapUploads(OpenNapUploadQuery query)
    {
        lock (gate) return QueryOpenNapUploads(state.OpenNapUploads, query, openNapUploadHistoryWriteFailed);
    }

    internal static OpenNapUploadPage QuerySavedOpenNapUploads(OpenNapUploadQuery query) =>
        QueryOpenNapUploads(Storage.Read().OpenNapUploads, query, failed: false);

    internal static OpenNapUploadPage QueryOpenNapUploads(List<OpenNapUploadReceipt> receipts, OpenNapUploadQuery query, bool failed)
    {
        string? user = query.User?.Trim().ToLowerInvariant(), outcome = query.Outcome?.Trim().ToLowerInvariant();
        if (user is { } name && (name.Length is < 1 or > 128 || name.Any(char.IsControl)) ||
            outcome is { } code && (code.Length is < 1 or > 48 || code.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '-')))
            throw new FormatException(I18n.Diagnostic("The user or result filter for OpenNap is invalid.", "38a2a2c1ba17"));
        if (query.ExpectedRevision is { } expected && (expected.Length != 64 || !expected.All(char.IsAsciiHexDigit)))
            throw new FormatException(I18n.Diagnostic("Enter a history of 64 witch characters.", "7a86e6dd93ed"));
        var filtered = receipts.Where(item => (user is null || user.Equals(item.User, StringComparison.OrdinalIgnoreCase)) &&
            (outcome is null || outcome == item.Outcome)).ToList();
        var result = ReadOpenNapUploads(filtered, query.Offset, query.Limit, failed);
        var material = JsonSerializer.SerializeToUtf8Bytes(new { user, outcome, receipts = filtered }, Storage.Json);
        var revision = Convert.ToHexStringLower(SHA256.HashData(material));
        if (query.ExpectedRevision is { } claim && !claim.Equals(revision, StringComparison.OrdinalIgnoreCase))
            throw new OpenNapUploadHistoryChangedException(revision);
        return result with { Revision = revision, NextOffset = query.Offset < result.Total - result.Items.Length
            ? query.Offset + result.Items.Length : null };
    }

    public OpenNapUploadReceipt OpenNapUpload(string id)
    {
        lock (gate) return FindOpenNapUpload(state.OpenNapUploads, id);
    }

    internal static OpenNapUploadReceipt SavedOpenNapUpload(string id) => FindOpenNapUpload(Storage.Read().OpenNapUploads, id);

    private static OpenNapUploadReceipt FindOpenNapUpload(List<OpenNapUploadReceipt> receipts, string id)
    {
        if (!Guid.TryParseExact(id, "N", out var key)) throw new FormatException(I18n.Diagnostic("Enter the identifier of the upload document.", "e1649a0d4f1a"));
        return receipts.FindLast(receipt => receipt.Id == key.ToString("N")) ??
            throw new FileNotFoundException(I18n.Diagnostic("The OpenNap upload document was not found or fell out of process.", "0e48fb531c23"));
    }

    private static OpenNapUploadPage ReadOpenNapUploads(List<OpenNapUploadReceipt> receipts, int offset, int limit, bool failed)
    {
        if (offset < 0 || limit is < 1 or > RetainedOpenNapUploads)
            throw new FormatException($"{I18n.Diagnostic("Select a non-negative starting index and a limit of 1 to", "24ab535ab7dd")} {RetainedOpenNapUploads}.");
        return new(receipts.AsEnumerable().Reverse().Skip(offset).Take(limit).ToArray(), offset, limit, receipts.Count, failed);
    }

    private void RecordOpenNapUploads(OpenNapUploadReceipt[] receipts)
    {
        lock (gate)
            openNapUploadHistoryWriteFailed = !TrySaveBoundedHistoryBatch(state.OpenNapUploads, receipts, RetainedOpenNapUploads,
                entries => state.OpenNapUploads = entries);
    }

    internal string OpenNapOwnPassword(string endpoint)
    {
        lock (gate)
        {
            var plan = openNapServer?.StartupPlan();
            return plan is not null && endpoint.Equals($"{plan.Address}:{plan.IndexPort}", StringComparison.Ordinal)
                ? plan.Secret : "";
        }
    }

    public async Task<bool> OpenNapStop()
    {
        OpenNapServer? server;
        lock (gate)
        {
            server = openNapServer;
            openNapServer = null;
        }
        if (server is null) return false;
        await server.DisposeAsync().ConfigureAwait(false);
        return true;
    }

    public async Task<OpenNapShare> OpenNapShareFile(string path, CancellationToken token,string? accepted=null)
    {
        OpenNapServer server;
        lock(gate)server=openNapServer??throw new IOException(I18n.Diagnostic("First start the OpenNap server.", "ca00b0feb063"));
        using var review=await BeforeRelease([path],accepted,token).ConfigureAwait(false);
        Task<OpenNapShare> pending;
        lock(gate)
        {
            if(openNapServer!=server)throw new IOException(I18n.Diagnostic("OpenNap servers changed.", "0d296266bfd5"));
            RequireNetworkAction("opennap","offer");
            ReviewSharePaths(review,"opennap");
            EnforceRelease(review,accepted);
            pending=server.AddFile(path,token);
        }
        return await pending.ConfigureAwait(false);
    }

    public (string Id, string[] Values)[] OpenNapPublicationRows()
    {
        lock (gate)
        {
            if (openNapServer?.Status() is not { } live) return [];
            return live.Shares.Select(share =>
                ("open-nap:" + share.Name, new[] { share.Name, "OpenNap", "Released", live.DataPort.ToString(), "—" })).ToArray();
        }
    }

    public string OpenNapSharedPath(string name)
    {
        lock (gate) return (openNapServer ?? throw new IOException(I18n.Diagnostic("The OpenNap server is not running.", "e655148f6e2b"))).SharedPath(name);
    }

    public Task<CreatedTorrent> CreateOpenNapTorrent(string name, string output, CancellationToken token)
    {
        string file = OpenNapSharedPath(name);
        return CreateTorrent(file, output, [], privateTorrent: false, token);
    }

    public bool OpenNapRemoveFile(string name)
    {
        lock (gate) return openNapServer?.RemoveFile(name) ?? false;
    }

    public async Task<OpenNapHit[]> SearchOpenNap(string endpoint, string nick, string? password, string query, CancellationToken token)
    {
        RequireNetworkAction("opennap","search");
        var hits = await UseOpenNap(endpoint, nick, password ?? OpenNapOwnPassword(endpoint), TimeSpan.FromSeconds(30),
            (stream, _, operation) => OpenNapClient.Search(stream, query, operation), token);
        return hits.Select(hit => hit with { Server = endpoint }).ToArray();
    }

    public async Task<OpenNapFederatedSearch> SearchOpenNapServers(string endpoints, string nick, string password,
        string query, CancellationToken token)
    {
        RequireNetworkAction("opennap","search");
        var addresses = endpoints.Split([';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal).ToArray();
        if (addresses.Length is < 1 or > 8) throw new FormatException(I18n.Diagnostic("Separate one to eight OpenNap servers with semicolon.", "4da51dad3503"));
        var results = await Task.WhenAll(addresses.Select(Search));
        return new(results.SelectMany(value => value.Hits).ToArray(),
            results.Where(value => value.Failed).Select(value => value.Address).ToArray());

        async Task<(string Address, bool Failed, OpenNapHit[] Hits)> Search(string address)
        {
            try
            {
                var results = await SearchOpenNap(address, nick, password, query, token);
                return (address, false, results);
            }
            catch (Exception error) when (!token.IsCancellationRequested &&
                error is IOException or SocketException or FormatException or OperationCanceledException)
            { return (address, true, []); }
        }
    }

    public Task<OpenNapDownload> DownloadOpenNap(string endpoint, string nick, string password,
        OpenNapHit hit, string destination, CancellationToken token, bool requireFullHash = false, string? expectedSha256 = null) =>
        RunOpenNapDownload(endpoint, nick, password, hit, destination, token, requireFullHash, expectedSha256, null);

    public OpenNapDownloadPreview PreviewOpenNapDownload(OpenNapDownloadInput input)
    {
        lock (gate) return PlanOpenNapDownload(input, OwnOpenNapListener());
    }

    internal static OpenNapDownloadPreview PreviewSavedOpenNapDownload(OpenNapDownloadInput input) => PlanOpenNapDownload(input, null);

    private static OpenNapDownloadPreview PlanOpenNapDownload(OpenNapDownloadInput input, (OpenNapListenerPlan Plan, string Id)? own)
    {
        if (input.Hit is not { Nick: not null, Hash: not null, File: not null, Size: >= 0 } hit ||
            !OpenNapWire.Atom(hit.Nick) || !OpenNapWire.Name(hit.File) || !OpenNapWire.Hash(hit.Hash))
            throw new FormatException(I18n.Diagnostic("Specify a valid OpenNap search hit.", "cea9559b42f3"));
        string destination = LocalShareFiles.ValidateVolumePath(input.Destination ??
            throw new FormatException(I18n.Diagnostic("Specify a new local destination file.", "aa3755790a50")));
        if (!ArchiveExtraction.IsSafeFileName(Path.GetFileName(destination)) || Directory.Exists(destination) || File.Exists(destination))
            throw new IOException(I18n.Diagnostic("The OpenNap retrieval requires a new local destination file.", "9ee17ecc5150"));
        var folder = LocalShareFiles.ValidateLocalOutputDirectory(Path.GetDirectoryName(destination)!);
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(I18n.Diagnostic("The local destination folder was not found.", "eae5851b2838"));
        var sha256 = input.ExpectedSha256?.Trim().ToLowerInvariant();
        if (sha256 is not null && (sha256.Length != 64 || !sha256.All(Uri.IsHexDigit)))
            throw new FormatException(I18n.Diagnostic("Enter the expected SHA-256 checksum with 64 witch characters.", "bf03a36b1741"));

        string server;
        string connection;
        if (hit.ListenerId is not null)
        {
            if (input.Endpoint is not null || input.Nick is not null)
                throw new FormatException(I18n.Diagnostic("A hit from your own OpenNap server does not require a new login.", "5c6f20c20138"));
            if (own is not { } listener || listener.Id != hit.ListenerId)
                throw new IOException(I18n.Diagnostic("Your OpenNap server has been terminated or restarted.", "2e0e95e102f6"));
            server = $"{listener.Plan.Address}:{listener.Plan.IndexPort}";
            if (server != hit.Server) throw new IOException(I18n.Diagnostic("Your OpenNap server has changed. Start the search again.", "f49283ee61e4"));
            connection = "own-loopback";
        }
        else
        {
            if (input.Endpoint is not { } endpoint || input.Nick is not { } nick ||
                !OpenNapEndpoint.TryParse(endpoint, 0, out var selected) || !OpenNapWire.Atom(nick) ||
                hit.Server is { } origin && (!OpenNapEndpoint.TryParse(origin, 0, out var expected) || expected.Text != selected.Text))
                throw new FormatException(I18n.Diagnostic("Provide the server and login name of the selected OpenNap search hit.", "bd1c58d71810"));
            server = selected.Text;
            connection = selected.Address is { } address && IPAddress.IsLoopback(address) ? "loopback" : "protected-legacy";
        }
        string md5 = hit.Hash.ToLowerInvariant();
        bool full = input.RequireFullHash || hit.Nick == "MultiTunnelDL";
        string revision = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        { destination, hit.File, hit.Nick, hit.Size, md5, hit.ListenerId, server, login = input.Nick, connection, full, sha256 }, Storage.Json)));
        return new(destination, hit.File, hit.Nick, hit.Size, md5, server, connection, full, sha256, revision);
    }

    public Task<OpenNapDownload> DownloadSelectedOpenNap(OpenNapDownloadInput input, CancellationToken token, string? password = null) =>
        DownloadSelectedOpenNapCore(input, token, password, null);

    private Task<OpenNapDownload> DownloadSelectedOpenNapCore(OpenNapDownloadInput input, CancellationToken token, string? password,
        SearchRunOrigin? searchOrigin)
    {
        if (input.ExpectedRevision is { } expected && (expected.Length != 64 || !expected.All(Uri.IsHexDigit)))
            throw new FormatException(I18n.Diagnostic("Specify the SHA-256 version from the OpenNap preview.", "8426f353a751"));
        if (input.Hit?.ListenerId is not null && password is not null)
            throw new FormatException(I18n.Diagnostic("A hit from your own OpenNap server does not require an additional password.", "20d91518c4c9"));
        var plan = PreviewOpenNapDownload(input);
        if (input.ExpectedRevision is { } revision && !plan.Revision.Equals(revision, StringComparison.OrdinalIgnoreCase))
            throw new OpenNapDownloadChangedException(plan.Revision);
        return plan.Connection == "own-loopback"
            ? DownloadOwnOpenNapCore(input.Hit!, plan.Destination, token, plan.RequireFullHash, plan.ExpectedSha256, plan.Revision, searchOrigin)
            : RunOpenNapDownload(plan.Server, input.Nick!, password ?? OpenNapOwnPassword(plan.Server), input.Hit!, plan.Destination,
                token, plan.RequireFullHash, plan.ExpectedSha256, plan.Revision, searchOrigin);
    }

    public async Task<OpenNapBrowse> BrowseOpenNap(string endpoint, string nick, string password, string user, CancellationToken token)
    {
        var result = await UseOpenNap(endpoint, nick, password, TimeSpan.FromSeconds(30),
            (stream, _, operation) => OpenNapClient.Browse(stream, user, operation), token);
        return result with { Files = result.Files.Select(file => file with { Server = endpoint }).ToArray() };
    }

    public Task<OpenNapRoom[]> OpenNapRooms(string endpoint, string nick, string password, CancellationToken token) =>
        UseOpenNap(endpoint, nick, password, TimeSpan.FromSeconds(25),
            (stream, _, operation) => OpenNapClient.Rooms(stream, operation), token);

    public Task WatchOpenNapUsers(string endpoint, string nick, string password, string[] users,
        Action<OpenNapPresence> update, CancellationToken token) =>
        UseOpenNap(endpoint, nick, password, TimeSpan.FromHours(24), async (stream, _, operation) =>
        {
            await OpenNapClient.Watch(stream, users, update, operation);
            return true;
        }, token);

    public Task<OpenNapPresence[]> OpenNapPresenceSnapshot(string endpoint, string nick, string password,
        string[] users, CancellationToken token) => UseOpenNap(endpoint, nick, password, TimeSpan.FromSeconds(27),
        async (stream, _, operation) =>
        {
            var result = users.Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(user => user,
                user => new OpenNapPresence(user, "unknown"), StringComparer.OrdinalIgnoreCase);
            using var observation = CancellationTokenSource.CreateLinkedTokenSource(operation);
            observation.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                await OpenNapClient.Watch(stream, users, presence =>
                {
                    if (presence.Status != "subscribed" || result[presence.User].Status == "unknown")
                        result[presence.User] = presence;
                }, observation.Token);
            }
            catch (OperationCanceledException) when (!operation.IsCancellationRequested && observation.IsCancellationRequested) { }
            return result.Values.ToArray();
        }, token);

    public async Task OpenNapChat(string endpoint, string nick, string password, string room,
        System.Threading.Channels.ChannelReader<string> messages, Action<string> show, CancellationToken token,
        Action<OpenNapRoomPresence>? presence = null)
    {
        RequireNetworkAction("opennap","chat");
        if (!OpenNapWire.Atom(room)) throw new FormatException(I18n.Diagnostic("Enter a valid OpenNap room name.", "d342551daabf"));
        await UseOpenNap(endpoint, nick, password, TimeSpan.FromHours(24), async (stream, _, operation) =>
        {
            await OpenNapWire.Write(stream, 400, room, operation);
            using var session = CancellationTokenSource.CreateLinkedTokenSource(operation);
            var tracker = new OpenNapRoomTracker(room);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var receive = Receive();
            var send = Send();
            await Task.WhenAny(receive, send);
            await session.CancelAsync();
            try { await Task.WhenAll(receive, send); }
            catch (OperationCanceledException) when (session.IsCancellationRequested) { }
            return true;

            async Task Receive()
            {
                while (true)
                {
                    var frame = await OpenNapWire.Read(stream, session.Token);
                    if (tracker.Apply(frame))
                    {
                        if (tracker.Joined) entered.TrySetResult();
                        presence?.Invoke(tracker.Snapshot());
                    }
                    if (frame.Code is 403 or 404 or 405 or 406 or 407) show(frame.Body);
                }
            }

            async Task Send()
            {
                try { await entered.Task.WaitAsync(TimeSpan.FromSeconds(15), session.Token); }
                catch (TimeoutException error) { throw new IOException(I18n.Diagnostic("The OpenNap server did not acknowledge the room entry.", "cad0c8e7b172"), error); }
                await foreach (string message in messages.ReadAllAsync(session.Token))
                    if (OpenNapWire.Name(message))
                        await OpenNapWire.Write(stream, 402, room + " " + message, session.Token);
            }
        }, token);
    }

    public Task<OpenNapMessageReceipt> SendOpenNapRoomMessage(string endpoint, string nick, string password, string room,
        string message, CancellationToken token)
    {
        RequireNetworkAction("opennap","chat");
        if (!OpenNapWire.Atom(room)) throw new FormatException(I18n.Diagnostic("Enter a valid OpenNap room name.", "d342551daabf"));
        string body = message.Trim();
        if (body.Length is < 1 or > 300 || body.Any(character => character is < ' ' or > 'ÿ' || char.IsControl(character)))
            throw new FormatException(I18n.Diagnostic("An OpenNap message needs 1 to 300 printable Latin-1 characters.", "dfb7f97a004c"));
        return UseOpenNap(endpoint, nick, password, TimeSpan.FromSeconds(35), async (stream, _, operation) =>
        {
            using var join = CancellationTokenSource.CreateLinkedTokenSource(operation);
            join.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                await OpenNapWire.Write(stream, 400, room, join.Token);
                for (int packet = 0; ; packet++)
                {
                    if (packet == 512) throw new IOException(I18n.Diagnostic("The OpenNap server did not acknowledge the room entry.", "cad0c8e7b172"));
                    var frame = await OpenNapWire.Read(stream, join.Token);
                    if (frame.Code == 405 && frame.Body.Trim().Equals(room, StringComparison.OrdinalIgnoreCase)) break;
                    if (frame.Code == 404) throw new IOException(I18n.Diagnostic("The OpenNap server has refused to join the room.", "002c1fc69124"));
                }
            }
            catch (OperationCanceledException) when (!operation.IsCancellationRequested && join.IsCancellationRequested)
            {
                throw new IOException(I18n.Diagnostic("The OpenNap server did not acknowledge the room entry.", "cad0c8e7b172"));
            }

            await OpenNapWire.Write(stream, 402, $"{room} {body}", operation);
            var sent = DateTimeOffset.UtcNow;
            using var echo = CancellationTokenSource.CreateLinkedTokenSource(operation);
            echo.CancelAfter(TimeSpan.FromSeconds(7));
            try
            {
                for (int packet = 0; packet < 512; packet++)
                {
                    var frame = await OpenNapWire.Read(stream, echo.Token);
                    if (frame.Code == 404) return new OpenNapMessageReceipt(room, nick, "rejected", sent, null);
                    if (frame.Code == 403 && frame.Body.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries) is
                            [var channel, var sender, var text] &&
                        channel.Equals(room, StringComparison.OrdinalIgnoreCase) && sender.Equals(nick, StringComparison.OrdinalIgnoreCase) &&
                        text == body)
                        return new OpenNapMessageReceipt(room, nick, "server-echo", sent, DateTimeOffset.UtcNow);
                }
            }
            catch (Exception error) when (!token.IsCancellationRequested &&
                error is IOException or SocketException or InvalidDataException or OperationCanceledException) { }
            token.ThrowIfCancellationRequested();
            return new OpenNapMessageReceipt(room, nick, "sent-unconfirmed", sent, null);
        }, token);
    }

    public Task<OpenNapRoomPresence> OpenNapRoomMembers(string endpoint, string nick, string password, string room,
        CancellationToken token)
    {
        if (!OpenNapWire.Atom(room)) throw new FormatException(I18n.Diagnostic("Enter a valid OpenNap room name.", "d342551daabf"));
        return UseOpenNap(endpoint, nick, password, TimeSpan.FromSeconds(27), async (stream, _, operation) =>
        {
            var tracker = new OpenNapRoomTracker(room);
            await OpenNapWire.Write(stream, 400, room, operation);
            using var read = CancellationTokenSource.CreateLinkedTokenSource(operation);
            read.CancelAfter(TimeSpan.FromSeconds(6));
            try
            {
                for (int packet = 0; packet < 1024; packet++)
                {
                    var frame = await OpenNapWire.Read(stream, read.Token);
                    if (frame.Code == 404 && !tracker.Joined) throw new IOException(I18n.Diagnostic("The OpenNap server has refused to join the room.", "002c1fc69124"));
                    bool wasComplete = tracker.ListComplete;
                    tracker.Apply(frame);
                    if (tracker.ListComplete && tracker.HasTopic) break;
                    if (!wasComplete && tracker.ListComplete) read.CancelAfter(TimeSpan.FromMilliseconds(500));
                }
            }
            catch (OperationCanceledException) when (!operation.IsCancellationRequested && read.IsCancellationRequested) { }
            if (!tracker.Joined) throw new IOException(I18n.Diagnostic("The OpenNap server did not acknowledge the room entry.", "cad0c8e7b172"));
            return tracker.Snapshot();
        }, token);
    }

    internal async Task<T> UseOpenNap<T>(string endpoint, string nick, string password, TimeSpan limit,
        Func<Stream, OpenNapClient.Connect, CancellationToken, Task<T>> action, CancellationToken token,
        Action<RouteServiceChoice>? routeOpened = null)
    {
        if (!OpenNapEndpoint.TryParse(endpoint, defaultPort: 0, out var server))
            throw new FormatException(I18n.Diagnostic("Enter OpenNap endpoint as hostname:Port or IPv4:Port.", "fba65b982ad4"));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        deadline.CancelAfter(limit);
        if (server.Address is { } address && IPAddress.IsLoopback(address))
        {
            routeOpened?.Invoke(new("local", "Local service (loopback)"));
            var peer = new IPEndPoint(address, server.Port);
            return await Run(ct => OpenNapClient.Loopback(peer, ct), OpenNapClient.Loopback);
        }
        return await UseProtectedLegacyTransport((transport, route) =>
        {
            routeOpened?.Invoke(route);
            return server.Address is { } numeric
                ? Run(ct => transport.OpenPeer(new IPEndPoint(numeric, server.Port), ct), transport.OpenPeer)
                : Run(ct => transport.OpenTarget(server.Host, server.Port, ct), transport.OpenPeer);
        }, deadline.Token);

        async Task<T> Run(Func<CancellationToken, Task<Stream>> openServer, OpenNapClient.Connect connect)
        {
            using var handshake = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            handshake.CancelAfter(TimeSpan.FromSeconds(20));
            await using var stream = await openServer(handshake.Token);
            await OpenNapClient.Login(stream, nick, password, handshake.Token);
            return await action(stream, connect, deadline.Token);
        }
    }

    private Task<T> UseProtectedLegacyTcp<T>(IPEndPoint server, Func<OpenNapClient.Connect, Task<T>> action, CancellationToken token) =>
        IPAddress.IsLoopback(server.Address) ? action(OpenNapClient.Loopback) :
            UseProtectedLegacyTransport(transport => action(transport.OpenPeer), token);

    private Task<T> UseProtectedLegacyTransport<T>(Func<Transport, Task<T>> action, CancellationToken token) =>
        UseProtectedLegacyTransport((transport, _) => action(transport), token);

    private async Task<T> UseProtectedLegacyTransport<T>(Func<Transport, RouteServiceChoice, Task<T>> action, CancellationToken token)
    {
        bool hostVpn = AppTunnelHostReady(ReadHostNetwork());
        if (!hostVpn) await AwaitLauncherReadiness(token);
        Lease lease;
        string key;
        RouteServiceChoice choice;
        lock (gate)
        {
            var profile = Ed2kVpnCandidate(hostVpn) ??
                throw new IOException(I18n.Diagnostic("For external legacy connections, a protected VPN route is required.", "5f38d3e5e1ac"));
            choice = new(profile.Id, profile.Id == LauncherWindowsVpn ? hostNetwork?.InterfaceName ?? profile.Name : profile.Name);
            var core = CoreFor(profile);
            key = TransportKey(profile, core);
            lease = Borrow(key, profile, core);
        }
        try
        {
            var transport = await lease.Transport.WaitAsync(token);
            if (!transport.SupportsPeerTcp) throw new IOException(I18n.Diagnostic("The chosen legacy route cannot open a peer TCP.", "20d49ab1060b"));
            return await action(transport, choice);
        }
        finally { Return(key, lease); }
    }
}
