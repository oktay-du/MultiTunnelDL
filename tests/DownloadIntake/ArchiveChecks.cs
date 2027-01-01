using System.IO.Compression;
using System.Formats.Tar;
using MultiTunnelDL.Core;

internal static class ArchiveChecks
{
    public static async Task Run(string root)
    {
        var source = Path.Combine(root, "fixture.zip");
        var output = Path.Combine(root, "extracted");
        var time = new DateTimeOffset(2025, 1, 2, 12, 0, 0, TimeSpan.Zero).ToLocalTime();
        using (var archive = ZipFile.Open(source, ZipArchiveMode.Create))
        {
            Entry(archive, "main.txt", "fixture", time);
            Entry(archive, "empty/", null, time);
            Entry(archive, "logs/exclude.txt", "ignore", time);
            Entry(archive, "keep/content.txt", "keep", time);
        }
        var options = new ArchiveExtractOptions(output, true, "{archive}", 1, 2, 3, Excludes: ["## comment", "^logs/"]);
        var result = await ArchiveExtraction.ExtractZip(source, options, default);
        var target = Path.Combine(output, "fixture");
        var file = Path.Combine(target, "main.txt");
        Check(result is { Files: 2, Folders: 2, Excluded: 1, Bytes: 11 } && result.Folder == target &&
            Directory.Exists(Path.Combine(target, "empty")) && !Directory.Exists(Path.Combine(target, "logs")) &&
            File.ReadAllText(file) == "fixture" && File.GetLastWriteTimeUtc(file) == time.UtcDateTime);
        await Reject(() => ArchiveExtraction.ExtractZip(source, options, default));
        File.WriteAllText(file, "original");
        var blocking = await ArchiveExtraction.Preview(source, options, default);
        Check(!blocking.CanExtract && blocking.Blocked == 2 && blocking.Conflicts == 2);
        var rename = options with { OnConflict = ArchiveConflict.Rename };
        var page = await ArchiveExtraction.Preview(source, rename, default, limit: 1);
        var renamed = Path.Combine(target, "main (2).txt");
        Check(page is { CanExtract: true, NextOffset: 1, BytesToWrite: 11 } &&
            page.Entries.Single() is { Action: "rename", OutputTarget: var destination } && destination == renamed);
        var following = await ArchiveExtraction.Preview(source, rename, default, offset: 1, expectedRevision: page.Revision);
        Check(following.Revision == page.Revision && following.NextOffset is null);
        File.WriteAllText(renamed, "occupied");
        await Reject(() => ArchiveExtraction.Extract(source, rename, default, expectedRevision: page.Revision));
        Check(File.ReadAllText(file) == "original" && File.ReadAllText(renamed) == "occupied");
        File.Delete(renamed);
        Check((await ArchiveExtraction.ExtractZip(source, options with { OnConflict = ArchiveConflict.Skip }, default)).Skipped == 2);
        await ArchiveExtraction.ExtractZip(source, options with { OnConflict = ArchiveConflict.Rename }, default);
        Check(File.ReadAllText(file) == "original" && File.ReadAllText(Path.Combine(target, "main (2).txt")) == "fixture");
        await ArchiveExtraction.ExtractZip(source, options with { OnConflict = ArchiveConflict.Replace }, default);
        Check(File.ReadAllText(file) == "fixture");
        var alternate = Path.Combine(root, "alternate");
        Check((await ArchiveExtraction.ExtractZip(source, options with { Folder = alternate, MinimumFiles = 20 }, default)).Folder == alternate);
        var invalid = Path.Combine(root, "invalid.zip");
        using (var archive = ZipFile.Open(invalid, ZipArchiveMode.Create)) Entry(archive, "CON.txt", "invalid", time);
        await Reject(() => ArchiveExtraction.ExtractZip(invalid, options with { Folder = Path.Combine(root, "invalid-output") }, default));
        Check(!Directory.Exists(Path.Combine(root, "invalid-output")));
        await Reject(() => ArchiveExtraction.ExtractZip(source, options with { MaxBytes = 1 }, default));
        var manual = options with { Folder = Path.Combine(root, "manual-preview"), Subfolder = false };
        await using (var engine = new Engine(false, offlineFixture: true, allowLocalTestProxy: false))
        {
            var reviewed = await engine.PreviewLocalArchive(new(source, manual), default);
            var occupied = Path.Combine(manual.Folder!, "main.txt");
            Directory.CreateDirectory(manual.Folder!);
            File.WriteAllText(occupied, "occupied");
            await Reject(() => engine.ExtractLocalArchive(new(source, reviewed.Revision, manual), default));
            Check(File.ReadAllText(occupied) == "occupied");
            File.Delete(occupied);
            var current = await engine.PreviewLocalArchive(new(source, manual), default);
            var extracted = await engine.ExtractLocalArchive(new(source, current.Revision, manual), default);
            Check(extracted.Files == 2 && File.ReadAllText(occupied) == "fixture");
        }
        var standalone = manual with { Folder = Path.Combine(root, "standalone-archive") };
        var localPreview = await ArchiveExtraction.Preview(source, standalone, default);
        string optionsJson = System.Text.Json.JsonSerializer.Serialize(new ArchiveExtractInput(source, localPreview.Revision, standalone), Storage.Json);
        var local = await Commands.ExtractSavedArchive(optionsJson, default);
        var repeated = await Commands.ExtractSavedArchive(optionsJson, default);
        Check(local is { Ok: true, Result: ArchiveExtractResult { Files: 2 } } &&
            repeated is { Ok: false, ErrorCode: "archive_preview_changed" });
        await CheckTar(root, time);
        Console.WriteLine("ZIP selection, thresholds, dates, CRC32, exclusion, conflicts and extraction bounds verified.");
    }

