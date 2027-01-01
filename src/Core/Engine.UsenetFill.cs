namespace MultiTunnelDL.Core;

public sealed record NewsSessionUsage(string Host, int Port, string RouteId, int Order, bool Fill, bool Enabled,
    int Limit, int? Reserved, int? Waiting);
public sealed partial class Engine
{
    private sealed class NewsSlotQueue
    {
        internal int Reserved { get; set; }
        internal LinkedList<object> Waiting { get; } = new();
    }

    private readonly Dictionary<string, NewsSlotQueue> newsSlotQueues = new(StringComparer.OrdinalIgnoreCase);
    private TaskCompletionSource newsSlotsChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public NewsFillView[] UsenetFills()
    {
        lock (gate) return state.NewsFills.Select(FillView).ToArray();
    }

    public NewsFillView UsenetFillStatus()
    {
        lock (gate) return state.NewsFills.Count > 0 ? FillView(state.NewsFills[0]) : new(new("", 563, "", "", false), 1, false);
    }

    public NewsFillView ConfigureUsenetFill(string host, int port, string user, string password, string route, int connections)
    {
        lock (gate) return SaveUsenetFill(state.NewsFills.FirstOrDefault()?.Id, host, port, user, password, route, connections, true);
    }

    public NewsFillView SaveUsenetFill(string? id, string host, int port, string user, string password, string route, int connections, bool enabled)
    {
        lock (gate)
        {
            var index = id is null ? -1 : FillIndex(id);
            if (connections is < 1 or > 8) throw new FormatException(I18n.Diagnostic("For the fill server, 1 to 8 connections are possible.", "9ec16ec60d02"));
            if (route is DirectRoute or LauncherWindowsVpn or NativeWindowsRoute or I2pRoute ||
                !state.Profiles.Any(profile => profile.Id == route && SupportsNews(profile)))
                throw new FormatException(I18n.Diagnostic("Select a saved tunnel for the fill server.", "afe3c71a9094"));
            var previous = index < 0 ? null : state.NewsFills[index];
            var server = NewNewsServer(host, port, user, password, route, previous?.Server);
            if (SameNewsHost(state.NewsServer, server.Host) || state.NewsFills.Any(fill => fill.Id != id && SameNewsHost(fill.Server, server.Host)))
                throw new FormatException(I18n.Diagnostic("A news server hostname can only be used once.", "54c124879c76"));
            var fill = new NewsFillSettings(server, connections, enabled, id ?? Guid.NewGuid().ToString("N"));
            if (previous == fill) return FillView(fill);
            List<NewsFillSettings> updated = [.. state.NewsFills];
            if (index < 0) updated.Add(fill);
            else updated[index] = fill;
            SaveFills(updated);
            return FillView(fill);
        }
    }

    public NewsFillView DisableUsenetFill()
    {
        lock (gate)
        {
            if (state.NewsFills.FirstOrDefault() is { Enabled: true } fill)
            {
                List<NewsFillSettings> updated = [.. state.NewsFills];
                updated[0] = fill with { Enabled = false };
                SaveFills(updated);
            }
            return UsenetFillStatus();
        }
    }

    public void RemoveUsenetFill(string id)
    {
        lock (gate)
        {
            List<NewsFillSettings> updated = [.. state.NewsFills];
            updated.RemoveAt(FillIndex(id));
            SaveFills(updated);
        }
    }

    public void MoveUsenetFill(string id, int direction)
    {
        if (direction is not (-1 or 1)) throw new ArgumentOutOfRangeException(nameof(direction));
        lock (gate)
        {
            int from = FillIndex(id);
            int to = from + direction;
            if (to < 0 || to >= state.NewsFills.Count) return;
            List<NewsFillSettings> updated = [.. state.NewsFills];
            (updated[from], updated[to]) = (updated[to], updated[from]);
            SaveFills(updated);
        }
    }

    private int FillIndex(string id)
    {
        int index = state.NewsFills.FindIndex(fill => fill.Id == id);
        return index >= 0 ? index : throw new FormatException(I18n.Diagnostic("The fill server is no longer stored.", "56eebe430065"));
    }

    private static NewsFillView FillView(NewsFillSettings fill) =>
        new(new(fill.Server.Host, fill.Server.Port, fill.Server.User, fill.Server.RouteId, true), fill.Connections, fill.Enabled, fill.Id);

