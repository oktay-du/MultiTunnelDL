namespace MultiTunnelDL.Core;

public sealed record TorrentRouteTransfer(string? SecondaryRoute, long PrimaryBytes, long SecondaryBytes);

public sealed partial class Engine
{
    public TorrentRouteTransfer TorrentRouteActivity(string id)
    {
        lock (gate)
        {
            var job = TorrentTask(id);
            return new(job.TorrentSecondaryRoute, job.TorrentPrimaryPieceBytes, job.TorrentSecondaryPieceBytes);
        }
    }

    public string? TorrentSecondRoute(string id)
    {
        lock (gate) return TorrentTask(id).TorrentSecondaryRoute;
    }

    public object SetTorrentSecondRoute(string id, string? routeId)
    {
        lock (gate)
        {
            var job = TorrentTask(id);
            if (running.ContainsKey(id) || job.Status == "Finished")
                throw new IOException(I18n.Diagnostic("The second route can be changed in the case of paused or waiting torrents.", "e1259b8aa281"));
            if (routeId is not null)
            {
                var eligible = DownloadCandidates().OfType<Profile>().Where(IsGopeedRoute).ToArray();
                if (routeId == (job.RequiredRoute ?? job.LastRouteId) ||
                    !IntakeOptions(job, eligible, null).Any(route => route.Id == routeId))
                    throw new IOException(I18n.Diagnostic("Select a different compatible app route as the second exit.", "7fce1421d4cd"));
            }
            var previous = job.TorrentSecondaryRoute;
            job.TorrentSecondaryRoute = routeId;
            try { Storage.Save(state); }
            catch { job.TorrentSecondaryRoute = previous; throw; }
            return new { id, route = routeId };
        }
    }
}
