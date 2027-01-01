using System.Globalization;

namespace MultiTunnelDL.Core;

public sealed record ProwlarrImportRequest(string Name,string BrowseRevision,string[] Indexers,bool EnableTorrent=false,
    string? Revision=null,bool Confirm=false);
public sealed record ProwlarrImportEntry(string Id,string Name,string Kind,bool Existing,bool Enabled);
public sealed record ProwlarrImportReview(string Revision,ProwlarrImportEntry[] Indexers,string Connection);

public sealed partial class Engine
{
    private static bool SameProwlarrBinding(ProwlarrIndexerBinding? first,ProwlarrIndexerBinding? second)=>
        first!=null && second!=null && first.Indexer==second.Indexer &&
        first.Parent.Equals(second.Parent,StringComparison.OrdinalIgnoreCase);

    private static Service? ResolveProwlarrIndexer(State state,Service service)
    {
        if(service.Prowlarr is not {} binding)return service;
        var parent=state.Services.FirstOrDefault(item=>item.Kind=="prowlarr" &&
            item.Name.Equals(binding.Parent,StringComparison.OrdinalIgnoreCase));
        if(parent==null || parent.Secret=="" || parent.LocalTheater || binding.Indexer<=0)return null;
        try
        {
            Uri address=Services.Url(parent.Url);
            if(!Services.Local(address) && address.Scheme!="https")return null;
            return service with{Url=Services.Child(address,binding.Indexer.ToString(CultureInfo.InvariantCulture)+"/api").AbsoluteUri,
                Secret=parent.Secret};
        }
        catch(FormatException){return null;}
    }

    private void RequireCurrentProwlarrIndexer(Service service)
    {
        if(service.Prowlarr==null)return;
        lock(gate)
            if(GetService(service.Name)!=service)throw new FormatException(I18n.Diagnostic("The stored Prowlarr service has been changed.", "a342777cee96"));
    }

