using System.Text;
using MultiTunnelDL.Core;

internal static class I2pSamOfflineChecks
{
    internal static async Task Run()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var token = deadline.Token;
        const string id = "fixture-sam";
        const string peer = "peer.fixture.i2p";
        const string createOptions = "DESTINATION=TRANSIENT SIGNATURE_TYPE=7 i2cp.leaseSetEncType=4,0 inbound.quantity=2 outbound.quantity=2";
        var destinationBytes = new byte[387];
        destinationBytes[0] = 32;
        var destination = Convert.ToBase64String(destinationBytes).Replace('+', '-').Replace('/', '~');
        byte[] peerBytes = [19, 0, 255, 71];
        var replies = Encoding.ASCII.GetBytes("HELLO REPLY RESULT=OK VERSION=3.2\r\n" +
            "PING fixture\r\nSESSION STATUS RESULT=OK\r\n" +
            $"NAMING REPLY RESULT=OK NAME=ME VALUE={destination}\r\nSTREAM STATUS RESULT=OK\r\n");
        using var source = new MemoryStream([.. replies, .. peerBytes]);
        using var written = new MemoryStream();
        using var stream = new FeatureBatchChecks.DuplexFixture(source, written);
        string version = await I2pSamSession.NegotiateVersion(stream, datagrams: false, token);
        string local = await I2pSamSession.CreateSession(stream, id, primary: false, token);
        await I2pSamSession.ConnectStream(stream, id, version, peer, 6881, token);
        var payload = new byte[peerBytes.Length];
        await stream.ReadExactlyAsync(payload, token);
        if (version != "3.2" || local != destination || !payload.AsSpan().SequenceEqual(peerBytes) ||
            Encoding.ASCII.GetString(written.ToArray()) != "HELLO VERSION MIN=3.1 MAX=3.2\n" +
                $"SESSION CREATE STYLE=STREAM ID={id} {createOptions}\nPONG fixture\nNAMING LOOKUP NAME=ME\n" +
                $"STREAM CONNECT ID={id} DESTINATION={peer} SILENT=false TO_PORT=6881\n")
            throw new IOException("SAM stream setup must preserve the negotiated version, destination, explicit port and binary payload.");

        string primary = await Reject("HELLO REPLY RESULT=OK VERSION=3.3\nSESSION STATUS RESULT=I2P_ERROR\n", async session =>
        {
            if (await I2pSamSession.NegotiateVersion(session, datagrams: true, token) != "3.3")
                throw new InvalidOperationException("The simulated router did not negotiate SAM 3.3.");
            await I2pSamSession.CreateSession(session, id, primary: true, token);
        }, "I2P datagrams");
        if (primary != $"HELLO VERSION MIN=3.1 MAX=3.3\nSESSION CREATE STYLE=PRIMARY ID={id} {createOptions}\n")
            throw new IOException("A rejected SAM primary session must stop before querying its destination.");

        var outsideRange = await Reject("HELLO REPLY RESULT=OK VERSION=3.3\n",
            session => I2pSamSession.NegotiateVersion(session, datagrams: false, token), "SAM version");
        if (outsideRange != "HELLO VERSION MIN=3.1 MAX=3.2\n")
            throw new IOException("The SAM version outside the advertised range was used.");
        if ((await Reject("", session => I2pSamSession.ConnectStream(session, id, "3.1", peer, 6881, token), "SAM 3.2")).Length != 0)
            throw new IOException("A port that requires SAM 3.2 was sent to a SAM 3.1 router.");
        var denied = await Reject("STREAM STATUS RESULT=CANT_REACH_PEER\n",
            session => I2pSamSession.ConnectStream(session, id, "3.2", peer, 0, token), "CANT_REACH_PEER");
        if (denied != $"STREAM CONNECT ID={id} DESTINATION={peer} SILENT=false\n")
            throw new IOException("The default port must be absent from STREAM CONNECT.");

        Console.WriteLine("SAM offline: stream and primary negotiation, destination lookup, peer port, router refusal and untouched binary payload passed.");

        static async Task<string> Reject(string replies, Func<Stream, Task> attempt, string detail)
        {
            using var input = new MemoryStream(Encoding.ASCII.GetBytes(replies));
            using var output = new MemoryStream();
            using var connection = new FeatureBatchChecks.DuplexFixture(input, output);
            try { await attempt(connection); }
            catch (IOException error) when (error.Message.Contains(detail, StringComparison.Ordinal))
            { return Encoding.ASCII.GetString(output.ToArray()); }
            throw new InvalidOperationException("The simulated SAM refusal or unsupported version was accepted.");
        }
    }
}
