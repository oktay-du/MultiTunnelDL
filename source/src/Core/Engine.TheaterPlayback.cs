namespace MultiTunnelDL.Core;

public sealed record TheaterLibraryPlayRequest(string Name,string Item,string BrowseRevision,string? Route=null,string? Revision=null,bool Confirm=false,
    int StartPositionMs=0,bool ReportPlayback=false,string AudioFormat="raw",int AudioBitrateKbps=0);
public sealed record TheaterLibraryPlayReview(string Revision,string Service,string Item,string Title,string Connection,int StartPositionMs=0,bool ReportPlayback=false,
    string AudioFormat="raw",int AudioBitrateKbps=0);
public sealed record TheaterLibraryPlayReceipt(string Service,string Item,bool Submitted);
internal sealed record TheaterServerLaunch(string Profile,TheaterLibraryPlayRequest Request,string Title);

public sealed partial class Engine
{
    private sealed record TheaterServerPlayEntry(TheaterLibraryPlayRequest Request,TheaterBrowseEntry Browse,TheaterItem Item,
        DateTimeOffset Until,bool Submitted=false);
    private readonly Dictionary<string,TheaterServerPlayEntry> theaterServerPlays=[];
    internal event Action<TheaterServerLaunch>? ServerMediaRequested;

    public TheaterLibraryPlayReview PreviewTheaterLibraryPlay(TheaterLibraryPlayRequest request)
    {
        lock(gate)
        {
            TvLibrary.Require();
            var now=DateTimeOffset.UtcNow;
            if(!theaterBrowses.TryGetValue(request.BrowseRevision,out var browse) || browse.Until<=now ||
                browse.Service.Name!=request.Name || browse.Route!=request.Route || GetService(request.Name)!=browse.Service ||
                browse.Service.Kind is not ("jellyfin" or "emby" or "plex" or "subsonic"))
                throw new FormatException(I18n.Diagnostic("Reload the selected media server.", "666f98c4b443"));
            TvLibrary.Require(browse.Profile);
            var item=browse.Page.Items.FirstOrDefault(x=>x.Id==request.Item)??throw new FormatException(I18n.Diagnostic("Title not in the loaded library.", "50a2c9dde0d5"));
            if(request.StartPositionMs is <0 or >604800000||
                request.ReportPlayback&&browse.Service.Kind is ("jellyfin" or "emby")&&string.IsNullOrWhiteSpace(browse.Service.User)||
                request.ReportPlayback&&browse.Service.Kind=="plex"&&string.IsNullOrWhiteSpace(browse.Service.Secret))
                throw new FormatException(I18n.Diagnostic("Check the playback position and user account for the media server report.", "a0be4d7bb634"));
            if(request.AudioFormat is not ("raw" or "mp3" or "wav")||
                request.AudioFormat=="mp3"&&(request.AudioBitrateKbps is <32 or >320)||
                request.AudioFormat!="mp3"&&request.AudioBitrateKbps!=0||
                request.AudioFormat!="raw"&&browse.Service.Kind!="subsonic")
                throw new FormatException(I18n.Diagnostic("Check the desired audio quality of the music server.", "3e01adf1acfa"));
            if(request.AudioFormat!="raw"&&subsonicPages.TryGetValue(request.BrowseRevision,out var library)&&
                !library.Page.Rows.Any(row=>row.Kind=="audio"&&row.Id==item.Id))
                throw new FormatException(I18n.Diagnostic("This audio conversion is available for selected music tracks.", "9e7b139276b7"));
            if(request.StartPositionMs>0&&subsonicPages.TryGetValue(request.BrowseRevision,out var positionPage)&&
                positionPage.Page.Rows.FirstOrDefault(row=>row.Id==item.Id)?.DurationSeconds is long duration&&
                duration>0&&request.StartPositionMs/1000L>=duration)
                throw new FormatException(I18n.Diagnostic("The playback position is outside the music title.", "52031cfd95f6"));
            if(request.StartPositionMs>0&&cinemaCatalogPages.TryGetValue(request.BrowseRevision,out var catalogPage)&&
                catalogPage.Page.Rows.FirstOrDefault(row=>row.Id==item.Id)?.DurationMs is long mediaDuration&&
                mediaDuration>0&&request.StartPositionMs>=mediaDuration)
                throw new FormatException(I18n.Diagnostic("The playback position is outside the selected title.", "ef70c47a51b6"));
            if(request.ReportPlayback&&subsonicPages.TryGetValue(request.BrowseRevision,out var music)&&
                !music.Page.Rows.Any(row=>row.Kind=="audio"&&row.Id==item.Id))
                throw new FormatException(I18n.Diagnostic("Playback reports are available for selected music tracks.", "6d35368c167d"));
            if(!new[]{"movie","episode","audio","track","clip"}.Contains(item.Kind,StringComparer.OrdinalIgnoreCase))
                throw new FormatException(I18n.Diagnostic("This library entry is not a directly playable audio or video file.", "4ac905b6da26"));
            foreach(var old in theaterServerPlays.Where(x=>x.Value.Until<=now).Select(x=>x.Key).ToArray())theaterServerPlays.Remove(old);
            if(theaterServerPlays.Count>=48)theaterServerPlays.Remove(theaterServerPlays.MinBy(x=>x.Value.Until).Key);
            string revision=Guid.NewGuid().ToString("N");
            theaterServerPlays[revision]=new(request with{Revision=null,Confirm=false},browse,item,now.AddMinutes(2));
            return new(revision,request.Name,item.Id,item.Title,TheaterConnection(browse.Service),request.StartPositionMs,request.ReportPlayback,
                request.AudioFormat,request.AudioBitrateKbps);
        }
    }
    private TheaterServerPlayEntry ReviewedServerPlay(TheaterLibraryPlayRequest request)
    {
        if(!request.Confirm || request.Revision==null || !theaterServerPlays.TryGetValue(request.Revision,out var reviewed) ||
            reviewed.Until<=DateTimeOffset.UtcNow || reviewed.Request!=(request with{Revision=null,Confirm=false}) ||
            GetService(request.Name)!=reviewed.Browse.Service)
            throw new FormatException(I18n.Diagnostic("Re-check and confirm the playback of the selected server title.", "b9595dd2f49a"));
        TvLibrary.Require(reviewed.Browse.Profile);
        return reviewed;
    }
    public TheaterLibraryPlayReceipt SubmitTheaterLibraryPlay(TheaterLibraryPlayRequest request)
    {
        TheaterServerLaunch launch;
        Action<TheaterServerLaunch> handler;
        lock(gate)
        {
            var reviewed=ReviewedServerPlay(request);
            if(reviewed.Submitted)throw new FormatException(I18n.Diagnostic("The playback order has already been handed over to the desktop.", "75873388a0b3"));
            handler=ServerMediaRequested??throw new FormatException(I18n.Diagnostic("Open the desktop for media playback.", "bb9eb5027c57"));
            theaterServerPlays[request.Revision!]=reviewed with{Submitted=true};
            launch=new(reviewed.Browse.Profile,request,reviewed.Item.Title);
        }
        try{handler(launch);}
        catch
        {
            lock(gate)
                if(theaterServerPlays.TryGetValue(request.Revision!,out var current))
                    theaterServerPlays[request.Revision!]=current with{Submitted=false};
            throw;
        }
        return new(request.Name,request.Item,true);
    }
    internal async Task PlayReviewedTheaterLibrary(TheaterLibraryPlayRequest request,BroadcastSink sink,CancellationToken token)
    {
        try
        {
            TheaterServerPlayEntry reviewed;
            lock(gate)
            {
                reviewed=ReviewedServerPlay(request);
                theaterServerPlays.Remove(request.Revision!);
            }
            var service=reviewed.Browse.Service;
            void Validate()
            {
                TvLibrary.Require(reviewed.Browse.Profile);
                RequireNetworkAction("https","fetch");
                if(GetService(service.Name)!=service)throw new IOException(I18n.Diagnostic("The media server has been changed. Please select again.", "d5913fb950cf"));
                if(TheaterConnection(service)=="Protected tunnel")
                {
                    lock(gate)
                        if(!DownloadCandidates().Any(p=>p!=null && p.Id==request.Route && p.Enabled && !p.TorrentOnly && p.Type!="tor"))
                            throw new IOException(I18n.Diagnostic("The protected tunnel for this reproduction is not available.", "0820e70c8c77"));
                }
            }
            Validate();
            void ValidateReport(){Validate();RequireNetworkAction("https","offer");}
            await WithCinema(service,request.Route,token,(client,ct)=>request.ReportPlayback?
                service.Kind=="subsonic"?
                    client.PlayLibraryWithSubsonicReport(reviewed.Item,sink,Validate,ValidateReport,ct,request.AudioFormat,request.AudioBitrateKbps,request.StartPositionMs):
                    client.PlayLibraryWithCinemaReport(reviewed.Item,sink,Validate,ValidateReport,ct,request.StartPositionMs):
                client.PlayLibrary(reviewed.Item,sink,Validate,ct,request.AudioFormat,request.AudioBitrateKbps,request.StartPositionMs),
                TimeSpan.FromHours(8)).ConfigureAwait(false);
        }
        catch(Exception error){sink.Tracks.TrySetException(error);throw;}
        finally{sink.Complete();}
    }
}
