using System.Globalization;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record ArrEntry(string Id,string Title,string Status,string Detail,bool? Monitored=null,bool CanSearch=false);
public sealed record ArrPage(string Service,string Kind,string Section,ArrEntry[] Items,int? NextPage,string Revision,string Connection);
public sealed record ArrBrowseRequest(string Name,string Section="library",string? Route=null,int Page=1);
public sealed record ArrSearchRequest(string Name,string BrowseRevision,string Item,string? Route=null,string? Revision=null,bool Confirm=false);
public sealed record ArrSearchPreview(string Revision,string Service,string Title,string Command,string Connection);
public sealed record ArrSearchReceipt(string Service,string Title,string Command,string? Id,string Status);

public sealed partial class Engine
{
    private sealed record ArrBrowse(string Root,Service Service,ArrBrowseRequest Request,ArrPage Page,DateTimeOffset Until);
    private readonly Dictionary<string,ArrBrowse> arrBrowses=[];
    public static bool AutomationKind(string kind)=>kind is "sonarr" or "radarr" or "lidarr" or "readarr";

    public async Task<ArrPage> BrowseAutomation(ArrBrowseRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(request.Section is not ("library" or "queue" or "history") || request.Page is <1 or >1000)
            throw new FormatException(I18n.Diagnostic("Library, queue or history and select a valid page.", "38652d14e16c"));
        string root=Storage.Root;
        Service service=GetService(request.Name);
        if(!AutomationKind(service.Kind))throw new FormatException(I18n.Diagnostic("Sonarr, Radarr, Lidarr or Readarr.", "9f7b2fe07392"));
        var (items,next)=await WithCinema(service,request.Route,token,
            (client,ct)=>client.ArrRows(request.Section,request.Page,ct)).ConfigureAwait(false);
        lock(gate)
        {
            TvLibrary.Require(root);
            if(GetService(service.Name)!=service)throw new FormatException(I18n.Diagnostic("Service has been changed. Please reload.", "198dca3db8dd"));
            var now=DateTimeOffset.UtcNow;
            foreach(var key in arrBrowses.Where(pair=>pair.Value.Until<=now).Select(pair=>pair.Key).ToArray())
                arrBrowses.Remove(key);
            if(arrBrowses.Count>=24)arrBrowses.Remove(arrBrowses.MinBy(pair=>pair.Value.Until).Key);
            var page=new ArrPage(service.Name,service.Kind,request.Section,items,next,Guid.NewGuid().ToString("N"),TheaterConnection(service));
            arrBrowses[page.Revision]=new(root,service,request,page,now.AddMinutes(10));
            return page;
        }
    }

    private (ArrBrowse Browse,ArrEntry Item,ArrSearchPreview Review) AutomationSearchReview(ArrSearchRequest request)
    {
        TvLibrary.Require();
        if(!arrBrowses.TryGetValue(request.BrowseRevision,out var browse) || browse.Root!=Storage.Root ||
            browse.Until<=DateTimeOffset.UtcNow || browse.Service.Name!=request.Name || browse.Request.Route!=request.Route ||
            browse.Request.Section!="library" || GetService(request.Name)!=browse.Service)
            throw new FormatException(I18n.Diagnostic("Reload library and connection of service.", "d63836be0b2b"));
        var matches=browse.Page.Items.Where(item=>item.Id==request.Item && item.CanSearch).Take(2).ToArray();
        if(matches.Length!=1)throw new FormatException(I18n.Diagnostic("Select a unique library title for the search.", "db77725b88bb"));
        var item=matches[0];
        var command=AutomationCommand(browse.Service.Kind);
        string revision=BroadcastRevision(new{Profile=browse.Root,request.BrowseRevision,request.Name,request.Route,Item=item,Command=command});
        return (browse,item,new(revision,browse.Service.Name,item.Title,command,browse.Page.Connection));
    }
    public ArrSearchPreview PreviewAutomationSearch(ArrSearchRequest request)
    {
        lock(gate)return AutomationSearchReview(request).Review;
    }

