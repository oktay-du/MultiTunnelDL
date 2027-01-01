using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal enum UtpKind : byte { Data, Fin, State, Reset, Syn }

internal readonly record struct UtpPacket(UtpKind Kind, ushort Connection, uint Timestamp, uint Delay,
    uint Window, ushort Sequence, ushort Ack, ReadOnlyMemory<byte> Data, ReadOnlyMemory<byte> SelectiveAck = default)
{
    internal const int HeaderLength = 20;

    internal byte[] Serialize()
    {
        int extensionSize = SelectiveAck.IsEmpty ? 0 : 2 + SelectiveAck.Length;
        var bytes = new byte[HeaderLength + extensionSize + Data.Length];
        bytes[0] = (byte)(((int)Kind << 4) | 1);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), Connection);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), Timestamp);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), Delay);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(12), Window);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(16), Sequence);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(18), Ack);
        if (extensionSize > 0)
        {
            bytes[1] = 1;
            bytes[HeaderLength + 1] = (byte)SelectiveAck.Length;
            SelectiveAck.Span.CopyTo(bytes.AsSpan(HeaderLength + 2));
        }
        Data.Span.CopyTo(bytes.AsSpan(HeaderLength + extensionSize));
        return bytes;
    }

    internal static bool TryRead(byte[] bytes, out UtpPacket packet)
    {
        packet = default;
        if (bytes.Length is < HeaderLength or > 4096 || (bytes[0] & 15) != 1 || bytes[0] >> 4 > (byte)UtpKind.Syn)
            return false;
        int position = HeaderLength;
        int extension = bytes[1];
        ReadOnlyMemory<byte> selectiveAck = default;
        while (extension != 0)
        {
            if (position + 2 > bytes.Length) return false;
            int type = extension;
            extension = bytes[position];
            int length = bytes[position + 1];
            position += 2;
            if (position + length > bytes.Length) return false;
            if (type == 1)
            {
                if (!selectiveAck.IsEmpty || length < 4 || length % 4 != 0) return false;
                selectiveAck = bytes.AsMemory(position, length);
            }
            position += length;
        }
        var kind = (UtpKind)(bytes[0] >> 4);
        if (kind != UtpKind.Data && position != bytes.Length || kind == UtpKind.Data && position == bytes.Length) return false;
        packet = new(kind, BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(2)), BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(4)),
            BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(8)), BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(12)),
            BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(16)), BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(18)),
            bytes.AsMemory(position), selectiveAck);
        return true;
    }

    internal static byte[] AcknowledgeOutOfOrder(ushort ack, IEnumerable<ushort> received)
    {
        var mask = new byte[64];
        int length = 0;
        foreach (ushort sequence in received)
        {
            int bit = unchecked((ushort)(sequence - ack - 2));
            if (bit >= mask.Length * 8) continue;
            mask[bit / 8] |= (byte)(1 << (bit % 8));
            length = Math.Max(length, (bit / 32 + 1) * 4);
        }
        return length == mask.Length ? mask : mask[..length];
    }
}

internal sealed class UtpStream : Stream
{
    private const int ReceiveCapacity = 512 * 1024;
    private const int MaximumBufferedPackets = 512;
    private const int SendChunk = 1024;
    private readonly Transport.IProxyDatagrams transport;
    private readonly ushort receiveId;
    private readonly ushort sendId;
    private readonly ushort synSequence;
    private readonly object gate = new();
    private readonly CancellationTokenSource stop = new();
    private readonly SemaphoreSlim sending = new(1);
    private readonly Queue<ReadOnlyMemory<byte>> ready = new();
    private readonly Dictionary<ushort, UtpPacket> reordered = [];
    private readonly Task receiver;
    private TaskCompletionSource changed = NewSignal();
    private ushort nextSequence;
    private ushort remoteAck;
    private ushort? awaitingAck;
    private uint remoteWindow;
    private uint receiveDelay;
    private uint lastAdvertisedWindow = ReceiveCapacity;
    private int bufferedBytes;
    private int readyOffset;
    private double? roundTrip;
    private double roundTripVariation;
    private bool connected;
    private bool remoteFinished;
    private IOException? failure;
    private int closed;

    private UtpStream(Transport.IProxyDatagrams transport, ushort receiveId, ushort synSequence)
    {
        this.transport = transport;
        this.receiveId = receiveId;
        sendId = unchecked((ushort)(receiveId + 1));
        this.synSequence = synSequence;
        nextSequence = unchecked((ushort)(synSequence + 1));
        receiver = ReceiveLoop();
    }

