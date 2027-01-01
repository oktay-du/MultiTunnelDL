using MultiTunnelDL.Core;

// Window-local discovery hints only. Always revalidate candidates at preview and import.
internal sealed class LocalMediaIndex : IDisposable
{
    private const FileAttributes Skip = FileAttributes.ReparsePoint | FileAttributes.Hidden |
        FileAttributes.System | FileAttributes.Offline | FileAttributes.Directory;
    private readonly object gate = new();
    private FileSystemWatcher? watcher;
    private string? owner;
    private string[]? names;
    private int generation;
    private int version;
    private bool disposed;

    public IEnumerable<string> Candidates(string path, string profile, CancellationToken token)
    {
        string[] snapshot;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            token.ThrowIfCancellationRequested();
            path = LocalShareFiles.ValidatePath(path);
            if (profile != owner || watcher is null || watcher.Path != path || watcher.EnableRaisingEvents == false)
            {
                watcher?.Dispose();
                watcher = null;
                names = null;
                owner = profile;
                try
                {
                    watcher = new(path) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.Attributes };
                    watcher.Created += Changed;
                    watcher.Deleted += Changed;
                    watcher.Changed += Changed;
                    watcher.Renamed += Changed;
                    watcher.Error += Changed;
                    watcher.EnableRaisingEvents = true;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
                {
                    watcher?.Dispose();
                    watcher = null;
                }
            }
            int before = Volatile.Read(ref generation);
            if (names is not null && version == before) snapshot = names;
            else
            {
                var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = Skip };
                snapshot = Directory.EnumerateFiles(path, "*", options).Take(10000)
                    .Select(file => { token.ThrowIfCancellationRequested(); return file; }).ToArray();
                version = before;
                names = watcher is null ? null : snapshot;
            }
        }
        foreach (var file in snapshot)
        {
            token.ThrowIfCancellationRequested();
            if (profile != Storage.Root) yield break;
            var info = new FileInfo(file);
            if (info.Exists && (info.Attributes & Skip) == 0) yield return file;
        }
    }

    private void Changed(object sender, EventArgs args) => Interlocked.Increment(ref generation);

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            watcher?.Dispose();
            watcher = null;
            names = null;
        }
    }
}