    private static async Task CheckTar(string root, DateTimeOffset time)
    {
        var path = Path.Combine(root, "fixture.tar.gz");
        using (var file = File.Create(path))
        using (var compressed = new GZipStream(file, CompressionLevel.Fastest))
        using (var writer = new TarWriter(compressed))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "./") { ModificationTime = time });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "empty") { ModificationTime = time });
            using var body = new MemoryStream("contents"u8.ToArray());
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "./folder/main.txt") { DataStream = body, ModificationTime = time });
            using var ignored = new MemoryStream("ignored"u8.ToArray());
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "folder/ignore.txt") { DataStream = ignored, ModificationTime = time });
        }
        var output = Path.Combine(root, "tar-result");
        var result = await ArchiveExtraction.Extract(path, new(output, Excludes: ["ignore"]), default);
        Check(result is { Files: 1, Folders: 2, Bytes: 8, Excluded: 1 } &&
            Path.GetFileName(result.Folder) == "fixture" && Directory.Exists(Path.Combine(result.Folder, "empty")) &&
            File.ReadAllText(Path.Combine(result.Folder, "folder", "main.txt")) == "contents");
        var links = Path.Combine(root, "links.tar");
        using (var file = File.Create(links))
        using (var writer = new TarWriter(file))
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "alias") { LinkName = "some-file" });
        await Reject(() => ArchiveExtraction.Extract(links, new(output), default));
        Console.WriteLine("TAR.GZ plans, safe paths, exclusions and file layout verified.");
    }

    private static void Entry(ZipArchive archive, string name, string? contents, DateTimeOffset time)
    {
        var entry = archive.CreateEntry(name);
        entry.LastWriteTime = time;
        if (contents is null) return;
        using var file = new StreamWriter(entry.Open());
        file.Write(contents);
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("ZIP extraction assertion failed.");
    }

    private static async Task Reject(Func<Task> action)
    {
        try { await action(); }
        catch (IOException) { return; }
        throw new InvalidOperationException("ZIP extraction had to reject an invalid or conflicting request.");
    }
}
