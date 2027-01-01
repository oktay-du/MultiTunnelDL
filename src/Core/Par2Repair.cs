using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record Par2RepairResult(string[] Verified, string[] Repaired, string? Output);

public static partial class Par2Repair
{
    private const int MaxSlice = 8 * 1024 * 1024;
    private const int MaxMissing = 64;
    private const int MaxRecoveryMemory = 96 * 1024 * 1024;
    private const int MaxBlocks = 32768;
    private sealed record Description(string Name, long Length, byte[] Hash);
    private sealed record Primary(int Slice, string[] Files);
    private sealed record Volume(string Path, long Offset, int Size, ushort Exponent);
    private sealed record Source(Description Description, string Path, bool Good, int First, bool[] Known, byte[]? Checksums);

    public static Par2RepairResult RepairFromFolder(string[] packets,string? sourceFolder,CancellationToken token) =>
        Repair(packets,token,null,null,sourceFolder);

    public static Par2RepairResult Repair(string[] packets, CancellationToken token, Action? repairing = null) =>
        Repair(packets, token, repairing, outputParent: null);

    internal static Par2RepairResult Repair(string[] packets, CancellationToken token, Action? repairing, string? outputParent, string? sourceFolder=null)
    {
        if(sourceFolder!=null)
        {
            sourceFolder=LocalShareFiles.ValidatePath(sourceFolder);
            if(!Directory.Exists(sourceFolder))throw new IOException(I18n.Diagnostic("The source folder is missing.", "814b3f0cc3a6"));
        }
        if (packets.Length is < 1 or > 64) throw new FormatException(I18n.Diagnostic("Choose 1 to 64 PAR2 files of the same repair group.", "89718c515666"));
        var folder = Path.GetDirectoryName(Path.GetFullPath(packets[0]))!;
        RejectLinks(folder);
        var files = packets.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var descriptions = new Dictionary<string, Description>(StringComparer.Ordinal);
        var inputChecksums = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var recovery = new Dictionary<ushort, Volume>();
        string? setId = null;
        Primary? primary = null;
        var header = new byte[64];
        int scanned = 0;
        int checksumCount = 0;
        foreach (var packet in files)
        {
            if (!string.Equals(Path.GetDirectoryName(packet), folder, StringComparison.OrdinalIgnoreCase) ||
                !Path.GetExtension(packet).Equals(".par2", StringComparison.OrdinalIgnoreCase))
                throw new FormatException(I18n.Diagnostic("All PAR2 volumes must be in the same folder.", "fad19cfa877b"));
            RejectLinks(packet);
            using var input = File.OpenRead(packet);
            while (input.Position < input.Length)
            {
                token.ThrowIfCancellationRequested();
                if (++scanned > 100000 || input.Length - input.Position < header.Length)
                    throw new IOException(I18n.Diagnostic("Incomplete or excessive PAR2 volume.", "288760a97c91"));
                input.ReadExactly(header);
                long size = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(8));
                if (!header.AsSpan(0, 8).SequenceEqual("PAR2\0PKT"u8) || size < 64 || size % 4 != 0 ||
                    size > input.Length - input.Position + 64)
                    throw new IOException(I18n.Diagnostic("Invalid PAR2 package header.", "ba49a0b5d115"));
                var kind = header.AsSpan(48, 16);
                var next = input.Position + size - 64;
                if (!kind.SequenceEqual("PAR 2.0\0Main\0\0\0\0"u8) && !kind.SequenceEqual("PAR 2.0\0FileDesc"u8) &&
                    !kind.SequenceEqual("PAR 2.0\0RecvSlic"u8) && !kind.SequenceEqual("PAR 2.0\0IFSC\0\0\0\0"u8))
                { input.Position = next; continue; }
                var set = Convert.ToHexString(header.AsSpan(32, 16));
                if (setId is not null && set != setId)
                { input.Position = next; continue; }
                if (size > MaxSlice + 68) throw new IOException(I18n.Diagnostic("The PAR2 slice size exceeds 8 MiB.", "ce86c2c9912f"));
                long bodyOffset = input.Position;
                byte[] body = new byte[(int)size - 64];
                input.ReadExactly(body);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
                hash.AppendData(header.AsSpan(32, 32));
                hash.AppendData(body);
                if (!hash.GetHashAndReset().AsSpan().SequenceEqual(header.AsSpan(16, 16))) continue;
                setId ??= set;
                if (kind.SequenceEqual("PAR 2.0\0Main\0\0\0\0"u8))
                {
                    var parsed = MainPacket(body);
                    if (primary is not null && (primary.Slice != parsed.Slice || !primary.Files.SequenceEqual(parsed.Files)))
                        throw new IOException(I18n.Diagnostic("The PAR2 volume metadata are contradictory.", "f145c6613fd4"));
                    primary = parsed;
                }
                else if (kind.SequenceEqual("PAR 2.0\0FileDesc"u8))
                {
                    if (body.Length < 60 || body.Length > 4096) throw new IOException(I18n.Diagnostic("Invalid PAR2 file description.", "80677c8218df"));
                    var id = Convert.ToHexString(body.AsSpan(0, 16));
                    string name = new UTF8Encoding(false, true).GetString(body.AsSpan(56)).TrimEnd('\0');
                    if (name.Length is < 1 or > 240 || name != Path.GetFileName(name) || name is "." or ".." ||
                        name.EndsWith('.') || name.EndsWith(' ') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                        Engine.SanitizeFileName(name) != name)
                        throw new IOException(I18n.Diagnostic("The PAR2 group contains an unsupported file path.", "b0aa7485e87c"));
                    long length = BinaryPrimitives.ReadInt64LittleEndian(body.AsSpan(48));
                    if (length < 0) throw new IOException(I18n.Diagnostic("Invalid PAR2 file size.", "6e94d7a42df2"));
                    descriptions.TryAdd(id, new(name, length, body[16..32]));
                }
                else if (kind.SequenceEqual("PAR 2.0\0IFSC\0\0\0\0"u8))
                {
                    if (body.Length < 16 || (body.Length - 16) % 20 != 0)
                        throw new IOException(I18n.Diagnostic("Invalid PAR2 block checksums.", "2bc7ec6a51c9"));
                    var id = Convert.ToHexString(body.AsSpan(0, 16));
                    var checksums = body[16..];
                    if (inputChecksums.TryGetValue(id, out var prior))
                    {
                        if (!checksums.AsSpan().SequenceEqual(prior))
                            throw new IOException(I18n.Diagnostic("The PAR2 block checksums are contradictory.", "baea63f46008"));
                    }
                    else
                    {
                        checksumCount += checksums.Length / 20;
                        if (checksumCount > MaxBlocks || inputChecksums.Count >= 1024)
                            throw new IOException(I18n.Diagnostic("The PAR2 group contains too many block checksums.", "c0cbd5453b43"));
                        inputChecksums.Add(id, checksums);
                    }
                }
                else if (body.Length >= 8 && BinaryPrimitives.ReadUInt32LittleEndian(body) < ushort.MaxValue)
                {
                    var exponent = (ushort)BinaryPrimitives.ReadUInt32LittleEndian(body);
                    recovery.TryAdd(exponent, new(packet, bodyOffset + 4, body.Length - 4, exponent));
                }
            }
        }
        var main = primary ?? throw new IOException(I18n.Diagnostic("No main readable package in the selected PAR2 volumes.", "c51f2cc2ae68"));
        int maxMissing = Math.Min(MaxMissing, MaxRecoveryMemory / main.Slice);
        var sources = new List<Source>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var missing = new List<int>();
        byte[] buffer = new byte[main.Slice];
        int blocks = 0;
        foreach (var id in main.Files)
        {
            token.ThrowIfCancellationRequested();
            if (!descriptions.TryGetValue(id, out var description) || !names.Add(description.Name))
                throw new IOException(I18n.Diagnostic("The PAR2 group contains missing or duplicate file descriptions.", "728ba26aeeba"));
            string path = Path.Combine(sourceFolder??folder, description.Name);
            if (File.Exists(path)) RejectLinks(path);
            if (description.Length > (long)main.Slice * MaxBlocks)
                throw new IOException(I18n.Diagnostic("The PAR2 file exceeds the supported repair scope.", "621bf0e80980"));
            int count = (int)((description.Length + main.Slice - 1) / main.Slice);
            if (blocks + count > MaxBlocks) throw new IOException(I18n.Diagnostic("The PAR2 group contains too many source blocks.", "bcafcdc5ae8c"));
            bool good = Verify(path, description, token);
            inputChecksums.TryGetValue(id, out var checksums);
            if (checksums is not null && checksums.Length != count * 20)
                throw new IOException(I18n.Diagnostic("The number of PAR2 block checksums does not match the file.", "f06b3876f0cc"));
            var known = new bool[count];
            if (good) Array.Fill(known, true);
            else if (checksums is not null && File.Exists(path))
            {
                using var input = File.OpenRead(path);
                for (int i = 0; i < count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    int length = SliceLength(description, main.Slice, i);
                    if (!ReadSlice(input, buffer, i, length)) break;
                    known[i] = VerifySlice(buffer, checksums, i);
                }
            }
            for (int i = 0; i < count; i++)
            {
                if (known[i]) continue;
                if (missing.Count == maxMissing)
                    throw new IOException($"{I18n.Diagnostic("For this PAR2 slice size, up to", "71c5a7d0c3a8")} {maxMissing} {I18n.Diagnostic("damaged or missing blocks are repaired.", "1459d00a69d5")}");
                missing.Add(blocks + i);
            }
            sources.Add(new(description, path, good, blocks, known, checksums));
            blocks += count;
        }
        var verified = sources.Where(source => source.Good).Select(source => source.Description.Name).ToArray();
        if (sources.All(source => source.Good)) return new(verified, [], null);
        var powers = BlockPowers(blocks);
        var parity = IndependentVolumes(recovery.Values.Where(volume => volume.Size == main.Slice)
            .OrderBy(volume => volume.Exponent), powers, missing, token);
        if (parity.Length < missing.Count) throw new IOException(I18n.Diagnostic("There are no independent PAR2 recovery blocks.", "c01933d224da"));
        repairing?.Invoke();
        var matrix = new ushort[missing.Count, missing.Count];
        var data = new byte[missing.Count][];
        for (var row = 0; row < parity.Length; row++)
        {
            token.ThrowIfCancellationRequested();
            using var input = File.OpenRead(parity[row].Path);
            input.Position = parity[row].Offset;
            input.ReadExactly(data[row] = new byte[main.Slice]);
            for (var column = 0; column < missing.Count; column++)
                matrix[row, column] = Coefficient(powers[missing[column]], parity[row].Exponent);
        }
        if (missing.Count > 0)
            foreach (var source in sources.Where(source => source.Known.Contains(true)))
            {
                RejectLinks(source.Path);
                using var input = File.OpenRead(source.Path);
                using var hash = source.Good ? IncrementalHash.CreateHash(HashAlgorithmName.MD5) : null;
                for (var i = 0; i < source.Known.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    if (!source.Known[i]) continue;
                    int length = SliceLength(source.Description, main.Slice, i);
                    if (!ReadSlice(input, buffer, i, length) ||
                        !source.Good && !VerifySlice(buffer, source.Checksums!, i))
                        throw new IOException(I18n.Diagnostic("A source block has changed during repair.", "1eb19d944554"));
                    hash?.AppendData(buffer.AsSpan(0, length));
                    for (var row = 0; row < data.Length; row++)
                        Combine(data[row], buffer.AsSpan(0, (length + 1) & ~1), Coefficient(powers[source.First + i], parity[row].Exponent), token);
                }
                if (hash is not null && !hash.GetHashAndReset().AsSpan().SequenceEqual(source.Description.Hash))
                    throw new IOException(I18n.Diagnostic("A PAR2 source file has changed during repair.", "79b14fe73359"));
            }
        Solve(matrix, data, token);
        var needed = sources.Where(source => !source.Good).Sum(source => source.Description.Length);
        var drive = new DriveInfo(Path.GetPathRoot(outputParent??folder)!);
        if (drive.IsReady && drive.AvailableFreeSpace < needed)
            throw new IOException(I18n.Diagnostic("There is not enough space available for the repaired files.", "0f668773eaed"));
        var parent = outputParent is null ? folder : Path.GetFullPath(outputParent);
        RejectLinks(parent);
        var output = Path.Combine(parent, $"PAR2-Repaired-{Guid.NewGuid():N}");
        var repaired = new List<string>();
        var written = new List<string>();
        Directory.CreateDirectory(output);
        try
        {
            int block = 0;
            foreach (var source in sources.Where(source => !source.Good))
            {
                token.ThrowIfCancellationRequested();
                var target = Path.Combine(output, source.Description.Name);
                if (source.Known.Contains(true)) RejectLinks(source.Path);
                using var original = source.Known.Contains(true) ? File.OpenRead(source.Path) : null;
                using (var destination = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    written.Add(target);
                    for (var i = 0; i < source.Known.Length; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        int length = SliceLength(source.Description, main.Slice, i);
                        if (!source.Known[i]) destination.Write(data[block++].AsSpan(0, length));
                        else
                        {
                            if (!ReadSlice(original!, buffer, i, length) || !VerifySlice(buffer, source.Checksums!, i))
                                throw new IOException(I18n.Diagnostic("A source block has changed when writing the repair.", "dce816378eea"));
                            destination.Write(buffer.AsSpan(0, length));
                        }
                    }
                }
                if (!Verify(target, source.Description, token)) throw new IOException(I18n.Diagnostic("The PAR2 checksum of the repaired file is not correct.", "5c84074a35e3"));
                repaired.Add(source.Description.Name);
            }
            return new(verified, [.. repaired], output);
        }
        catch
        {
            foreach (var path in written) File.Delete(path);
            Directory.Delete(output);
            throw;
        }
    }

    private static int SliceLength(Description file, int size, int index) =>
        (int)Math.Min(size, file.Length - (long)index * size);

    private static bool ReadSlice(FileStream input, byte[] buffer, int index, int length)
    {
        input.Position = (long)index * buffer.Length;
        if (input.Length - input.Position < length) return false;
        input.ReadExactly(buffer.AsSpan(0, length));
        buffer.AsSpan(length).Clear();
        return true;
    }

    private static bool VerifySlice(byte[] data, byte[] checksums, int index)
    {
        Span<byte> digest = stackalloc byte[16];
        MD5.HashData(data, digest);
        return digest.SequenceEqual(checksums.AsSpan(index * 20, 16));
    }

    private static Primary MainPacket(byte[] body)
    {
        if (body.Length < 28) throw new IOException(I18n.Diagnostic("Invalid PAR2 main package.", "fa52480d329c"));
        long size = BinaryPrimitives.ReadInt64LittleEndian(body);
        int count = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(8));
        if (size is < 4 or > MaxSlice || size % 4 != 0 || count <= 0 || count > 1024 || body.Length < 12 + 16 * count)
            throw new IOException(I18n.Diagnostic("Invalid PAR2 slice size or file list.", "ba93a7da2273"));
        return new((int)size, Enumerable.Range(0, count).Select(i => Convert.ToHexString(body.AsSpan(12 + i * 16, 16))).ToArray());
    }

    private static bool Verify(string path, Description file, CancellationToken token)
    {
        if (!File.Exists(path) || new FileInfo(path).Length != file.Length) return false;
        using var input = File.OpenRead(path);
        using var checksum = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        byte[] buffer = new byte[65536];
        int read;
        while ((read = input.Read(buffer)) != 0)
        {
            token.ThrowIfCancellationRequested();
            checksum.AppendData(buffer.AsSpan(0, read));
        }
        return checksum.GetHashAndReset().AsSpan().SequenceEqual(file.Hash);
    }

    private static void RejectLinks(string path)
    {
        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException(I18n.Diagnostic("PAR2 repair does not use symbolic links.", "28a5471a8f2e"));
        for (var parent = Path.GetDirectoryName(path); parent is not null; parent = Path.GetDirectoryName(parent))
            if (File.GetAttributes(parent).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException(I18n.Diagnostic("The PAR2 path contains a symbolic link.", "bed701b54a47"));
    }

    private static Volume[] IndependentVolumes(IEnumerable<Volume> volumes, int[] powers, List<int> missing, CancellationToken token)
    {
        if (missing.Count == 0) return [];
        var basis = new ushort[missing.Count][];
        var coefficients = new ushort[missing.Count];
        var selected = new List<Volume>(missing.Count);
        foreach (var volume in volumes)
        {
            token.ThrowIfCancellationRequested();
            for (int column = 0; column < missing.Count; column++)
                coefficients[column] = Coefficient(powers[missing[column]], volume.Exponent);
            for (int pivot = 0; pivot < coefficients.Length; pivot++)
            {
                ushort value = coefficients[pivot];
                if (value == 0) continue;
                if (basis[pivot] is { } previous)
                {
                    for (int index = pivot; index < missing.Count; index++)
                        coefficients[index] ^= Multiply(previous[index], value);
                    continue;
                }
                var inverse = Field.Exp[65535 - Field.Log[value]];
                for (int index = pivot; index < missing.Count; index++)
                    coefficients[index] = Multiply(coefficients[index], inverse);
                basis[pivot] = [.. coefficients];
                selected.Add(volume);
                break;
            }
            if (selected.Count == missing.Count) break;
        }
        return [.. selected];
    }

    private static void Solve(ushort[,] matrix, byte[][] data, CancellationToken token)
    {
        int size = data.Length;
        for (int column = 0; column < size; column++)
        {
            token.ThrowIfCancellationRequested();
            int pivot = column;
            while (pivot < size && matrix[pivot, column] == 0) pivot++;
            if (pivot == size) throw new IOException(I18n.Diagnostic("The selected PAR2 recovery blocks are not independent.", "610d0bf8a1ac"));
            if (pivot != column)
            {
                for (int x = 0; x < size; x++) (matrix[pivot, x], matrix[column, x]) = (matrix[column, x], matrix[pivot, x]);
                (data[pivot], data[column]) = (data[column], data[pivot]);
            }
            ushort inverse = Field.Exp[65535 - Field.Log[matrix[column, column]]];
            for (int x = column; x < size; x++) matrix[column, x] = Multiply(matrix[column, x], inverse);
            Combine(data[column], data[column], inverse, token, replace: true);
            for (int row = 0; row < size; row++)
            {
                if (row == column || matrix[row, column] == 0) continue;
                ushort factor = matrix[row, column];
                for (int x = column; x < size; x++) matrix[row, x] ^= Multiply(matrix[column, x], factor);
                Combine(data[row], data[column], factor, token);
            }
        }
    }

    private static void Combine(Span<byte> destination, ReadOnlySpan<byte> source, ushort factor, CancellationToken token, bool replace = false)
    {
        if (factor == 1 && replace) return;
        Span<ushort> low = stackalloc ushort[256];
        Span<ushort> high = stackalloc ushort[256];
        bool lookup = factor != 1 && source.Length >= 2048;
        if (lookup)
            for (int value = 0; value < 256; value++)
            {
                low[value] = Multiply((ushort)value, factor);
                high[value] = Multiply((ushort)(value << 8), factor);
            }
        for (int i = 0; i < source.Length; i += 2)
        {
            if ((i & 65535) == 0) token.ThrowIfCancellationRequested();
            ushort word = BinaryPrimitives.ReadUInt16LittleEndian(source[i..]);
            if (lookup) word = (ushort)(low[source[i]] ^ high[source[i + 1]]);
            else if (factor != 1) word = Multiply(word, factor);
            if (!replace) word ^= BinaryPrimitives.ReadUInt16LittleEndian(destination[i..]);
            BinaryPrimitives.WriteUInt16LittleEndian(destination[i..], word);
        }
    }

    private static int Gcd(int a, int b)
    {
        while (b != 0) (a, b) = (b, a % b);
        return a;
    }

    private static ushort Coefficient(int power, ushort exponent) => Field.Exp[(int)(power * (long)exponent % 65535)];
    private static ushort Multiply(ushort a, ushort b) => a == 0 || b == 0 ? (ushort)0 : Field.Exp[Field.Log[a] + Field.Log[b]];

    private static class Field
    {
        internal static readonly ushort[] Exp = new ushort[131070];
        internal static readonly ushort[] Log = new ushort[65536];
        static Field()
        {
            int value = 1;
            for (int i = 0; i < 65535; i++)
            {
                Exp[i] = Exp[i + 65535] = (ushort)value;
                Log[value] = (ushort)i;
                value <<= 1;
                if ((value & 0x10000) != 0) value ^= 0x1100b;
            }
        }
    }
}
