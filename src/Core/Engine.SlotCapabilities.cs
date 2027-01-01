namespace MultiTunnelDL.Core;

// These are observations, never authorizations. No URI, credential or filename leaves this projection.
public sealed record SlotCapability(string Id, string Title, bool Supported, bool? Configured,
    string Evidence, bool Counterparty, string Detail)
{
    public bool Editable => Supported && Id != "revoke";
    public bool Allowed {get;init;}
    public bool Enabled {get;init;}
    public DateTimeOffset? ObservedAt {get;init;}
    public bool? Reachable => ObservedAt == null || !Counterparty && Evidence!="response" ? null :
        ObservedAt <= DateTimeOffset.UtcNow && ObservedAt >= DateTimeOffset.UtcNow.AddMinutes(-10) ? true : null;
    public string State => !Supported ? "Not available" : !Allowed ? "Locked" : !Enabled ? "Conditions blocked" :
        Counterparty && ObservedAt!=null && Reachable!=true ? "Previously confirmed" : Counterparty ? "Contradictory office confirmed" :
        Evidence == "local" ? "Locally tested" : Evidence == "active" ? "Active service" :
        Evidence == "response" ? "Search response" : Evidence == "sent" ? "Message sent" :
        Configured == true ? "Set up" : Configured == false ? "Not established" : "Support";
}

public sealed partial class Engine
{
    public Dictionary<string,SlotCapability[]> SlotCapabilities()
    {
        lock (gate)
        {
            var searches=ConfiguredSlotSearches();
            var ingress=PeerIngressStatus();
            return ContentNetworks.ToDictionary(n=>n.Id,n=>SlotActions(
                new(n.Id,n.Title,false,"waiting","","unchecked",[],null),searches,ingress,false));
        }
    }

    private HashSet<string> ConfiguredSlotSearches() =>
        SearchSources(ConfiguredSearchProviders(null),null,state.Settings with {DisabledNetworkActions=[]},OwnOpenNapListener()?.Id)
            .Where(source=>source.QueryMode=="text").Select(source=>ContentNetwork(source.Network)).ToHashSet(StringComparer.Ordinal);

