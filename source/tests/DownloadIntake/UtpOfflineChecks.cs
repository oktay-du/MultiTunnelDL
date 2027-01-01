using System.Threading.Channels;
using MultiTunnelDL.Core;

internal static class UtpOfflineChecks
{
    internal static async Task Run()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var token = deadline.Token;
        using var peer = new SimulatedPeer();
        await using var stream = await UtpStream.Open(peer, token, receiveId: ushort.MaxValue, sequence: ushort.MaxValue);
        await stream.WriteAsync("req"u8.ToArray(), token);
        if (peer.Requests != 2) throw new Exception("µTP did not retransmit the dropped outbound data.");
        var one = new byte[1];
        var buffers = new List<byte>();
        for (int i = 0; i < 6; i++)
        {
            if (await stream.ReadAsync(one, token) != 1) throw new Exception("The µTP stream ended in the middle of received data.");
            buffers.Add(one[0]);
        }
        if (!buffers.SequenceEqual("ABCDEF"u8.ToArray()))
            throw new Exception("µTP reassembly did not handle reordering, duplicate packets or sequence wrap.");
        if (!peer.SawSelectiveAck)
            throw new Exception("Out-of-order packets must be selectively acknowledged across the 16-bit sequence wrap.");
        var bitmap = UtpPacket.AcknowledgeOutOfOrder(10, [9, 11, 12, 43, 44]);
        if (!bitmap.AsSpan().SequenceEqual(new byte[] { 1, 0, 0, 128, 1, 0, 0, 0 }))
            throw new Exception("µTP selective acknowledgements did not pad and order bits correctly.");
        peer.Finish();
        if (await stream.ReadAsync(one, token) != 0) throw new Exception("A valid peer FIN did not close the data stream.");
        if (UtpPacket.TryRead([0x01, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 4], out _))
            throw new Exception("A truncated µTP extension was accepted.");
        Console.WriteLine("µTP framing, wrapping sequences, retransmission, selective acknowledgements, reassembly and FIN verified without sockets.");
    }

    private sealed class SimulatedPeer : Transport.IProxyDatagrams
    {
        private readonly Channel<byte[]> responses = Channel.CreateUnbounded<byte[]>();
        internal int Requests { get; private set; }
        internal bool SawSelectiveAck { get; private set; }

        public Task<byte[]> Exchange(byte[] packet, uint? transaction, CancellationToken token) =>
            throw new InvalidOperationException("The µTP test uses paired datagram queues.");

        public Task SendPacket(byte[] bytes, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!UtpPacket.TryRead(bytes, out var request)) throw new Exception("Invalid outgoing µTP header.");
            switch (request.Kind)
            {
                case UtpKind.Syn:
                    if (request.Connection != ushort.MaxValue || request.Sequence != ushort.MaxValue)
                        throw new Exception("The µTP handshake used the wrong connection ID.");
                    Send(UtpKind.State, ushort.MaxValue, ushort.MaxValue, ushort.MaxValue, []);
                    break;
                case UtpKind.Data:
                    if (request.Connection != 0 || request.Sequence != 0 || request.Ack != ushort.MaxValue - 1 ||
                        !request.Data.Span.SequenceEqual("req"u8))
                        throw new Exception("The µTP data header did not acknowledge the correct peer sequence.");
                    if (++Requests == 1) break;
                    Send(UtpKind.Data, 7, ushort.MaxValue, 0, "BAD"u8.ToArray());
                    Send(UtpKind.Data, ushort.MaxValue, 0, 0, "DEF"u8.ToArray());
                    Send(UtpKind.Data, ushort.MaxValue, ushort.MaxValue, 0, "ABC"u8.ToArray(), withExtension: true);
                    Send(UtpKind.Data, ushort.MaxValue, ushort.MaxValue, 0, "ABC"u8.ToArray());
                    break;
                case UtpKind.State when request.Ack == ushort.MaxValue - 1:
                    SawSelectiveAck |= request.SelectiveAck.Span.SequenceEqual(new byte[] { 1, 0, 0, 0 });
                    break;
            }
            return Task.CompletedTask;
        }

        public Task<byte[]> ReceivePacket(CancellationToken token) => responses.Reader.ReadAsync(token).AsTask();

        public void Dispose() => responses.Writer.TryComplete();

        internal void Finish() => Send(UtpKind.Fin, ushort.MaxValue, 1, 0, []);

        private void Send(UtpKind kind, ushort id, ushort sequence, ushort ack, byte[] data, bool withExtension = false)
        {
            var bytes = new UtpPacket(kind, id, 1, 0, 65536, sequence, ack, data).Serialize();
            if (withExtension)
            {
                bytes[1] = 1;
                bytes = [.. bytes.AsSpan(0, 20), 0, 4, 0, 0, 0, 0, .. bytes.AsSpan(20)];
            }
            responses.Writer.TryWrite(bytes);
        }
    }
}
