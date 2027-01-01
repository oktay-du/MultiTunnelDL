using System.Net;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed record DlnaReceiveLaunch(string Profile,DlnaReceiveRequest Request);

public sealed partial class Engine
{
    internal event Action<DlnaReceiveLaunch>? DlnaReceiveRequested;
    private readonly SemaphoreSlim dlnaReceiveActions=new(1,1);
    private DlnaReceive? dlnaReceiver;
    private DlnaReceiveStatus dlnaReceiveLast=new();
    private sealed record DlnaReceiveDraft(DlnaReceiveReview View,LocalLink Link,IPAddress Controller,IPAddress MediaServer,string Profile);
    private static DlnaReceiveDraft ReviewDlnaReceive(State state,DlnaReceiveRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","fetch"))throw new IOException(I18n.Diagnostic("Local media reception is blocked in the network functions.", "b91aa67d5133"));
        var link=LocalLink.Select(request.Adapter,request.AdapterId);var controller=link.Peer(request.Controller);
        var media=string.IsNullOrWhiteSpace(request.MediaServer)?controller:link.Peer(request.MediaServer);
        string name=AirDropProtocol.DisplayName(request.Name,60),profile=Storage.Root;
        if(Encoding.UTF8.GetByteCount(name)>120 || request.Port is <0 or >65535 || request.MediaPort is <0 or >65535 ||
            request.Minutes is <1 or >120 || request.Discovery && (link.IsIpv6 || !link.View.Multicast))
            throw new FormatException(I18n.Diagnostic("Check DLNA name, ports, duration and multicast interface.", "7a623ea8b155"));
        string revision=BroadcastRevision(new{Profile=profile,Link=link.View,Controller=controller.ToString(),MediaServer=media.ToString(),
            Name=name,request.Port,request.MediaPort,request.Minutes,request.Discovery});
        return new(new(revision,link.View.Address,link.View.Id,controller.ToString(),media.ToString(),name,request.Port,request.MediaPort,
            request.Minutes,request.Discovery),link,controller,media,profile);
    }
    public static DlnaReceiveReview SavedDlnaReceiveReview(DlnaReceiveRequest request)=>ReviewDlnaReceive(Storage.Read(),request).View;
    public DlnaReceiveReview PreviewDlnaReceive(DlnaReceiveRequest request)
    {lock(gate)return ReviewDlnaReceive(state,request).View;}
    public bool SubmitDlnaReceive(DlnaReceiveRequest request)
    {
        Action<DlnaReceiveLaunch> handler;DlnaReceiveLaunch launch;
        lock(gate)
        {
            var draft=ReviewDlnaReceive(state,request);
            if(!request.Confirm || request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Confirm the selected DLNA receiver.", "67a2f8e82e85"));
            if(offlineFixture || dlnaReceiver?.Active==true)throw new IOException(I18n.Diagnostic("The DLNA receiver is currently not available.", "09fb8f0edb11"));
            handler=DlnaReceiveRequested??throw new IOException(I18n.Diagnostic("For DLNA playback, open the desktop app.", "146a3c878865"));
            launch=new(draft.Profile,request);
        }
        handler(launch);return true;
    }
    internal async Task<DlnaReceiveStatus> OpenDlnaReceive(DlnaReceiveRequest request,CancellationToken token)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("DLNA reception is turned off in offline mode.", "3a9c9865b0a9"));
        await dlnaReceiveActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            DlnaReceiveDraft draft;DlnaReceive? old;
            lock(gate)
            {
                draft=ReviewDlnaReceive(state,request);
                if(!request.Confirm || request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Confirm the selected DLNA receiver.", "67a2f8e82e85"));
                if(dlnaReceiver?.Active==true)throw new IOException(I18n.Diagnostic("A DLNA reception is already open.", "0413c3b814f1"));
                old=dlnaReceiver;dlnaReceiver=null;
            }
            if(old!=null)await old.DisposeAsync().ConfigureAwait(false);token.ThrowIfCancellationRequested();
            bool Allowed()=>!LocalUsers.Locked && Storage.Root==draft.Profile && !lifetime.IsCancellationRequested &&
                AllowsNetworkAction("https","fetch");
            var receiver=new DlnaReceive(draft.View,draft.Link,draft.Controller,draft.MediaServer,Allowed,lifetime.Token);
            try
            {
                lock(gate)
                {
                    TvLibrary.Require(draft.Profile);
                    if(!Allowed() || token.IsCancellationRequested)throw new IOException(I18n.Diagnostic("DLNA reception was revoked.", "2b783f867de3"));
                    dlnaReceiver=receiver;
                }
                return receiver.View();
            }
            catch{await receiver.DisposeAsync().ConfigureAwait(false);throw;}
        }
        finally{dlnaReceiveActions.Release();}
    }
    public DlnaReceiveStatus DlnaReceiveCurrent()
    {
        TvLibrary.Require();DlnaReceive? receiver;DlnaReceiveStatus last;
        lock(gate){receiver=dlnaReceiver;last=dlnaReceiveLast;}return receiver?.View()??last;
    }
    public bool ApproveDlnaReceive(DlnaReceiveApproval request)
    {TvLibrary.Require();DlnaReceive? receiver;lock(gate)receiver=dlnaReceiver;return receiver?.Approve(request)??false;}
    public bool ControlDlnaReceive(DlnaReceiveControl request)
    {TvLibrary.Require();DlnaReceive? receiver;lock(gate)receiver=dlnaReceiver;return receiver?.Control(request)??false;}
    private DlnaReceive? FindDlnaReceive(string id)
    {lock(gate)return dlnaReceiver?.Id==id?dlnaReceiver:null;}
    internal Task PlayDlnaReceive(string id,string playback,BroadcastSink sink,CancellationToken token)
    {
        TvLibrary.Require();var receiver=FindDlnaReceive(id)??throw new IOException(I18n.Diagnostic("DLNA reception is no longer available.", "2801966df0ce"));
        return receiver.Attach(playback,sink,token);
    }
    internal Task<byte[]> ReadDlnaReceivePhoto(string id,string playback,CancellationToken token)
    {
        TvLibrary.Require();var receiver=FindDlnaReceive(id)??throw new IOException(I18n.Diagnostic("DLNA reception is no longer available.", "2801966df0ce"));
        return receiver.Photo(playback,token);
    }
    internal MediaReceiverCommand[] DlnaReceiveCommands(string id,string playback)=>FindDlnaReceive(id)?.Commands(playback)??[];
    internal void DlnaReceiveFeedback(string id,string playback,MediaReceiverFeedback feedback)=>FindDlnaReceive(id)?.Report(playback,feedback);
    internal bool CloseDlnaPlayback(string id,string playback,bool ended)=>FindDlnaReceive(id)?.Close(playback,ended)??false;
    internal string? DlnaApprovedMediaAddress(string id,string offer)
    {TvLibrary.Require();return FindDlnaReceive(id)?.LocalApprovedUrl(offer);}
    public async Task<bool> StopDlnaReceive(DlnaReceiveStop request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the DLNA reception stop.", "0548072ace64"));
        await dlnaReceiveActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            DlnaReceive? receiver;lock(gate){receiver=dlnaReceiver;if(receiver?.Id!=request.Id)return false;dlnaReceiver=null;}
            await receiver!.DisposeAsync().ConfigureAwait(false);lock(gate)dlnaReceiveLast=receiver.View();return true;
        }
        finally{dlnaReceiveActions.Release();}
    }
    private async Task FinishDlnaReceive()
    {
        await dlnaReceiveActions.WaitAsync().ConfigureAwait(false);
        try
        {
            DlnaReceive? receiver;lock(gate){receiver=dlnaReceiver;dlnaReceiver=null;}
            if(receiver!=null)await receiver.DisposeAsync().ConfigureAwait(false);
        }
        finally{dlnaReceiveActions.Release();}
    }
}