    private SlotCapability[] SlotActions(ContentSlot slot, HashSet<string> searches, PeerIngress[] ingress, bool verified, DateTimeOffset? searchAt=null)
    {
        string id=slot.Id;
        var s=state.Settings;
        bool search=id is "torrent" or "ed2k" or "gnutella" or "opennap" or "ares" or "winmx" or "fasttrack" or "usenet";
        bool p2p=id is "torrent" or "torrent-i2p" or "ed2k" or "gnutella" or "opennap" or "ares" or "winmx" or "fasttrack";
        bool receive=id is "ed2k" or "gnutella" or "torrent" or "torrent-i2p" or "opennap";
        bool grant=id is "gnutella" or "ed2k" or "opennap";
        bool? transfer=id switch
        {
            "ed2k"=>Ed2kAccess.CanDownload(s),
            "gnutella"=>s.GnutellaEnabled,
            "usenet"=>state.NewsServer!=null,
            "torrent-i2p"=>state.I2p.TorrentEnabled,
            "winmx" or "ares" or "fasttrack"=>searches.Contains(id),
            "opennap"=>openNapServer!=null || state.OpenNapServers.Count>0,
            _=>null
        };
        bool? listener=id switch
        {
            "ed2k"=>Ed2kAccess.CanReceive(s),
            "gnutella"=>s.GnutellaEnabled,
            "torrent"=>s.TorrentIncomingPeers,
            "torrent-i2p"=>state.I2p.TorrentEnabled,
            "opennap"=>openNapServer!=null,
            _=>null
        };
        var evidence=ingress.FirstOrDefault(p=>p.ConfirmedAt!=null &&
            (id=="ed2k" && (p.Network=="eD2k" || p.Network=="Kad") || id=="gnutella" && p.Network=="Gnutella"));
        DateTimeOffset? ingressAt=evidence?.ConfirmedAt;
        if (id is "torrent" or "torrent-i2p")
            ingressAt=torrentIngressResults.Values.SelectMany(r=>r).Concat(torrentSeeds.Values.SelectMany(r=>r.Ingress.Values))
                .Where(p=>p.Handshakes>0 && (p.I2pListening||p.I2pDestination!=null)==(id=="torrent-i2p"))
                .Max(p=>p.LastConfirmedAt);
        bool found=slot.Findings.Any(f=>f.Evidence is "candidate" or "identifier" or "articles");
        bool contacted=searchAt!=null && (slot.Search=="complete" || slot.Search=="incomplete" && found);
        DateTimeOffset? fetched=null;
        foreach (var key in slot.Findings.Where(f=>f.Evidence is "original" or "verified" && f.JobId!=null).Select(f=>f.JobId).Distinct())
        {
            if (state.Jobs.Find(j=>j.Id==key) is not {} job || ContentNetwork(job.Kind,job.Url)!=id) continue;
            DateTimeOffset? at=id switch {
                "ed2k" => (job.Ed2kVerificationRuns??[]).Where(r=>r.Endpoints.Any(p=>p.VerifiedBytes>0)).Max(r=>(DateTimeOffset?)r.FinishedAt),
                "gnutella" => (job.GnutellaPeers??[]).Where(p=>p.FileHashVerified && p.BytesWritten>0).Max(p=>(DateTimeOffset?)p.CheckedAt),
                "torrent" or "torrent-i2p" => (job.TorrentVerificationRuns??[]).Where(r=>r.VerifiedPieces>0 && r.Sources.Any(p=>p.Bytes>0)).Max(r=>r.FinishedAt),
                _ => null };
            if (at!=null && (fetched==null || fetched<at)) fetched=at;
        }
        var sharing=slot.Status is "seeding" or "sharing";
        var published=id=="ed2k" && slot.Status=="sharing";
        var known=id is "http" or "https" or "ftp" or "usenet" || p2p;
        SlotCapability Row(string key,string label,bool supported,bool? configured=null,string proof="none",
            bool confirmed=false,string note="") =>
            new(key,label,supported,supported?configured:null,supported?proof:"none",supported&&confirmed,note)
            {
                Allowed=supported && (key=="revoke" || s.DisabledNetworkActions?.Contains(PermissionNetwork(id)+"/"+key)!=true),
                Enabled=supported && NetworkPermits(s,id,key),
                ObservedAt=!supported?null:key switch {
                    "search" when contacted=>searchAt, "sources" when contacted && found=>searchAt,
                    "receive"=>ingressAt, "fetch"=>fetched, _=>null }
            };
        return [
            Row("search","Search",search,searches.Contains(id),contacted?"response":"none",false,
                "Hits in the last search do not say anything about the current accessibility of the file."),
            Row("sources","Finding sources",p2p || id=="usenet",id switch {
                "ed2k"=>Ed2kAccess.CanDownload(s) && (Ed2kAccess.Read(s).ResolveServers &&
                    !string.IsNullOrWhiteSpace(s.Ed2kServers) || Ed2kAccess.UsesKad(s)),
                "usenet"=>searches.Contains(id), _=>transfer },contacted && found?"response":"none"),
            Row("fetch","Retrieve data",known,transfer,fetched==null?"none":"verified",fetched!=null,note:fetched!=null?"Tested data in the documented run.":id=="usenet"?"The native retrieval requires a news server account.":"The route is only checked at the job."),
            Row("identity","File identification shall be:",true,true,verified?"local":"none",false,"Local file identity, no promise of the network."),
            Row("export","Export reference",id is "torrent" or "ed2k" or "gnutella" or "usenet" or "ares" or "winmx" or "opennap" or "fasttrack",
                id is "torrent" or "usenet" ? slot.Findings.Any(f=>f.NetworkId!=null && f.Evidence is "pieces" or "original" or "verified") : true,
                note:id is "ares" or "winmx" or "opennap" or "fasttrack"?"Local search. No server address.":"Only checked local data. No publication."),
            Row("offer","Offering",receive,slot.Status is "listed" or "offered" || sharing ? true : null,
                published?"observed":sharing?"active":slot.Status=="offered"?"sent":"none",published,
                published?"All files were confirmed as Kad source.":"A local offer does not prove a call."),
            Row("receive","Peer input",receive,listener,ingressAt!=null?"ingress":"none",ingressAt!=null,
                ingressAt!=null?"Logged peer input with timestamp.":"An open service alone does not occupy an external input."),
            Row("post","Posting articles",false,note:id=="usenet"?"An NCB call shall not publish any articles.":""),
            Row("chat","Chat",id is "opennap" or "ares" or "winmx" or "torrent" or "torrent-i2p",
                note:id is "torrent" or "torrent-i2p"?"Handover to BiglyBT.":"Rooms use their own connections."),
            Row("revoke","Revocation of the authorisation",grant,note:"Only local releases with suitable proof. External copies remain.")
        ];
    }
}