    public async Task<ArrSearchReceipt> StartAutomationSearch(ArrSearchRequest request,CancellationToken token)
    {
        await theaterActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ArrBrowse browse;
            ArrEntry item;
            ArrSearchPreview review;
            lock(gate)
            {
                (browse,item,review)=AutomationSearchReview(request);
                if(!request.Confirm || request.Revision!=review.Revision)
                    throw new FormatException(I18n.Diagnostic("Confirm the search by the selected service.", "8e74961e4f1e"));
                // Consume a reviewed browse revision before dispatch. If the remote response is lost,
                // the caller must reload the library and choose whether to submit again.
                arrBrowses.Remove(request.BrowseRevision);
            }
            return await WithCinema(browse.Service,request.Route,token,
                (client,ct)=>client.ArrSearch(item,review,ct)).ConfigureAwait(false);
        }
        finally{theaterActions.Release();}
    }

    private static string AutomationCommand(string kind)=>kind switch
    {
        "sonarr"=>"SeriesSearch","radarr"=>"MoviesSearch","lidarr"=>"ArtistSearch","readarr"=>"BookSearch",
        _=>throw new FormatException(I18n.Diagnostic("The service does not provide supported library search.", "eaddd11b6309"))
    };

    private sealed partial class CinemaClient
    {
        private string ArrPrefix=>Kind is "sonarr" or "radarr"?"api/v3/":"api/v1/";
        private string ArrResource=>Kind switch
        {
            "sonarr"=>"series","radarr"=>"movie","lidarr"=>"artist","readarr"=>"book",
            _=>throw new FormatException(I18n.Diagnostic("The service does not have a supported library.", "10a52b9f7b45"))
        };

        private static bool? ArrBool(JsonElement row,string key)=>Field(row,key).ValueKind switch
        {
            JsonValueKind.True=>true,JsonValueKind.False=>false,_=>null
        };
        private ArrEntry LibraryEntry(JsonElement row)
        {
            string id=Text(row,"id");
            string title=Text(row,Kind=="lidarr"?"artistName":"title");
            bool? monitored=ArrBool(row,"monitored");
            string status=Text(row,"status"),year=Text(row,"year");
            if(status=="")status=monitored==true?"Supervised":monitored==false?"Not monitored":"–";
            string detail=string.Join(" · ",new[]{year,Text(Field(row,"statistics"),"percentOfEpisodes"),
                ArrBool(row,"hasFile")==true?"File available":null}.Where(value=>!string.IsNullOrWhiteSpace(value)));
            return new(id,title,status,detail,monitored,int.TryParse(id,NumberStyles.None,CultureInfo.InvariantCulture,out int n) && n>0);
        }

        internal async Task<(ArrEntry[] Rows,int? NextPage)> ArrRows(string section,int page,CancellationToken token)
        {
            const int pageSize=100;
            if(section=="library")
            {
                var all=await Request(ArrPrefix+ArrResource,token).ConfigureAwait(false);
                if(all.ValueKind!=JsonValueKind.Array)throw new IOException(I18n.Diagnostic("The service did not provide a library list.", "9380c7d6aa94"));
                // Arr library endpoints are arrays. Keep pagination local and use the actual row count.
                var rows=all.EnumerateArray().Skip((page-1)*pageSize).Take(pageSize+1).Select(LibraryEntry).ToArray();
                return (rows.Take(pageSize).Where(row=>row.Title!="").ToArray(),rows.Length>pageSize?page+1:null);
            }
            string sort=section=="queue"?"timeleft":"date";
            var result=await Request(ArrPrefix+section+"?page="+page.ToString(CultureInfo.InvariantCulture)+
                "&pageSize=100&sortKey="+sort+"&sortDirection="+(section=="queue"?"ascending":"descending"),token).ConfigureAwait(false);
            var records=Field(result,"records");
            if(records.ValueKind!=JsonValueKind.Array)throw new IOException(I18n.Diagnostic("The service did not provide any entries.", "b3b74a77da96"));
            var items=records.EnumerateArray().Take(pageSize).Select(row=>
            {
                string title=Text(row,"title");
                if(title=="")title=Text(row,"sourceTitle");
                string status=section=="queue"?Text(row,"trackedDownloadStatus"):Text(row,"eventType");
                if(status=="")status=Text(row,"status");
                string info=string.Join(" · ",new[]{Text(row,"protocol"),Text(row,"timeleft"),Text(row,"date")}
                    .Where(value=>value!=""));
                return new ArrEntry(Text(row,"id"),title,status,info);
            }).Where(row=>row.Title!="").ToArray();
            var totalField=Field(result,"totalRecords");
            bool more=totalField.ValueKind==JsonValueKind.Number && totalField.TryGetInt64(out long total)?
                total>page*pageSize:records.GetArrayLength()==pageSize;
            return (items,more?page+1:null);
        }

        internal async Task<ArrSearchReceipt> ArrSearch(ArrEntry item,ArrSearchPreview review,CancellationToken token)
        {
            if(!int.TryParse(item.Id,NumberStyles.None,CultureInfo.InvariantCulture,out int id) || id<=0)
                throw new FormatException(I18n.Diagnostic("Invalid library identifier.", "a2fa9eaea093"));
            var current=LibraryEntry(await Request(ArrPrefix+ArrResource+"/"+id.ToString(CultureInfo.InvariantCulture),token)
                .ConfigureAwait(false));
            if(current.Id!=item.Id || current.Title!=item.Title || current.Monitored!=item.Monitored)
                throw new FormatException(I18n.Diagnostic("The library title has been changed. Please check again.", "bd8413fe4d23"));
            object command=Kind switch
            {
                "sonarr"=>new{name=review.Command,seriesId=id},
                "radarr"=>new{name=review.Command,movieIds=new[]{id}},
                "lidarr"=>new{name=review.Command,artistId=id},
                "readarr"=>new{name=review.Command,bookIds=new[]{id}},
                _=>throw new FormatException(I18n.Diagnostic("Search is not supported by this service.", "bfe57f9cfe0e"))
            };
            var result=await Request(ArrPrefix+"command",token,command).ConfigureAwait(false);
            string commandId=Text(result,"id"),status=Text(result,"status");
            return new(review.Service,review.Title,review.Command,commandId==""?null:commandId,status==""?"Hand over":status);
        }
    }
}
