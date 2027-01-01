using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading.Channels;

namespace MultiTunnelDL.Core;

public sealed record LegacyRoomMessage(long Sequence, string Kind, string Sender, string Text, DateTimeOffset At)
{
    public string? DeliveryId { get; init; }
}
public sealed record LegacyRoomDelivery(string Id, string SessionId, string State, DateTimeOffset QueuedAt, DateTimeOffset UpdatedAt)
{
    public bool Queued => true;
    public string? RouteId { get; init; }
}
public sealed class LegacyRoomDeliveryConflictException(string id) : IOException(I18n.Diagnostic("This shipping identifier already belongs to another message.", "332cf63fd15f"))
{
    public string DeliveryId { get; } = id;
}
public sealed record LegacyRoomSnapshot(string? Id, string Phase, string Detail, string? Room, string? Endpoint,
    string? Nickname, string? Topic, string[] Participants, LegacyRoomMessage[] Messages, long LastSequence)
{
    public long LatestSequence { get; init; }
    public long MissedBeforePage { get; init; }
    public bool HasMore => LastSequence < LatestSequence;
    public RouteServiceChoice? Route { get; init; }
    public LegacyRoomDelivery[] RecentDeliveries { get; init; } = [];
    public static LegacyRoomSnapshot Idle => new(null, "idle", "No chat room open.", null, null, null, null, [], [], 0);
}

public sealed partial class Engine
{
    private enum RoomNetwork { WinMx, Ares }
    private sealed record RoomPost(string Id, byte[] Payload, string Text);
    private sealed record RoomDeliveryEntry(string Fingerprint, LegacyRoomDelivery Receipt);

    private sealed class LegacyRoomSession(RoomNetwork network, string room, IPEndPoint endpoint, string nickname, CancellationTokenSource stop)
    {
        internal RoomNetwork Network { get; } = network;
        internal string Id { get; } = Guid.NewGuid().ToString("N");
        internal string Room { get; } = room;
        internal IPEndPoint Endpoint { get; } = endpoint;
        internal string Nickname { get; } = nickname;
        internal CancellationTokenSource Stop { get; } = stop;
        internal Task Worker { get; set; } = Task.CompletedTask;
        internal string Phase { get; set; } = "connecting";
        internal string Detail { get; set; } = "Connects to the chat server …";
        internal string? Topic { get; set; }
        internal string? WindowsVpnAdapter { get; set; }
        internal RouteServiceChoice? Route { get; set; }
        internal Dictionary<string, RoomDeliveryEntry> Deliveries { get; } = new(StringComparer.Ordinal);
        internal HashSet<string> Participants { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal Queue<LegacyRoomMessage> Messages { get; } = new();
        internal Channel<RoomPost> Outbox { get; } = Channel.CreateBounded<RoomPost>(new BoundedChannelOptions(16) { SingleReader = true });
        internal long Revision { get; set; }
        internal bool Active => Phase is "connecting" or "joined" or "leaving";
    }

    private readonly Dictionary<RoomNetwork, LegacyRoomSession> legacyRooms = [];
    private readonly Dictionary<(RoomNetwork Network, string Session), LegacyRoomDelivery[]> closedRoomDeliveries = [];

    public LegacyRoomSnapshot WinMxChatStatus(long after = 0, int limit = 128) => RoomStatus(RoomNetwork.WinMx, after, limit);
    public LegacyRoomSnapshot AresChatStatus(long after = 0, int limit = 128) => RoomStatus(RoomNetwork.Ares, after, limit);

    private LegacyRoomSnapshot RoomStatus(RoomNetwork network, long after, int limit)
    {
        if (after < 0 || limit is < 1 or > 128)
            throw new FormatException(I18n.Diagnostic("For the chat, specify a valid message position and a limit of 1 to 128.", "8f90f2489721"));
        lock (gate) return legacyRooms.TryGetValue(network, out var session) ? ChatSnapshot(session, after, limit) : LegacyRoomSnapshot.Idle;
    }

    private static LegacyRoomSnapshot ChatSnapshot(LegacyRoomSession session, long after, int limit)
    {
        var page = session.Messages.Where(message => message.Sequence > after).Take(limit).ToArray();
        long cursor = page.LastOrDefault()?.Sequence ?? Math.Min(after, session.Revision);
        return new(session.Id, session.Phase, session.Detail, session.Room, session.Endpoint.ToString(), session.Nickname,
            session.Topic, session.Participants.Order(StringComparer.OrdinalIgnoreCase).ToArray(), page, cursor)
        {
            LatestSequence = session.Revision, Route = session.Route,
            MissedBeforePage = session.Messages.TryPeek(out var earliest) ? Math.Max(0, earliest.Sequence - 1 - after) : 0,
            RecentDeliveries = session.Deliveries.Values.Select(entry => entry.Receipt).OrderByDescending(receipt => receipt.QueuedAt).Take(16).ToArray()
        };
    }

