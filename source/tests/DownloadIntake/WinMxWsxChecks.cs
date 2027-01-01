using System.Text;
using MultiTunnelDL.Core;

internal static class WinMxWsxChecks
{
    internal static async Task Run(Engine engine, string directory)
    {
        const string text = """
            # Synthetic fixture in the WinMX WSX text format
            N: Café
            V: Beispiel 3.5
            P: 7222
            A: server.example
            T: META USE_100_COMMAND
            A: directory.example
            A: SERVER.EXAMPLE:7222
            A: reports.example
            A: 198.51.100.11:8888
            A: bad.example:99999
            N: Bücher
            A: books.example
            """;
        var ansi = WinMxWsx.Read("ansi.wsx", Encoding.Latin1.GetBytes(text), false);
        if (ansi.Servers is not
            [
                { Group: "Café", Endpoint: "server.example:7222", Meta: false, Version: "Beispiel 3.5" },
                { Group: "Café", Endpoint: "directory.example:8875", Meta: true, Use100: true },
                { Group: "Café", Endpoint: "reports.example:8888", Meta: false, Use100: false, Version: null },
                { Group: "Bücher", Endpoint: "books.example:8888" }
            ] || ansi.IssueCount != 3)
            throw new InvalidOperationException("WSX groups, one-entry overrides, default ports and rejected lines must remain distinct.");
        if (!OpenNapEndpoint.TryParse("bücher.example:8888", 0, out var host) ||
            host.Text != "xn--bcher-kva.example:8888" || OpenNapEndpoint.TryParse("http://bad.example:8888", 0, out _))
            throw new InvalidOperationException("An OpenNap endpoint should accept international domain names, and reject URL syntax.");
        await CheckMetaResponse();
        string path = Path.Combine(directory, "fixture.wsx");
        await File.WriteAllTextAsync(path, text, Encoding.UTF8);
        var preview = await engine.PreviewWinMxWsx(path, true, default);
        if (preview.Servers.Length != 5 || preview.Servers.All(row => row.Endpoint != "198.51.100.11:8888"))
            throw new InvalidOperationException("An explicit preview option must include numeric addresses.");
        int[] selection = [preview.Servers[0].Line, preview.Servers[1].Line, preview.Servers[^1].Line];
        var first = await engine.ImportWinMxWsx(path, preview.Sha256, selection, true, default, preview.Revision);
        try
        {
            await engine.ImportWinMxWsx(path, preview.Sha256, selection, true, default, preview.Revision);
            throw new InvalidOperationException("A preview was reused after the same server lines became duplicates.");
        }
        catch (WinMxWsxImportChangedException error) when (error.CurrentRevision != preview.Revision) { }
        var repeat = await engine.ImportWinMxWsx(path, preview.Sha256, selection, true, default);
        var updated = await engine.PreviewWinMxWsx(path, true, default);
        if (first.Added.Length != 3 || repeat.Added.Length != 0 || repeat.AlreadySaved != 3 ||
            updated.Servers.Count(server => server.AlreadySaved) != 3 ||
            !Engine.GetSavedOpenNapServers().Where(server => first.Added.Any(added => added.Id == server.Id)).SequenceEqual(first.Added))
            throw new InvalidOperationException("WSX import must persist only reviewed rows and be safe to repeat.");
        var history = Engine.SavedWinMxWsxImports();
        if (history is not [var duplicates, var imported, ..] ||
            imported.Id != first.ReceiptId || imported.Revision != preview.Revision || duplicates.Id != repeat.ReceiptId ||
            !imported.Lines.Select(line => line.Line).SequenceEqual(selection) ||
            !imported.Lines.All(line => line.Outcome == "added") || !duplicates.Lines.All(line => line.Outcome == "already-saved") ||
            !duplicates.Lines.Select(line => line.ServerId).SequenceEqual(imported.Lines.Select(line => line.ServerId)))
            throw new InvalidOperationException("WSX receipts should map selected lines to the same servers after an idempotent repeat.");
        var export = new WinMxWsxExportInput(Path.Combine(directory, "saved-wpn-fixture.wsx"), first.Added.Select(server => server.Id).ToArray());
        var exportPreview = engine.PreviewWinMxWsxExport(export);
        var written = await engine.ExportWinMxWsx(export with { ExpectedSha256 = exportPreview.Sha256 }, default);
        var restored = await WinMxWsx.ReadFile(written.Path, true, default);
        if (exportPreview is not { Servers: 3, Groups: 2 } || written.Preview != exportPreview ||
            restored.IssueCount != 0 || restored.Sha256 != exportPreview.Sha256 || restored.Servers is not
                [{ Group: "Café", Version: "Beispiel 3.5" }, { Group: "Café", Meta: true, Use100: true }, { Group: "Bücher" }])
            throw new InvalidOperationException("A WSX export must preserve selected names, versions, modes and group order.");
        await File.AppendAllTextAsync(path, "\r\nA: modified.example\r\n");
        try
        {
            await engine.ImportWinMxWsx(path, preview.Sha256, selection, true, default);
            throw new InvalidOperationException("Changed import input was accepted using a previous preview.");
        }
        catch (IOException error) when (error.Message.Contains("changed after the preview", StringComparison.Ordinal)) { }
        foreach (var server in first.Added)
            if (!engine.RemoveOpenNapServer(server.Id)) throw new InvalidOperationException("Saved servers should be removable by ID.");
    }

    private static async Task CheckMetaResponse()
    {
        foreach (string response in new[] { "leaf.example:8888", "leaf.example:8888\r\n", "leaf.example:8888\0" })
        {
            using var stream = new MemoryStream(Encoding.ASCII.GetBytes(response));
            if (await Engine.ReadOpenNapMetaTarget(stream, default) != "leaf.example:8888")
                throw new InvalidOperationException("Valid META replies must yield a canonical endpoint.");
        }
        foreach (string response in new[] { "127.0.0.1:8888", "meta.localhost:8888", "leaf.example", new string('a', 320) })
        {
            using var stream = new MemoryStream(Encoding.ASCII.GetBytes(response));
            try { await Engine.ReadOpenNapMetaTarget(stream, default); }
            catch (IOException) { continue; }
            throw new InvalidOperationException("Invalid META endpoints must be rejected.");
        }
    }
}
