namespace MultiTunnelDL.Core;

internal sealed record TvStationAccess(string Root,string Source,string Station,TvLine Line,string CacheRevision);

public static partial class TvLibrary
{
    internal static TvStationAccess ReviewStationAccess(string source,string id)
    {
        lock(Gate)
        {
            string root=Storage.Root;var config=Read();
            if(!config.Enabled.Contains(source))throw new FormatException("Source is deactivated.");
            var line=Snapshot(source)?.Stations.FirstOrDefault(item=>item.Id==id)
                ??throw new FormatException(I18n.Diagnostic("No station found.", "3c175e1737f0"));
            return new(root,source,id,line,RefreshCacheRevision(config,source));
        }
    }

    internal static TvStationAccess VerifyStationAccess(TvStationAccess access)
    {
        lock(Gate)
        {
            Require(access.Root);var config=Read();
            if(!config.Enabled.Contains(access.Source))throw new IOException("The transmitter source was switched off.");
            string revision=RefreshCacheRevision(config,access.Source);
            if(revision==access.CacheRevision)return access;
            var line=Snapshot(access.Source)?.Stations.FirstOrDefault(item=>item.Id==access.Station);
            if(line==null||line.Url!=access.Line.Url||line.Radio!=access.Line.Radio||line.Protocol!=access.Line.Protocol)
                throw new IOException(I18n.Diagnostic("The selected sender address has been changed.", "602bd07928d6"));
            return access with{CacheRevision=RefreshCacheRevision(config,access.Source)};
        }
    }
}

public sealed partial class Engine
{
    private string LiveBroadcastRouteStamp(string route)
    {
        lock(gate)
        {
            var profile=DownloadCandidates().FirstOrDefault(item=>item!=null&&item.Id==route&&
                item.Enabled&&!item.TorrentOnly&&item.Type!="tor")??
                throw new IOException(I18n.Diagnostic("The selected protected tunnel is not available.", "bdf37a7dbf9f"));
            return TheaterRouteStamp(profile);
        }
    }

    private async Task MonitorBroadcastAccess(TvStationAccess access,string route,string routeStamp,
        CancellationTokenSource session,Action<string> revoked)
    {
        try
        {
            while(!session.IsCancellationRequested)
            {
                access=TvLibrary.VerifyStationAccess(access);
                RequireNetworkAction("hls","fetch");
                if(LiveBroadcastRouteStamp(route)!=routeStamp)
                    throw new IOException(I18n.Diagnostic("The chosen tunnel has been changed.", "83d22728377e"));
                await Task.Delay(TimeSpan.FromSeconds(2),session.Token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException)when(session.IsCancellationRequested){}
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            revoked(TvLibrary.BatchIssue(error));
            session.Cancel();
        }
    }
}
