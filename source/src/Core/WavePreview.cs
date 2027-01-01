using System.Buffers.Binary;

namespace MultiTunnelDL.Core;

public sealed record WaveFormat(int Channels, int SampleRate, int Bits, bool FloatingPoint, long Frames, int DurationMs);

// Independent of MCI, codecs and output devices. Keep one validated file handle for the whole preview.
public sealed class WavePreview : IDisposable
{
    private readonly FileStream source;
    private readonly long start;
    private readonly int align;
    private readonly byte[] buffer;
    public WaveFormat Format { get; }

    internal static WavePreview Open(string file)
    {
        var input = LocalShareFiles.Open(file, randomAccess:true);
        try { return new WavePreview(input); }
        catch { input.Dispose(); throw; }
    }

    private WavePreview(FileStream file)
    {
        source = file;
        Span<byte> bytes = stackalloc byte[40];
        if (file.Length < 12) throw BadWave();
        file.ReadExactly(bytes[..12]);
        if (!bytes[..4].SequenceEqual("RIFF"u8) || !bytes[8..12].SequenceEqual("WAVE"u8)) throw BadWave();
        long end = 8L + BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]);
        if (end < 12 || end > file.Length) throw BadWave();
        int channels = 0, rate = 0, bits = 0, tag = 0;
        long size = 0;
        for (int count = 0; file.Position < end; count++)
        {
            if (count >= 4096 || end - file.Position < 8) throw BadWave();
            file.ReadExactly(bytes[..8]);
            uint n = BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]);
            long next = file.Position + n + (n & 1);
            if (next > end) throw BadWave();
            if (bytes[..4].SequenceEqual("fmt "u8))
            {
                if (n < 16 || tag != 0) throw BadWave();
                file.ReadExactly(bytes[..(int)Math.Min(40u,n)]);
                tag = BinaryPrimitives.ReadUInt16LittleEndian(bytes);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(bytes[2..]);
                rate = BinaryPrimitives.ReadInt32LittleEndian(bytes[4..]);
                int bandwidth = BinaryPrimitives.ReadInt32LittleEndian(bytes[8..]);
                align = BinaryPrimitives.ReadUInt16LittleEndian(bytes[12..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(bytes[14..]);
                if (tag == 0xfffe)
                {
                    if (n < 40 || BinaryPrimitives.ReadUInt16LittleEndian(bytes[16..]) != 22 ||
                        BinaryPrimitives.ReadUInt16LittleEndian(bytes[18..]) > bits) throw BadWave();
                    var sub = new Guid(bytes[24..40]);
                    tag = sub == new Guid("00000001-0000-0010-8000-00aa00389b71") ? 1 :
                        sub == new Guid("00000003-0000-0010-8000-00aa00389b71") ? 3 : 0;
                }
                if (!(tag == 1 && bits is 8 or 16 or 24 or 32 || tag == 3 && bits is 32 or 64))
                    throw new FormatException(I18n.Diagnostic("For the silent waveform, a PCM or float WAV is required.", "50a20b53d4b5"));
                if (channels is < 1 or > 32 || rate is < 1 or > 768000 ||
                    align != channels * (bits / 8) || bandwidth != rate * align) throw BadWave();
            }
            else if (bytes[..4].SequenceEqual("data"u8))
            {
                if (start != 0 || n == 0) throw BadWave();
                start = file.Position;
                size = n;
            }
            file.Position = next;
        }
        if (align == 0 || start == 0 || size % align != 0) throw BadWave();
        long frames = size / align;
        long length = (frames * 1000 + rate - 1) / rate;
        if (length > 604800000) throw new FormatException(I18n.Diagnostic("The WAV file is longer than seven days.", "97ec328a7f91"));
        Format = new(channels, rate, bits, tag == 3, frames, (int)length);
        buffer = new byte[Math.Min(Math.Max(1,rate / 10),65536 / align) * align];
    }

    // One window from the current frame. All channels contribute, including opposite-phase stereo.
    public void ReadPeaks(int positionMs, Span<float> peaks)
    {
        if (positionMs < 0 || positionMs > Format.DurationMs) throw new ArgumentOutOfRangeException(nameof(positionMs));
        peaks.Clear();
        long first = (long)positionMs * Format.SampleRate / 1000;
        int frames = (int)Math.Min(Format.Frames - first, buffer.Length / align);
        if (frames <= 0 || peaks.Length == 0) return;
        source.Position = start + first * align;
        source.ReadExactly(buffer.AsSpan(0, frames * align));
        int step = Format.Bits / 8;
        for (int i = 0; i < frames; i++)
        {
            int bucket = (int)((long)i * peaks.Length / frames);
            for (int channel = 0; channel < align; channel += step)
            {
                var data = buffer.AsSpan(i * align + channel, step);
                double sample = step switch
                {
                    1 => (data[0] - 128) / 128d,
                    2 => BinaryPrimitives.ReadInt16LittleEndian(data) / 32768d,
                    3 => ((data[0] << 8) | (data[1] << 16) | (data[2] << 24)) / 2147483648d,
                    4 when Format.FloatingPoint => BinaryPrimitives.ReadSingleLittleEndian(data),
                    4 => BinaryPrimitives.ReadInt32LittleEndian(data) / 2147483648d,
                    _ => BinaryPrimitives.ReadDoubleLittleEndian(data)
                };
                if (double.IsFinite(sample))
                    peaks[bucket] = Math.Max(peaks[bucket],(float)Math.Min(1,Math.Abs(sample)));
            }
        }
    }

    private static FormatException BadWave() => new("The WAV file is incomplete or its structure is invalid.");
    public void Dispose() => source.Dispose();
}

public sealed partial class Engine
{
    public WavePreview OpenWavePreview(string id)
    {
        string file = LocalPlaybackFile(id);
        if (!Path.GetExtension(file).Equals(".wav", StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Please select a local WAV order.", "a19322c320d3"));
        return WavePreview.Open(file);
    }
}