    private void SaveFills(List<NewsFillSettings> updated)
    {
        RequireIdleUsenet();
        var previous = state.NewsFills;
        state.NewsFills = updated;
        try { Storage.Save(state); }
        catch { state.NewsFills = previous; throw; }
        NotifyNewsSlots();
    }

    private void RequireIdleUsenet()
    {
        if (nzbBridges.Count > 0 || state.Jobs.Any(job => job.Kind == "usenet" && running.ContainsKey(job.Id)))
            throw new IOException(I18n.Diagnostic("Pause active Usenet jobs before changing a news server.", "1f1c30f252f3"));
    }

    private static bool SameNewsHost(NewsServer? server, string host) =>
        string.Equals(server?.Host, host, StringComparison.OrdinalIgnoreCase);

    private static NewsServer NewNewsServer(string host, int port, string user, string password, string route, NewsServer? previous)
    {
        host = host.Trim().TrimEnd('.');
        user = user.Trim();
        if (Uri.CheckHostName(host) != UriHostNameType.Dns || !host.Contains('.') || IsOnion(host) || port is < 1 or > 65535 ||
            user.Length is 0 or > 220 || user.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("Check news server hostname, TLS port and user name.", "59e5b5200917"));
        if (password.Length == 0 && previous is not null && SameNewsHost(previous, host) && previous.Port == port && previous.User == user)
            password = previous.Password;
        if (password.Length is 0 or > 220 || password.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("A valid news server password is required.", "0ad061862683"));
        return new(host, port, user, password, route);
    }

    private int NewsLimit(string host) => SameNewsHost(state.NewsServer, host)
        ? Math.Clamp(state.Settings.UsenetConnections, 1, 8)
        : state.NewsFills.FirstOrDefault(entry => SameNewsHost(entry.Server, host)) is { } fill ? Math.Clamp(fill.Connections, 1, 8) : 1;

    public NewsSessionUsage[] UsenetSessionUsage()
    {
        lock (gate) return DescribeNewsSessionUsage(state, newsSlotQueues);
    }

    internal static NewsSessionUsage[] SavedUsenetSessionUsage() => DescribeNewsSessionUsage(Storage.Read(), null);

    private static NewsSessionUsage[] DescribeNewsSessionUsage(State saved, Dictionary<string, NewsSlotQueue>? live)
    {
        var fills = saved.NewsFills.Select((entry, index) => Describe(entry.Server, entry.Connections, index + 2, true, entry.Enabled));
        return saved.NewsServer is { } primary
            ? [Describe(primary, saved.Settings.UsenetConnections, 1, false, true), .. fills] : [.. fills];

        NewsSessionUsage Describe(NewsServer server, int limit, int order, bool fill, bool enabled)
        {
            var counts = live?.GetValueOrDefault(server.Host);
            return new(server.Host, server.Port, server.RouteId, order, fill, enabled, Math.Clamp(limit, 1, 8),
                live is null ? null : counts?.Reserved ?? 0, live is null ? null : counts?.Waiting.Count ?? 0);
        }
    }

    internal async Task<Action> ReserveNewsSlot(string host, CancellationToken token)
    {
        LinkedListNode<object>? waiter = null;
        try
        {
            while (true)
            {
                Task changed;
                lock (gate)
                {
                    token.ThrowIfCancellationRequested();
                    if (!newsSlotQueues.TryGetValue(host, out var queue)) newsSlotQueues.Add(host, queue = new());
                    if (queue.Reserved < NewsLimit(host) && queue.Waiting.First == waiter)
                    {
                        queue.Reserved++;
                        if (waiter is not null) queue.Waiting.Remove(waiter);
                        waiter = null;
                        if (queue.Waiting.Count > 0 && queue.Reserved < NewsLimit(host)) NotifyNewsSlots();
                        int released = 0;
                        return () =>
                        {
                            if (Interlocked.Exchange(ref released, 1) == 0) ReleaseNewsSlot(host);
                        };
                    }
                    waiter ??= queue.Waiting.AddLast(new object());
                    changed = newsSlotsChanged.Task;
                }
                await changed.WaitAsync(token);
            }
        }
        finally
        {
            if (waiter is not null)
            {
                lock (gate)
                {
                    var queue = newsSlotQueues[host];
                    queue.Waiting.Remove(waiter);
                    if (queue.Reserved == 0 && queue.Waiting.Count == 0) newsSlotQueues.Remove(host);
                    NotifyNewsSlots();
                }
            }
        }
    }