    public LegacyRoomSnapshot JoinWinMxChat(string room)
    {
        room = room.Trim();
        var endpoint = WinMxChatWire.RoomEndpoint(room);
        lock (gate)
        {
            var settings = state.Settings.WinMxWpn;
            if (settings is not { Enabled: true } || !WinMxWpnClient.ValidNickname(settings.Nickname))
                throw new IOException(I18n.Diagnostic("Activate WPN and save a nickname.", "0860ea6d4db4"));
            string nickname = FormattableString.Invariant($"{settings.Nickname}_{RandomNumberGenerator.GetInt32(100000):D5}");
            return StartRoom(RoomNetwork.WinMx, room, endpoint, nickname);
        }
    }

    public LegacyRoomSnapshot JoinAresChat(string link)
    {
        var room = AresLink.Preview(link);
        if (room.Kind != "chatroom" || room.Endpoint is not string address || !IPEndPoint.TryParse(address, out var endpoint) ||
            !Gnutella.PublicPeer(endpoint.Address, endpoint.Port))
            throw new FormatException(I18n.Diagnostic("Select a Ares space link with public IPv4 endpoint.", "ba9ba17937e6"));
        lock (gate)
        {
            var settings = state.Settings.Ares;
            if (settings is not { Enabled: true }) throw new IOException(I18n.Diagnostic("Activate Ares in the connection overview.", "323f1d1747c5"));
            return StartRoom(RoomNetwork.Ares, room.Name, endpoint, settings.Nickname);
        }
    }

    private LegacyRoomSnapshot StartRoom(RoomNetwork network, string room, IPEndPoint endpoint, string nickname)
    {
        RequireNetworkAction(network==RoomNetwork.Ares?"ares":"winmx","chat");
        lifetime.Token.ThrowIfCancellationRequested();
        if (legacyRooms.GetValueOrDefault(network)?.Active == true)
            throw new IOException(I18n.Diagnostic("First leave the currently open chat room.", "d503bd970280"));
        var session = new LegacyRoomSession(network, room, endpoint, nickname,
            CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token));
        if (legacyRooms.GetValueOrDefault(network) is { } old && old.Deliveries.Count > 0)
        {
            if (closedRoomDeliveries.Count >= 6)
                closedRoomDeliveries.Remove(closedRoomDeliveries.MinBy(entry => entry.Value.Max(item => item.UpdatedAt)).Key);
            closedRoomDeliveries[(network, old.Id)] = old.Deliveries.Values.Select(entry => entry.Receipt).ToArray();
        }
        legacyRooms[network] = session;
        session.Worker = Task.Run(() => RunLegacyRoom(session));
        return ChatSnapshot(session, 0, 128);
    }

    public bool SendWinMxChat(string id, string text) => QueueWinMxChat(id, text).Queued;
    public bool SendAresChat(string id, string text) => QueueAresChat(id, text).Queued;

    public LegacyRoomDelivery QueueWinMxChat(string id, string text, string? deliveryId = null) =>
        SendRoomMessage(RoomNetwork.WinMx, id, WinMxChatWire.MessageBody(text), text.Trim(), deliveryId);

    public LegacyRoomDelivery QueueAresChat(string id, string text, string? deliveryId = null) =>
        SendRoomMessage(RoomNetwork.Ares, id, AresChatWire.MessageBody(text), text.Trim(), deliveryId);

    public LegacyRoomDelivery WinMxChatDelivery(string id, string deliveryId) => RoomDelivery(RoomNetwork.WinMx, id, deliveryId);
    public LegacyRoomDelivery AresChatDelivery(string id, string deliveryId) => RoomDelivery(RoomNetwork.Ares, id, deliveryId);

    private LegacyRoomDelivery RoomDelivery(RoomNetwork network, string id, string deliveryId)
    {
        string key = DeliveryKey(deliveryId);
        lock (gate)
        {
            var session = legacyRooms.GetValueOrDefault(network);
            var receipt = session?.Id == id ? session.Deliveries.GetValueOrDefault(key)?.Receipt :
                closedRoomDeliveries.GetValueOrDefault((network, id))?.FirstOrDefault(item => item.Id == key);
            return receipt ?? throw new FileNotFoundException(I18n.Diagnostic("The chat shipping document is not available.", "517bfdd4ae22"));
        }
    }

