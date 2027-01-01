namespace MultiTunnelDL.Core;

public sealed record CrawlInboxEntry(string Path, string FileName, long Bytes, DateTimeOffset ChangedAt);
public sealed record CrawlInboxReceipt(string FileName, long Bytes, DateTimeOffset ChangedAt, int Queued, string? Details);

public sealed partial class Engine
{
    private readonly SemaphoreSlim crawlInboxImport = new(1);

    public string CrawlInboxFolder()
    {
        lock (gate) return state.Settings.CrawlJobFolder;
    }

    public (string Folder, bool Badge) CrawlInboxSettings()
    {
        lock (gate) return (state.Settings.CrawlJobFolder, state.Settings.CrawlJobInboxBadge);
    }

    public void SetCrawlInboxBadge(bool enabled)
    {
        lock (gate)
        {
            var old = state.Settings.CrawlJobInboxBadge;
            if (old == enabled) return;
            state.Settings.CrawlJobInboxBadge = enabled;
            try { Storage.Save(state); }
            catch { state.Settings.CrawlJobInboxBadge = old; throw; }
        }
    }

    public void SetCrawlInboxFolder(string folder)
    {
        folder = ValidateCrawlInboxFolder(folder);
        lock (gate) ChangeCrawlInbox(folder, state.Settings.CrawlJobInboxBadge,
            folder.Length > 0 && state.Settings.CrawlJobAutoQueuePaused);
    }

    public bool CrawlInboxAutoQueue()
    {
        lock (gate) return state.Settings.CrawlJobAutoQueuePaused;
    }

    public void SaveCrawlInboxOptions(string folder, bool badge, bool autoQueue)
    {
        folder = ValidateCrawlInboxFolder(folder);
        if (autoQueue && folder.Length == 0) throw new FormatException(I18n.Diagnostic("For the automatic crawljob import, select a folder first.", "60a0554a5d85"));
        lock (gate) ChangeCrawlInbox(folder, badge, autoQueue);
    }

    public CrawlInboxReceipt[] CrawlInboxReceipts()
    {
        lock (gate) return state.CrawlInboxReceipts.ToArray();
    }

    private void ChangeCrawlInbox(string folder, bool badge, bool autoQueue)
    {
        var settings = state.Settings;
        var old = (settings.CrawlJobFolder, settings.CrawlJobInboxBadge, settings.CrawlJobAutoQueuePaused);
        var receipts = state.CrawlInboxReceipts;
        if (!old.CrawlJobFolder.Equals(folder, StringComparison.OrdinalIgnoreCase))
            state.CrawlInboxReceipts = [];
        (settings.CrawlJobFolder, settings.CrawlJobInboxBadge, settings.CrawlJobAutoQueuePaused) = (folder, badge, autoQueue);
        try { Storage.Save(state); }
        catch
        {
            (settings.CrawlJobFolder, settings.CrawlJobInboxBadge, settings.CrawlJobAutoQueuePaused) = old;
            state.CrawlInboxReceipts = receipts;
            throw;
        }
    }

    private static string ValidateCrawlInboxFolder(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return "";
        var path = LocalCrawlFolder(folder);
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException(I18n.Diagnostic("The crawljob folder is not accessible.", "a5d44233f00c"));
        return path;
    }

