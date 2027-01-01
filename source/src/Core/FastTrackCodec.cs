using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;

namespace MultiTunnelDL.Core;

internal sealed class FastTrackCodec(Process process) : IAsyncDisposable
{
    private readonly Stream requests = process.StandardInput.BaseStream;
    private readonly Stream replies = process.StandardOutput.BaseStream;
    private readonly byte[] requestHeader = new byte[5];
    private readonly byte[] replyHeader = new byte[5];
    private static string Executable => Path.Combine(AppContext.BaseDirectory, "Protocols", "FastTrack", "fasttrack-codec.exe");
    internal static bool Available => File.Exists(Executable);

    internal static async Task<FastTrackCodec> Start(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string path = Executable;
        if (!File.Exists(path))
            throw new IOException(I18n.Diagnostic("For the FastTrack search, the codec is missing in the Protocols/FastTrack folder.", "88fa57006089"));
        var start = new ProcessStartInfo(path)
        {
            UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(path)!,
            RedirectStandardInput = true, RedirectStandardOutput = true
        };
        FastTrackCodec codec;
        OfflineTestGuard.RequireLive();
        try { codec = new(Process.Start(start) ?? throw new IOException(I18n.Diagnostic("The FastTrack codec could not start.", "c5e0ac5e6370"))); }
        catch (Win32Exception error) { throw new IOException(I18n.Diagnostic("The FastTrack codec could not start.", "c5e0ac5e6370"), error); }
        try
        {
            byte[] greeting = new byte[7];
            await codec.replies.ReadExactlyAsync(greeting, token);
            if (!greeting.AsSpan().SequenceEqual("MTDLFT1"u8))
                throw new IOException(I18n.Diagnostic("The FastTrack codec has an unsupported interface.", "142ccb658a31"));
            return codec;
        }
        catch
        {
            await codec.DisposeAsync();
            throw;
        }
    }

    internal async Task<uint> Offer(uint seed, CancellationToken token)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, seed);
        await Exchange(1, bytes, bytes, token);
        return BinaryPrimitives.ReadUInt32LittleEndian(bytes);
    }

    internal async Task<uint> Accept(uint seed, uint encodedType, CancellationToken token)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, seed);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), encodedType);
        await Exchange(2, bytes, bytes.AsMemory(0, 4), token);
        return BinaryPrimitives.ReadUInt32LittleEndian(bytes);
    }

    internal Task Encode(Memory<byte> bytes, CancellationToken token) => Exchange(3, bytes, bytes, token);
    internal Task Decode(Memory<byte> bytes, CancellationToken token) => Exchange(4, bytes, bytes, token);

    private async Task Exchange(byte operation, ReadOnlyMemory<byte> input, Memory<byte> output, CancellationToken token)
    {
        if (input.Length > ushort.MaxValue) throw new ArgumentException(I18n.Diagnostic("The codec processes up to 65,535 bytes per package.", "518e43e26e1a"));
        requestHeader[0] = operation;
        BinaryPrimitives.WriteInt32LittleEndian(requestHeader.AsSpan(1), input.Length);
        await requests.WriteAsync(requestHeader, token);
        await requests.WriteAsync(input, token);
        await requests.FlushAsync(token);
        await replies.ReadExactlyAsync(replyHeader, token);
        int length = BinaryPrimitives.ReadInt32LittleEndian(replyHeader.AsSpan(1));
        if (replyHeader[0] == 1 && length == 0) throw new IOException(I18n.Diagnostic("The Supernode uses an unsupported FastTrack cipher.", "0a586a41b185"));
        if (replyHeader[0] != 0 || length != output.Length)
            throw new IOException(I18n.Diagnostic("The FastTrack codec has provided an invalid response.", "9d499fb3a36a"));
        await replies.ReadExactlyAsync(output, token);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            requests.Dispose();
            using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
            try { await process.WaitForExitAsync(stop.Token); }
            catch (OperationCanceledException)
            {
                try { process.Kill(); }
                catch (InvalidOperationException) { }
            }
        }
        finally { process.Dispose(); }
    }
}
