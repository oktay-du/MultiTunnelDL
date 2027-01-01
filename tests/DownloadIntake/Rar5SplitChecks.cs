using System.Diagnostics;
using System.Security.Cryptography;
using MultiTunnelDL.Core;

internal static class Rar5SplitChecks
{
    internal static async Task Run(string winRar, string sourceFolder, string outputFolder)
    {
        if (!File.Exists(winRar) || !Directory.Exists(sourceFolder) || !Directory.Exists(outputFolder))
            throw new InvalidOperationException("The offline RAR5 test needs a local WinRAR and two existing folders.");
        string prefix = "mtdl-rar5-" + Guid.NewGuid().ToString("N");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(65));
        var token = timeout.Token;
        const string password = "local-rar5-fixture";
        var source = new byte[49173];
        new Random(28146).NextBytes(source);
        for (int offset = 1024; offset + 1024 <= source.Length; offset += 4096)
            source.AsSpan(0, 1024).CopyTo(source.AsSpan(offset, 1024));
        var options = new ArchiveExtractOptions(outputFolder, Subfolder: false);
        try
        {
            await Check("stored", ["-m0", "-p" + password, "-v8k"], encrypted: true, multipart: true, faults: true);
            await Check("compressed", ["-m3", "-p" + password, "-htb", "-v8k"], encrypted: true,
                multipart: true, faults: false);
            await Check("solid", ["-m3", "-hp" + password, "-htb", "-v8k", "-s"], encrypted: true,
                multipart: true, faults: false, solid: true);
            await Check("clear", ["-m3", "-v8k"], encrypted: false, multipart: true, faults: false);
            await Check("single", ["-m3", "-hp" + password, "-htb"], encrypted: true, multipart: false, faults: false);
            Console.WriteLine("All RAR5 samples matched their originals byte for byte.");
        }
        finally
        {
            foreach (var folder in new[] { sourceFolder, outputFolder })
                foreach (var path in Directory.EnumerateFiles(folder, prefix + "-*"))
                    File.Delete(path);
        }

        async Task Check(string label, string[] switches, bool encrypted, bool multipart, bool faults, bool solid = false)
        {
            string stem = prefix + "-" + label;
            var names = solid ? new[] { stem + "-a.bin", stem + "-b.bin" } : [stem + "-a.bin"];
            var filenames = names.Select(name => Path.Combine(sourceFolder, name)).ToArray();
            var payloads = solid ? new[] { source, source[4096..] } : [source];
            for (int i = 0; i < filenames.Length; i++)
                await File.WriteAllBytesAsync(filenames[i], payloads[i], token);
            string archive = Path.Combine(sourceFolder, stem + ".rar");
            await MakeArchive(["a", "-ma5", "-cfg-", "-inul", "-ep", .. switches, archive, .. filenames]);
            string[] volumes = multipart
                ? Directory.GetFiles(sourceFolder, stem + ".part*.rar").Order(StringComparer.Ordinal).ToArray()
                : [archive];
            if (multipart && volumes.Length < 3) throw new InvalidOperationException($"The {label} fixture was not split into three or more volumes.");
            string entry = multipart ? volumes[1] : archive;
            if (encrypted)
            {
                await Reject(() => ArchiveExtraction.Preview(entry, options, token, password: "wrong-password"), passwordOnly: true);
                await Reject(() => ArchiveExtraction.Extract(entry, options, token), passwordOnly: true);
                CheckDestinationsAbsent(names);
            }

            string[] hashes = volumes.Select(path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))).ToArray();
            var preview = await ArchiveExtraction.Preview(entry, options, token, password: encrypted ? password : null);
            if (preview.Files != names.Length || preview.PlannedBytes != payloads.Sum(bytes => (long)bytes.Length))
                throw new InvalidOperationException($"Wrong preview for {label}.");
            CheckDestinationsAbsent(names);
            var result = await ArchiveExtraction.Extract(entry, options, token, password: encrypted ? "wrong-password" : null,
                savedPasswords: encrypted ? [password] : []);
            if (result.Files != names.Length) throw new InvalidOperationException($"Wrong file count for {label}.");
            for (int i = 0; i < names.Length; i++)
            {
                string destination = Path.Combine(outputFolder, names[i]);
                if (!(await File.ReadAllBytesAsync(destination, token)).AsSpan().SequenceEqual(payloads[i]))
                    throw new InvalidOperationException($"Incorrect payload for {label}.");
                File.Delete(destination);
            }
            if (!volumes.Select(path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))).SequenceEqual(hashes))
                throw new InvalidOperationException("Extraction changed one of the source volumes.");
            Console.WriteLine($"RAR5 {label}: {volumes.Length} volume(s), {names.Length} file(s), byte checks passed.");

            if (!faults) return;
            foreach (string volume in new[] { volumes[1], volumes[^1] })
            {
                string displaced = volume + ".missing";
                File.Move(volume, displaced);
                try
                {
                    await Reject(() => ArchiveExtraction.Extract(volumes[0], options, token, password: password), passwordOnly: false);
                    CheckDestinationsAbsent(names);
                }
                finally { File.Move(displaced, volume); }
            }
            byte[] corrupt = await File.ReadAllBytesAsync(volumes[0], token);
            corrupt[corrupt.Length / 2] ^= 0x40;
            await File.WriteAllBytesAsync(volumes[0], corrupt, token);
            await Reject(() => ArchiveExtraction.Extract(volumes[0], options, token, password: password), passwordOnly: false);
            CheckDestinationsAbsent(names);
            Console.WriteLine("Missing and damaged RAR5 volumes were rejected without output.");
        }

        void CheckDestinationsAbsent(string[] names)
        {
            if (names.Any(name => File.Exists(Path.Combine(outputFolder, name))))
                throw new InvalidOperationException("Preview or failed extraction wrote an output file.");
        }

        async Task MakeArchive(string[] arguments)
        {
            var info = new ProcessStartInfo(winRar)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var arg in arguments) info.ArgumentList.Add(arg);
            using var process = Process.Start(info) ?? throw new IOException("WinRAR could not create the fixture.");
            var stdout = process.StandardOutput.ReadToEndAsync(token);
            var stderr = process.StandardError.ReadToEndAsync(token);
            try { await process.WaitForExitAsync(token); }
            finally { if (!process.HasExited) process.Kill(); }
            if (process.ExitCode != 0) throw new IOException(await stdout + await stderr);
        }

        static async Task Reject(Func<Task> operation, bool passwordOnly)
        {
            try { await operation(); }
            catch (ArchivePasswordException) { return; }
            catch (IOException) when (!passwordOnly) { return; }
            throw new InvalidOperationException("The invalid RAR5 extraction was accepted.");
        }
    }
}
