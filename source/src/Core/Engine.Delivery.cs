using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private readonly DeliveryHub delivery = new(Path.Combine(Storage.Root, "delivery-journal.bin"));
    private readonly object deliveryRuntime = new();
    private Task? deliveryWorker;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string File, string Target), CancellationTokenSource> pendingPublications = new();

    public bool DeliveryRunning() => delivery.Running;
    public RelayTargetView[] DeliveryTargets() => delivery.Views();
    public RelayMessage[] DeliveryMessages() => delivery.Messages();
    public void SetDeliveryRunning(bool running)
    {
        delivery.SetRunning(running);
        if (running) InitializeDeliveryRuntime();
    }

    public void EnsureFileDeliveryTargets()
    {
        var existing = delivery.Targets();
        if (!existing.Any(target => target.Kind == "file-opennap"))
            SaveDeliveryTarget(new("bf2bd24cb28644d4acc1234c77734d83", "Own OpenNap server",
                "file-opennap", "", "", "", "", "", "", false, false, true));
        if (!existing.Any(target => target.Kind == "file-torrent"))
            SaveDeliveryTarget(new("98094af666a349ed99749842bbc14466", "Public BitTorrent",
                "file-torrent", "", "", "", "", "", "", false, false, true));
    }

    public RouteServiceChoice[] DeliveryRoutes()
    {
        lock (gate) return [new("", "Automatically protected"), new(LauncherWindowsVpn, "Windows VPN with program filter"),
            .. state.Profiles.Where(p => p.Enabled).Select(p => new RouteServiceChoice(p.Id, p.Name))];
    }

    public void InitializeDeliveryRuntime()
    {
        lock (deliveryRuntime)
        {
            if (deliveryWorker is not null || !delivery.Running && delivery.Listener is null) return;
            delivery.ResetFiles();
            deliveryWorker = Task.Run(() => RunDelivery(lifetime.Token));
        }
    }

    public string SaveDeliveryTarget(RelayTarget target)
    {
        target = target with
        {
            Id = target.Id.Length == 0 ? Guid.NewGuid().ToString("N") : target.Id,
            Name = target.Name.Trim(), Address = target.Address.Trim(), Room = target.Room.Trim(), User = target.User.Trim()
        };
        if (!Guid.TryParseExact(target.Id, "N", out _) || target.Name.Length is < 1 or > 100 || target.Name.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("Enter a valid target name.", "7c32000ca4b7"));
        if (target.Kind is "Matrix" or "file-matrix")
        {
            if (!Uri.TryCreate(target.Address, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps ||
                url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0 ||
                !target.Room.StartsWith('!') || target.Room.Length > 255 || target.Room.Any(char.IsWhiteSpace) ||
                target.Secret.Length == 0 && !delivery.Views().Any(view => view.Id == target.Id && view.HasSecret))
                throw new FormatException(I18n.Diagnostic("The matrix requires an HTTPS home server, a room ID (!...), and an access token.", "06f9e2554c18"));
        }
        else if (target.Kind is "IRC" or "OpenNap")
        {
            if (!IPEndPoint.TryParse(target.Address, out var endpoint) || endpoint.AddressFamily != AddressFamily.InterNetwork ||
                endpoint.Port == 0 || !OpenNapWire.Atom(target.User) || !OpenNapWire.Atom(target.Room))
                throw new FormatException(I18n.Diagnostic("IPv4:Port, enter a valid name and a valid space.", "80995044d8df"));
            if (target.Kind == "IRC" && target.Room[0] is not ('#' or '!'))
                throw new FormatException(I18n.Diagnostic("Enter IRC channel with # or !.", "7439583c1dfa"));
            if (target.TlsName.Length > 0 && Uri.CheckHostName(target.TlsName) != UriHostNameType.Dns)
                throw new FormatException(I18n.Diagnostic("Provide DNS names for TLS testing.", "c8b579a7a043"));
            if (target.Kind == "OpenNap" && target.Secret.Length > 0 && !OpenNapWire.Atom(target.Secret))
                throw new FormatException(I18n.Diagnostic("The OpenNap access code contains invalid characters.", "4d70f1be0beb"));
        }
        else if (!DeliveryHub.FileTargets.Contains(target.Kind)) throw new FormatException("Unknown destination network.");
        if (target.Secret.Length > 2048 || target.Secret.Any(char.IsControl)) throw new FormatException(I18n.Diagnostic("Invalid access token.", "d6976d91e324"));
        return delivery.Save(target);
    }

    public void RemoveDeliveryTarget(string id) => delivery.Remove(id);

    public RelayMessage QueueChatMessage(string text, string? room = null, string[]? targets = null)
    {
        text = text.Trim();
        if (!RelayText.Compatible(text)) throw new FormatException(I18n.Diagnostic("Enter up to 280 characters. Multibyte characters shorten the common limit.", "a414dedfdc50"));
        var entry = delivery.Enqueue(text, "chat", room, targets);
        SetDeliveryRunning(true);
        return entry;
    }

    public async Task<RelayMessage> QueueFilePublication(string path, string[]? targets, CancellationToken token)
    {
        path = Path.GetFullPath(path);
        if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException(I18n.Diagnostic("Select a single existing file.", "af070e239810"));
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        string hash = Convert.ToHexString(await SHA256.HashDataAsync(input, token));
        RelayMessage entry;
        lock(gate)
        {
            RequireSharingPath(path);
            entry=delivery.Enqueue(path,"file",null,targets,hash);
        }
        SetDeliveryRunning(true);
        return entry;
    }

    public bool CancelFilePublication(string id)
    {
        if (delivery.RemoveFile(id) is not { } removed) return false;
        foreach (var item in pendingPublications.Where(item => item.Key.File == id))
        {
            try { item.Value.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        foreach (var target in removed.Delivery)
            DeletePartial(Path.Combine(Storage.Root, "queued-torrents", id + "-" + target.Target + ".torrent"));
        return true;
    }

    private async Task RunDelivery(CancellationToken token)
    {
        var workers = new Dictionary<string, (RelayTarget Target, CancellationTokenSource Stop, Task Work)>();
        var retryListener = DateTimeOffset.MinValue;
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (DateTimeOffset.UtcNow >= retryListener && delivery.Listener is { } listener && OpenNapView() is null)
                {
                    retryListener = DateTimeOffset.UtcNow.AddSeconds(10);
                    try
                    {
                        lock (gate)
                            if (openNapServer is null && delivery.Listener == listener)
                                OpenNapStart(listener.Address, listener.IndexPort, listener.DataPort, listener.Secret, listener.Upload);
                    }
                    catch (Exception error) when (RelayFailure(error)) { }
                }
                var desired = delivery.Running ? delivery.Targets().Where(target => target.Send || target.Receive).ToArray() : [];
                foreach (var (id, worker) in workers.ToArray())
                {
                    if (desired.Contains(worker.Target) && !worker.Work.IsCompleted) continue;
                    await worker.Stop.CancelAsync();
                    try { await worker.Work; }
                    catch (OperationCanceledException) when (worker.Stop.IsCancellationRequested) { }
                    worker.Stop.Dispose();
                    workers.Remove(id);
                    delivery.Status(id, "Paused");
                }
                foreach (var target in desired)
                {
                    if (workers.ContainsKey(target.Id)) continue;
                    var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
                    workers[target.Id] = (target, stop, Task.Run(() => RunRelayTarget(target, stop.Token), stop.Token));
                }
                await Task.Delay(750, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            foreach (var worker in workers.Values) await worker.Stop.CancelAsync();
            foreach (var worker in workers.Values)
            {
                try { await worker.Work; }
                catch (OperationCanceledException) { }
                finally { worker.Stop.Dispose(); }
            }
        }
    }

    private static bool RelayFailure(Exception error) => error is IOException or SocketException or HttpRequestException or
        AuthenticationException or OperationCanceledException or JsonException or UnauthorizedAccessException or FormatException or ArgumentException;

    private async Task RunRelayTarget(RelayTarget target, CancellationToken token)
    {
        if (DeliveryHub.FileTargets.Contains(target.Kind))
        {
            await RunFileDelivery(target, token);
            return;
        }
        int delay = 3;
        while (!token.IsCancellationRequested)
        {
            try
            {
                delivery.Status(target.Id, "Connected");
                await ChatSession(() => delay = 3);
            }
            catch (Exception error) when (RelayFailure(error))
            {
                if (token.IsCancellationRequested) return;
                delivery.Status(target.Id, "Waiting for connection · " + RelayFailureText(error));
            }
            try { await Task.Delay(TimeSpan.FromSeconds(delay), token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            delay = Math.Min(delay * 2, 60);
        }

        async Task ChatSession(Action online)
        {
            using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
            if (target.Kind == "Matrix") session.CancelAfter(TimeSpan.FromMinutes(10));
            var channel = Channel.CreateBounded<RelayPacket>(1);
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            (string Id, TaskCompletionSource<string> Receipt)? awaiting = null;
            var gate = new object();
            var network = Connect();
            var writer = Write();
            await Task.WhenAny(network, writer);
            await session.CancelAsync();
            channel.Writer.TryComplete();
            await Task.WhenAll(network, writer);

            void Ready()
            {
                online();
                delivery.Status(target.Id, "Related");
                ready.TrySetResult();
            }

            void Acknowledge(string id, string proof)
            {
                lock (gate)
                    if (awaiting is { } current && current.Id == id)
                        current.Receipt.TrySetResult(proof);
            }

            void Receive(RelayInput line) => delivery.Incoming(target, line.Sender, line.Id, line.Text, line.Transaction, line.Own);

            async Task Connect()
            {
                if (target.Kind is "Matrix" or "file-matrix")
                {
                    await WithRelayTransport(target.Route, session.Token, transport =>
                        MatrixRelay.Run(transport.Client, target, channel.Reader, Ready, Receive, Acknowledge,
                            delivery.Cursor(target.Id), cursor => delivery.Cursor(target, cursor), session.Token));
                    return;
                }
                var endpoint = IPEndPoint.Parse(target.Address);
                if (IPAddress.IsLoopback(endpoint.Address) && target.Route.Length == 0)
                {
                    await using var connection = await OpenNapClient.Loopback(endpoint, session.Token);
                    await LegacyRelay.Run(connection, target, channel.Reader, Ready, Receive, Acknowledge, session.Token);
                }
                else await WithRelayTransport(target.Route, session.Token, async transport =>
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(18));
                    await using var connection = await transport.OpenTarget(endpoint.Address.ToString(), endpoint.Port, timeout.Token);
                    await LegacyRelay.Run(connection, target, channel.Reader, Ready, Receive, Acknowledge, session.Token);
                });
            }

            async Task Write()
            {
                await ready.Task.WaitAsync(session.Token);
                var writtenWithoutEcho = new HashSet<string>();
                while (true)
                {
                    if (!target.Send || delivery.Pending(target.Id, candidate => !writtenWithoutEcho.Contains(candidate.Id), includeUnconfirmed: true) is not { } entry)
                    {
                        await Task.Delay(700, session.Token);
                        continue;
                    }
                    var key = RelayText.Key(entry.Id);
                    var ack = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                    lock (gate) awaiting = (key, ack);
                    await channel.Writer.WriteAsync(new(key, RelayText.Tag(entry, target.Kind)), session.Token);
                    string proof;
                    try { proof = await ack.Task.WaitAsync(TimeSpan.FromSeconds(35), session.Token); }
                    catch (TimeoutException) { throw new IOException(I18n.Diagnostic("The server has not yet confirmed the message.", "eae546146b73")); }
                    if (proof.StartsWith("irc-pong:", StringComparison.Ordinal))
                    {
                        delivery.Unconfirmed(target.Id, entry.Id);
                        writtenWithoutEcho.Add(entry.Id);
                    }
                    else delivery.Delivered(target.Id, entry.Id, proof);
                    lock (gate) awaiting = null;
                }
            }
        }
    }

    private static string RelayFailureText(Exception error) => error switch
    {
        AuthenticationException => "TLS test failed",
        UnauthorizedAccessException => "Access denied",
        HttpRequestException or SocketException => "Rearing point not reachable",
        OperationCanceledException => "Time limit or route interrupted",
        IOException => error.Message,
        _ => "Data or configuration has been rejected"
    };

    private async Task WithRelayTransport(string id, CancellationToken token, Func<Transport, Task> run)
    {
        bool host = AppTunnelHostReady(ReadHostNetwork());
        if (id.Length == 0 && !host) await AwaitLauncherReadiness(token);
        Lease lease;
        string key;
        lock (gate)
        {
            Profile? profile = id.Length == 0 ? Ed2kVpnCandidate(host) :
                id == LauncherWindowsVpn ? host ? windowsLauncher : null :
                state.Profiles.Find(p => p.Id == id && p.Enabled && !p.TorrentOnly && TunnelRouteReady(p));
            if (profile is null || state.Settings.UnsafeRouting || state.Settings.AllowPhysicalUnderlay)
                throw new IOException(I18n.Diagnostic("The protected path for this goal is currently not available.", "584fc00eeb60"));
            var core = CoreFor(profile);
            key = TransportKey(profile, core);
            lease = Borrow(key, profile, core);
        }
        try { await run(await lease.Transport.WaitAsync(token)); }
        finally { Return(key, lease); }
    }
}
