using System.Net;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed record QuickReceiveDraft(QuickShareReceiveReview View,LocalLink? Link,IPAddress? Sender,ulong? Radio,string Directory,string Profile,
        NearbyLanRoute? Upgrade,NearbyRecoveryRoute? Primary,NearbyRecoveryRoute[] Recovery,NearbyDirectOffer? DirectOffer);
    private readonly SemaphoreSlim quickReceiveActions=new(1,1);
    private QuickShareReceiver? quickReceiver;
    private static QuickReceiveDraft ReviewQuickReceive(State state,QuickShareReceiveRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","fetch"))throw new IOException(I18n.Diagnostic("Quick share file reception is locked in the network functions.", "3e98b601da61"));
        LocalLink? link=request.Bluetooth?null:LocalLink.Select(request.Adapter,request.AdapterId);
        IPAddress? sender=link?.Peer(request.Sender);ulong? radio=request.Bluetooth?WindowsRfcomm.Address(request.Sender):null;
        var upgrade=NearbyLanRoute.Review(request.Upgrade,request.Bluetooth);
        var directOffer=NearbyDirectOffer.Review(request.DirectOffer,request.Bluetooth);
        if(directOffer!=null&&!NetworkPermits(state.Settings,"https","offer"))throw new IOException(I18n.Diagnostic("Private WLAN group sharing is blocked.", "c417d7ad1ee1"));
        if((link?.IsIpv6??false) || request.Port is <0 or >65535 || request.Minutes is <1 or >120 || request.MaximumBytes is <1 or >137438953472L)
            throw new FormatException(I18n.Diagnostic("Check private IPv4 addresses, reception time and storage limit.", "fdc1fe020e68"));
        string folder=LocalShareFiles.ValidateLocalOutputDirectory(request.Directory);
        if(!Directory.Exists(folder))throw new FormatException(I18n.Diagnostic("Select an existing local reception folder.", "b6a7a14391f2"));
        string name=TvLibrary.Title(request.Name,60);
        _=QuickShareTransport.EndpointInfo(name);
        string selected=radio.HasValue?WindowsRfcomm.Format(radio.Value):sender!.ToString();
        int port=radio.HasValue?0:request.Port;bool discovery=request.Discovery && !request.Bluetooth;
        var primary=link==null?null:new NearbyRecoveryRoute(link,sender!,port);
        if(new[]{request.Resume,request.NativeResume,request.ConnectionsResume}.Count(value=>value)>1)
            throw new FormatException(I18n.Diagnostic("Select a Quick Share continuation type.", "8b636c528f04"));
        var recovery=NearbyRecoveryRoute.Review(request.RecoveryRoutes,primary,request.Resume||request.NativeResume||request.ConnectionsResume,false,true);
        string revision=BroadcastRevision(new{Profile=Storage.Root,Link=link?.View,Sender=selected,Folder=folder,
            Name=name,Port=port,request.Minutes,request.MaximumBytes,Discovery=discovery,request.Bluetooth,Upgrade=upgrade?.View,request.Resume,
            request.NativeResume,request.ConnectionsResume,DirectOffer=directOffer?.View,Recovery=recovery.Select(route=>route.View).ToArray()});
        return new(new(revision,link?.View.Address??"Bluetooth",selected,name,port,request.Minutes,request.MaximumBytes,discovery,request.Bluetooth,upgrade?.View,
            request.Resume,recovery.Select(route=>route.View).ToArray(),request.NativeResume,request.ConnectionsResume,directOffer?.View),
            link,sender,radio,folder,Storage.Root,upgrade,primary,recovery,directOffer);
    }
    public static PrivateWifiCard[] QuickShareDirectOwnerAdapters(){TvLibrary.Require();return PrivateWifiGroup.OwnerCards();}
    public QuickShareReceiveReview PreviewQuickReceive(QuickShareReceiveRequest request)
    {lock(gate)return ReviewQuickReceive(state,request).View;}
    public static QuickShareReceiveReview SavedQuickReceiveReview(QuickShareReceiveRequest request)=>ReviewQuickReceive(Storage.Read(),request).View;
    public QuickShareReceiveStatus QuickReceiveCurrent()
    {
        TvLibrary.Require();QuickShareReceiver? receiver;lock(gate)receiver=quickReceiver;
        return receiver?.View()??new();
    }
    public async Task<QuickShareReceiveStatus> StartQuickReceive(QuickShareReceiveRequest request,CancellationToken token)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("Quick Share is turned off in offline mode.", "575ed6c8fe04"));
        await quickReceiveActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            QuickReceiveDraft draft;QuickShareReceiver? old;
            lock(gate)
            {
                draft=ReviewQuickReceive(state,request);
                if(!request.Confirm || request.Revision!=draft.View.Revision)
                    throw new FormatException(I18n.Diagnostic("Re-check and confirm the Quick Share Receipt Release.", "9dd4961086c1"));
                if(quickReceiver?.Active==true)throw new IOException(I18n.Diagnostic("There is already a quick share reception.", "44f575240fc7"));
                old=quickReceiver;quickReceiver=null;
            }
            if(old!=null)await old.DisposeAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            bool Allowed()=>!LocalUsers.Locked && Storage.Root==draft.Profile && !lifetime.IsCancellationRequested &&
                AllowsNetworkAction("https","fetch")&&(draft.DirectOffer==null||AllowsNetworkAction("https","offer"));
            using var opening=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
            var listener=await NearbyRecoveryListener.Open(draft.Primary,draft.Radio,RfcommProtocol.QuickShare,draft.Recovery,opening.Token,
                authenticated:(draft.View.ConnectionsResume||draft.DirectOffer!=null)&&draft.View.Bluetooth).ConfigureAwait(false);
            QuickShareReceiver receiver;
            try{receiver=new QuickShareReceiver(draft.View,draft.Link,draft.Sender,listener,draft.Directory,Allowed,
                (staging,file,hash,ct)=>PublishPrivateReceivedFile(draft.Profile,draft.Directory,staging,file,hash,
                    file.ExpectedSha256!=null?true:null,"quickshare","Quick Share",ct),
                receipt=>
                {
                    lock(gate)
                        if(!LocalUsers.Locked && Storage.Root==draft.Profile)
                            _=TrySaveBoundedHistory(state.QuickShareHistory,receipt,128,value=>state.QuickShareHistory=value);
                },lifetime.Token,draft.Upgrade,draft.DirectOffer);}
            catch{await listener.DisposeAsync().ConfigureAwait(false);throw;}
            try
            {
                lock(gate)
                {
                    TvLibrary.Require(draft.Profile);
                    if(!Allowed() || token.IsCancellationRequested)throw new IOException(I18n.Diagnostic("Quick share release has been revoked.", "fa0b01b53ca4"));
                    quickReceiver=receiver;
                }
                return receiver.View();
            }
            catch{await receiver.DisposeAsync().ConfigureAwait(false);throw;}
        }
        finally{quickReceiveActions.Release();}
    }
    public bool ApproveQuickReceive(QuickShareReceiveApproval request)
    {
        TvLibrary.Require();QuickShareReceiver? receiver;lock(gate)receiver=quickReceiver;
        return receiver?.Approve(request)??throw new FormatException(I18n.Diagnostic("There is no Quick Share file request.", "68795bca2a04"));
    }
    public async Task<bool> StopQuickReceive(QuickShareStop request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the reception stop.", "398a5003178e"));
        await quickReceiveActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            QuickShareReceiver? receiver;
            lock(gate)
            {
                receiver=quickReceiver;
                if(receiver?.Id!=request.Id)return false;
                quickReceiver=null;
            }
            await receiver!.DisposeAsync().ConfigureAwait(false);return true;
        }
        finally{quickReceiveActions.Release();}
    }
    private async Task FinishQuickReceive()
    {
        await quickReceiveActions.WaitAsync().ConfigureAwait(false);
        try
        {
            QuickShareReceiver? receiver;
            lock(gate){receiver=quickReceiver;quickReceiver=null;}
            if(receiver!=null)await receiver.DisposeAsync().ConfigureAwait(false);
        }
        finally{quickReceiveActions.Release();}
    }
}
