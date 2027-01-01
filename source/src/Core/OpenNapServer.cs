using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record OpenNapShare(string Name, long Size, string Hash, int Bitrate = 0, int Frequency = 0, int Seconds = 0);
public sealed record OpenNapUploadOptions(int PerUser = 2, int RateKiB = 0)
{
    internal void Validate()
    {
        if (PerUser is < 1 or > 8 || RateKiB is < 0 or > 100000)
            throw new FormatException(I18n.Diagnostic("Choose 1 to 8 uploads per user and 0 to 100,000 KiB/s.", "712397a99859"));
    }
}

public sealed record OpenNapUploadReceipt(string File, string Md5, long Size, long Offset, long BytesSent, string Outcome,
    DateTimeOffset StartedAt, DateTimeOffset FinishedAt)
{
    public string? Id { get; init; }
    public string? User { get; init; }
    public DateTimeOffset? RequestedAt { get; init; }
    public DateTimeOffset? AcceptedAt { get; init; }
    public int? SlotLimit { get; init; }
    public int? VerifiedBlocks { get; init; }
    public int? VerificationBlockSize { get; init; }
    public long? RejectedBlockOffset { get; init; }
}

public sealed record OpenNapReservedUpload(string Id, string User, string File, long Size,
    DateTimeOffset RequestedAt, DateTimeOffset ExpiresAt);
public sealed record OpenNapActiveUpload(string Id, string User, string File, long Size, long Offset, long BytesSent,
    DateTimeOffset StartedAt)
{
    public string? StopReason { get; init; }
}

public sealed record OpenNapStatus(string Address, int ServerPort, int DataPort, int Clients, OpenNapShare[] Shares)
{
    public OpenNapUploadOptions UploadOptions { get; init; } = new();
    public int ActiveUploads { get; init; }
    public long UploadedBytes { get; init; }
    public OpenNapUploadReceipt[] RecentUploads { get; init; } = [];
    public OpenNapReservedUpload[] ReservedUploads { get; init; } = [];
    public OpenNapActiveUpload[] Transfers { get; init; } = [];
    public long UploadLimitRejections { get; init; }
}

internal sealed class OpenNapServer : IAsyncDisposable
{
    private const string LocalNick = "MultiTunnelDL";
    private const int MaximumReceipts = 32;
    private sealed record Entry(OpenNapShare File, string? Path = null, DateTime? Written = null,
        OpenNapFileVerification? Verification = null,ShareOrigin? Approval=null);
    private sealed record UploadTicket(string Id, OpenNapShare File, DateTimeOffset RequestedAt, DateTimeOffset ExpiresAt);
    private sealed class UploadTransfer(UploadTicket ticket, Session requester, Entry entry, long offset, DateTimeOffset startedAt,
        CancellationTokenSource stop)
    {
        internal long Sent;
        internal Session Requester { get; } = requester;
        internal Entry CatalogEntry { get; } = entry;
        internal Task StopTask { get; private set; } = Task.CompletedTask;
        private string? stopReason;
        internal string? StopReason => Volatile.Read(ref stopReason);

        internal bool RequestStop(string reason)
        {
            if (stopReason is not null) return false;
            Volatile.Write(ref stopReason, reason);
            StopTask = stop.CancelAsync();
            return true;
        }

        internal OpenNapActiveUpload View() => new(ticket.Id, Requester.Nick, ticket.File.Name, ticket.File.Size,
            offset, Interlocked.Read(ref Sent), startedAt) { StopReason = StopReason };
    }
    private readonly CancellationTokenSource stop = new();
    private readonly TcpListener index;
    private readonly TcpListener data;
    private readonly string password;
    private readonly Task accepting;
    private readonly ConcurrentDictionary<string, Session> sessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Entry> local = new(StringComparer.OrdinalIgnoreCase);
    private readonly object catalogGate = new();
    private readonly ConcurrentDictionary<long, Task> active = new();
    private long serial;
    private readonly DownloadPacer uploadPacer;
    private readonly Action<OpenNapUploadReceipt[]>? recordUploads;
    private OpenNapUploadOptions options;
    private readonly object uploadLogGate = new();
    private readonly Queue<OpenNapUploadReceipt> receipts = [];
    private readonly Dictionary<string, UploadTransfer> transfers = [];
    private long uploadLimitRejections;
    private long uploadedBytes;

