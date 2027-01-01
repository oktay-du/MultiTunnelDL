using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using MultiTunnelDL.Core;

internal static class DeliveryChecks
{
    internal static async Task Run(string directory)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(65));
        var token = deadline.Token;
        using var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start();
        int late = ((IPEndPoint)reservation.LocalEndpoint).Port;
        reservation.Stop();
        await using var first = new OpenNapServer(IPAddress.Loopback, 0, 0, "");
        await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
        var left = Save("A", first.Status().ServerPort, "#shared", "bridgeA", true);
        var right = Save("B", late, "#shared", "bridgeB", true);
        var isolated = Save("Private", first.Status().ServerPort, "#private", "bridgeSolo", false);
        string store = Path.Combine(directory, "delivery-journal.bin");
        await using var watcher = await Peer(first.Status().ServerPort, "watcher", "#shared");
        var queued = engine.QueueChatMessage("later also in the second network");
        await Frame(watcher, 403, "later also");
        await Until(() => engine.DeliveryMessages().Single(m => m.Id == queued.Id).Delivery is
            [{ Target: var ack, State: "Confirmed" }, { Target: var wait, State: "Waiting" }] && ack == left && wait == right);
        var reopened = new DeliveryHub(store);
        Require(reopened.Messages().Single(m => m.Id == queued.Id).Delivery.Count(d => d.State == "Waiting") == 1,
            "open goal survives loading the journal");
        Require(!Encoding.UTF8.GetString(File.ReadAllBytes(store)).Contains("later", StringComparison.Ordinal), "DPAPI-Journal");

        await using var second = new OpenNapServer(IPAddress.Loopback, late, 0, "");
        await using var listener = await Peer(late, "listener", "#shared");
        await Frame(listener, 403, "later also");
        await Until(() => engine.DeliveryMessages().Single(m => m.Id == queued.Id).Delivery.All(d => d.State == "Confirmed"));
        Require(engine.DeliveryMessages().Count(m => m.Content == queued.Content) == 1, "Echo remains a message");

        await OpenNapWire.Write(watcher, 402, "#shared vom Legacy-Netz", token);
        Require((await Frame(listener, 403, "from the legacy network")).Body.Contains("[OpenNap watcher]", StringComparison.Ordinal),
            "Source of incoming public contribution received");
        await Until(() => engine.DeliveryMessages().Any(m => m.Content == "from the legacy network" &&
            m.Sender == "watcher" && m.Delivery is [{ State: "Confirmed" }]));
        Require(engine.DeliveryMessages().Count(m => m.Content == "from the legacy network") == 1, "Forwarding without echo duplicate");

        await using var privatePeer = await Peer(first.Status().ServerPort, "privatewatch", "#private");
        await OpenNapWire.Write(privatePeer, 402, "#private nur privat", token);
        await Until(() => engine.DeliveryMessages().Any(m => m.Content == "Only private" && m.Origin == isolated));
        Require(engine.DeliveryMessages().Single(m => m.Content == "Only private") is { Public: false, Delivery.Length: 0 },
            "Single room remains isolated");
        var privateSend = engine.QueueChatMessage("Only here answers", isolated);
        Require(privateSend.Delivery is [{ Target: var destination }] && destination == isolated, "Response only to the selected network");
        await Frame(privatePeer, 403, "Only here answers");

        string path = Path.Combine(directory, "resumed-file.txt");
        await File.WriteAllTextAsync(path, "Testdatei", token);
        var file = await engine.QueueFilePublication(path, null, token);
        Require(file.Delivery.Length == 0, "No file destination yet");
        engine.EnsureFileDeliveryTargets();
        await Until(() => engine.DeliveryMessages().Single(m => m.Id == file.Id).Delivery.Length == 2);
        var local = engine.OpenNapStart("127.0.0.1", 0, 0, "");
        var endpoint = $"127.0.0.1:{local.ServerPort}";
        await Until(() => engine.OpenNapView()?.Shares.Any(s => s.Name == "resumed-file.txt") == true);
        Require((await engine.SearchOpenNap(endpoint, "checker", "", "resumed-file", token)).Length == 1,
            "File is published at the later server start");
        engine.CancelFilePublication(file.Id);
        await Until(() => engine.OpenNapView()?.Shares.Length == 0);

        engine.ConfigureOpenNapAutoStart(true);
        Require(new DeliveryHub(store).Listener?.IndexPort == local.ServerPort, "OpenNap listeners permanently stored");
        await engine.OpenNapStop();
        await Until(() => engine.OpenNapView()?.ServerPort == local.ServerPort);
        engine.ConfigureOpenNapAutoStart(false);
        Require(new DeliveryHub(store).Listener is null, "OpenNap autostart can be disabled");

        var relays = new DeliveryHub(Path.Combine(directory, "pseudonym.bin"));
        var source = new RelayTarget("test", "Alias", "IRC", "", "#pub", "bridge", "", "", "", true, true, false, true);
        relays.Save(source);
        relays.SetRunning(true);
        relays.Incoming(source, "secret-nick", "1", "eins", null, false);
        var stored = new DeliveryHub(Path.Combine(directory, "pseudonym.bin"));
        stored.Incoming(source, "secret-nick", "2", "zwei", null, false);
        var aliases = stored.Messages().Select(message => message.RelayAlias).Distinct().ToArray();
        Require(aliases is [{ Length: > 5 }] && RelayText.For(stored.Messages()[0], "OpenNap")
            .Contains(aliases[0]!, StringComparison.Ordinal), "Pseudonym remains stable after restart");
        await ModernIrc(token);
        await Matrix(token);
        Console.WriteLine("DeliveryHub persisted pending targets, caught up after endpoint recovery, merged echoes, kept private rooms isolated and republished a file. Matrix IDs and idempotent send checked.");
        return;

        string Save(string name, int port, string room, string nick, bool share) =>
            engine.SaveDeliveryTarget(new("", name, "OpenNap", $"127.0.0.1:{port}", room, nick, "", "", "", share, true, true));

        async Task<Stream> Peer(int port, string user, string room)
        {
            var stream = await OpenNapClient.Loopback(new(IPAddress.Loopback, port), token);
            await OpenNapClient.Login(stream, user, "", token);
            await OpenNapWire.Write(stream, 400, room, token);
            await Frame(stream, 405, room);
            return stream;
        }

        async Task<OpenNapWire.Frame> Frame(Stream stream, ushort code, string text)
        {
            while (true)
            {
                var f = await OpenNapWire.Read(stream, token);
                if (f.Code == code && f.Body.Contains(text, StringComparison.Ordinal)) return f;
            }
        }

        async Task Until(Func<bool> condition)
        {
            while (!condition()) await Task.Delay(80, token);
        }
    }

    private static async Task ModernIrc(CancellationToken token)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var address = (IPEndPoint)listener.LocalEndpoint;
        await using var local = await OpenNapClient.Loopback(address, session.Token);
        using var tcp = await listener.AcceptTcpClientAsync(session.Token);
        await using var remote = tcp.GetStream();
        using var input = new StreamReader(remote, leaveOpen: true);
        await using var output = new StreamWriter(remote, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true, NewLine = "\r\n" };
        var target = new RelayTarget("irc", "IRC", "IRC", address.ToString(), "#room", "mine", "", "", "", true, true, true);
        var sender = Channel.CreateUnbounded<RelayPacket>();
        var delivery = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var inputMessage = new TaskCompletionSource<RelayInput>(TaskCreationOptions.RunContinuationsAsynchronously);
        string id = Guid.NewGuid().ToString("N");
        string line = $"Hello [MTDL] :{id}]";
        var adapter = LegacyRelay.Run(local, target, sender.Reader, () => sender.Writer.TryWrite(new(id, line)),
            inMessage => { if (!inMessage.Own) inputMessage.TrySetResult(inMessage); },
            (key, proof) => { if (key == id) delivery.TrySetResult(proof); }, session.Token);
        await Check("CAP LS 302");
        await Check("NICK mine");
        await Check("USER mine 0 * :MultiTunnelDL");
        await output.WriteLineAsync(":server CAP * LS :echo-message message-tags account-tag");
        await Check("CAP REQ :echo-message message-tags account-tag");
        await output.WriteLineAsync(":server CAP mine ACK :echo-message message-tags account-tag");
        await Check("CAP END");
        await output.WriteLineAsync(":server 001 mine :Welcome");
        await Check("JOIN #room");
        await output.WriteLineAsync(":mine!u@host JOIN :#room");
        await Check("MODE #room");
        await output.WriteLineAsync(":server 324 mine #room +nt");
        await Check("PRIVMSG #room :" + line);
        await output.WriteLineAsync("@msgid=actual-echo;account=mine :mine!u@host PRIVMSG #room :" + line);
        await output.WriteLineAsync("@msgid=one;account=actual-account :display!u@host PRIVMSG #room :Gruppenbeitrag");
        Require(await delivery.Task.WaitAsync(token) == "actual-echo", "IRCv3 server echo confirmed");
        Require(await inputMessage.Task.WaitAsync(token) is { Sender: "actual-account", Id: "one" }, "IRCv3 Account and Message ID");
        session.Cancel();
        try { await adapter; }
        catch (OperationCanceledException) { }

        async Task Check(string expected)
        {
            Require(await input.ReadLineAsync(token) == expected, "IRC-Protokollzeile " + expected);
        }
    }

    private static async Task Matrix(CancellationToken token)
    {
        using var stopped = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var handler = new TestMatrix();
        using var http = new HttpClient(handler);
        var outgoing = Channel.CreateUnbounded<RelayPacket>();
        var receipt = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var incoming = new TaskCompletionSource<RelayInput>(TaskCreationOptions.RunContinuationsAsynchronously);
        var checkpoints = new List<string>();
        string id = Guid.NewGuid().ToString("N");
        var target = new RelayTarget("matrix", "Matrix", "Matrix", "https://fixture.invalid", "!case:example",
            "@user:example", "fake-test-token", "", "", true, true, true);
        var task = MatrixRelay.Run(http, target, outgoing.Reader, () => outgoing.Writer.TryWrite(new(id, "Test")),
            message => incoming.TrySetResult(message), (key, result) => { if (key == id) receipt.TrySetResult(result); },
            "saved-cursor", cursor => checkpoints.Add(cursor), stopped.Token);
        Require(await receipt.Task.WaitAsync(token) == "$sent" && handler.Sends.Single().EndsWith(id, StringComparison.Ordinal),
            "idempotent matrix delivery with server event ID");
        Require(await incoming.Task.WaitAsync(token) is { Sender: "@other:example", Id: "$received" }, "Matrix origin ID");
        stopped.Cancel();
        try { await task; }
        catch (OperationCanceledException) { }
        Require(checkpoints.Contains("saved-cursor") && checkpoints.Contains("cursor-after"), "Matrix Sync Continues After Connection Failure");
    }

    private sealed class TestMatrix : HttpMessageHandler
    {
        internal readonly List<string> Sends = [];
        private int sync;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Require(request.Headers.Authorization?.Parameter == "fake-test-token", "Matrix authentication");
            string path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/whoami", StringComparison.Ordinal)) return Json("{\"user_id\":\"@user:example\"}");
            if (path.EndsWith("/m.room.encryption", StringComparison.Ordinal)) return Json("{\"errcode\":\"M_NOT_FOUND\"}", HttpStatusCode.NotFound);
            if (path.EndsWith("/m.room.join_rules", StringComparison.Ordinal)) return Json("{\"join_rule\":\"public\"}");
            if (path.Contains("/send/", StringComparison.Ordinal))
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                Require(body.RootElement.GetProperty("body").GetString() == "Test", "Matrix payload");
                Sends.Add(path);
                return Json("{\"event_id\":\"$sent\"}");
            }
            if (Interlocked.Increment(ref sync) == 1)
                return Json("{\"next_batch\":\"first\",\"rooms\":{\"join\":{\"!case:example\":{}}}}");
            if (sync == 2)
            {
                Require(request.RequestUri.Query.Contains("since=saved-cursor", StringComparison.Ordinal), "Take over previous cursors");
                return Json("{\"next_batch\":\"cursor-after\",\"rooms\":{\"join\":{\"!case:example\":{\"timeline\":{\"events\":[{\"type\":\"m.room.message\",\"event_id\":\"$received\",\"sender\":\"@other:example\",\"content\":{\"msgtype\":\"m.text\",\"body\":\"Hallo\"}}]}}}}}");
            }
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException("End of the matrix fixture.");
        }

        private static HttpResponseMessage Json(string text, HttpStatusCode code = HttpStatusCode.OK) =>
            new(code) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
    }

    private static void Require(bool result, string action)
    {
        if (!result) throw new InvalidOperationException("Failed notification: " + action);
    }
}
