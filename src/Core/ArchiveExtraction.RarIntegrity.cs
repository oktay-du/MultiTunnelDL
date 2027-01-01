using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public static partial class ArchiveExtraction
{
    private sealed record Rar5Mac(int Iterations, byte[] Salt);
    private sealed record Rar5Proof(uint? Crc, byte[]? Blake2Sp, bool Encrypted, Rar5Mac? Mac);

    private const int Rar5MaximumHeader = 2 * 1024 * 1024;
    private const int Rar5CipherBlock = 16;

    private sealed record Rar5Layout(Dictionary<string, Rar5Proof> Proofs, Rar5Span[]? JoinedVolumes);
    private sealed record Rar5File(string Name, ulong Compression, ulong Attributes, ulong HostOs, bool Redirected,
        Rar5Proof? Proof, byte[]? CipherParameters);

    // Read the checksums independently of the decompressor, including when the file headers are encrypted.
    private static Rar5Layout? ReadRar5Layout(IReadOnlyList<Stream> volumes, CancellationToken token,
        out bool protectedHeaders, string? password = null)
    {
        protectedHeaders = false;
        Span<byte> marker = stackalloc byte[8];
        var proofs = new Dictionary<string, Rar5Proof>(StringComparer.Ordinal);
        int blocks = 0;
        bool needsJoin = false;
        long headerBytes = 0;
        List<Rar5VolumeBlock>? volumeBlocks = volumes.Count > 1 ? [] : null;
        try
        {
            for (int volume = 0; volume < volumes.Count; volume++)
            {
                var input = volumes[volume];
                token.ThrowIfCancellationRequested();
                input.Position = 0;
                if (input.Length < marker.Length) return null;
                input.ReadExactly(marker);
                if (!marker.SequenceEqual("Rar!\u001a\u0007\u0001\u0000"u8)) return null;

                Aes? cipher = null;
                bool passwordVerified = false;
                try
                {
                    while (input.Position < input.Length)
                    {
                        token.ThrowIfCancellationRequested();
                        if (++blocks > 120_000) throw new IOException(I18n.Diagnostic("The RAR5 archive contains too many blocks of archives.", "23428beb90ca"));
                        var header = ReadRar5Header(input, cipher);
                        passwordVerified |= cipher is not null;
                        var fields = new RarHeaderFields(header.Span);
                        ulong type = fields.Variable();
                        ulong flags = fields.Variable();
                        ulong extraSize = (flags & 1) != 0 ? fields.Variable() : 0;
                        ulong dataSize = (flags & 2) != 0 ? fields.Variable() : 0;
                        if (extraSize > (ulong)fields.Remaining || dataSize > (ulong)(input.Length - input.Position))
                            throw InvalidRarHeader();
                        if (type == 4)
                        {
                            if (cipher is not null) throw InvalidRarHeader();
                            protectedHeaders = true;
                            if (password is null) return null;
                            var encryption = new RarHeaderFields(fields.Take(fields.Remaining - (int)extraSize));
                            cipher = Rar5HeaderCipher(ref encryption, password, out passwordVerified);
                        }
                        var body = header[^fields.Remaining..];
                        Rar5File? fileHeader = null;
                        if (type == 2)
                        {
                            var extra = new RarHeaderFields(header.Span[(header.Length - (int)extraSize)..]);
                            var file = new RarHeaderFields(fields.Take(fields.Remaining - (int)extraSize));
                            fileHeader = ReadRar5File(ref file, ref extra);
                            if ((flags & Rar5SplitAfter) == 0 && fileHeader.Proof is { } proof)
                            {
                                var key = fileHeader.Name;
                                if (Path.DirectorySeparatorChar == '\\') key = key.Replace('\\', '-').Replace('/', '\\');
                                if (!proofs.TryAdd(key, proof)) throw InvalidRarHeader();
                            }
                            needsJoin |= volumes.Count > 1 && (flags & Rar5SplitFlags) != 0 && fileHeader.CipherParameters is not null;
                        }
                        if (volumeBlocks is not null && type is 1 or 2 or 5)
                        {
                            // Bound the retained headers needed for the virtual view of a multipart archive.
                            headerBytes += header.Length;
                            if (headerBytes > 64 * 1024 * 1024) volumeBlocks = null;
                            else volumeBlocks.Add(new(volume, type, flags, (int)extraSize, body, fileHeader,
                                new(input, input.Position, (long)dataSize)));
                        }
                        if (type == 5) break;
                        input.Position += (long)dataSize;
                    }
                }
                catch (IOException error) when (cipher is not null && !passwordVerified && error is not ArchivePasswordException)
                {
                    throw new ArchivePasswordException(I18n.Diagnostic("The encrypted RAR5 headers could not be checked with this password.", "7a11d60f15d1"));
                }
                finally { cipher?.Dispose(); }
            }
            if (!needsJoin) return new(proofs, null);
            if (volumeBlocks is null) throw new IOException(I18n.Diagnostic("The RAR5 file headers are too large for the multi-part unpacking.", "333079476e7d"));
            return new(proofs, JoinRar5Volumes(volumeBlocks, volumes.Count, token));
        }
        finally
        {
            foreach (var stream in volumes) stream.Position = 0;
        }
    }

    private static ReadOnlyMemory<byte> ReadRar5Header(Stream input, Aes? cipher)
    {
        byte[] raw = cipher is null ? ReadRar5PlainBlock(input) : ReadRar5EncryptedBlock(input, cipher);
        int length = Rar5HeaderSize(raw.AsSpan(4), out int sizeBytes);
        int bytesWithSize = sizeBytes + length;
        if (bytesWithSize > raw.Length - 4) throw InvalidRarHeader();
        var headerCrc = new Crc32Accumulator();
        headerCrc.Append(raw.AsSpan(4, bytesWithSize));
        if (headerCrc.Value != BinaryPrimitives.ReadUInt32LittleEndian(raw)) throw InvalidRarHeader();
        return raw.AsMemory(4 + sizeBytes, length);
    }

    private static byte[] ReadRar5PlainBlock(Stream input)
    {
        Span<byte> prefix = stackalloc byte[7];
        input.ReadExactly(prefix[..4]);
        int count = 0;
        int next;
        do
        {
            if (count == 3 || (next = input.ReadByte()) < 0) throw InvalidRarHeader();
            prefix[4 + count++] = (byte)next;
        } while ((next & 0x80) != 0);
        int length = Rar5HeaderSize(prefix.Slice(4, count), out _);
        if (length > input.Length - input.Position) throw InvalidRarHeader();
        var raw = new byte[4 + count + length];
        prefix[..(4 + count)].CopyTo(raw);
        input.ReadExactly(raw.AsSpan(4 + count));
        return raw;
    }

    private static byte[] ReadRar5EncryptedBlock(Stream input, Aes cipher)
    {
        Span<byte> iv = stackalloc byte[Rar5CipherBlock];
        Span<byte> first = stackalloc byte[Rar5CipherBlock];
        Span<byte> clear = stackalloc byte[Rar5CipherBlock];
        input.ReadExactly(iv);
        input.ReadExactly(first);
        cipher.DecryptCbc(first, iv, clear, PaddingMode.None);
        int length = Rar5HeaderSize(clear[4..], out int sizeBytes);
        int padded = (4 + sizeBytes + length + Rar5CipherBlock - 1) & ~(Rar5CipherBlock - 1);
        if (padded == Rar5CipherBlock) return clear.ToArray();
        if (padded - Rar5CipherBlock > input.Length - input.Position) throw InvalidRarHeader();
        var encrypted = new byte[padded];
        first.CopyTo(encrypted);
        input.ReadExactly(encrypted.AsSpan(Rar5CipherBlock));
        return cipher.DecryptCbc(encrypted, iv, PaddingMode.None);
    }

    private static int Rar5HeaderSize(ReadOnlySpan<byte> bytes, out int width)
    {
        var fields = new RarHeaderFields(bytes[..Math.Min(3, bytes.Length)]);
        ulong length = fields.Variable();
        width = Math.Min(3, bytes.Length) - fields.Remaining;
        return length is > 0 and <= Rar5MaximumHeader ? (int)length : throw InvalidRarHeader();
    }

    private static Aes Rar5HeaderCipher(ref RarHeaderFields fields, string password, out bool verified)
    {
        if (fields.Variable() != 0) throw new IOException(I18n.Diagnostic("This RAR5 header encryption is not supported.", "bf779bcc0e9c"));
        ulong flags = fields.Variable();
        int iterations = Rar5Iterations(fields.Take(1)[0]);
        var salt = fields.Take(16);
        verified = false;
        if ((flags & 1) != 0)
        {
            var check = fields.Take(12);
            var digest = SHA256.HashData(check[..8]);
            if (CryptographicOperations.FixedTimeEquals(check[8..], digest.AsSpan(0, 4)))
            {
                Span<byte> derived = stackalloc byte[32];
                Span<byte> folded = stackalloc byte[8];
                folded.Clear();
                try
                {
                    Rfc2898DeriveBytes.Pbkdf2(password.AsSpan(), salt, derived, iterations + 32, HashAlgorithmName.SHA256);
                    for (int i = 0; i < derived.Length; i++) folded[i % folded.Length] ^= derived[i];
                    if (!CryptographicOperations.FixedTimeEquals(check[..8], folded))
                        throw new ArchivePasswordException(I18n.Diagnostic("The password does not match the RAR5 header check.", "66003a0b988c"));
                    verified = true;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(derived);
                    CryptographicOperations.ZeroMemory(folded);
                }
            }
        }

        byte[] key = new byte[32];
        var aes = Aes.Create();
        try
        {
            Rfc2898DeriveBytes.Pbkdf2(password.AsSpan(), salt, key, iterations, HashAlgorithmName.SHA256);
            aes.Key = key;
            return aes;
        }
        catch { aes.Dispose(); throw; }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static int Rar5Iterations(int power) => power <= 24 ? 1 << power :
        throw new IOException(I18n.Diagnostic("The RAR5 archive exceeds the key derivation limit.", "65a7e3b0df10"));

    private static Rar5File ReadRar5File(ref RarHeaderFields file, ref RarHeaderFields extras)
    {
        ulong flags = file.Variable();
        _ = file.Variable(); // Unpacked size
        ulong attributes = file.Variable();
        if ((flags & 2) != 0) _ = file.Take(4);
        uint? crc = (flags & 4) != 0 ? BinaryPrimitives.ReadUInt32LittleEndian(file.Take(4)) : null;
        ulong compression = file.Variable();
        ulong hostOs = file.Variable();
        ulong nameLength = file.Variable();
        if (nameLength is 0 or > 65535) throw InvalidRarHeader();
        string name = Encoding.UTF8.GetString(file.Take((int)nameLength));
        if ((flags & 1) != 0) return new(name, compression, attributes, hostOs, false, null, null);

        bool redirected = false;
        byte[]? cipherParameters = null;
        byte[]? blake2Sp = null;
        Rar5Mac? mac = null;
        while (extras.Remaining > 0)
        {
            ulong size = extras.Variable();
            if (size is 0 || size > (ulong)extras.Remaining) throw InvalidRarHeader();
            var record = new RarHeaderFields(extras.Take((int)size));
            ulong type = record.Variable();
            if (type == 5) redirected = true;
            if (type == 2)
            {
                if (record.Variable() != 0) continue; // Unrecognized hash type
                if (blake2Sp is not null || record.Remaining != 32) throw InvalidRarHeader();
                blake2Sp = record.Take(32).ToArray();
                continue;
            }
            if (type != 1) continue;
            if (cipherParameters is not null || record.Variable() != 0) throw InvalidRarHeader();
            ulong encryptionFlags = record.Variable();
            cipherParameters = record.Take(33).ToArray(); // KDF count, salt and IV
            int iterations = Rar5Iterations(cipherParameters[0]);
            if ((encryptionFlags & 1) != 0) _ = record.Take(12);
            if ((encryptionFlags & 2) != 0) mac = new(iterations + 16, cipherParameters.AsSpan(1, 16).ToArray());
        }
        return new(name, compression, attributes, hostOs, redirected,
            new(crc, blake2Sp, cipherParameters is not null, mac), cipherParameters);
    }

    private static uint Rar5Checksum(uint crc, Rar5Mac mac, string password)
    {
        Span<byte> message = stackalloc byte[4];
        Span<byte> digest = stackalloc byte[32];
        try
        {
            BinaryPrimitives.WriteUInt32LittleEndian(message, crc);
            Rar5IntegrityMac(message, mac, password, digest);
            uint result = 0;
            for (int index = 0; index < digest.Length; index += sizeof(uint))
                result ^= BinaryPrimitives.ReadUInt32LittleEndian(digest[index..]);
            return result;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(digest);
        }
    }

    private static bool MatchesRar5Digest(byte[] actual, byte[] expected, Rar5Mac? mac, string password)
    {
        if (mac is null) return CryptographicOperations.FixedTimeEquals(actual, expected);
        Span<byte> digest = stackalloc byte[32];
        Rar5IntegrityMac(actual, mac, password, digest);
        return CryptographicOperations.FixedTimeEquals(digest, expected);
    }

    private static void Rar5IntegrityMac(ReadOnlySpan<byte> message, Rar5Mac mac, string password, Span<byte> digest)
    {
        Span<byte> key = stackalloc byte[32];
        try
        {
            Rfc2898DeriveBytes.Pbkdf2(password.AsSpan(), mac.Salt, key, mac.Iterations, HashAlgorithmName.SHA256);
            HMACSHA256.HashData(key, message, digest);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static IOException InvalidRarHeader() => new("The RAR5 archive contains an invalid or incomplete header.");

    private ref struct RarHeaderFields
    {
        private ReadOnlySpan<byte> data;
        internal RarHeaderFields(ReadOnlySpan<byte> data) => this.data = data;

        internal readonly int Remaining => data.Length;

        internal ReadOnlySpan<byte> Take(int size)
        {
            if (size < 0 || size > Remaining) throw InvalidRarHeader();
            var result = data[..size];
            data = data[size..];
            return result;
        }

        internal ulong Variable()
        {
            ulong result = 0;
            for (int shift = 0; shift <= 63; shift += 7)
            {
                byte part = Take(1)[0];
                if (shift == 63 && part > 1) throw InvalidRarHeader();
                result |= (ulong)(part & 0x7f) << shift;
                if ((part & 0x80) == 0) return result;
            }
            throw InvalidRarHeader();
        }
    }
}