    internal static async Task<UtpStream> Open(Transport.IProxyDatagrams transport, CancellationToken token,
        ushort? receiveId = null, ushort? sequence = null)
    {
        var stream = new UtpStream(transport, receiveId ?? (ushort)RandomNumberGenerator.GetInt32(65536),
            sequence ?? (ushort)RandomNumberGenerator.GetInt32(65536));
        try
        {
            await stream.Retry(UtpKind.Syn, stream.synSequence, ReadOnlyMemory<byte>.Empty, token, handshake: true);
            return stream;
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }

    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
        ReadAsync(buffer.AsMemory(offset, count), token).AsTask();
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
        WriteAsync(buffer.AsMemory(offset, count), token).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (buffer.IsEmpty) return 0;
        while (true)
        {
            Task update;
            int count = 0;
            bool announceWindow = false;
            lock (gate)
            {
                if (ready.TryPeek(out var chunk))
                {
                    chunk = chunk[readyOffset..];
                    count = Math.Min(chunk.Length, buffer.Length);
                    chunk[..count].CopyTo(buffer);
                    bufferedBytes -= count;
                    if (count != chunk.Length) readyOffset += count;
                    else { ready.Dequeue(); readyOffset = 0; }
                    announceWindow = lastAdvertisedWindow < SendChunk && RemainingWindow() >= SendChunk;
                }
                else
                {
                    ThrowIfUnavailable();
                    if (remoteFinished) return 0;
                }
                update = changed.Task;
            }
            if (count != 0)
            {
                if (announceWindow) await SendState(token);
                return count;
            }
            await update.WaitAsync(token);
        }
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        while (!buffer.IsEmpty)
        {
            Task update;
            ushort sequence = 0;
            int count;
            lock (gate)
            {
                ThrowIfUnavailable();
                if (remoteFinished) throw new IOException(I18n.Diagnostic("The μTP peer has ended the transfer.", "9281629a1c5b"));
                if (awaitingAck.HasValue) throw new InvalidOperationException(I18n.Diagnostic("Parallel μTP write accesses are not supported.", "6ab3fc536e41"));
                count = (int)Math.Min((uint)Math.Min(buffer.Length, SendChunk), remoteWindow);
                update = changed.Task;
                if (count > 0)
                {
                    sequence = nextSequence++;
                    awaitingAck = sequence;
                }
            }
            if (count == 0)
            {
                try { await update.WaitAsync(TimeSpan.FromSeconds(15), token); }
                catch (TimeoutException error) { throw new IOException(I18n.Diagnostic("The μTP peer did not release a receiving window.", "1107d4d6cdec"), error); }
                continue;
            }
            try { await Retry(UtpKind.Data, sequence, buffer[..count], token, handshake: false); }
            finally { lock (gate) awaitingAck = null; }
            buffer = buffer[count..];
        }
    }

