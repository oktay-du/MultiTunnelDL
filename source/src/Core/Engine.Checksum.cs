using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record FileChecksumResult(string Algorithm, string Digest, bool? Matches, DateTimeOffset CheckedAt);
public sealed record ChecksumImportResult(int Matched, int Entries, string[] Unmatched);

public sealed partial class Engine
{
    private sealed record ExpectedHash(string Algorithm, string Digest, long? Length = null)
    {
        public string Stored => Length is long size
            ? $"ED2K:{Digest}:{size.ToString(System.Globalization.CultureInfo.InvariantCulture)}" : $"{Algorithm}:{Digest}";

        public static ExpectedHash? Parse(string? text)
        {
            if (text?.TrimStart().StartsWith("ed2k://", StringComparison.OrdinalIgnoreCase) == true)
            {
                var link = Ed2kFile.Parse(text);
                return new("ED2K", link.Digest.ToUpperInvariant(), link.Size);
            }
            var value = text?.Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(value)) return null;
            if (value.StartsWith("ED2K:", StringComparison.Ordinal))
            {
                var parts = value.Split(':');
                if (parts.Length is 2 or 3 && parts[1].Length == 32 && parts[1].All(char.IsAsciiHexDigit))
                {
                    if (parts.Length == 2) return new("ED2K", parts[1]);
                    if (long.TryParse(parts[2], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var size))
                        return new("ED2K", parts[1], size);
                }
                throw new FormatException(I18n.Diagnostic("ED2K is expected followed by a 32-digit hex value or an eD2k file link.", "dfc160a79a86"));
            }
            var hash = value.Contains(':') ? value.Split(':', 2) : ["", value];
            var algorithm = hash[1].Length switch { 8 => "CRC32", 32 => "MD5", 40 => "SHA1", 64 => "SHA256", _ => "" };
            if (algorithm.Length == 0 || hash[1].Any(character => !Uri.IsHexDigit(character)) ||
                (hash[0].Length > 0 && hash[0].Replace("-", "") != algorithm))
                throw new FormatException(I18n.Diagnostic("Allowed are CRC32, MD5, SHA-1 and SHA-256 as hex value and ED2K with prefix or file link.", "18f8d0882ffb"));
            return new(algorithm, hash[1]);
        }
    }

    public void SetTaskChecksum(string id, string? checksum)
    {
        var expected = ExpectedHash.Parse(checksum);
        lock (gate)
        {
            var job = state.Jobs.Find(item => item.Id == id) ?? throw new FormatException(I18n.Diagnostic("Unknown download ID.", "0299654def61"));
            if (running.ContainsKey(id)) throw new FormatException(I18n.Diagnostic("Stop the order before you change the expected checksum.", "f9d041b55977"));
            var previous = (job.ExpectedChecksum, job.Checksum);
            job.ExpectedChecksum = expected?.Stored;
            job.Checksum = null;
            try { Storage.Save(state); }
            catch { (job.ExpectedChecksum, job.Checksum) = previous; throw; }
        }
    }

    public async Task<FileChecksumResult> CheckTaskChecksum(string id, CancellationToken token)
    {
        DownloadItem job;
        string path;
        string? saved;
        lock (gate)
        {
            job = state.Jobs.Find(item => item.Id == id) ?? throw new FormatException(I18n.Diagnostic("Unknown download ID.", "0299654def61"));
            if (job.Status != "Finished" || !Path.IsPathFullyQualified(job.File) || !File.Exists(job.File))
                throw new IOException(I18n.Diagnostic("For the checksum, a finished download with a single file is required.", "d83bb500d014"));
            (path, saved) = (job.File, job.ExpectedChecksum);
        }
        var result = await ReadChecksum(path, ExpectedHash.Parse(saved), token);
        lock (gate)
        {
            if (!state.Jobs.Any(item => ReferenceEquals(item, job)) || job.File != path || job.ExpectedChecksum != saved)
                throw new IOException(I18n.Diagnostic("The job or checksum specification has changed during the test.", "c3a8d6a50df4"));
            var previous = job.Checksum;
            job.Checksum = result;
            try { Storage.Save(state); }
            catch { job.Checksum = previous; throw; }
        }
        return result;
    }

    public async Task<ChecksumImportResult> ImportTaskChecksums(IEnumerable<string> ids, string path, CancellationToken token)
    {
        var selection = ids.Take(501).ToHashSet(StringComparer.Ordinal);
        if (selection.Count is < 1 or > 500) throw new FormatException(I18n.Diagnostic("Select one to 500 orders for the checksum import.", "8c1ed204288f"));
        var format = Path.GetExtension(path).ToLowerInvariant();
        if (format is not (".sfv" or ".md5" or ".sha1" or ".sha256" or ".txt"))
            throw new FormatException(I18n.Diagnostic("Support is provided for SFV, MD5, SHA1, SHA256 and text checksum lists.", "d65637a6f1af"));
        await using var stream = File.OpenRead(path);
        if (stream.Length > 1048576) throw new FormatException(I18n.Diagnostic("The checksum list may be up to 1 MiB in size.", "b7a06c6cc046"));
        using var reader = new StreamReader(stream);
        Dictionary<string, ExpectedHash> entries = new(StringComparer.OrdinalIgnoreCase);
        for (int count = 0; await reader.ReadLineAsync(token) is { } raw; count++)
        {
            if (count >= 20000) throw new FormatException(I18n.Diagnostic("The checksum list contains more than 20,000 lines.", "238d6ef2691a"));
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#')) continue;
            var item = format == ".sfv" ? line.LastIndexOfAny([' ', '\t']) : line.IndexOfAny([' ', '\t']);
            if (item <= 0) throw new FormatException($"{I18n.Diagnostic("Checksum format in row", "70216d3482ed")} {count + 1} {I18n.Diagnostic("not recognized.", "0b894e9a6dc4")}");
            var (filename, digest) = format == ".sfv" ? (line[..item].TrimEnd(), line[(item + 1)..]) :
                (line[(item + 1)..].TrimStart().TrimStart('*'), line[..item]);
            var bsd = format == ".txt" ? Regex.Match(line, @"^(CRC32|MD5|SHA-?[0-9]{1,3}) \((.+)\) = ([a-fA-F0-9]+)$",
                RegexOptions.CultureInvariant) : Match.Empty;
            if (bsd.Success) (filename, digest) = (bsd.Groups[2].Value, bsd.Groups[1].Value + ":" + bsd.Groups[3].Value);
            var expected = ExpectedHash.Parse(digest) ?? throw new FormatException($"{I18n.Diagnostic("In line", "1f4191d421f4")} {count + 1} {I18n.Diagnostic("The checksum is missing.", "d075c9c5fc78")}");
            if (format switch { ".sfv" => expected.Algorithm != "CRC32", ".md5" => expected.Algorithm != "MD5",
                ".sha1" => expected.Algorithm != "SHA1", ".sha256" => expected.Algorithm != "SHA256", _ => false })
                throw new FormatException($"{I18n.Diagnostic("The checksum in row", "ab12b60f15df")} {count + 1} {I18n.Diagnostic("Does not fit the file type.", "87bef2705b5f")}");
            var name = ManifestName(filename);
            if (entries.TryGetValue(name, out var prior) && prior != expected)
                throw new FormatException($"{I18n.Diagnostic("The checksum list contains conflicting values for", "e5fe37a11566")} {name}.");
            entries[name] = expected;
        }
        if (entries.Count == 0) throw new FormatException(I18n.Diagnostic("The checksum list does not contain any entries.", "f3517418f581"));
        lock (gate)
        {
            var changes = new List<(DownloadItem Job, string? Expected, FileChecksumResult? Result)>();
            var skipped = new List<string>();
            foreach (var id in selection)
            {
                var job = state.Jobs.Find(item => item.Id == id);
                if (job is null || running.ContainsKey(id) || !entries.TryGetValue(TaskName(job), out var found))
                {
                    skipped.Add(job is null ? id : TaskName(job));
                    continue;
                }
                changes.Add((job, job.ExpectedChecksum, job.Checksum));
                job.ExpectedChecksum = found.Stored;
                job.Checksum = null;
            }
            try { if (changes.Count > 0) Storage.Save(state); }
            catch
            {
                foreach (var (job, expected, result) in changes) (job.ExpectedChecksum, job.Checksum) = (expected, result);
                throw;
            }
            return new(changes.Count, entries.Count, [.. skipped]);
        }

        static string ManifestName(string name)
        {
            var normalized = name.Replace('\\', '/');
            if (normalized.Length == 0 || normalized.Any(char.IsControl)) throw new FormatException(I18n.Diagnostic("Invalid file name in the checksum list.", "5842099f2487"));
            // A manifest only supplies names and values. It never authorizes reading a second file.
            return normalized[(normalized.LastIndexOf('/') + 1)..];
        }
    }

    private static async Task<FileChecksumResult> ReadChecksum(string path, ExpectedHash? expected, CancellationToken token)
    {
        if (!File.Exists(path)) throw new IOException("The checksum requires a single file as output.");
        var algorithm = expected?.Algorithm ?? "CRC32";
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (expected is { Algorithm: "ED2K" })
        {
            var length = stream.Length;
            var (raw, alternate) = await Ed2kFile.Hash(stream, token);
            var primary = Convert.ToHexString(raw);
            var fallback = alternate is null ? null : Convert.ToHexString(alternate);
            var actual = expected.Digest == fallback && fallback is not null ? fallback : primary;
            return new("ED2K", actual, (expected.Length is null || expected.Length == length) &&
                stream.Position == length && expected.Digest == actual, DateTimeOffset.UtcNow);
        }
        string digest;
        if (algorithm == "CRC32")
        {
            var crc = new Crc32Accumulator();
            var buffer = new byte[65536];
            int read;
            while ((read = await stream.ReadAsync(buffer, token)) > 0) crc.Append(buffer.AsSpan(0, read));
            digest = crc.Value.ToString("X8");
        }
        else
        {
            var hash = algorithm switch
            {
                "MD5" => await MD5.HashDataAsync(stream, token),
                "SHA1" => await SHA1.HashDataAsync(stream, token),
                _ => await SHA256.HashDataAsync(stream, token)
            };
            digest = Convert.ToHexString(hash);
        }
        return new(algorithm, digest, expected is null ? null : expected.Digest == digest, DateTimeOffset.UtcNow);
    }
}