    internal OpenNapServer(IPAddress address, int serverPort, int dataPort, string password,
        OpenNapUploadOptions? upload = null, DownloadPacer? sharedPacer = null, Action<OpenNapUploadReceipt[]>? recordUploads = null)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork || address.Equals(IPAddress.Any) ||
            address.Equals(IPAddress.Broadcast) || address.GetAddressBytes()[0] >= 224)
            throw new FormatException(I18n.Diagnostic("Select a specific IPv4 address of the local interface.", "7cef421833d5"));
        if ((!IPAddress.IsLoopback(address) || password.Length > 0) && !OpenNapWire.Atom(password))
            throw new FormatException(I18n.Diagnostic("Enter an access code with 1 to 64 allowed characters.", "2390cc1467c3"));
        if (serverPort is < 0 or > 65535 || dataPort is < 0 or > 65535)
            throw new FormatException(I18n.Diagnostic("Select an OpenNap port between 0 and 65535.", "51dafc0e5209"));
        options = upload ?? new();
        options.Validate();
        uploadPacer = new(sharedPacer);
        uploadPacer.Set(options.RateKiB);
        this.password = password;
        this.recordUploads = recordUploads;
        index = new(address, serverPort);
        data = new(address, dataPort);
        try
        {
            index.Start(32);
            data.Start(16);
        }
        catch
        {
            index.Stop();
            data.Stop();
            stop.Dispose();
            uploadPacer.Dispose();
            throw;
        }
        accepting = Task.Run(() => Task.WhenAll(Accept(index, ServeIndex), Accept(data, ServeFile), ExpireReservations()));
    }

    internal string InstanceId { get; } = Guid.NewGuid().ToString("N");
    private IPEndPoint Index => (IPEndPoint)index.LocalEndpoint;
    private IPEndPoint Data => (IPEndPoint)data.LocalEndpoint;
    internal OpenNapListenerPlan StartupPlan() => new(Index.Address.ToString(), Index.Port, Data.Port, password, Volatile.Read(ref options));
    internal OpenNapStatus Status()
    {
        lock (uploadLogGate) return new(Index.Address.ToString(), Index.Port, Data.Port, sessions.Count,
            local.Values.Select(entry => entry.File).OrderBy(file => file.Name).ToArray())
        {
            UploadOptions = Volatile.Read(ref options), ActiveUploads = transfers.Count,
            UploadedBytes = Interlocked.Read(ref uploadedBytes), RecentUploads = receipts.Reverse().ToArray(),
            ReservedUploads = sessions.Values.SelectMany(session => session.Reservations()).OrderBy(ticket => ticket.RequestedAt).ToArray(),
            Transfers = transfers.Values.Select(transfer => transfer.View()).OrderBy(transfer => transfer.StartedAt).ToArray(),
            UploadLimitRejections = Interlocked.Read(ref uploadLimitRejections)
        };
    }

    internal void ChangeUploadOptions(OpenNapUploadOptions replacement)
    {
        replacement.Validate();
        uploadPacer.Set(replacement.RateKiB);
        Volatile.Write(ref options, replacement);
    }

    internal async Task<OpenNapShare> AddFile(string path, CancellationToken token)
    {
        path = Path.GetFullPath(path);
        string name = Path.GetFileName(path);
        if (!OpenNapWire.Name(name)) throw new FormatException(I18n.Diagnostic("The filename must be displayable in Latin-1 for OpenNap.", "160201b15ccd"));
        var entry = await ReadSharedFile(path, name, token);
        var file = entry.File;
        OpenNapUploadReceipt[] revoked;
        lock (catalogGate)
        {
            if (local.Count >= 1000 && !local.ContainsKey(name)) throw new IOException(I18n.Diagnostic("The OpenNap release catalogue is full.", "c4ab1a9387a4"));
            local.TryGetValue(name, out var previous);
            local[name] = entry;
            revoked = previous is null ? [] : RevokeFile(previous);
        }
        RecordReceipts(revoked);
        return file;
    }

    internal string SharedPath(string name) => local.TryGetValue(name, out var entry) && IsCurrent(entry)
        ? entry.Path! : throw new IOException(I18n.Diagnostic("The file is no longer unchanged in the OpenNap catalogue.", "e59a444a218f"));

    internal async Task<(OpenNapShare File, bool Owned)> AddRelayFile(string path, CancellationToken token)
    {
        path = Path.GetFullPath(path);
        string name = Path.GetFileName(path);
        if (!OpenNapWire.Name(name)) throw new FormatException(I18n.Diagnostic("The filename cannot be displayed for OpenNap.", "aae82d6b4108"));
        if (local.TryGetValue(name, out var found))
        {
            if (found.Path == path && IsCurrent(found)) return (found.File, false);
            throw new IOException(I18n.Diagnostic("In the OpenNap server, this file name is already assigned.", "ddcf6acdec70"));
        }
        var entry = await ReadSharedFile(path, name, token);
        var share = entry.File;
        lock (catalogGate)
        {
            if (local.TryGetValue(name, out var existing) && existing.Path == path && IsCurrent(existing)) return (existing.File, false);
            if (local.Count >= 1000 || !local.TryAdd(name, entry))
                throw new IOException(I18n.Diagnostic("The OpenNap name is already assigned or the catalogue is full.", "ec63e7ffd9b2"));
        }
        return (share, true);
    }

    private static async Task<Entry> ReadSharedFile(string path, string name, CancellationToken token)
    {
        await using var input = LocalShareFiles.Open(path);
        var written = File.GetLastWriteTimeUtc(input.SafeFileHandle);
        var verification = await OpenNapFileVerification.Read(input, token);
        return new(new(name, input.Length, verification.Md5), path, written, verification);
    }

    internal bool HasRelayFile(string path, OpenNapShare file) => local.TryGetValue(file.Name, out var current) &&
        current.File == file && current.Path == path && IsCurrent(current);

    internal void RemoveRelayFile(string path, OpenNapShare file)
    {
        OpenNapUploadReceipt[] revoked;
        lock (catalogGate)
        {
            if (!local.TryGetValue(file.Name, out var current) || current.File != file || current.Path != path ||
                !local.TryRemove(new KeyValuePair<string, Entry>(file.Name, current))) return;
            revoked = RevokeFile(current);
        }
        RecordReceipts(revoked);
    }

    internal ShareOrigin[] ApprovedEntries()=>local.Values.Select(e=>e.Approval).OfType<ShareOrigin>().ToArray();

    internal async Task<Action> PrepareApprovedEntries(string[] paths,ShareOrigin origin,CancellationToken token)
    {
        var entries=new List<Entry>();
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var path in paths)
        {
            token.ThrowIfCancellationRequested();
            string name=Path.GetFileName(path);
            if(!OpenNapWire.Name(name)||!names.Add(name))throw new FormatException(I18n.Diagnostic("Invalid or duplicate OpenNap name.", "642091fa2e64"));
            entries.Add((await ReadSharedFile(path,name,token).ConfigureAwait(false)) with {Approval=origin});
        }
        return ()=>
        {
            lock(catalogGate)
            {
                token.ThrowIfCancellationRequested();
                if(local.Count+entries.Count>1000||entries.Any(e=>local.ContainsKey(e.File.Name)||!IsCurrent(e)))
                    throw new IOException(I18n.Diagnostic("OpenNap file modified, catalog full or name occupied.", "bebfc1ac9e57"));
                foreach(var e in entries)local[e.File.Name]=e;
            }
        };
    }

    internal int RevokeApprovedEntries(string id)=>RevokeWhere(e=>e.Approval?.Id==id);

    internal int RevokeSharingScope(string jobId,Func<string,bool> match)=>
        RevokeWhere(e=>e.Approval?.JobId==jobId || e.Path!=null && match(e.Path));

    private int RevokeWhere(Func<Entry,bool> filter)
    {
        var receipts=new List<OpenNapUploadReceipt>();
        int removed=0;
        lock(catalogGate)
        {
            foreach(var pair in local.Where(p=>filter(p.Value)).ToArray())
            {
                if(!local.TryRemove(pair))continue;
                removed++;
                receipts.AddRange(RevokeFile(pair.Value));
            }
        }
        if(receipts.Count>0)RecordReceipts(receipts.ToArray());
        return removed;
    }

    internal bool RemoveFile(string name)
    {
        OpenNapUploadReceipt[] revoked;
        lock (catalogGate)
        {
            if (!local.TryRemove(name, out var entry)) return false;
            revoked = RevokeFile(entry);
        }
        RecordReceipts(revoked);
        return true;
    }

    internal bool CancelReservation(string id)
    {
        foreach (var session in sessions.Values)
        {
            if (session.CancelReservation(id) is not { } ticket) continue;
            RecordReceipts([ReservationReceipt(ticket, session.Nick, "operator-cancelled")]);
            return true;
        }
        return false;
    }

    internal bool StopUpload(string id)
    {
        lock (uploadLogGate) return transfers.TryGetValue(id, out var activeUpload) && activeUpload.RequestStop("operator-stopped");
    }

    private OpenNapUploadReceipt[] RevokeFile(Entry entry)
    {
        StopAffectedUploads(transfer => ReferenceEquals(transfer.CatalogEntry, entry), "revoked");
        return sessions.Values.Select(session => session.RevokeReservation(entry.File) is { } ticket
            ? ReservationReceipt(ticket, session.Nick, "revoked") : null).OfType<OpenNapUploadReceipt>().ToArray();
    }

    private void StopAffectedUploads(Func<UploadTransfer, bool> filter, string reason)
    {
        lock (uploadLogGate)
            foreach (var transfer in transfers.Values.Where(filter)) transfer.RequestStop(reason);
    }

    private async Task ExpireReservations()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        try
        {
            while (await timer.WaitForNextTickAsync(stop.Token))
            {
                var now = DateTimeOffset.UtcNow;
                RecordReceipts(sessions.Values.SelectMany(session => session.TrimReservations(now)
                    .Select(ticket => ReservationReceipt(ticket, session.Nick, "reservation-expired"))).ToArray());
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    private static OpenNapUploadReceipt ReservationReceipt(UploadTicket ticket, string user, string outcome,
        int? limit = null, long offset = 0) =>
        new(ticket.File.Name, ticket.File.Hash, ticket.File.Size, offset, 0, outcome, ticket.RequestedAt, DateTimeOffset.UtcNow)
        { Id = ticket.Id, User = user, RequestedAt = ticket.RequestedAt, SlotLimit = limit };

    private void RecordReceipts(OpenNapUploadReceipt[] batch)
    {
        if (batch.Length == 0) return;
        lock (uploadLogGate)
        {
            foreach (var receipt in batch.TakeLast(MaximumReceipts))
            {
                if (receipts.Count == MaximumReceipts) receipts.Dequeue();
                receipts.Enqueue(receipt);
            }
        }
        recordUploads?.Invoke(batch);
    }

    private async Task Accept(TcpListener listener, Func<TcpClient, CancellationToken, Task> serve)
    {
        try
        {
            while (true)
            {
                var client = await listener.AcceptTcpClientAsync(stop.Token);
                if (active.Count >= 64) { client.Dispose(); continue; }
                long id = Interlocked.Increment(ref serial);
                var task = Run(client, serve);
                active[id] = task;
                _ = task.ContinueWith(completed => active.TryRemove(id, out _), CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (SocketException) when (stop.IsCancellationRequested) { }
    }

    private async Task Run(TcpClient client, Func<TcpClient, CancellationToken, Task> serve)
    {
        using (client)
        {
            client.NoDelay = true;
            try { await serve(client, stop.Token); }
            catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
        }
    }

    private sealed class Session(string nick, Stream stream, IPAddress address, ushort port, string speed)
    {
        internal readonly string Nick = nick;
        internal readonly IPAddress Address = address;
        internal readonly ushort Port = port;
        internal readonly string Speed = speed;
        internal readonly ConcurrentDictionary<string, Entry> Shares = new(StringComparer.OrdinalIgnoreCase);
        internal readonly ConcurrentDictionary<string, byte> Rooms = new(StringComparer.OrdinalIgnoreCase);
        internal readonly ConcurrentDictionary<string, byte> Hotlist = new(StringComparer.OrdinalIgnoreCase);
        private readonly SemaphoreSlim output = new(1);
        private readonly object uploadGate = new();
        private readonly Dictionary<string, UploadTicket> tickets = new(StringComparer.OrdinalIgnoreCase);
        private int uploading;

        internal bool OfferFile(OpenNapShare file, int limit, out UploadTicket[] expired)
        {
            lock (uploadGate)
            {
                var now = DateTimeOffset.UtcNow;
                expired = RemoveReservations(now);
                if (tickets.TryGetValue(file.Name, out var existing) && existing.File == file) return true;
                if (uploading + tickets.Count >= limit && existing is null) return false;
                tickets[file.Name] = new(Guid.NewGuid().ToString("N"), file, now, now.AddMinutes(2));
                return true;
            }
        }

        internal (UploadTicket? Ticket, string? Rejected) ClaimFile(OpenNapShare file, int limit)
        {
            lock (uploadGate)
            {
                if (!tickets.Remove(file.Name, out var ticket)) return (null, null);
                if (ticket.File != file) return (ticket, "revoked");
                if (ticket.ExpiresAt <= DateTimeOffset.UtcNow) return (ticket, "reservation-expired");
                if (uploading >= limit) return (ticket, "limit-changed");
                uploading++;
                return (ticket, null);
            }
        }

        internal UploadTicket[] TrimReservations(DateTimeOffset? now = null)
        {
            lock (uploadGate) return RemoveReservations(now);
        }

        private UploadTicket[] RemoveReservations(DateTimeOffset? until)
        {
            var expired = tickets.Values.Where(ticket => until is null || ticket.ExpiresAt <= until).ToArray();
            foreach (var ticket in expired) tickets.Remove(ticket.File.Name);
            return expired;
        }

        internal OpenNapReservedUpload[] Reservations()
        {
            var now = DateTimeOffset.UtcNow;
            lock (uploadGate) return tickets.Values.Where(ticket => ticket.ExpiresAt > now)
                .Select(ticket => new OpenNapReservedUpload(ticket.Id, Nick, ticket.File.Name, ticket.File.Size,
                    ticket.RequestedAt, ticket.ExpiresAt)).ToArray();
        }

        internal UploadTicket? RevokeReservation(OpenNapShare file)
        {
            lock (uploadGate)
            {
                if (!tickets.TryGetValue(file.Name, out var ticket) || ticket.File != file) return null;
                tickets.Remove(file.Name);
                return ticket;
            }
        }

        internal UploadTicket? CancelReservation(string id)
        {
            lock (uploadGate)
            {
                var ticket = tickets.Values.SingleOrDefault(item => item.Id == id);
                if (ticket is null || ticket.ExpiresAt <= DateTimeOffset.UtcNow) return null;
                tickets.Remove(ticket.File.Name);
                return ticket;
            }
        }

        internal void ReleaseFile() { lock (uploadGate) uploading--; }

        internal async Task Send(ushort code, string body, CancellationToken token)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            await output.WaitAsync(deadline.Token);
            try { await OpenNapWire.Write(stream, code, body, deadline.Token); }
            finally { output.Release(); }
        }
    }

    private async Task ServeIndex(TcpClient client, CancellationToken token)
    {
        var stream = client.GetStream();
        using var loginTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        loginTimeout.CancelAfter(TimeSpan.FromSeconds(10));
        var login = await OpenNapWire.Read(stream, loginTimeout.Token);
        var fields = OpenNapWire.Fields(login.Body);
        if (login.Code is not (2 or 6) || fields.Length < 5 || !OpenNapWire.Atom(fields[0]) ||
            fields[0].Equals(LocalNick, StringComparison.OrdinalIgnoreCase) ||
            !ushort.TryParse(fields[2], out var port) ||
            (password.Length > 0 && !CryptographicOperations.FixedTimeEquals(
                Encoding.Latin1.GetBytes(fields[1]), Encoding.Latin1.GetBytes(password))))
        {
            await OpenNapWire.Write(stream, 0, "Login rejected", token);
            return;
        }
        var address = ((IPEndPoint)client.Client.RemoteEndPoint!).Address;
        string speed = byte.TryParse(fields[4], out var rate) && rate <= 10 ? fields[4] : "0";
        var session = new Session(fields[0], stream, address, port, speed);
        if (!sessions.TryAdd(session.Nick, session))
        {
            await OpenNapWire.Write(stream, 0, "Nickname in use", token);
            return;
        }
        try
        {
            await session.Send(3, "guest@multitunneldl.local", token);
            await session.Send(214, "1 0 0", token);
            await NotifyHotlists(session, online: true, token);
            while (true)
            {
                var frame = await OpenNapWire.Read(stream, token);
                await Dispatch(session, frame, token);
            }
        }
        finally
        {
            sessions.TryRemove(new KeyValuePair<string, Session>(session.Nick, session));
            if (!token.IsCancellationRequested) StopAffectedUploads(transfer => ReferenceEquals(transfer.Requester, session), "session-ended");
            RecordReceipts(session.TrimReservations().Select(ticket => ReservationReceipt(ticket, session.Nick,
                token.IsCancellationRequested ? "cancelled" : "session-ended")).ToArray());
            if (!token.IsCancellationRequested)
            {
                await NotifyHotlists(session, online: false, token);
                foreach (string room in session.Rooms.Keys)
                    await Broadcast(room, 407, $"{room} {session.Nick} {session.Shares.Count} {session.Speed}", token);
            }
        }
    }

    private async Task Dispatch(Session sender, OpenNapWire.Frame frame, CancellationToken token)
    {
        var parts = OpenNapWire.Fields(frame.Body);
        switch (frame.Code)
        {
            case 100 when parts.Length >= 3 && OpenNapWire.Name(parts[0]) && OpenNapWire.Hash(parts[1]) &&
                long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var size):
                if (sender.Shares.Count < 1000 || sender.Shares.ContainsKey(parts[0]))
                    sender.Shares[parts[0]] = new(new(parts[0], size, parts[1], OpenNapWire.MediaValue(parts, 3),
                        OpenNapWire.MediaValue(parts, 4), OpenNapWire.MediaValue(parts, 5)));
                break;
            case 102 when parts.Length == 1:
                sender.Shares.TryRemove(parts[0], out _);
                break;
            case 110:
                sender.Shares.Clear();
                break;
            case 200:
                await Search(sender, parts, token);
                break;
            case 203 when parts.Length == 2:
                await Locate(sender, parts[0], parts[1], token);
                break;
            case 500 when parts.Length == 2:
                if (sender.Port != 0 && sessions.TryGetValue(parts[0], out var uploader) && uploader.Port == 0 &&
                    uploader.Shares.TryGetValue(parts[1], out var pushed))
                    await uploader.Send(501, $"""{sender.Nick} {OpenNapWire.Address(sender.Address)} {sender.Port} {OpenNapWire.Quote(pushed.File.Name)} {pushed.File.Hash} {sender.Speed}""", token);
                else await sender.Send(206, frame.Body, token);
                break;
            case 205 when parts.Length >= 2:
                if (sessions.TryGetValue(parts[0], out var recipient))
                    await TrySend(recipient, 205, sender.Nick + frame.Body.TrimStart()[parts[0].Length..], token);
                break;
            case 207 or 208 when parts.Length == 1 && OpenNapWire.Atom(parts[0]):
                await AddHotlist(sender, parts[0], token);
                break;
            case 303 when parts.Length == 1:
                sender.Hotlist.TryRemove(parts[0], out _);
                break;
            case 211 when parts.Length == 1 && OpenNapWire.Atom(parts[0]):
                await Browse(sender, parts[0], token);
                break;
            case 400 when parts.Length == 1 && OpenNapWire.Atom(parts[0]) && sender.Rooms.Count < 24:
                string joined = parts[0];
                if (!sender.Rooms.TryAdd(joined, 0)) break;
                await sender.Send(405, joined, token);
                await sender.Send(410, joined, token);
                foreach (var member in Room(joined))
                    await sender.Send(408, $"{joined} {member.Nick} {member.Shares.Count} {member.Speed}", token);
                await sender.Send(409, joined, token);
                await Broadcast(joined, 406, $"{joined} {sender.Nick} {sender.Shares.Count} {sender.Speed}", token);
                break;
            case 401 when parts.Length == 1 && sender.Rooms.TryRemove(parts[0], out _):
                await sender.Send(401, parts[0], token);
                await Broadcast(parts[0], 407, $"{parts[0]} {sender.Nick} {sender.Shares.Count} {sender.Speed}", token);
                break;
            case 402 when parts.Length >= 2 && parts[0].Length < frame.Body.Length && sender.Rooms.ContainsKey(parts[0]):
                string message = frame.Body.TrimStart()[parts[0].Length..].TrimStart();
                if (message.Length <= 2000 && !message.Any(char.IsControl))
                    await Broadcast(parts[0], 403, $"{parts[0]} {sender.Nick} {message}", token);
                break;
            case 214:
                await sender.Send(214, $"{sessions.Count} {local.Count + sessions.Values.Sum(peer => peer.Shares.Count)} 0", token);
                break;
            case 617:
                foreach (var channel in sessions.Values.SelectMany(peer => peer.Rooms.Keys)
                    .GroupBy(room => room, StringComparer.OrdinalIgnoreCase).Take(150))
                    await sender.Send(618, $"{channel.Key} {channel.Count()}", token);
                await sender.Send(617, "", token);
                break;
        }
    }

    private async Task AddHotlist(Session sender, string nick, CancellationToken token)
    {
        if (sender.Hotlist.Count >= 100 && !sender.Hotlist.ContainsKey(nick))
        {
            await sender.Send(302, nick, token);
            return;
        }
        sender.Hotlist.TryAdd(nick, 0);
        await sender.Send(301, nick, token);
        if (nick.Equals(LocalNick, StringComparison.OrdinalIgnoreCase))
            await sender.Send(209, $"{LocalNick} 10", token);
        else if (sessions.TryGetValue(nick, out var online))
            await sender.Send(209, $"{online.Nick} {online.Speed}", token);
    }

    private Task NotifyHotlists(Session member, bool online, CancellationToken token) =>
        Task.WhenAll(sessions.Values.Where(peer => peer.Hotlist.ContainsKey(member.Nick))
            .Select(peer => TrySend(peer, online ? (ushort)209 : (ushort)210,
                online ? $"{member.Nick} {member.Speed}" : member.Nick, token)));

    private async Task Browse(Session sender, string nick, CancellationToken token)
    {
        IEnumerable<Entry> entries;
        if (nick.Equals(LocalNick, StringComparison.OrdinalIgnoreCase)) entries = local.Values.Where(IsCurrent);
        else if (sessions.TryGetValue(nick, out var peer)) entries = peer.Shares.Values;
        else
        {
            await sender.Send(210, nick, token);
            return;
        }
        foreach (var entry in entries.OrderBy(item => item.File.Name, StringComparer.OrdinalIgnoreCase).Take(100))
            await sender.Send(212, $"{nick} {FileFields(entry.File)}", token);
        await sender.Send(213, nick, token);
    }

    private static string FileFields(OpenNapShare file) => FormattableString.Invariant(
        $"{OpenNapWire.Quote(file.Name)} {file.Hash} {file.Size} {file.Bitrate} {file.Frequency} {file.Seconds}");

    private IEnumerable<Session> Room(string room) => sessions.Values.Where(peer => peer.Rooms.ContainsKey(room));
    private Task Broadcast(string room, ushort code, string body, CancellationToken token) =>
        Task.WhenAll(Room(room).Select(peer => TrySend(peer, code, body, token)));

    private static async Task TrySend(Session session, ushort code, string body, CancellationToken token)
    {
        try { await session.Send(code, body, token); }
        catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
    }

    private async Task Search(Session sender, string[] parts, CancellationToken token)
    {
        List<string> terms = [];
        int limit = 50;
        for (int i = 0; i + 1 < parts.Length; i++)
        {
            if (parts[i].Equals("MAX_RESULTS", StringComparison.OrdinalIgnoreCase) && int.TryParse(parts[i + 1], out int requested))
                limit = Math.Clamp(requested, 1, 100);
            if (i + 2 < parts.Length && parts[i].Equals("FILENAME", StringComparison.OrdinalIgnoreCase) &&
                parts[i + 1].Equals("CONTAINS", StringComparison.OrdinalIgnoreCase))
                terms.Add(parts[i + 2]);
        }
        if (terms.Count > 0)
        {
            var hosted = local.Values.Where(IsCurrent).Select(entry => (entry, LocalNick, Index.Address, "10"));
            var attached = sessions.Values.Where(peer => peer != sender).SelectMany(peer => peer.Shares.Values
                .Select(entry => (entry, peer.Nick, peer.Address, peer.Speed)));
            foreach (var (entry, nick, address, speed) in hosted.Concat(attached).Where(item =>
                terms.All(term => item.entry.File.Name.Contains(term, StringComparison.OrdinalIgnoreCase))).Take(limit))
            {
                var file = entry.File;
                await sender.Send(201, FormattableString.Invariant(
                    $"{FileFields(file)} {nick} {OpenNapWire.Address(address)} {speed}"), token);
            }
        }
        await sender.Send(202, "", token);
    }

    private async Task Locate(Session sender, string nick, string name, CancellationToken token)
    {
        if (nick.Equals(LocalNick, StringComparison.OrdinalIgnoreCase) && local.TryGetValue(name, out var file) && IsCurrent(file))
        {
            int uploadLimit = Volatile.Read(ref options).PerUser;
            UploadTicket[] expired = [];
            bool reserved;
            lock (catalogGate)
            {
                if (!local.TryGetValue(name, out var current) || !ReferenceEquals(file, current)) file = null;
                reserved = file is not null && sender.OfferFile(file.File, uploadLimit, out expired);
            }
            RecordReceipts(expired.Select(ticket => ReservationReceipt(ticket, sender.Nick, "reservation-expired")).ToArray());
            if (file is null)
            {
                await sender.Send(206, $"{nick} {OpenNapWire.Quote(name)}", token);
                return;
            }
            if (!reserved)
            {
                Interlocked.Increment(ref uploadLimitRejections);
                await sender.Send(620, FormattableString.Invariant(
                    $"{LocalNick} {OpenNapWire.Quote(name)} {file.File.Size} {uploadLimit}"), token);
                return;
            }
            await Reply(LocalNick, Data.Address, Data.Port, file.File, "10");
        }
        else if (sessions.TryGetValue(nick, out var peer) && peer.Shares.TryGetValue(name, out var remote))
            await Reply(peer.Nick, peer.Address, peer.Port, remote.File, peer.Speed);
        else await sender.Send(206, $"{nick} {OpenNapWire.Quote(name)}", token);

        Task Reply(string owner, IPAddress address, int port, OpenNapShare share, string speed) =>
            sender.Send(204, $"{owner} {OpenNapWire.Address(address)} {port} {OpenNapWire.Quote(share.Name)} {share.Hash} {speed}", token);
    }

    private static bool IsCurrent(Entry entry)
    {
        if (entry.Path is null) return false;
        try
        {
            var info = new FileInfo(LocalShareFiles.ValidatePath(entry.Path));
            return info.Exists && info.Length == entry.File.Size && info.LastWriteTimeUtc == entry.Written;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException) { return false; }
    }

    private async Task ServeFile(TcpClient client, CancellationToken token)
    {
        var stream = client.GetStream();
        using var header = CancellationTokenSource.CreateLinkedTokenSource(token);
        header.CancelAfter(TimeSpan.FromSeconds(10));
        await stream.WriteAsync("1"u8.ToArray(), header.Token);
        byte[] prefix = new byte[3];
        await stream.ReadExactlyAsync(prefix, header.Token);
        if (!prefix.AsSpan().SequenceEqual("GET"u8)) return;
        string request = await ReadGet(stream, header.Token);
        var parts = OpenNapWire.Fields(request);
        if (parts.Length != 3 || !sessions.TryGetValue(parts[0], out var requester) ||
            !requester.Address.Equals(((IPEndPoint)client.Client.RemoteEndPoint!).Address)
            || !local.TryGetValue(parts[1], out var entry) ||
            !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out long offset) || offset > entry.File.Size)
        {
            await stream.WriteAsync("FILE NOT SHARED"u8.ToArray(), header.Token);
            return;
        }
        int slotLimit = Volatile.Read(ref options).PerUser;
        var (ticket, rejected) = requester.ClaimFile(entry.File, slotLimit);
        if (ticket is null || rejected is not null)
        {
            if (ticket is not null) RecordReceipts([ReservationReceipt(ticket, requester.Nick, rejected!, slotLimit, offset)]);
            await stream.WriteAsync("FILE NOT SHARED"u8.ToArray(), header.Token);
            return;
        }
        var started = DateTimeOffset.UtcNow;
        DateTimeOffset? accepted = null;
        long sent = 0;
        int verifiedBlocks = 0;
        long? rejectedBlock = null;
        var verification = entry.Verification!;
        byte[] data = ArrayPool<byte>.Shared.Rent(verification.BlockSize);
        string outcome = "file-unavailable";
        using var upload = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var responseDeadline = CancellationTokenSource.CreateLinkedTokenSource(header.Token, upload.Token);
        var transfer = new UploadTransfer(ticket, requester, entry, offset, started, upload);
        lock (uploadLogGate) transfers.Add(ticket.Id, transfer);
        try
        {
            await using var input = LocalShareFiles.Open(entry.Path!);
            if (!SessionPresent() || !Available() || input.Length != entry.File.Size ||
                File.GetLastWriteTimeUtc(input.SafeFileHandle) != entry.Written)
            {
                outcome = !SessionPresent() ? "session-ended" : !Available() ? "revoked" : "file-changed";
                await stream.WriteAsync("FILE NOT SHARED"u8.ToArray(), responseDeadline.Token);
                return;
            }
            long blockOffset = offset - offset % verification.BlockSize;
            int inside = (int)(offset - blockOffset);
            int blockLength = offset < entry.File.Size ? await ReadBlock(input, blockOffset) : 0;
            if (blockLength < 0) return;
            outcome = "transfer-error";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(OpenNapWire.Number(entry.File.Size)), responseDeadline.Token);
            accepted = DateTimeOffset.UtcNow;
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(upload.Token);
            while (sent < entry.File.Size - offset)
            {
                while (inside < blockLength)
                {
                    int length = Math.Min(uploadPacer.ReadSize(65536), blockLength - inside);
                    await uploadPacer.Pace(length, upload.Token);
                    if (!SessionPresent()) { outcome = "session-ended"; return; }
                    if (!Available()) { outcome = "revoked"; return; }
                    idle.CancelAfter(TimeSpan.FromSeconds(15));
                    await stream.WriteAsync(data.AsMemory(inside, length), idle.Token);
                    idle.CancelAfter(Timeout.InfiniteTimeSpan);
                    inside += length;
                    sent += length;
                    Interlocked.Exchange(ref transfer.Sent, sent);
                    Interlocked.Add(ref uploadedBytes, length);
                }
                if (sent == entry.File.Size - offset) break;
                blockOffset += blockLength;
                inside = 0;
                blockLength = await ReadBlock(input, blockOffset);
                if (blockLength < 0) return;
            }
            outcome = offset == 0 ? "full-file-sent" : sent > 0 ? "range-sent" : "offset-at-end";
        }
        catch (OperationCanceledException)
        {
            outcome = transfer.StopReason ?? (token.IsCancellationRequested ? "cancelled" : "timed-out");
            throw;
        }
        catch (Exception error) when (accepted is null && error is (UnauthorizedAccessException or FormatException))
        { outcome = "file-unavailable"; }
        catch (Exception error) when (outcome == "transfer-error" && error is (IOException or SocketException))
        { outcome = "peer-disconnected"; }
        finally
        {
            ArrayPool<byte>.Shared.Return(data, clearArray: true);
            lock (uploadLogGate) transfers.Remove(ticket.Id);
            try { await transfer.StopTask; }
            finally
            {
                requester.ReleaseFile();
                if (sent < entry.File.Size - offset && transfer.StopReason is { } reason) outcome = reason;
                var receipt = new OpenNapUploadReceipt(entry.File.Name, entry.File.Hash, entry.File.Size, offset, sent, outcome,
                    started, DateTimeOffset.UtcNow)
                {
                    Id = ticket.Id, User = requester.Nick, RequestedAt = ticket.RequestedAt, AcceptedAt = accepted, SlotLimit = slotLimit,
                    VerifiedBlocks = verifiedBlocks, VerificationBlockSize = verification.BlockSize, RejectedBlockOffset = rejectedBlock
                };
                RecordReceipts([receipt]);
            }
        }

        async Task<int> ReadBlock(FileStream input, long start)
        {
            if (!SessionPresent() || !Available())
            {
                outcome = !SessionPresent() ? "session-ended" : "revoked";
                return -1;
            }
            int length = (int)Math.Min(verification.BlockSize, entry.File.Size - start);
            input.Position = start;
            try { await input.ReadExactlyAsync(data.AsMemory(0, length), upload.Token); }
            catch (IOException) { outcome = "file-unavailable"; throw; }
            if (!verification.Check(start, data.AsSpan(0, length)))
            {
                outcome = "file-changed";
                rejectedBlock = start;
                if (accepted is null) await stream.WriteAsync("FILE NOT SHARED"u8.ToArray(), responseDeadline.Token);
                return -1;
            }
            verifiedBlocks++;
            return length;
        }

        bool Available() => local.TryGetValue(entry.File.Name, out var current) && ReferenceEquals(entry, current);
        bool SessionPresent() => sessions.TryGetValue(requester.Nick, out var current) && ReferenceEquals(requester, current);
    }

    private static async Task<string> ReadGet(Stream stream, CancellationToken token)
    {
        byte[] one = new byte[1];
        var result = new StringBuilder();
        int quotes = 0;
        while (result.Length < 512)
        {
            using var gap = CancellationTokenSource.CreateLinkedTokenSource(token);
            // The original GET request has no terminator. A short idle period ends the decimal offset.
            if (quotes == 2 && char.IsAsciiDigit(result[^1])) gap.CancelAfter(TimeSpan.FromMilliseconds(200));
            try { if (await stream.ReadAsync(one, gap.Token) == 0 || one[0] == '\n') break; }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { break; }
            if (one[0] == '"') quotes++;
            result.Append((char)one[0]);
        }
        return result.ToString();
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync().ConfigureAwait(false);
        index.Stop();
        data.Stop();
        await accepting.ConfigureAwait(false);
        try { await Task.WhenAll(active.Values).ConfigureAwait(false); }
        finally
        {
            uploadPacer.Dispose();
            stop.Dispose();
        }
    }
}