    private async Task Retry(UtpKind kind, ushort sequence, ReadOnlyMemory<byte> data, CancellationToken token, bool handshake)
    {
        int delay;
        lock (gate) delay = roundTrip is double sample ? Math.Clamp((int)(sample + 4 * roundTripVariation), 200, 3000) : 450;
        for (int attempt = 0; attempt < (handshake ? 4 : 5); attempt++)
        {
            var sentAt = Stopwatch.GetTimestamp();
            await Send(kind, sequence, data, token);
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
            wait.CancelAfter(TimeSpan.FromMilliseconds(delay));
            try
            {
                while (true)
                {
                    Task update;
                    lock (gate)
                    {
                        ThrowIfUnavailable();
                        if (handshake ? connected : awaitingAck is null)
                        {
                            if (attempt == 0 && kind == UtpKind.Data) UpdateRoundTrip(Stopwatch.GetElapsedTime(sentAt).TotalMilliseconds);
                            return;
                        }
                        update = changed.Task;
                    }
                    await update.WaitAsync(wait.Token);
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && wait.IsCancellationRequested) { }
            delay = Math.Min(3000, delay * 2);
        }
        throw new IOException(handshake ? I18n.Diagnostic("The peer does not respond to μTP.", "8167f501454c") : I18n.Diagnostic("The μTP peer did not confirm the package.", "503a0a65b0b4"));
    }

    private void UpdateRoundTrip(double value)
    {
        if (roundTrip is double previous)
        {
            roundTripVariation = 0.75 * roundTripVariation + 0.25 * Math.Abs(previous - value);
            roundTrip = 0.875 * previous + 0.125 * value;
        }
        else
        {
            roundTrip = value;
            roundTripVariation = value / 2;
        }
    }

    private async Task ReceiveLoop()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var bytes = await transport.ReceivePacket(stop.Token);
                if (UtpPacket.TryRead(bytes, out var packet) && packet.Connection == receiveId && Accept(packet))
                    await SendState(stop.Token);
            }
        }
        catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            lock (gate)
            {
                failure ??= new IOException(I18n.Diagnostic("The uTP data channel was interrupted.", "97a70a7f13cc"), error);
                Signal();
            }
        }
    }

    private bool Accept(UtpPacket packet)
    {
        lock (gate)
        {
            if (packet.Kind == UtpKind.Reset)
                throw new IOException(I18n.Diagnostic("The peer has reset μTP.", "329d7ca7854e"));
            if (!connected)
            {
                if (packet.Kind != UtpKind.State || packet.Ack != synSequence) return false;
                connected = true;
                remoteAck = unchecked((ushort)(packet.Sequence - 1));
            }
            if (packet.Kind == UtpKind.Syn) return false;
            receiveDelay = unchecked(Timestamp() - packet.Timestamp);
            remoteWindow = packet.Window;
            if (awaitingAck == packet.Ack) awaitingAck = null;
            bool hasPayload = packet.Kind is UtpKind.Data or UtpKind.Fin;
            if (hasPayload && !remoteFinished)
            {
                uint distance = unchecked((ushort)(packet.Sequence - remoteAck - 1));
                uint reserve = distance == 0 ? 0U : 4096U;
                if (distance < MaximumBufferedPackets && (uint)packet.Data.Length + reserve <= RemainingWindow() &&
                    reordered.TryAdd(packet.Sequence, packet))
                {
                    bufferedBytes += packet.Data.Length;
                    while (reordered.Remove(unchecked((ushort)(remoteAck + 1)), out var next))
                    {
                        remoteAck++;
                        if (next.Kind == UtpKind.Fin)
                        {
                            remoteFinished = true;
                            bufferedBytes -= reordered.Values.Sum(packet => packet.Data.Length);
                            reordered.Clear();
                            break;
                        }
                        ready.Enqueue(next.Data);
                    }
                }
            }
            Signal();
            return hasPayload;
        }
    }

    private uint RemainingWindow() =>
        ready.Count + reordered.Count >= MaximumBufferedPackets ? 0U : (uint)(ReceiveCapacity - bufferedBytes);

    private Task SendState(CancellationToken token) => Send(UtpKind.State, null, ReadOnlyMemory<byte>.Empty, token);

    private async Task Send(UtpKind kind, ushort? sequence, ReadOnlyMemory<byte> data, CancellationToken token)
    {
        await sending.WaitAsync(token);
        try
        {
            UtpPacket packet;
            lock (gate)
            {
                lastAdvertisedWindow = RemainingWindow();
                var selective = kind == UtpKind.State && reordered.Count > 0
                    ? UtpPacket.AcknowledgeOutOfOrder(remoteAck, reordered.Keys) : null;
                packet = new(kind, kind == UtpKind.Syn ? receiveId : sendId, Timestamp(), receiveDelay,
                    lastAdvertisedWindow, sequence ?? nextSequence, remoteAck, data, selective);
            }
            await transport.SendPacket(packet.Serialize(), token);
        }
        finally { sending.Release(); }
    }

    private void ThrowIfUnavailable()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref closed) != 0, this);
        if (failure is not null) throw failure;
    }

    private static uint Timestamp() => unchecked((uint)(Stopwatch.GetElapsedTime(0).Ticks / 10));

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private void Signal()
    {
        changed.TrySetResult();
        changed = NewSignal();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) DisposeAsync().AsTask().GetAwaiter().GetResult();
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref closed, 1) != 0) return;
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
            bool finish;
            lock (gate) finish = connected && !remoteFinished && failure is null;
            if (finish) await Send(UtpKind.Fin, null, ReadOnlyMemory<byte>.Empty, deadline.Token);
        }
        catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
        finally
        {
            await stop.CancelAsync();
            transport.Dispose();
            lock (gate) Signal();
            await receiver.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            stop.Dispose();
            sending.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}
