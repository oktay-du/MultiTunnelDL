using System.Diagnostics;
using MultiTunnelDL.Core;

internal static class ManagedArchiveChecks
{
    public static async Task Run(string root)
    {
        CheckBlake2Sp();
        await CheckClassicZip(root);
        await CheckNestedZip(root);
        var program = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip", "7z.exe");
        if (!File.Exists(program)) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var token = timeout.Token;
        var source = Path.Combine(root, "managed-source");
        Directory.CreateDirectory(source);
        var payload = Path.Combine(source, "payload.bin");
        var bytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(20480);
        await File.WriteAllBytesAsync(payload, bytes, token);
        var zip = Path.Combine(root, "encrypted.zip");
        await Run7z("a", "-tzip", "-mem=AES256", "-pfixture-aes", zip, payload);
        string zipOutput = Path.Combine(root, "aes-output");
        var options = new ArchiveExtractOptions(zipOutput, false);
        await RejectPassword(() => ArchiveExtraction.Preview(zip, options, token, password: "wrong-fixture"));
        await RejectPassword(() => ArchiveExtraction.Extract(zip, options, token, password: "wrong-fixture"));
        var preview = await ArchiveExtraction.Preview(zip, options, token, password: "fixture-aes");
        Check(preview is { Files: 1, Entries: [{ Entry: "payload.bin", Exists: false }] } && preview.PlannedBytes == bytes.Length &&
            preview.Entries[0].Target == Path.Combine(zipOutput, "payload.bin") && !Directory.Exists(zipOutput),
            "An encrypted archive preview uses the extraction path rules without creating the destination");
        Check(!Directory.Exists(zipOutput), "A rejected password does not create output");
        var aes = await ArchiveExtraction.Extract(zip, options, token, savedPasswords: ["wrong-fixture", "fixture-aes"]);
        Check(aes.Files == 1 && File.ReadAllBytes(Path.Combine(zipOutput, "payload.bin")).SequenceEqual(bytes), "Encrypted ZIP password candidates");
        await CheckPasswordRetry(root, zip, bytes, token);

        var encrypted7z = Path.Combine(root, "protected.7z");
        await Run7z("a", "-t7z", "-mhe=on", "-pfixture-header", encrypted7z, payload);
        string sevenOutput = Path.Combine(root, "seven-output");
        await RejectPassword(() => ArchiveExtraction.Extract(encrypted7z, options with { Folder = sevenOutput }, token));
        var seven = await ArchiveExtraction.Extract(encrypted7z, options with { Folder = sevenOutput }, token, password: "fixture-header");
        Check(seven.Files == 1 && File.ReadAllBytes(Path.Combine(sevenOutput, "payload.bin")).SequenceEqual(bytes), "7z encrypted file names and contents");

        var split = Path.Combine(root, "split.7z");
        await Run7z("a", "-t7z", "-mx0", "-v8k", split, payload);
        string splitOutput = Path.Combine(root, "split-output");
        var result = await ArchiveExtraction.Extract(split + ".001", options with { Folder = splitOutput }, token);
        Check(result.Files == 1 && File.ReadAllBytes(Path.Combine(splitOutput, "payload.bin")).SequenceEqual(bytes), "Multipart 7z reconstruction");
        File.Move(split + ".002", split + ".second-test-part");
        try
        {
            await ArchiveExtraction.Extract(split + ".001", options with { Folder = Path.Combine(root, "missing-volume") }, token);
            throw new InvalidOperationException("A missing middle volume must be rejected.");
        }
        catch (IOException error) when (error.Message.Contains("Part", StringComparison.OrdinalIgnoreCase)) { }
        var splitZip = Path.Combine(root, "split-zip.zip");
        await Run7z("a", "-tzip", "-mx0", "-v8k", splitZip, payload);
        string splitZipOutput = Path.Combine(root, "split-zip-output");
        var zipResult = await ArchiveExtraction.Extract(splitZip + ".001", options with { Folder = splitZipOutput }, token);
        Check(zipResult.Files == 1 && File.ReadAllBytes(Path.Combine(splitZipOutput, "payload.bin")).SequenceEqual(bytes), "Numbered ZIP volumes");
        Console.WriteLine("AES ZIP password trial, encrypted 7z headers, split ZIP/7z extraction and missing volume verified.");

        var rarProgram = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WinRAR", "Rar.exe");
        if (File.Exists(rarProgram))
        {
            var rar = Path.Combine(root, "protected-rar.rar");
            await RunWriter(rarProgram, ["a", "-cfg-", "-inul", "-m0", "-ep", "-hpfixture-rar", rar, payload]);
            var rarOutput = Path.Combine(root, "rar-output");
            await RejectPassword(() => ArchiveExtraction.Extract(rar, options with { Folder = rarOutput }, token));
            var unpacked = await ArchiveExtraction.Extract(rar, options with { Folder = rarOutput }, token, password: "fixture-rar");
            Check(unpacked.Files == 1 && File.ReadAllBytes(Path.Combine(rarOutput, "payload.bin")).SequenceEqual(bytes), "Encrypted RAR");

            var rarSplit = Path.Combine(root, "multi-rar.rar");
            await RunWriter(rarProgram, ["a", "-cfg-", "-inul", "-m0", "-ep", "-v8k", rarSplit, payload]);
            var first = Directory.GetFiles(root, "multi-rar.part*.rar").Order(StringComparer.Ordinal).First();
            var splitRarOutput = Path.Combine(root, "multi-rar-output");
            var unpackedSplit = await ArchiveExtraction.Extract(first, options with { Folder = splitRarOutput }, token);
            Check(unpackedSplit.Files == 1 && File.ReadAllBytes(Path.Combine(splitRarOutput, "payload.bin")).SequenceEqual(bytes), "Multipart RAR");
            var encryptedVolume = Path.Combine(root, "multi-encrypted.rar");
            await RunWriter(rarProgram, ["a", "-cfg-", "-inul", "-m0", "-ep", "-pfixture-rar-mac", "-v8k", encryptedVolume, payload]);
            var encryptedFirst = Directory.GetFiles(root, "multi-encrypted.part*.rar").Order(StringComparer.Ordinal).First();
            var encryptedOutput = Path.Combine(root, "multi-encrypted-output");
            var encryptedOptions = options with { Folder = encryptedOutput };
            await RejectPassword(() => ArchiveExtraction.Extract(encryptedFirst, encryptedOptions, token, password: "wrong-fixture"));
            Check(!Directory.Exists(encryptedOutput), "Encrypted RAR5 volumes with an invalid password do not create output");
            var encryptedSplit = await ArchiveExtraction.Extract(encryptedFirst, encryptedOptions, token, password: "fixture-rar-mac");
            Check(encryptedSplit.Files == 1 && File.ReadAllBytes(Path.Combine(encryptedOutput, "payload.bin")).SequenceEqual(bytes),
                "Encrypted RAR5 volume output passed the keyed CRC check");
            var blakeArchive = Path.Combine(root, "protected-blake2sp.rar");
            await RunWriter(rarProgram, ["a", "-ma5", "-cfg-", "-inul", "-m0", "-ep", "-htb", "-hpfixture-blake", blakeArchive, payload]);
            var blakeOutput = Path.Combine(root, "blake2sp-output");
            var blakeOptions = options with { Folder = blakeOutput };
            await RejectPassword(() => ArchiveExtraction.Extract(blakeArchive, blakeOptions, token, password: "wrong-fixture"));
            Check(!Directory.Exists(blakeOutput), "A rejected BLAKE2sp RAR5 password does not create output");
            var blakeResult = await ArchiveExtraction.Extract(blakeArchive, blakeOptions, token,
                password: "wrong-fixture", savedPasswords: ["fixture-blake"]);
            Check(blakeResult.Files == 1 && File.ReadAllBytes(Path.Combine(blakeOutput, "payload.bin")).SequenceEqual(bytes),
                "Encrypted RAR5 headers exposed a keyed BLAKE2sp digest for the checked output");
            Console.WriteLine("Encrypted RAR5 CRC32 and BLAKE2sp checks and multipart RAR verified.");
        }

        Task Run7z(params string[] args) => RunWriter(program, args);

        async Task RunWriter(string executable, string[] args)
        {
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new IOException("Unable to start fixture archive writer.");
            var output = process.StandardOutput.ReadToEndAsync(token);
            var error = process.StandardError.ReadToEndAsync(token);
            await process.WaitForExitAsync(token);
            if (process.ExitCode != 0) throw new IOException(await error + await output);
        }

        static async Task RejectPassword(Func<Task> attempt)
        {
            try { await attempt(); }
            catch (ArchivePasswordException) { return; }
            throw new InvalidOperationException("Expected a password requirement.");
        }

    }