    public async Task ImportCrawlInbox(CancellationToken token = default)
    {
        if (!await crawlInboxImport.WaitAsync(0, token)) return;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        try
        {
            string folder;
            CrawlInboxReceipt[] receipts;
            lock (gate)
            {
                if (!state.Settings.CrawlJobAutoQueuePaused) return;
                folder = state.Settings.CrawlJobFolder;
                receipts = [.. state.CrawlInboxReceipts];
            }
            var known = receipts.ToDictionary(receipt => receipt.FileName, StringComparer.OrdinalIgnoreCase);
            var ready = ScanCrawlInbox(folder).Where(file => !known.TryGetValue(file.FileName, out var receipt) ||
                receipt.ChangedAt != file.ChangedAt || receipt.Bytes != file.Bytes).Take(8);
            foreach (var file in ready)
            {
                stop.Token.ThrowIfCancellationRequested();
                // Keep a read handle until the parse and queue commit finish. Changes are left for the next scan.
                if (!TryOpenCrawlInboxEntry(file, out var handle)) continue;
                using (handle)
                {
                    var analysis = await AnalyzeDownloads([new(file.Path, Local: true)], stop.Token);
                    string? details = analysis.UninspectedPageCount > 0
                        ? "Contains web pages for manual preview in the links collector."
                        : analysis.Issues.Length == 0 ? null : analysis.Issues[0].Reason;
                    lock (gate)
                    {
                        stop.Token.ThrowIfCancellationRequested();
                        if (!state.Settings.CrawlJobAutoQueuePaused ||
                            !state.Settings.CrawlJobFolder.Equals(folder, StringComparison.OrdinalIgnoreCase)) return;
                        var keys = state.Jobs.Select(JobInputKey).ToHashSet(StringComparer.Ordinal);
                        int queued = analysis.Downloads.Count(draft => keys.Add(draft.Key));
                        var previous = state.CrawlInboxReceipts;
                        state.CrawlInboxReceipts = [new(file.FileName, file.Bytes, file.ChangedAt, queued, details),
                            .. previous.Where(item => !file.FileName.Equals(item.FileName, StringComparison.OrdinalIgnoreCase)).Take(149)];
                        try
                        {
                            try
                            {
                                if (queued == 0) Storage.Save(state);
                                else QueuePreparedDownloads(analysis.Downloads, new string?[analysis.Downloads.Length], new(StartPaused: true));
                            }
                            catch (FormatException error)
                            {
                                state.CrawlInboxReceipts[0] = state.CrawlInboxReceipts[0] with { Queued = 0, Details = error.Message };
                                Storage.Save(state);
                            }
                        }
                        catch
                        {
                            state.CrawlInboxReceipts = previous;
                            throw;
                        }
                    }
                }
            }
        }
        finally { crawlInboxImport.Release(); }
    }

    private static bool TryOpenCrawlInboxEntry(CrawlInboxEntry file, out FileStream? handle)
    {
        handle = null;
        try
        {
            var info = new FileInfo(file.Path);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            handle = File.OpenRead(file.Path);
            info.Refresh();
            if (info.Length == file.Bytes && info.LastWriteTimeUtc == file.ChangedAt &&
                (info.Attributes & FileAttributes.ReparsePoint) == 0) return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        handle?.Dispose();
        handle = null;
        return false;
    }

    public CrawlInboxEntry[] ScanCrawlInbox() => ScanCrawlInbox(CrawlInboxFolder());

    private static CrawlInboxEntry[] ScanCrawlInbox(string folder)
    {
        if (folder.Length == 0) return [];
        folder = LocalCrawlFolder(folder);
        var stable = DateTime.UtcNow.AddSeconds(-2);
        return new DirectoryInfo(folder).EnumerateFiles("*.crawljob", new EnumerationOptions
            {
                RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint
            })
            .Where(file => file.Extension.Equals(".crawljob", StringComparison.OrdinalIgnoreCase) &&
                file.LastWriteTimeUtc <= stable && file.Length is > 0 and <= 256 * 1024)
            .Select(file => new CrawlInboxEntry(file.FullName, file.Name, file.Length, file.LastWriteTimeUtc))
            .OrderByDescending(entry => entry.ChangedAt).ThenBy(entry => entry.FileName, StringComparer.OrdinalIgnoreCase)
            .Take(100).ToArray();
    }

    private static string LocalCrawlFolder(string input)
    {
        var folder = input.Trim();
        if (folder.StartsWith(@"\\", StringComparison.Ordinal) || !Path.IsPathFullyQualified(folder))
            throw new FormatException(I18n.Diagnostic("Choose a crawljob folder on a local drive.", "aa864415e1f6"));
        folder = Path.GetFullPath(folder);
        var drive = new DriveInfo(Path.GetPathRoot(folder)!);
        if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new FormatException(I18n.Diagnostic("The Crawljob folder needs a local drive.", "0d3557ef3380"));
        for (var directory = new DirectoryInfo(folder); directory is not null; directory = directory.Parent)
            if (directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new FormatException(I18n.Diagnostic("The crawljob folder contains a symbolic link.", "bed9e44b6a2f"));
        return folder;
    }
}