    private LegacyRoomDelivery SendRoomMessage(RoomNetwork network, string id, byte[] payload, string text, string? deliveryId)
    {
        RequireNetworkAction(network==RoomNetwork.Ares?"ares":"winmx","chat");
        string key = deliveryId is null ? Guid.NewGuid().ToString("N") : DeliveryKey(deliveryId);
        string fingerprint = Convert.ToHexStringLower(SHA256.HashData(payload));
        lock (gate)
        {
            var session = legacyRooms.GetValueOrDefault(network);
            if (session?.Id != id) throw new IOException(I18n.Diagnostic("The chat connection has changed.", "b458c716b1cb"));
            if (session.Deliveries.GetValueOrDefault(key) is { } previous)
                return previous.Fingerprint == fingerprint ? previous.Receipt : throw new LegacyRoomDeliveryConflictException(key);
            if (session.Phase != "joined" || session.Stop.IsCancellationRequested)
                throw new IOException(I18n.Diagnostic("Room access for this chat connection is not confirmed.", "72aa4c1d4aae"));
            if (!session.Outbox.Writer.TryWrite(new(key, payload, text))) throw new IOException(I18n.Diagnostic("The chat shipping is currently busy.", "16516996d6df"));
            if (session.Deliveries.Count >= 128)
                session.Deliveries.Remove(session.Deliveries.Where(item => item.Value.Receipt.State is "written" or "uncertain" or "not-sent")
                    .MinBy(item => item.Value.Receipt.QueuedAt).Key);
            var now = DateTimeOffset.UtcNow;
            var receipt = new LegacyRoomDelivery(key, id, "queued", now, now) { RouteId = session.Route?.Id };
            session.Deliveries.Add(key, new(fingerprint, receipt));
            return receipt;
        }
    }

    private static string DeliveryKey(string id) => Guid.TryParseExact(id, "N", out var parsed) ? parsed.ToString("N") :
        throw new FormatException(I18n.Diagnostic("Enter the 32-digit identifier of the chat sender.", "341996eb52a3"));

    private static void SetRoomDelivery(LegacyRoomSession session, string id, string state)
    {
        var value = session.Deliveries[id];
        session.Deliveries[id] = value with { Receipt = value.Receipt with { State = state, UpdatedAt = DateTimeOffset.UtcNow } };
    }

    public Task<LegacyRoomSnapshot> LeaveWinMxChat(string id) => LeaveRoom(RoomNetwork.WinMx, id);
    public Task<LegacyRoomSnapshot> LeaveAresChat(string id) => LeaveRoom(RoomNetwork.Ares, id);

    private async Task<LegacyRoomSnapshot> LeaveRoom(RoomNetwork network, string id)
    {
        LegacyRoomSession session;
        lock (gate)
        {
            if (legacyRooms.GetValueOrDefault(network) is not { } current || current.Id != id)
                throw new FormatException(I18n.Diagnostic("Specify the current chat connection.", "f003309c0294"));
            session = current;
            CancelRoom(network, "Leave the chat room.");
        }
        await session.Worker;
        lock (gate) return ChatSnapshot(session, 0, 128);
    }

    private void CancelRoom(RoomNetwork network, string detail)
    {
        if (legacyRooms.GetValueOrDefault(network) is not { Active: true } session || session.Stop.IsCancellationRequested) return;
        session.Phase = "leaving";
        session.Detail = detail;
        session.Stop.Cancel();
    }

    private void MonitorLegacyRooms()
    {
        foreach (var (network, session) in legacyRooms)
            if (session is { Active: true, WindowsVpnAdapter: string adapter } &&
                (!AppTunnelHostReady(hostNetwork) || hostNetwork!.AdapterId != adapter))
                CancelRoom(network, "The protected Windows VPN has changed.");
    }

