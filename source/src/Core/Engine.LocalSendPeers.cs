namespace MultiTunnelDL.Core;

public sealed record LocalSendPeerPreset(string Id,string Name,string Adapter,string Address,int Port,string Fingerprint,DateTimeOffset Saved);
public sealed record LocalSendPeerChange(string Name,string Adapter,string Address,int Port,string Fingerprint,string? Revision=null,bool Confirm=false);
public sealed record LocalSendPeerChangeReview(string Revision,LocalSendPeerPreset Peer,bool ReplacingFingerprint);
public sealed record LocalSendPeerRemove(string Id,string Fingerprint,bool Confirm);

public sealed partial class Engine
{
    private static LocalSendPeerPreset[] NearbyPeerRows(State state)=>
        (state.LocalSendPeers??[]).OrderBy(peer=>peer.Name,StringComparer.CurrentCultureIgnoreCase).ThenBy(peer=>peer.Address).ToArray();
    public LocalSendPeerPreset[] NearbyPeers()
    {
        TvLibrary.Require();lock(gate)return NearbyPeerRows(state);
    }
    public static LocalSendPeerPreset[] SavedNearbyPeers()
    {TvLibrary.Require();return NearbyPeerRows(Storage.Read());}
    private static LocalSendPeerChangeReview ReviewNearbyPeerChange(State state,LocalSendPeerChange request)
    {
        TvLibrary.Require();
        var endpoint=LocalSendProtocol.ReviewEndpoint(new(request.Adapter,request.Address,request.Port));
        string name=TvLibrary.Title(request.Name,100);
        if(name=="")throw new FormatException(I18n.Diagnostic("Enter a name for the device.", "13b380052625"));
        string fingerprint=LocalSendProtocol.Pin(request.Fingerprint);
        string id=TvLibrary.Hash(endpoint.Adapter+"\n"+endpoint.Receiver+"\n"+endpoint.Port);
        var existing=(state.LocalSendPeers??[]).FirstOrDefault(peer=>peer.Id==id);
        var proposed=new LocalSendPeerPreset(id,name,endpoint.Adapter.ToString(),endpoint.Receiver.ToString(),
            endpoint.Port,fingerprint,existing?.Saved??DateTimeOffset.MinValue);
        string revision=BroadcastRevision(new{Profile=Storage.Root,Prior=existing,Proposed=proposed});
        return new(revision,proposed,existing!=null && existing.Fingerprint!=fingerprint);
    }
    public LocalSendPeerChangeReview PreviewNearbyPeerChange(LocalSendPeerChange request)
    {lock(gate)return ReviewNearbyPeerChange(state,request);}
    public static LocalSendPeerChangeReview SavedNearbyPeerChange(LocalSendPeerChange request)=>ReviewNearbyPeerChange(Storage.Read(),request);
    public LocalSendPeerPreset SaveNearbyPeer(LocalSendPeerChange request)
    {
        lock(gate)
        {
            var reviewed=ReviewNearbyPeerChange(state,request);
            if(!request.Confirm || reviewed.Revision!=request.Revision)
                throw new FormatException(I18n.Diagnostic("Re-check and confirm the device entry and its certificate fingerprint.", "f0ca0ef0fb28"));
            var previous=state.LocalSendPeers??[];
            var saved=reviewed.Peer with{Saved=DateTimeOffset.UtcNow};
            state.LocalSendPeers=previous.Where(peer=>peer.Id!=saved.Id).Append(saved).ToList();
            if(state.LocalSendPeers.Count>128)
            {state.LocalSendPeers=previous;throw new FormatException(I18n.Diagnostic("A maximum of 128 stored devices is possible.", "b4363fc9325a"));}
            try{Storage.Save(state);}
            catch{state.LocalSendPeers=previous;throw;}
            return saved;
        }
    }
    public bool RemoveNearbyPeer(LocalSendPeerRemove request)
    {
        TvLibrary.Require();
        lock(gate)
        {
            var previous=state.LocalSendPeers??[];
            var existing=previous.FirstOrDefault(peer=>peer.Id==request.Id);
            if(existing==null || !request.Confirm || existing.Fingerprint!=LocalSendProtocol.Pin(request.Fingerprint))
                throw new FormatException(I18n.Diagnostic("Confirm the current device entry for removal.", "8b88997abe3a"));
            state.LocalSendPeers=previous.Where(peer=>peer.Id!=request.Id).ToList();
            try{Storage.Save(state);}
            catch{state.LocalSendPeers=previous;throw;}
            return true;
        }
    }
}
