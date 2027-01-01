using System.Net;

namespace MultiTunnelDL.Core;

public sealed record MtaGroupReceiveRequest(string PairingId,string AdapterId,string Sender,string Directory,int Minutes=10,
    long MaximumBytes=1073741824,string? Fingerprint=null,string? Revision=null,bool Confirm=false);
public sealed record MtaGroupReceiveReview(string Revision,string PairingId,string Ssid,PrivateWifiCard Adapter,string Sender,int Port,
    int Minutes,long MaximumBytes,string? Fingerprint,bool Encrypted);

public sealed partial class Engine
{
    private sealed record MtaGroupDraft(MtaGroupReceiveReview View,string Directory,string Profile,MtaProtocol.Credentials Credentials);
    public static PrivateWifiCard[] MtaGroupAdapters(){TvLibrary.Require();return PrivateWifiGroup.Cards();}
    private MtaGroupDraft ReviewMtaGroupReceive(MtaGroupReceiveRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","fetch"))throw new IOException(I18n.Diagnostic("MTA file reception is blocked.", "cfa42aec06a4"));
        var credentials=MtaPairingCredentials(request.PairingId);
        var selected=PrivateWifiGroup.Require(request.AdapterId);
        if(!IPAddress.TryParse(request.Sender,out var peer)||!LocalLink.Private(peer)||peer.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork||
            request.Minutes is <1 or >120||request.MaximumBytes is <1 or >137438953472L)
            throw new FormatException(I18n.Diagnostic("Check MTA device address, duration and size limit.", "52bc538c8991"));
        string directory=LocalShareFiles.ValidateLocalOutputDirectory(request.Directory);
        if(!Directory.Exists(directory))throw new FormatException(I18n.Diagnostic("Select the existing receiving folder.", "ed843a61fcd9"));
        string? pin=MtaPin(request.Fingerprint);
        string revision=BroadcastRevision(new{Profile=Storage.Root,request.PairingId,Adapter=selected,Peer=peer.ToString(),Directory=directory,
            credentials.Ssid,credentials.Port,credentials.Mac,credentials.PublicKey,request.Minutes,request.MaximumBytes,Fingerprint=pin});
        return new(new(revision,request.PairingId,credentials.Ssid,selected,peer.ToString(),credentials.Port,request.Minutes,
            request.MaximumBytes,pin,credentials.PublicKey!=null),directory,Storage.Root,credentials);
    }
    public MtaGroupReceiveReview PreviewMtaGroupReceive(MtaGroupReceiveRequest request){lock(gate)return ReviewMtaGroupReceive(request).View;}
    public MtaShareStatus StartMtaGroupReceive(MtaGroupReceiveRequest request)
    {
        OfflineTestGuard.RequireLive("MTA-WLAN group reception");
        if(offlineFixture)throw new IOException(I18n.Diagnostic("MTA is turned off in offline mode.", "b761e55fbee8"));
        lock(gate)
        {
            var draft=ReviewMtaGroupReceive(request);
            if(!request.Confirm||draft.View.Revision!=request.Revision)
                throw new FormatException(I18n.Diagnostic("Confirm the Bluetooth group change to the separate adapter.", "ee57773ed96c"));
            if(mtaShare!=null)throw new IOException(I18n.Diagnostic("An MTA transmission is already running.", "41d8e3a4d400"));
            mtaCredentials=null;mtaPairingProfile=null;mtaPairingStatus=new(request.PairingId,"consumed");
            var operation=NewMta("receive",draft.View.Sender,draft.View.Port,TimeSpan.FromMinutes(draft.View.Minutes),0,0);
            mtaStatus=mtaStatus with{State="joining-group",Transport="Wi-Fi group",Adapter=draft.View.Adapter.Id};
            operation.Work=Task.Run(()=>RunMtaGroupReceive(operation,draft));
            return mtaStatus;
        }
    }
    private async Task RunMtaGroupReceive(MtaOperation operation,MtaGroupDraft draft)
    {
        var started=DateTimeOffset.UtcNow;var token=operation.Stop.Token;
        PrivateWifiGroup? group=null;
        bool Allowed()=>!token.IsCancellationRequested&&!LocalUsers.Locked&&Storage.Root==draft.Profile&&AllowsNetworkAction("https","fetch");
        try
        {
            var connection=await PrivateWifiGroup.Connect(draft.View.Adapter,draft.Credentials.Ssid,draft.Credentials.Password,Allowed,token).ConfigureAwait(false);
            group=connection.Group;
            var link=connection.Link;var peer=link.Peer(draft.View.Sender);
            if(!Allowed())throw new OperationCanceledException(token);
            MtaChange(operation,current=>current with{State="connecting",Adapter=link.View.Id,LocalAddress=link.View.Address});
            var view=new MtaShareReview(draft.View.Revision,peer.ToString(),draft.View.Port,null,draft.View.MaximumBytes,draft.View.Fingerprint,
                PairingId:draft.View.PairingId);
            var receive=new MtaReceiveDraft(link,peer,draft.Profile,draft.Directory,draft.View.Minutes,view);
            var owned=group;group=null;
            await RunMtaReceive(operation,receive,owned).ConfigureAwait(false);
        }
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            if(group!=null)await group.DisposeAsync().ConfigureAwait(false);
            MtaFinish(operation,draft.Profile,"receive",draft.View.Sender,started,
                error is OperationCanceledException?"cancelled":"failed",[],error is OperationCanceledException?
                "WLAN group connection has been terminated.":TvLibrary.Title(error.Message,220));
        }
    }
}