    private static void Check(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }

    private static void CheckBlake2Sp()
    {
        // Unkeyed known-answer vectors from the BLAKE2 reference repository.
        var empty = new Blake2Sp();
        Check(Convert.ToHexStringLower(empty.Finish()) == "dd0e891776933f43c7d032b08a917e25741f8aa9a12c12e1cac8801500f2ca4f",
            "BLAKE2sp empty-file digest");
        byte[] first = Enumerable.Range(0, 65).Select(index => (byte)index).ToArray();
        var partial = new Blake2Sp();
        partial.Append(first.AsSpan(0, 63));
        partial.Append(first.AsSpan(63));
        Check(Convert.ToHexStringLower(partial.Finish()) == "fff24d3cc729d395daf978b0157306cb495797e6c8dca1731d2f6f81b849baae",
            "BLAKE2sp digest across a stripe boundary");
        byte[] multiple = Enumerable.Range(0, 2048).Select(index => (byte)index).ToArray();
        var contiguous = new Blake2Sp();
        contiguous.Append(multiple);
        var chunked = new Blake2Sp();
        for (int offset = 0; offset < multiple.Length; offset += 47)
            chunked.Append(multiple.AsSpan(offset, Math.Min(47, multiple.Length - offset)));
        Check(chunked.Finish().SequenceEqual(contiguous.Finish()), "BLAKE2sp chunking across full rounds of leaf blocks");
    }

