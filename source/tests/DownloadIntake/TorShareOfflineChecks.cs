using System.Security.Cryptography;
using System.Text;
using MultiTunnelDL.Core;

internal static class TorShareOfflineChecks
{
    internal static async Task Run(string folder)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var token = deadline.Token;
        await CheckControlPublication(token);
        FeatureBatchChecks.CheckTorShareSelection(folder);
        string path = Path.Combine(folder, "mtdl-tor-payload-" + Guid.NewGuid().ToString("N") + ".bin");
        try
        {
            byte[] source = new byte[200000];
            new Random(203).NextBytes(source);
            await File.WriteAllBytesAsync(path, source, token);
            var stored = new State { Jobs = [new("test-share", "local file", "") { Status = "Finished", File = path }] };
            var preview = Engine.PreviewTorShare(stored, new("test-share"));
            await using var file = LocalShareFiles.Open(path, randomAccess: true);
            var session = new TorShareSession(preview, file, default, observedUnderlay: "fixture");
            var length = source.LongLength;
            const string request = "GET / HTTP/1.1\r\nRange: bytes=1024-2047\r\n\r\n";
            var partial = TorShareSession.SelectBytes(request, length, "\"fixture\"", head: false);
            using var response = new MemoryStream();
            await session.SendPayload(response, partial, length, token);
            if (!response.ToArray().AsSpan().SequenceEqual(source.AsSpan(1024, 1024)) ||
                session.View() is not { Downloads: 0, CompletedRanges: 1, ActiveTransfers: 0, SentBytes: 1024,
                    CompletedPayloadBytes: 1024, InterruptedTransfers: 0, Coverage.DistinctBytes: 1024 })
                throw new IOException("The completed range must return the requested bytes and record its coverage once.");

            using var interrupted = new FailAfterFirstBlock();
            try
            {
                await session.SendPayload(interrupted, new(0, length), length, token);
                throw new InvalidOperationException("The simulated disconnected recipient was counted as a complete download.");
            }
            catch (IOException error) when (error.Message == FailAfterFirstBlock.Reason) { }
            if (!interrupted.ToArray().AsSpan().SequenceEqual(source.AsSpan(0, 65536)) ||
                session.View() is not { Downloads: 0, CompletedRanges: 1, ActiveTransfers: 0, SentBytes: 66560,
                    CompletedPayloadBytes: 1024, InterruptedPayloadBytes: 65536, InterruptedTransfers: 1, Coverage.DistinctBytes: 1024 })
                throw new IOException("Only successfully written bytes should count toward an interrupted transfer, with coverage kept separate.");

            response.SetLength(0);
            await session.SendPayload(response, new(0, length), length, token);
            if (!response.ToArray().AsSpan().SequenceEqual(source) ||
                session.View() is not { Downloads: 1, CompletedRanges: 1, SentBytes: 266560,
                    CompletedPayloadBytes: 201024, InterruptedPayloadBytes: 65536, InterruptedTransfers: 1,
                    ActiveTransfers: 0, Coverage: { DistinctBytes: 200000, FullyCovered: true, Intervals: 1 } })
                throw new IOException("A successful retry must allow exact total coverage without counting previously sent bytes twice.");

            Storage.Save(stored);
            await using (var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true))
            {
                var finished = session.View() with { State = "stopped", EndReason = "manual-stop", FinishedAt = DateTimeOffset.UtcNow };
                engine.SaveTorShare(finished, "test-route");
                if (Engine.SavedTorShareReceipt(finished.RunId!) is not
                    { EndReason: "manual-stop", RouteId: "test-route", Downloads: 1, CompletedRanges: 1, SentBytes: 266560,
                        CompletedPayloadBytes: 201024, InterruptedPayloadBytes: 65536, InterruptedTransfers: 1,
                        Coverage: { DistinctBytes: 200000, FullyCovered: true } })
                    throw new IOException("The persisted Tor receipt lost the simulated transfer accounting.");
            }
            Console.WriteLine("Tor share offline: exact range bytes, interrupted writes, complete retry, unique coverage and saved receipt passed.");
        }
        finally { File.Delete(path); }
    }

    private static async Task CheckControlPublication(CancellationToken token)
    {
        var id = new string('a', 56);
        var otherId = new string('b', 56);
        const string publish = "ADD_ONION NEW:ED25519-V3 Flags=DiscardPK MaxStreams=4 Port=80,127.0.0.1:12345";
        var wrongEvent = $"650 HS_DESC UPLOADED {otherId} NO_AUTH relay";
        var attempt = $"650 HS_DESC UPLOAD {id} NO_AUTH relay";
        var failed = $"650 HS_DESC FAILED {id} NO_AUTH relay";
        var confirmed = $"650 HS_DESC UPLOADED {id} NO_AUTH relay";
        byte[] cookie = Enumerable.Repeat((byte)0x39, 32).ToArray();
        byte[] serverNonce = Enumerable.Repeat((byte)0x42, 32).ToArray();
        const string challenge = "AUTHCHALLENGE SAFECOOKIE ";
        string? proof = null;
        using var controller = new ControlFixture(command =>
        {
            if (command.StartsWith(challenge, StringComparison.Ordinal))
            {
                byte[] material = [.. cookie, .. Convert.FromHexString(command[challenge.Length..]), .. serverNonce];
                byte[] hash = HMACSHA256.HashData("Tor safe cookie authentication server-to-controller hash"u8, material);
                proof = Convert.ToHexString(HMACSHA256.HashData("Tor safe cookie authentication controller-to-server hash"u8, material));
                return $"250 AUTHCHALLENGE SERVERHASH={Convert.ToHexString(hash)} SERVERNONCE={Convert.ToHexString(serverNonce)}\r\n";
            }
            return command switch
            {
                var value when proof is not null && value == "AUTHENTICATE " + proof => "250 OK\r\n",
                "SETEVENTS HS_DESC" => "250 OK\r\n",
                publish => $"250-ServiceID={id}\r\n{wrongEvent}\r\n{attempt}\r\n{confirmed}\r\n250 OK\r\n{failed}\r\n{confirmed}\r\n",
                _ => throw new IOException("Unexpected command in the simulated Tor controller.")
            };
        });
        using var control = new TorControlSession(controller, controller);
        await control.Authenticate(cookie, token);
        if (await control.Publish(12345, token) != id)
            throw new IOException("The publication must preserve the service ID assigned by the controller.");
        await WatchUntilDisconnect(control, 2);

        using var unrelated = new ControlFixture(command => command switch
        {
            "SETEVENTS HS_DESC" => "250 OK\r\n",
            publish => $"250-ServiceID={id}\r\n250 OK\r\n{wrongEvent}\r\n{attempt}\r\n{failed}\r\n",
            _ => throw new IOException("Unexpected command in the simulated Tor controller.")
        });
        using var unconfirmed = new TorControlSession(unrelated, unrelated);
        await unconfirmed.Publish(12345, token);
        await WatchUntilDisconnect(unconfirmed, 0);

        using var unauthenticated = new ControlFixture(command => command.StartsWith(challenge, StringComparison.Ordinal)
            ? $"250 AUTHCHALLENGE SERVERHASH={new string('0', 64)} SERVERNONCE={Convert.ToHexString(serverNonce)}\r\n"
            : throw new InvalidOperationException("The client sent proof to an unauthenticated controller."));
        using var rejected = new TorControlSession(unauthenticated, unauthenticated);
        try
        {
            await rejected.Authenticate(cookie, token);
            throw new InvalidOperationException("A controller with an invalid SAFECOOKIE proof was accepted.");
        }
        catch (IOException error) when (error.Message.Contains("confirm its identity", StringComparison.Ordinal)) { }
        Console.WriteLine("Tor control offline: SAFECOOKIE challenge, early and late publication events, unrelated events and disconnect passed.");

        async Task WatchUntilDisconnect(TorControlSession session, int expectedConfirmations)
        {
            int confirmations = 0;
            try { await session.Watch(id, () => confirmations++, token); }
            catch (EndOfStreamException) when (confirmations == expectedConfirmations) { return; }
            throw new IOException("The publication watcher must remain active until the control stream disconnects.");
        }
    }

    private sealed class ControlFixture(Func<string, string> reply) : MemoryStream
    {
        private ReadOnlyMemory<byte> response;

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (response.Length != 0 || !buffer.Span.EndsWith("\r\n"u8))
                throw new IOException("The control request must follow the complete previous response.");
            response = Encoding.ASCII.GetBytes(reply(Encoding.ASCII.GetString(buffer.Span[..^2])));
            return ValueTask.CompletedTask;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int length = Math.Min(7, Math.Min(response.Length, buffer.Length));
            response.Span[..length].CopyTo(buffer.Span);
            response = response[length..];
            return ValueTask.FromResult(length);
        }
    }

    private sealed class FailAfterFirstBlock : MemoryStream
    {
        internal const string Reason = "Recipient closed the in-memory stream.";
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            Length == 0 ? base.WriteAsync(buffer, cancellationToken) : ValueTask.FromException(new IOException(Reason));
    }
}