    private void ReleaseNewsSlot(string host)
    {
        lock (gate)
        {
            var queue = newsSlotQueues[host];
            queue.Reserved--;
            if (queue.Reserved == 0 && queue.Waiting.Count == 0) newsSlotQueues.Remove(host);
            NotifyNewsSlots();
        }
    }

    private void NotifyNewsSlots()
    {
        newsSlotsChanged.TrySetResult();
        newsSlotsChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private async Task<Usenet.Session> OpenNewsSession(Transport transport, NewsServer server, CancellationToken token,
        DownloadPacer? pacer = null, Action? releaseTransport = null, Action<string>? stage = null)
    {
        stage?.Invoke("slot");
        var releaseSlot = await ReserveNewsSlot(server.Host, token);
        try
        {
            return await Usenet.Connect(transport, server, token, pacer: pacer, stage: stage, release: () =>
            {
                releaseSlot();
                releaseTransport?.Invoke();
            });
        }
        catch { releaseSlot(); throw; }
    }

    private Profile? FillRoute(NewsServer server) => RouteProfiles().FirstOrDefault(profile => profile.Id == server.RouteId &&
        profile.Id is not (LauncherWindowsVpn or NativeWindowsRoute or I2pRoute) && SupportsNews(profile) && TunnelRouteReady(profile));

    internal static bool FillMatchesJob(DownloadItem job, string activeRoute, string fillRoute) =>
        !job.AvoidRoutes.Contains(fillRoute) &&
        (job.RequiredRoute is null && !job.BatchDistinctExit || fillRoute == activeRoute);

    private Usenet.FillSource CreateFillSource(DownloadItem job, Transfer transfer, NewsServer server, int index,
        Action<Usenet.ServerObservation> observe)
    {
        int reported = 0, unavailable = 0;
        return new(Connect, () =>
        {
            if (Interlocked.Exchange(ref reported, 1) == 0)
                lock (gate)
                {
                    RecordUsenetSource(job, server, server.RouteId, fill: true);
                    RecordDecision(job, "usenet-fill", $"Missing articles from {server.Host} geladen.", server.RouteId);
                }
        }, MarkUnavailable);

        void MarkUnavailable(Exception error)
        {
            if (Interlocked.Exchange(ref unavailable, 1) == 0)
            {
                var detail = error is IOException ? error.Message : Outcome(error);
                lock (gate) RecordDecision(job, "usenet-fill-unavailable", $"{server.Host}: {detail}", server.RouteId);
            }
        }

        async Task<Usenet.Session?> Connect(CancellationToken token)
        {
            if (Volatile.Read(ref unavailable) != 0) return null;
            observe(new(index, Usenet.ServerEvent.Connecting));
            Lease? lease = null;
            string key = "";
            try
            {
                lock (gate)
                {
                    var route = FillRoute(server);
                    if (route is null || !FillMatchesJob(job, transfer.ProfileId, server.RouteId))
                        throw new IOException(I18n.Diagnostic("The fill server does not have a released tunnel for this job.", "a211793e1447"));
                    var core = CoreFor(route);
                    key = TransportKey(route, core);
                    lease = Borrow(key, route, core);
                    (transfer.FillRoutes ??= []).Add(route.Id);
                }
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(90));
                var transport = await lease.Transport.WaitAsync(deadline.Token);
                var fillPacer = transfer.Pacer.ForSource("usenet", server.RouteId);
                var session = await OpenNewsSession(transport, server, token, fillPacer, () => { fillPacer.Dispose(); Return(key, lease); });
                observe(new(index, Usenet.ServerEvent.Connected, OpenedPath: transport.OpenedPath));
                return session;
            }
            catch (Exception error) when (!token.IsCancellationRequested && ProbeError(error))
            {
                if (lease is not null) Return(key, lease);
                var (code, reply) = Usenet.ServerFailure(error);
                observe(new(index, Usenet.ServerEvent.Failure, reply, lease is null ? "nntp-route-unavailable" : code));
                MarkUnavailable(error);
                return null;
            }
            catch
            {
                if (lease is not null) Return(key, lease);
                throw;
            }
        }
    }
}