    private static async Task CheckNestedZip(string root)
    {
        var third = Zip("depth-3.txt", "no recursive extraction"u8.ToArray());
        var second = Zip("lower.zip", third);
        var outer = Path.Combine(root, "contains-zip.zip");
        await File.WriteAllBytesAsync(outer, Zip("inner.zip", second));
        var normal = Path.Combine(root, "nest-default");
        var normalResult = await ArchiveExtraction.Extract(outer, new(normal, Subfolder: false), default);
        if (normalResult.Files != 1 || Directory.Exists(Path.Combine(normal, "inner")))
            throw new InvalidOperationException("Nested extraction must be opt-in.");
        var enabled = Path.Combine(root, "nest-enabled");
        var nested = await ArchiveExtraction.Extract(outer, new ArchiveExtractOptions(enabled, Subfolder: false)
            { ExtractNestedZip = true }, default);
        var inner = Path.Combine(enabled, "inner");
        if (nested.Files != 2 || nested.NestedFolders is not [var child] || child != inner ||
            !File.ReadAllBytes(Path.Combine(inner, "lower.zip")).SequenceEqual(third) || Directory.Exists(Path.Combine(inner, "lower")))
            throw new InvalidOperationException("Only the first nesting level should be extracted under its own folder.");
        var limited = Path.Combine(root, "nest-limit");
        try
        {
            await ArchiveExtraction.Extract(outer, new ArchiveExtractOptions(limited, Subfolder: false, MaxBytes: second.Length + 1)
                { ExtractNestedZip = true }, default);
            throw new InvalidOperationException("Nested extraction accepted data exceeding the shared budget.");
        }
        catch (IOException) when (File.Exists(Path.Combine(limited, "inner.zip")) && !Directory.Exists(Path.Combine(limited, "inner"))) { }

        static byte[] Zip(string name, byte[] data)
        {
            using var output = new MemoryStream();
            using (var zip = new System.IO.Compression.ZipArchive(output, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            using (var entry = zip.CreateEntry(name).Open()) entry.Write(data);
            return output.ToArray();
        }
    }

    private static async Task CheckPasswordRetry(string root, string zip, byte[] expected, CancellationToken token)
    {
        const string id = "protected-nzb";
        var staging = Path.Combine(root, $".dna-{id}.part");
        Directory.CreateDirectory(staging);
        File.Copy(zip, Path.Combine(staging, "secured.zip"));
        Directory.CreateDirectory(Path.Combine(root, id));
        var previous = Storage.Read();
        var fixture = Storage.Read();
        fixture.Jobs = [new(id, $"{id}.nzb", "fixture")
            { Kind = "usenet", File = staging, Status = "Conflict", PendingOutputName = id }];
        fixture.AutoExtractZip = true;
        Storage.Save(fixture);
        try
        {
            await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
            await engine.ResolveDestinationConflict(id, "rename");
            await engine.RunUntilIdle(token);
            if (engine.TaskDetails(id) is not
                { Archive: { Status: "password", InputReceipts: [{ Name: "secured.zip", Outcome: "password" }] }, CanRetryArchive: true })
                throw new InvalidOperationException("A password-protected NZB did not offer archive retry.");

            engine.RetryArchiveTask(id, "wrong-fixture");
            await engine.RunUntilIdle(token);
            if (engine.TaskDetails(id).Archive?.Status != "password")
                throw new InvalidOperationException("A wrong retry password must retain the password error.");

            engine.RetryArchiveTask(id, "fixture-aes");
            await engine.RunUntilIdle(token);
            var task = engine.TaskDetails(id);
            var stored = Storage.Read();
            if (task.Archive is not { Status: "finished", Files: 1,
                    InputReceipts: [{ Name: "secured.zip", Outcome: "finished", WrittenFiles: 1 } receipt] } ||
                receipt.WrittenBytes != expected.Length || task.CanRetryArchive ||
                stored.Jobs.Single().Archive?.InputReceipts.SingleOrDefault() != receipt ||
                !File.ReadAllBytes(Path.Combine(task.Output!, "secured", "payload.bin")).SequenceEqual(expected) ||
                stored.ArchivePasswords.Contains("fixture-aes") || stored.Jobs.Single().JobArchivePasswords is not null)
                throw new InvalidOperationException("A retry password was saved or did not produce the expected bytes.");
        }
        finally { Storage.Save(previous); }
    }

    private static async Task CheckClassicZip(string root)
    {
        using var buffer = new MemoryStream();
        var payload = new byte[4096];
        new Random(13).NextBytes(payload);
        using (var zip = new System.IO.Compression.ZipArchive(buffer, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = zip.CreateEntry("classic.bin", System.IO.Compression.CompressionLevel.NoCompression).Open())
            entry.Write(payload);
        var bytes = buffer.ToArray();
        var end = bytes.Length - 22;
        var central = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(end + 16, 4));
        const int splitAt = 1024;
        // The local header is on disk zero after the split marker. The directory is on disk one.
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(central + 42, 4), 4);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(end + 4, 2), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(end + 6, 2), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(end + 16, 4), central - splitAt);
        var first = Path.Combine(root, "classic.z01");
        var final = Path.Combine(root, "classic.zip");
        await File.WriteAllBytesAsync(first, [0x50, 0x4b, 0x07, 0x08, .. bytes[..splitAt]]);
        await File.WriteAllBytesAsync(final, bytes[splitAt..]);
        if (!ArchiveExtraction.AutomaticArchiveInputs([first, final], additionalFormats: true, splitZip: true).SequenceEqual([final]) ||
            ArchiveExtraction.AutomaticArchiveInputs([first, final], additionalFormats: true, splitZip: false).Length != 0 ||
            !ArchiveExtraction.UniqueArchiveRetryInputs([first, final]).SequenceEqual([final]))
            throw new InvalidOperationException("Classic ZIP automatic extraction or retry did not select a single canonical input.");
        foreach (var path in new[] { first, final })
        {
            var destination = Path.Combine(root, Path.GetExtension(path)[1..] + "-classic-result");
            var options = new ArchiveExtractOptions(destination, Subfolder: false);
            var preview = await ArchiveExtraction.Preview(path, options, default, offset: 1, limit: 1);
            if (preview is not { Files: 1, TotalEntries: 1, Offset: 1, Entries: [] } || Directory.Exists(destination))
                throw new InvalidOperationException("Split ZIP preview did not preserve total counts or wrote to the destination.");
            var result = await ArchiveExtraction.Extract(path, options, default);
            if (result.Files != 1 || !File.ReadAllBytes(Path.Combine(destination, "classic.bin")).SequenceEqual(payload))
                throw new InvalidOperationException("Classic split ZIP reconstruction failed.");
        }
        File.Move(final, final + ".test-backup");
        if (!ArchiveExtraction.AutomaticArchiveInputs([first], additionalFormats: false, splitZip: true).SequenceEqual([first]))
            throw new InvalidOperationException("An opted-in incomplete split archive must report the missing final volume.");
        var missing = Path.Combine(root, "classic-incomplete");
        try
        {
            await ArchiveExtraction.Extract(first, new(missing, Subfolder: false), default);
            throw new InvalidOperationException("A split archive without its final ZIP disk must be rejected.");
        }
        catch (IOException) when (!Directory.Exists(missing)) { }
        Console.WriteLine("Classic ZIP disks .z01 + .zip verified from either entry point.");
    }
}
