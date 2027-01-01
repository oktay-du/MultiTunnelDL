using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record MtaGroupSendRequest(string AdapterId,string BluetoothAddress,string BluetoothType,string? BluetoothFingerprint=null,
    bool AllowLegacyBluetooth=false,string? ExpectedPeer=null,int Port=0,int Minutes=30,string[]? Items=null,string[]? Paths=null,
    string? Text=null,string Name="MultiTunnelDL",string? Revision=null,bool Confirm=false);
public sealed record MtaGroupSendReview(string Revision,PrivateWifiCard Adapter,string Name,string BluetoothAddress,string BluetoothType,
    string? BluetoothFingerprint,bool AllowLegacyBluetooth,string? ExpectedPeer,int Port,int Minutes,LocalSendFile[] Files,long Bytes);

public sealed partial class Engine
{
    private sealed record MtaGroupSendDraft(MtaGroupSendReview View,string Profile,WindowsShareSelection[] Sources,string? Text);
    public static PrivateWifiCard[] MtaGroupOwnerAdapters(){TvLibrary.Require();return PrivateWifiGroup.OwnerCards();}
    private MtaGroupSendDraft ReviewMtaGroupSend(MtaGroupSendRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","offer")||!NetworkPermits(state.Settings,"https","fetch"))
            throw new IOException(I18n.Diagnostic("MTA file or Bluetooth connection shares are locked.", "637dc029debf"));
        var radio=PrivateWifiGroup.RequireOwner(request.AdapterId);
        _=MtaBluetooth.AddressType(request.BluetoothType);
        string bluetooth=WindowsRfcomm.Format(WindowsRfcomm.Address(request.BluetoothAddress));
        string? fingerprint=MtaPin(request.BluetoothFingerprint);
        if(fingerprint==null&&!request.AllowLegacyBluetooth)
            throw new FormatException(I18n.Diagnostic("Check the MTA Bluetooth device key first.", "dfb3b76f3b20"));
        IPAddress? peer=null;
        if(!string.IsNullOrWhiteSpace(request.ExpectedPeer)&&
            (!IPAddress.TryParse(request.ExpectedPeer,out peer)||peer.AddressFamily!=AddressFamily.InterNetwork||!LocalLink.Private(peer)))
            throw new FormatException(I18n.Diagnostic("Select a private expected IPv4 receiver address.", "e0d3913f238b"));
        if(fingerprint==null&&peer==null)
            throw new FormatException(I18n.Diagnostic("An older unencrypted BLE offering requires the expected recipient IP.", "a76701287e53"));
        if(request.Port is <0 or >65535||request.Minutes is <1 or >240)throw new FormatException(I18n.Diagnostic("Check port and transmission time.", "061ceca7a977"));
        string name=TvLibrary.Title(request.Name,60);
        if(name.Length==0)throw new FormatException(I18n.Diagnostic("Select an MTA device name.", "c1430e753e33"));
        var (sources,files,text)=ReviewMtaSendContent(state,request.Items,request.Paths,request.Text);
        string revision=BroadcastRevision(new{Profile=Storage.Root,Radio=radio,Name=name,Bluetooth=bluetooth,
            request.BluetoothType,Fingerprint=fingerprint,request.AllowLegacyBluetooth,Peer=peer?.ToString(),
            request.Port,request.Minutes,Files=sources,TextHash=text==null?null:Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))});
        return new(new(revision,radio,name,bluetooth,request.BluetoothType,fingerprint,request.AllowLegacyBluetooth,
            peer?.ToString(),request.Port,request.Minutes,files,files.Sum(item=>item.Bytes)),Storage.Root,sources,text);
    }
    public MtaGroupSendReview PreviewMtaGroupSend(MtaGroupSendRequest request){lock(gate)return ReviewMtaGroupSend(request).View;}
    public MtaShareStatus StartMtaGroupSend(MtaGroupSendRequest request)
    {
        OfflineTestGuard.RequireLive("MTA-WLAN group transmitter");
        if(offlineFixture)throw new IOException(I18n.Diagnostic("MTA is turned off in offline mode.", "b761e55fbee8"));
        lock(gate)
        {
            var draft=ReviewMtaGroupSend(request);
            if(!request.Confirm||draft.View.Revision!=request.Revision)
                throw new FormatException(I18n.Diagnostic("The temporary WLAN group and the MTA file selection confirm.", "fe9526a638b7"));
            if(mtaShare!=null)throw new IOException(I18n.Diagnostic("An MTA transmission is already running.", "41d8e3a4d400"));
            var operation=NewMta("send",draft.View.BluetoothAddress,draft.View.Port,TimeSpan.FromMinutes(draft.View.Minutes),
                draft.View.Files.Length,draft.View.Bytes);
            mtaStatus=mtaStatus with{State="starting-group",Transport="Wi-Fi Direct group",Adapter=draft.View.Adapter.Id};
            operation.Work=Task.Run(()=>RunMtaGroupSend(operation,draft));
            return mtaStatus;
        }
    }
    private async Task RunMtaGroupSend(MtaOperation operation,MtaGroupSendDraft draft)
    {
        var started=DateTimeOffset.UtcNow;var token=operation.Stop.Token;
        PrivateWifiGroupOwner? group=null;
        bool Allowed()=>!token.IsCancellationRequested&&!LocalUsers.Locked&&Storage.Root==draft.Profile&&
            AllowsNetworkAction("https","offer")&&AllowsNetworkAction("https","fetch");
        try
        {
            var created=await PrivateWifiGroupOwner.Start(draft.View.Adapter,Allowed,token).ConfigureAwait(false);
            group=created.Group;var link=created.Link;
            if(!Allowed())throw new OperationCanceledException(token);
            MtaChange(operation,current=>current with{State="preparing",Adapter=link.View.Id,LocalAddress=link.View.Address});
            var review=new MtaShareReview(draft.View.Revision,draft.View.BluetoothAddress,draft.View.Port,draft.View.Files,draft.View.Bytes,
                BluetoothAddress:draft.View.BluetoothAddress,BluetoothFingerprint:draft.View.BluetoothFingerprint);
            var send=new MtaSendDraft(link,null,draft.Profile,draft.View.Name,review,draft.Sources,draft.Text,
                draft.View.BluetoothType,draft.View.AllowLegacyBluetooth);
            IPAddress? expected=draft.View.ExpectedPeer==null?null:link.Peer(draft.View.ExpectedPeer);
            var owned=group;var credentials=group.Credentials;group=null;
            await RunMtaSend(operation,send,credentials,owned,expected).ConfigureAwait(false);
        }
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            if(group!=null)await group.DisposeAsync().ConfigureAwait(false);
            MtaFinish(operation,draft.Profile,"send",draft.View.BluetoothAddress,started,error is OperationCanceledException?"cancelled":"failed",[],
                error is OperationCanceledException?"The WLAN group start was terminated.":TvLibrary.Title(error.Message,220));
        }
    }
}