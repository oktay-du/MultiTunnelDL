using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed record FileDeliveryRun(Func<bool> Available, Func<bool> Ready, Action Stop, string Receipt, string? Metadata);

    private async Task RunFileDelivery(RelayTarget target, CancellationToken token)
    {
        var active = new Dictionary<string, FileDeliveryRun>();
        var retry = new Dictionary<string, DateTimeOffset>();
        try
        {
            while (!token.IsCancellationRequested)
            {
                var now = DateTimeOffset.UtcNow;
                foreach (var (id, run) in active.ToArray())
                {
                    bool current = delivery.IsCurrent(target.Id, id);
                    if (current && run.Available())
                    {
                        if (run.Ready()) delivery.Delivered(target.Id, id, run.Receipt, activeFile: true);
                        continue;
                    }
                    run.Stop();
                    active.Remove(id);
                    if (current) delivery.ReopenFile(target.Id, id);
                    else if (run.Metadata is not null) DeletePartial(run.Metadata);
                }

                foreach (string expired in retry.Where(item => item.Value <= now).Select(item => item.Key).ToArray())
                    retry.Remove(expired);
                if (target.Send && delivery.Pending(target.Id, item => !active.ContainsKey(item.Id) &&
                    !retry.ContainsKey(item.Id)) is { } pending)
                {
                    using var publication = CancellationTokenSource.CreateLinkedTokenSource(token);
                    pendingPublications[(pending.Id, target.Id)] = publication;
                    try
                    {
                        lock(gate)
                        {
                            if(!delivery.IsCurrent(target.Id,pending.Id))continue;
                            RequireSharingPath(pending.Content);
                        }
                        if (target.Kind == "file-matrix")
                            await DeliverMatrixFile(target, pending, publication.Token);
                        else active[pending.Id] = await StartFileDelivery(target, pending, publication.Token);
                        delivery.Status(target.Id, "Release underway");
                    }
                    catch (Exception error) when (RelayFailure(error))
                    {
                        if (token.IsCancellationRequested) return;
                        retry[pending.Id] = now.AddSeconds(15);
                        delivery.Status(target.Id, "Wait for release · " + RelayFailureText(error));
                    }
                    finally { pendingPublications.TryRemove((pending.Id, target.Id), out _); }
                }
                await Task.Delay(1000, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            foreach (var (id, run) in active)
            {
                run.Stop();
                delivery.ReopenFile(target.Id, id);
            }
        }
    }

    private async Task<FileDeliveryRun> StartFileDelivery(RelayTarget target, RelayMessage transfer, CancellationToken token)
    {
        OpenNapServer? server = null;
        RouteServiceChoice? route = null;
        if (target.Kind == "file-opennap")
        {
            lock (gate) server = openNapServer ?? throw new IOException(I18n.Diagnostic("The OpenNap server has not yet started.", "462397bfcf4c"));
        }
        else
        {
            route = PublicationRoutes().FirstOrDefault(r => target.Route.Length == 0 || target.Route == r.Id)
                ?? throw new IOException(I18n.Diagnostic("No protected seeding route is available for BitTorrent yet.", "956c9d9e0724"));
        }

        await using var file = new FileStream(transfer.Content, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(file, token));
        if (hash != transfer.AssetHash) throw new IOException(I18n.Diagnostic("The file has been modified since the release.", "4880e116b92c"));
        var length = file.Length;
        var changed = File.GetLastWriteTimeUtc(transfer.Content);
        if (!delivery.IsCurrent(target.Id, transfer.Id)) throw new OperationCanceledException(token);

        if (server is not null)
        {
            var (share, owned) = await server.AddRelayFile(transfer.Content, token);
            return new(
                () => IsSameServer(server) && server.HasRelayFile(transfer.Content, share),
                () => true, () => { if (owned) server.RemoveRelayFile(transfer.Content, share); }, share.Hash, null);
        }

        var directory = Path.Combine(Storage.Root, "queued-torrents");
        Directory.CreateDirectory(directory);
        var metadata = Path.Combine(directory, transfer.Id + "-" + target.Id + ".torrent");
        if (!File.Exists(metadata)) await CreateTorrent(transfer.Content, metadata, [], false, token);
        var seed = await SeedLocalTorrent(metadata, transfer.Content, route!.Id, 60, 256, token);
        var grace = DateTimeOffset.UtcNow.AddSeconds(35);
        return new(
            () => DateTimeOffset.UtcNow < grace || File.Exists(transfer.Content) &&
                new FileInfo(transfer.Content).Length == length && File.GetLastWriteTimeUtc(transfer.Content) == changed &&
                LocalTorrentSeeds().Any(s => s.Id == seed && s.Status.Running),
            () => LocalTorrentSeeds().Any(s => s.Id == seed && s.Status.Running),
            () => StopLocalTorrentSeed(seed), seed, metadata);
    }

    private bool IsSameServer(OpenNapServer server)
    {
        lock (gate) return ReferenceEquals(openNapServer, server);
    }
}
