using System.Security.Cryptography;
using System.Text;
using MultiTunnelDL.Core;

internal static class LegacyTransfersMemoryChecks
{
    internal static Task Run(string folder) => NzbLoopbackOfflineChecks.WithEmptyStorage(folder, CheckWorkflow);

    private static async Task CheckWorkflow(string folder)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        string[] transferFiles = ["download.part", "fixture-server.met", "discovered.part", "ed2k-mirror.part", "recover-ed2k.part"];
        if (transferFiles.Any(name => Path.Exists(Path.Combine(folder, name))))
            throw new IOException("The offline eD2k test needs free fixture filenames.");
        try { await Ed2kTransferChecks.Run(folder); }
        finally
        {
            foreach (string name in transferFiles) File.Delete(Path.Combine(folder, name));
        }

        var file = Path.Combine(folder, $"mtdl-legacy-{Guid.NewGuid():N}.bin");
        byte[] data = new byte[80 * 1024];
        new Random(67).NextBytes(data);
        await using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write))
            await output.WriteAsync(data, token);
        try
        {
            await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
            var share = (await engine.AddEd2kShares([file], token)).Single();
            Check((await engine.VerifyEd2kShare(file, token)) is { Matches: true, FileParts: 1 } &&
                Engine.SavedEd2kShareLink(file) == share.Link && engine.Ed2kPublicationHistory().Total == 0,
                "Local eD2k checks must use the saved identity without publishing the file.");
            OpenNapFileVerification verification;
            await using (var input = File.OpenRead(file))
                verification = await OpenNapFileVerification.Read(input, token);
            Check(verification.Md5 == Convert.ToHexStringLower(MD5.HashData(data)) &&
                verification.Check(0, data.AsSpan(0, verification.BlockSize)) &&
                verification.Check(verification.BlockSize, data.AsSpan(verification.BlockSize)),
                "OpenNap must verify full and partial blocks of the selected source.");

            var when = File.GetLastWriteTimeUtc(file);
            data[0] ^= 1;
            await File.WriteAllBytesAsync(file, data, token);
            File.SetLastWriteTimeUtc(file, when);
            Check((await Engine.VerifySavedEd2kShare(file, token)) is { Matches: false, FileParts: 1 } &&
                verification.Check(0, data.AsSpan(0, verification.BlockSize)) == false &&
                verification.Check(verification.BlockSize, data.AsSpan(verification.BlockSize)),
                "Changed bytes with the same size and time must fail the local share checks.");
            Console.WriteLine("eD2k and OpenNap local share verification checks passed with changed bytes and unchanged metadata.");
        }
        finally { File.Delete(file); }

        CheckJournal(folder);
    }

    internal static async Task Community(string folder)
    {
        var path = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".bin");
        var left = new RelayTarget("left","Alpha","IRC","192.0.2.10:6667","#main","bot","","","",true,true,true);
        var right = left with { Id="right", Name="Beta", Kind="OpenNap", Room="#two" };
        var isolated = left with { Id="alone", Name="Isolated", Room="#isolated", Public=false };
        var hub = new DeliveryHub(path);
        hub.LocalNote("This stays local");
        hub.Save(left);
        hub.Save(right);
        hub.Save(isolated);
        Check(hub.ChooseHome(left.Id) == left.Id && !hub.Running, "Choosing a room must not start the bridge");
        try { hub.ChooseHome(isolated.Id); throw new Exception("Isolated home accepted"); }
        catch (FormatException) { }
        hub.SetRunning(true);
        hub.Incoming(left,"Alice","event-1","One",null,false);
        hub.Incoming(left,"Alice","event-1","One",null,false);
        var packet = hub.Pending(right.Id)!;
        Check(packet.Delivery is [{ Target:"right" }] && hub.Pending(left.Id)==null &&
            RelayText.For(packet,right.Kind).Contains("Alice") && RelayText.For(packet,right.Kind).Contains("IRC"),
            "Public bridge must preserve attribution and deliver once");
        hub.Incoming(right,"Bob","event-2","One",RelayText.Key(packet.Id),false);
        hub.Incoming(isolated,"Alice","private-1","Private input",null,false);
        hub.Enqueue("Isolated reply","chat",isolated.Id,null);
        hub.Delivered(right.Id,packet.Id,"done");
        Check(hub.Pending(left.Id)==null && hub.Pending(right.Id)==null &&
            hub.Pending(isolated.Id)?.Content=="Isolated reply","No echo loops or crossover");
        var next = new DeliveryHub(path);
        Check(next.HomeRoom=="left" && next.Messages().Count(m=>m.Id==packet.Id)==1 &&
            next.Messages().Where(m=>m.Kind=="local-note" || m.Content=="Private input").All(m=>!m.Public && m.Delivery.Length==0),
            "Isolated notes and inbound messages retained after restart");
        next.Remove("left");
        Check(next.HomeRoom==null,"Removed home cannot survive");
        Check(Engine.PrivateMatrixLink("!local:example.invalid")=="matrix:roomid/local:example.invalid","Handoff");
        foreach (var bad in new[]{"https://example.invalid","!a:example.invalid?join","!../test:example.invalid","!room:example.invalid/path","!x:secret@example.invalid"})
        {
            try { Engine.PrivateMatrixLink(bad); throw new Exception("Unsafe external reference"); }
            catch (FormatException) { }
        }
        await using var engine = ReviewChecks.Start();
        var room = engine.SaveDeliveryTarget(left with { Id="" });
        engine.SaveLocalCommunityNote("private fixture text");
        var summary = engine.SelectCommunityHome(room);
        string json = System.Text.Json.JsonSerializer.Serialize(summary);
        Check(!summary.Running && summary.LocalEntries==1 && summary.PublicTargets.SequenceEqual([room]) &&
            !json.Contains("Alpha") && !json.Contains("private fixture") && !json.Contains("192.0.2.") &&
            !json.Contains("#main"),"Summary leaked room data");
        Console.WriteLine("Two senders, public bridge, isolated room, local fallback, restart and redacted summary.");
    }

    private sealed class PolicyReply(string mode) : HttpMessageHandler
    {
        internal int Writes;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (request.Method != HttpMethod.Get) { Writes++; throw new InvalidOperationException("Unexpected outgoing event"); }
            var path = request.RequestUri!.AbsolutePath;
            bool missing = path.EndsWith("m.room.encryption") && mode != "encrypted";
            string policy = mode == "sync-encrypted" ? "m.room.encryption" : "m.room.join_rules";
            string body = path.EndsWith("/whoami") ? "{\"user_id\":\"@test:example.invalid\"}" :
                path.EndsWith("m.room.encryption") ? (missing ? "{\"errcode\":\"M_NOT_FOUND\"}" : "{}") :
                path.EndsWith("m.room.join_rules") ? (mode=="restricted" ? "{\"join_rule\":\"invite\"}" : "{\"join_rule\":\"public\"}") :
                "{\"next_batch\":\"1\",\"rooms\":{\"join\":{\"!room:example.invalid\":{\"state\":{\"events\":[{\"type\":\""+
                policy+"\"}]}}}}}";
            return Task.FromResult(new HttpResponseMessage(missing ? System.Net.HttpStatusCode.NotFound :
                System.Net.HttpStatusCode.OK){Content = new StringContent(body)});
        }
    }

    internal static async Task MatrixPolicy(string folder)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        foreach (string mode in new[]{"encrypted","restricted","sync-encrypted","missing-content"})
        {
            var target = new RelayTarget("demo","room","Matrix","https://example.invalid","!room:example.invalid","",
                "fake","","",true,true,true);
            var fixture = new PolicyReply(mode);
            using var http = new HttpClient(fixture);
            var queue = System.Threading.Channels.Channel.CreateUnbounded<RelayPacket>();
            queue.Writer.TryWrite(new("test","never transmitted"));
            int ready = 0, received = 0, accepted = 0, cursors = 0;
            try
            {
                await MatrixRelay.Run(http, target,queue.Reader,()=>ready++,_=>received++,(_,_)=>accepted++,
                    "",_=>cursors++,limit.Token);
                throw new Exception("Unsafe room accepted");
            }
            catch (IOException error) when (error.Message.Contains("room", StringComparison.OrdinalIgnoreCase) || error.Message.Contains("Matrix", StringComparison.OrdinalIgnoreCase)) { }
            Check(ready+received+accepted+cursors+fixture.Writes==0 && queue.Reader.TryPeek(out _),
                "Protected room must fail before dispatch, readiness and checkpoint");
        }
        Console.WriteLine("Encrypted, restricted, changed and missing Matrix policies blocked before first dispatch.");
    }

    private static void CheckJournal(string folder)
    {
        string path = Path.Combine(folder, $"mtdl-journal-{Guid.NewGuid():N}.bin");
        try
        {
            var left = new RelayTarget("left", "Left", "IRC", "127.0.0.1:6667", "#public", "left", "", "", "", true, true, true);
            var right = new RelayTarget("right", "Right", "Matrix", "https://fixture.invalid", "!right:fixture.invalid", "right",
                "fixture-token", "", "", true, true, true);
            var personal = left with { Id = "private", Name = "Private", Room = "#private", Public = false };
            var journal = new DeliveryHub(path);
            journal.Save(left);
            journal.Save(right);
            journal.Save(personal);
            journal.SetRunning(true);
            var outgoing = journal.Enqueue("fixture chat", "chat", null, null);
            journal.Unconfirmed(left.Id, outgoing.Id);
            journal.Delivered(right.Id, outgoing.Id, "remote-redacted-receipt");
            var reopened = new DeliveryHub(path);
            Check(reopened.Messages().Single().Delivery is [{ Target: "left", State: "Unconfirmed" },
                { Target: "right", State: "Confirmed", Receipt: "remote-redacted-receipt" }] &&
                reopened.Pending(left.Id) is null && reopened.Pending(left.Id, includeUnconfirmed: true)?.Id == outgoing.Id &&
                !Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains("fixture chat", StringComparison.Ordinal),
                "An unconfirmed message must survive restart and retry separately from the confirmed delivery.");
            reopened.Incoming(left, left.User, "echo", RelayText.For(outgoing, left.Kind), RelayText.Key(outgoing.Id), own: true);
            reopened.Incoming(left, left.User, "echo", RelayText.For(outgoing, left.Kind), RelayText.Key(outgoing.Id), own: true);
            Check(reopened.Messages() is [{ Delivery: [{ State: "Confirmed", Receipt: "echo" }, _] }],
                "The matching echo must confirm the original message once.");
            reopened.Incoming(personal, "guest", "private-reply", "Only in this room", null, own: false);
            Check(reopened.Messages().Single(message => message.Origin == personal.Id) is { Public: false, Delivery.Length: 0 },
                "A private channel must not be bridged.");

            reopened.Save(left with { Receive = false });
            reopened.Incoming(left, "guest", "stale-reply", "Old session after receive was disabled", null, own: false);
            Check(reopened.Messages().All(message => message.Id != "left:stale-reply"),
                "A stale session must not relay messages after its receive setting was disabled.");
            reopened.Cursor(right, "old-cursor");
            reopened.Remove(right.Id);
            reopened.Incoming(right, "guest", "late-reply", "Old session after removal", null, own: false);
            reopened.Cursor(right, "late-cursor");
            reopened.Save(right with { Room = "!new:fixture.invalid" });
            Check(reopened.Messages().All(message => message.Id != "right:late-reply") && reopened.Cursor(right.Id) == "",
                "A removed room must not contribute late messages or leave an unrelated sync cursor.");
            reopened.SetRunning(false);
            reopened.Incoming(personal, "guest", "paused-reply", "Old session after pause", null, own: false);
            Check(reopened.Messages().All(message => message.Id != "private:paused-reply"),
                "Pausing delivery must prevent new messages from a connection that is still closing.");
            Console.WriteLine("Delivery journal persisted confirmations, de-duplicated the echo and ignored stale room sessions.");
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".tmp");
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