    private async Task RunLegacyRoom(LegacyRoomSession session)
    {
        var token = session.Stop.Token;
        string? error = null;
        try
        {
            using var filter = UseDomainFilter(DomainFilterUse.Torrent);
            await UseProtectedLegacyTransport(async (route, choice) =>
            {
                using var setup = CancellationTokenSource.CreateLinkedTokenSource(token);
                setup.CancelAfter(TimeSpan.FromSeconds(15));
                lock (gate)
                {
                    session.WindowsVpnAdapter = route.WindowsVpnAdapterId;
                    MonitorLegacyRooms();
                }
                setup.Token.ThrowIfCancellationRequested();
                await using var stream = await route.OpenPeer(session.Endpoint, setup.Token);
                ILegacyRoomChannel connection = session.Network == RoomNetwork.WinMx
                    ? await WinMxChatWire.Connect(stream, session.Room, session.Nickname, setup.Token)
                    : await AresChatWire.Connect(stream, session.Nickname, setup.Token);
                lock (gate)
                {
                    token.ThrowIfCancellationRequested();
                    session.Route = choice;
                    session.Phase = "joined";
                    session.Detail = "Space Access Confirmed.";
                }
                var receive = Receive(connection);
                var send = Send(connection);
                try { await await Task.WhenAny(receive, send); }
                finally
                {
                    await session.Stop.CancelAsync();
                    try { await Task.WhenAll(receive, send); }
                    catch (OperationCanceledException) when (session.Stop.IsCancellationRequested) { }
                }
                return true;
            }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception failure) when (failure is IOException or SocketException or InvalidDataException or
            OperationCanceledException or HttpRequestException or UnauthorizedAccessException)
        {
            error = failure switch
            {
                EndOfStreamException => "The chat server has terminated the connection.",
                OperationCanceledException => "The chat connection was not confirmed in the time limit.",
                IOException or InvalidDataException => failure.Message,
                _ => Outcome(failure)
            };
        }
        finally
        {
            lock (gate)
            {
                bool cancelled = session.Phase == "leaving" || lifetime.IsCancellationRequested;
                session.Outbox.Writer.TryComplete();
                foreach (string id in session.Deliveries.Values.Where(entry => entry.Receipt.State == "queued")
                    .Select(entry => entry.Receipt.Id).ToArray()) SetRoomDelivery(session, id, "not-sent");
                session.Participants.Clear();
                session.Phase = error is null || cancelled ? "left" : "failed";
                if (!cancelled) session.Detail = error ?? "Leave the chat room.";
                session.Stop.Dispose();
            }
        }

        async Task Receive(ILegacyRoomChannel connection)
        {
            while (!token.IsCancellationRequested)
                if (await connection.Read(token) is { } frame)
                    lock (gate) ApplyRoomFrame(session, frame);
        }

        async Task Send(ILegacyRoomChannel connection)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            await foreach (var message in session.Outbox.Reader.ReadAllAsync(token))
            {
                token.ThrowIfCancellationRequested();
                lock (gate) SetRoomDelivery(session, message.Id, "writing");
                deadline.CancelAfter(TimeSpan.FromSeconds(12));
                try { await connection.Send(message.Payload, deadline.Token); }
                catch (Exception failure)
                {
                    lock (gate) SetRoomDelivery(session, message.Id, "uncertain");
                    if (failure is OperationCanceledException && !token.IsCancellationRequested && deadline.IsCancellationRequested)
                        throw new IOException(I18n.Diagnostic("The writing process to the chat server has reached its time limit.", "8387cb2247e9"), failure);
                    throw;
                }
                deadline.CancelAfter(Timeout.InfiniteTimeSpan);
                lock (gate)
                {
                    SetRoomDelivery(session, message.Id, "written");
                    AddRoomMessage(session, "sent", session.Nickname, message.Text, message.Id);
                }
            }
        }
    }

    private static void ApplyRoomFrame(LegacyRoomSession session, LegacyRoomFrame frame)
    {
        switch (frame.Kind)
        {
            case "participant":
                if (session.Participants.Count < 2000) session.Participants.Add(frame.Name);
                break;
            case "rename":
                if (session.Participants.Remove(frame.Name)) session.Participants.Add(frame.Text);
                break;
            case "leave":
                session.Participants.Remove(frame.Name);
                break;
            case "topic":
                session.Topic = frame.Text;
                break;
            default:
                if (frame.Kind != "message" || !frame.Name.Equals(session.Nickname, StringComparison.OrdinalIgnoreCase))
                    AddRoomMessage(session, frame.Kind, frame.Name, frame.Text);
                break;
        }
    }

    private static void AddRoomMessage(LegacyRoomSession session, string kind, string sender, string text, string? deliveryId = null)
    {
        if (session.Messages.Count == 128) session.Messages.Dequeue();
        session.Messages.Enqueue(new(++session.Revision, kind, sender, text, DateTimeOffset.UtcNow) { DeliveryId = deliveryId });
    }
}