    private (ProwlarrImportReview Review,Service Parent,Service[] Entries) ReviewProwlarrImport(ProwlarrImportRequest request)
    {
        TvLibrary.Require();
        if(request.Indexers==null || request.Indexers.Length is <1 or >256 ||
            request.Indexers.Distinct(StringComparer.Ordinal).Count()!=request.Indexers.Length)
            throw new FormatException(I18n.Diagnostic("Select one to 256 different indexers.", "43e2bc9770a6"));
        if(!theaterBrowses.TryGetValue(request.BrowseRevision,out var browse) || browse.Profile!=Storage.Root ||
            browse.Until<=DateTimeOffset.UtcNow || browse.Service.Name!=request.Name || browse.Service.Kind!="prowlarr" ||
            GetService(request.Name)!=browse.Service)
            throw new FormatException(I18n.Diagnostic("Reload Prowlarr.", "5af7ff9a6401"));
        var parent=browse.Service;
        if(parent.Secret=="")throw new FormatException(I18n.Diagnostic("Prowlarr requires an API key.", "7ea0bf97b097"));
        if(parent.LocalTheater)throw new FormatException(I18n.Diagnostic("Set up Prowlarr on a loopback IP or via HTTPS for the joint index search.", "7030fd1ac602"));
        // These child endpoints use the normal Newznab/Torznab search and metadata handlers.
        // Only supported loopback or HTTPS endpoints can be imported into that connection flow.
        Uri address=Services.Url(parent.Url);
        if(!Services.Local(address) && address.Scheme!="https")throw new FormatException(I18n.Diagnostic("Use HTTPS for this indexer.", "bee90c3721fa"));
        var selected=new List<ProwlarrImportEntry>();
        var entries=new List<Service>();
        var names=state.Services.Select(service=>service.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(string id in request.Indexers.Order(StringComparer.Ordinal))
        {
            if(!int.TryParse(id,NumberStyles.None,CultureInfo.InvariantCulture,out int number) || number<=0)
                throw new FormatException(I18n.Diagnostic("Invalid Prowlarr index detection.", "5ac76390879a"));
            var matches=browse.Page.Items.Where(item=>item.Id==id).Take(2).ToArray();
            if(matches.Length!=1)throw new FormatException(I18n.Diagnostic("The selected indexer is not in the loaded catalog.", "ddc867b2a264"));
            var item=matches[0];
            if(item.Info!="Active")throw new FormatException(I18n.Diagnostic("The selected indexer is disabled in Prowlarr.", "5f4c8abf1a29"));
            string kind=item.Kind.ToLowerInvariant() switch
            {
                "torrent"=>"torznab","usenet"=>"newznab",_=>throw new FormatException(I18n.Diagnostic("Unknown indexer transport.", "c9738f3bc963"))
            };
            var binding=new ProwlarrIndexerBinding(parent.Name,number);
            var existing=state.Services.SingleOrDefault(service=>SameProwlarrBinding(service.Prowlarr,binding));
            var title=TvLibrary.Title(parent.Name+" · "+item.Title,57);
            string name=existing?.Name??title+" ["+number.ToString(CultureInfo.InvariantCulture)+"]";
            if(existing==null)
            {
                int suffix=2;
                string basis=name;
                while(!names.Add(name))name=basis+" "+(suffix++).ToString(CultureInfo.InvariantCulture);
            }
            var endpoint=Services.Child(address,number.ToString(CultureInfo.InvariantCulture)+"/api");
            // Child indexers reference the parent credential at use time.
            var entry=new Service(name,kind,endpoint.AbsoluteUri,"",""){Prowlarr=binding};
            string preference=kind+":"+name;
            bool enabled=kind=="newznab" || (existing?.Kind=="torznab"?
                state.TorrentSearchPreferences.GetValueOrDefault(preference,true):request.EnableTorrent);
            entries.Add(entry);
            selected.Add(new(id,name,kind,existing!=null,enabled));
        }
        string revision=BroadcastRevision(new{Profile=browse.Profile,request.BrowseRevision,request.Name,request.EnableTorrent,
            Rows=selected,Previous=state.Services.Where(service=>entries.Any(entry=>SameProwlarrBinding(entry.Prowlarr,service.Prowlarr)))
                .Select(service=>new{service.Name,service.Kind,service.Url,service.Prowlarr}).ToArray()});
        return (new(revision,selected.ToArray(),TheaterConnection(parent)),parent,entries.ToArray());
    }

    public ProwlarrImportReview PreviewProwlarrImport(ProwlarrImportRequest request)
    {
        lock(gate)return ReviewProwlarrImport(request).Review;
    }

    public ProwlarrImportReview ApplyProwlarrImport(ProwlarrImportRequest request)
    {
        lock(gate)
        {
            var (review,_,entries)=ReviewProwlarrImport(request);
            if(!request.Confirm || request.Revision!=review.Revision)
                throw new FormatException(I18n.Diagnostic("Re-check and confirm the selected Prowlarr indexers.", "12ca6fe84241"));
            var previous=state.Services.ToArray();
            var preferences=state.TorrentSearchPreferences.ToDictionary(pair=>pair.Key,pair=>pair.Value);
            try
            {
                foreach(var entry in entries)
                {
                    int existing=state.Services.FindIndex(service=>SameProwlarrBinding(service.Prowlarr,entry.Prowlarr));
                    if(existing>=0)state.Services[existing]=entry;
                    else state.Services.Add(entry);
                    if(entry.Kind=="torznab")
                        state.TorrentSearchPreferences[entry.Kind+":"+entry.Name]=review.Indexers.Single(item=>item.Name==entry.Name).Enabled;
                }
                Storage.Save(state);
            }
            catch
            {
                state.Services=[..previous];
                state.TorrentSearchPreferences.Clear();
                foreach(var pair in preferences)state.TorrentSearchPreferences[pair.Key]=pair.Value;
                throw;
            }
            return review;
        }
    }
}
