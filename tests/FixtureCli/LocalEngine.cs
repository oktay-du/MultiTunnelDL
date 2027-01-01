using MultiTunnelDL.Core;

internal static class LocalEngine
{
    public static async Task<Reply> Run(string[] args, CancellationToken token)
    {
        var directory = Environment.GetEnvironmentVariable("MULTITUNNELDL_DATA");
        if (string.IsNullOrEmpty(directory) ||
            Path.GetRelativePath(Path.GetTempPath(), Path.GetFullPath(directory)).Split(Path.DirectorySeparatorChar) is not [var fixture, "state"] ||
            !fixture.StartsWith("multitunneldl-", StringComparison.Ordinal))
            throw new IOException("Fixture CLI requires an isolated test data directory under the Windows temporary directory.");
        using var ownership = Storage.TryOwn();
        if (ownership is null) return await Commands.Send(args, token);
        await using var engine = new Engine(false, allowLocalTestProxy: true);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var listener = Task.Run(() => Commands.Listen(engine, stop.Token));
        try { return await Commands.Execute(engine, args, token); }
        finally
        {
            await stop.CancelAsync();
            await listener;
        }
    }
}
