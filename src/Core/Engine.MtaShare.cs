using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record MtaSendRequest(string Adapter,string Receiver,int Port=0,string[]? Items=null,string[]? Paths=null,string? Text=null,
    string Name="MultiTunnelDL",string? BluetoothAddress=null,string? BluetoothType=null,string? BluetoothFingerprint=null,bool AllowLegacyBluetooth=false,
    string? AdapterId=null,string? Revision=null,bool Confirm=false);
public sealed record MtaReceiveRequest(string Adapter,string Sender,int Port,string Directory,int Minutes=10,long MaximumBytes=1073741824,
    string? Fingerprint=null,string? PairingId=null,string? AdapterId=null,string? Revision=null,bool Confirm=false);
public sealed record MtaShareReview(string Revision,string Peer,int Port,LocalSendFile[]? Files,long Bytes,string? Fingerprint=null,
    string? BluetoothAddress=null,string? BluetoothFingerprint=null,string? PairingId=null);
public sealed record MtaIncomingOffer(string Revision,string Sender,string Name,int FileCount,long Bytes,bool Text);
public sealed record MtaShareStatus(string? Id=null,string State="idle",string? Direction=null,string? Peer=null,int Port=0,
    string? Fingerprint=null,MtaIncomingOffer? Offer=null,long Bytes=0,long TotalBytes=0,int Completed=0,int Total=0,string? Issue=null,string? Transport=null,string? Adapter=null,string? LocalAddress=null);
public sealed record MtaShareApproval(string Id,string Revision,bool Accept,bool Confirm);
public sealed record MtaShareKeyApproval(string Id,string Fingerprint,bool Confirm);
public sealed record MtaShareReceipt(string Id,string Direction,string Peer,DateTimeOffset Started,DateTimeOffset Finished,string State,
    LocalSendFileResult[] Files,string? Issue=null);

public sealed partial class Engine
{
    private sealed record MtaSendDraft(LocalLink Link,IPAddress? Peer,string Profile,string Name,MtaShareReview View,
        WindowsShareSelection[] Sources,string? Text,string? BluetoothType,bool Legacy);
    private sealed record MtaReceiveDraft(LocalLink Link,IPAddress Peer,string Profile,string Directory,int Minutes,MtaShareReview View);
    private sealed class MtaOperation(string id,CancellationTokenSource stop)
    {
        internal readonly string Id=id;
        internal readonly CancellationTokenSource Stop=stop;
        internal readonly TaskCompletionSource<bool> KeyDecision=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<bool> FileDecision=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task? Work;
    }
    private MtaOperation? mtaShare;
    private MtaShareStatus mtaStatus=new();

    private static string? MtaPin(string? value)=>string.IsNullOrWhiteSpace(value)?null:LocalSendProtocol.Pin(value).ToUpperInvariant();
    private static MtaSendDraft ReviewMtaSend(State state,MtaSendRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","offer"))throw new IOException(I18n.Diagnostic("MTA file sharing is locked.", "7a78230f1140"));
        var link=LocalLink.Select(request.Adapter,request.AdapterId);
        var peer=link.Peer(request.Receiver);
        if(link.IsIpv6||request.Port is <0 or >65535)throw new FormatException(I18n.Diagnostic("Check local MTA-IPv4 adapter and port.", "611b8407a3e1"));
        string name=TvLibrary.Title(request.Name,60);
        if(name.Length==0)throw new FormatException(I18n.Diagnostic("Select an MTA device name.", "c1430e753e33"));
        string? radio=null,fingerprint=MtaPin(request.BluetoothFingerprint);
        if(request.BluetoothAddress!=null)
        {
            _=MtaBluetooth.AddressType(request.BluetoothType??"");
            radio=WindowsRfcomm.Format(WindowsRfcomm.Address(request.BluetoothAddress));
            if(fingerprint==null&&!request.AllowLegacyBluetooth)throw new FormatException(I18n.Diagnostic("Check the MTA Bluetooth device key first.", "dfb3b76f3b20"));
        }
        else if(request.BluetoothType!=null||fingerprint!=null||request.AllowLegacyBluetooth)
            throw new FormatException(I18n.Diagnostic("Select an accurate MTA device for a BLE connection setup.", "72ad385c24c0"));
        var (sources,files,text)=ReviewMtaSendContent(state,request.Items,request.Paths,request.Text);
        string revision=BroadcastRevision(new{Profile=Storage.Root,Link=link.View,Peer=peer.ToString(),request.Port,Name=name,
            Bluetooth=radio,request.BluetoothType,Fingerprint=fingerprint,request.AllowLegacyBluetooth,Files=sources,
            TextHash=text==null?null:Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))});
        return new(link,peer,Storage.Root,name,new(revision,peer.ToString(),request.Port,files,files.Sum(file=>file.Bytes),
            BluetoothAddress:radio,BluetoothFingerprint:fingerprint),sources,text,request.BluetoothType,request.AllowLegacyBluetooth);
    }
    private static (WindowsShareSelection[] Sources,LocalSendFile[] Files,string? Text) ReviewMtaSendContent(State state,string[]? items,string[]? paths,string? text)
    {
        
        WindowsShareSelection[] sources=[];
        LocalSendFile[] files;
        if(text!=null)
        {
            if((items?.Length??0)+(paths?.Length??0)!=0||string.IsNullOrWhiteSpace(text)||
                text.Contains('\0')||Encoding.UTF8.GetByteCount(text)>16384)
                throw new FormatException(I18n.Diagnostic("Specify a single MTA text message with a maximum of 16 KiB.", "0d6237a20246"));
            files=[new("message","Nachricht.txt",Encoding.UTF8.GetByteCount(text))];
        }
        else
        {
            sources=ReviewWindowsShare(state,new(items,paths)).Files;
            files=sources.Select(file=>new LocalSendFile(file.Id,LocalSendProtocol.FileName(Path.GetFileName(file.Path)),file.Bytes)).ToArray();
            if(files.Length is <1 or >32||files.Select(file=>file.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=files.Length)
                throw new FormatException(I18n.Diagnostic("Select unique MTA files.", "dbb065602f39"));
        }
        return (sources,files,text);
    }
    private MtaReceiveDraft ReviewMtaReceive(MtaReceiveRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","fetch"))throw new IOException(I18n.Diagnostic("MTA file reception is blocked.", "cfa42aec06a4"));
        var link=LocalLink.Select(request.Adapter,request.AdapterId);
        var peer=link.Peer(request.Sender);
        if(link.IsIpv6||request.Port is <1 or >65535||request.Minutes is <1 or >120||request.MaximumBytes is <1 or >137438953472L)
            throw new FormatException(I18n.Diagnostic("Check local IPv4 adapter, MTA receiver port, duration and size limit.", "2f1fb330d988"));
        if(request.PairingId!=null)
        {
            var credentials=MtaPairingCredentials(request.PairingId);
            if(credentials.Port!=request.Port)throw new FormatException(I18n.Diagnostic("The MTA device port does not match the Bluetooth offer.", "e61bbdab2b3d"));
        }
        string directory=LocalShareFiles.ValidateLocalOutputDirectory(request.Directory);
        if(!Directory.Exists(directory))throw new FormatException(I18n.Diagnostic("Select an existing local MTA reception folder.", "133b5bae7514"));
        string? pin=MtaPin(request.Fingerprint);
        string revision=BroadcastRevision(new{Profile=Storage.Root,Link=link.View,Peer=peer.ToString(),request.Port,Directory=directory,
            request.Minutes,request.MaximumBytes,Fingerprint=pin,request.PairingId});
        return new(link,peer,Storage.Root,directory,request.Minutes,new(revision,peer.ToString(),request.Port,null,request.MaximumBytes,pin,
            PairingId:request.PairingId));
    }
    public MtaShareReview PreviewMtaSend(MtaSendRequest request){lock(gate)return ReviewMtaSend(state,request).View;}
    public MtaShareReview PreviewMtaReceive(MtaReceiveRequest request){lock(gate)return ReviewMtaReceive(request).View;}
    public MtaShareStatus MtaShareCurrent(){TvLibrary.Require();lock(gate)return mtaStatus;}
    public MtaShareReceipt[] MtaShareHistory(){TvLibrary.Require();lock(gate)return state.MtaShareHistory.OrderByDescending(item=>item.Finished).ToArray();}

    internal static string MtaAdapterMac(string address,string adapterId)
    {
        var link=LocalLink.Select(address,adapterId);
        OfflineTestGuard.RequireLive();
        byte[] mac=NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(item=>item.Id==link.View.Id)?.GetPhysicalAddress().GetAddressBytes()??[];
        if(mac.Length!=6)throw new IOException(I18n.Diagnostic("The MAC address of the selected adapter is not available.", "18de372eff77"));
        return string.Join(":",mac.Select(value=>value.ToString("x2")));
    }
    public MtaShareStatus StartMtaSend(MtaSendRequest request)=>StartMtaSendLocal(request,null,null,null);
    internal MtaShareStatus StartMtaSendLocal(MtaSendRequest request,string? ssid,string? password,string? mac)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("MTA is turned off in offline mode.", "b761e55fbee8"));
        lock(gate)
        {
            var draft=ReviewMtaSend(state,request);
            if(!request.Confirm||request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Re-confirm MTA file sharing.", "9ad2cca00108"));
            if(mtaShare!=null)throw new IOException(I18n.Diagnostic("An MTA transmission is already running.", "41d8e3a4d400"));
            MtaProtocol.Credentials? credentials=null;
            if(draft.View.BluetoothAddress!=null)
            {
                if(string.IsNullOrWhiteSpace(ssid)||string.IsNullOrWhiteSpace(password)||string.IsNullOrWhiteSpace(mac))
                    throw new FormatException(I18n.Diagnostic("Enter the WLAN group data for the BLE transfer locally.", "68963a9fa9e1"));
                credentials=new(ssid,password,mac,1,Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(2)),null);
            }
            var operation=NewMta("send",draft.View.Peer,draft.View.Port,TimeSpan.FromHours(4),(draft.View.Files??throw new InvalidOperationException(I18n.Diagnostic("The MTA file selection is missing.", "911c23f1f4ff"))).Length,draft.View.Bytes);
            operation.Work=Task.Run(()=>RunMtaSend(operation,draft,credentials));
            return mtaStatus;
        }
    }
    public MtaShareStatus StartMtaReceive(MtaReceiveRequest request)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("MTA is turned off in offline mode.", "b761e55fbee8"));
        lock(gate)
        {
            var draft=ReviewMtaReceive(request);
            if(!request.Confirm||request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Re-confirm MTA reception release.", "0a0741004ce3"));
            if(mtaShare!=null)throw new IOException(I18n.Diagnostic("An MTA transmission is already running.", "41d8e3a4d400"));
            if(draft.View.PairingId!=null)
            {
                mtaCredentials=null;mtaPairingProfile=null;mtaPairingStatus=new(draft.View.PairingId,"consumed");
            }
            var operation=NewMta("receive",draft.View.Peer,draft.View.Port,TimeSpan.FromMinutes(draft.Minutes),0,0);
            operation.Work=Task.Run(()=>RunMtaReceive(operation,draft));
            return mtaStatus;
        }
    }
    private MtaOperation NewMta(string direction,string peer,int port,TimeSpan time,int total,long bytes)
    {
        var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        stop.CancelAfter(time);
        var operation=new MtaOperation(Guid.NewGuid().ToString("N"),stop);
        mtaShare=operation;mtaStatus=new(operation.Id,"preparing",direction,peer,port,TotalBytes:bytes,Total:total);
        return operation;
    }
    public bool ConfirmMtaKey(MtaShareKeyApproval request)
    {
        TvLibrary.Require();
        lock(gate)
        {
            if(!request.Confirm||mtaShare==null||mtaShare.Id!=request.Id||mtaStatus.State!="awaiting-key"||
                MtaPin(request.Fingerprint)!=mtaStatus.Fingerprint)throw new FormatException(I18n.Diagnostic("Confirm the exact MTA device fingerprint.", "e6e8a3973e38"));
            return mtaShare.KeyDecision.TrySetResult(true);
        }
    }
    public bool ApproveMtaShare(MtaShareApproval request)
    {
        TvLibrary.Require();
        lock(gate)
        {
            if(!request.Confirm||mtaShare==null||mtaShare.Id!=request.Id||mtaStatus.State!="approval"||
                mtaStatus.Offer?.Revision!=request.Revision)throw new FormatException(I18n.Diagnostic("Confirm the exact MTA file offer.", "a4c2b9e2ff9f"));
            return mtaShare.FileDecision.TrySetResult(request.Accept);
        }
    }
    public bool StopMtaShare(LocalSendStop request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("confirm MTA transmission abort.", "f5150b2168b9"));
        MtaOperation? operation;
        lock(gate)operation=mtaShare?.Id==request.Id?mtaShare:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    private void MtaChange(MtaOperation operation,Func<MtaShareStatus,MtaShareStatus> change)
    {lock(gate)if(mtaShare==operation)mtaStatus=change(mtaStatus);}
    private async Task MtaGuard(MtaOperation operation,string profile,LocalLink link,string action,CancellationToken token,Func<bool>? transportAvailable=null)
    {
        try
        {
            while(!token.IsCancellationRequested&&!LocalUsers.Locked&&Storage.Root==profile&&link.Available()&&(transportAvailable?.Invoke()??true)&&AllowsNetworkAction("https",action))
                await Task.Delay(750,token).ConfigureAwait(false);
            if(!token.IsCancellationRequested)await operation.Stop.CancelAsync().ConfigureAwait(false);
        }
        catch(OperationCanceledException){}
    }
    private void MtaFinish(MtaOperation operation,string profile,string direction,string peer,DateTimeOffset started,string final,
        LocalSendFileResult[] files,string? issue)
    {
        if(final is not ("received" or "acknowledged")&&files.Any(item=>item.SentBytes>0||item.State is "received" or "acknowledged"))final="partial";
        lock(gate)
        {
            if(mtaShare==operation)
            {
                mtaShare=null;mtaStatus=mtaStatus with{State=final,Issue=issue,Offer=null};
                if(!LocalUsers.Locked&&Storage.Root==profile)
                    _=TrySaveBoundedHistory(state.MtaShareHistory,new MtaShareReceipt(operation.Id,direction,peer,started,DateTimeOffset.UtcNow,
                        final,files,issue),128,value=>state.MtaShareHistory=value);
            }
        }
        operation.Stop.Dispose();
    }
    private async Task RunMtaSend(MtaOperation operation,MtaSendDraft draft,MtaProtocol.Credentials? credentials,PrivateWifiGroupOwner? group=null,IPAddress? expectedPeer=null)
    {
        var started=DateTimeOffset.UtcNow;
        var token=operation.Stop.Token;
        var files=new List<MtaSender.Source>();
        LocalSendFileResult[] results=[];
        string final="failed";string? issue=null;
        using var guard=CancellationTokenSource.CreateLinkedTokenSource(token);
        var watcher=MtaGuard(operation,draft.Profile,draft.Link,"offer",guard.Token,group==null?null:()=>group.Available);
        string historyPeer=draft.View.Peer;
        void Change(Func<MtaShareStatus,MtaShareStatus> change)=>MtaChange(operation,change);
        try
        {
            var selected=draft.View.Files;
            if(selected is not {Length:>0} || selected.Length!=(draft.Text==null?draft.Sources.Length:1))
                throw new InvalidOperationException(I18n.Diagnostic("The MTA file selection is incomplete.", "ec1f0c338255"));
            results=selected.Select(item=>new LocalSendFileResult(item.Id,item.Name,item.Bytes,0,"pending")).ToArray();
            if(draft.Text!=null)
            {
                byte[] data=Encoding.UTF8.GetBytes(draft.Text);
                string hash=Convert.ToHexStringLower(SHA256.HashData(data));
                files.Add(new("message",selected[0].Name,data.Length,hash,new MemoryStream(data,false)));
                results[0]=results[0] with{Sha256=hash};
            }
            else
            {
                for(int index=0;index<draft.Sources.Length;index++)
                {
                    var item=draft.Sources[index];
                    var stream=LocalShareFiles.Open(item.Path,true);
                    try
                    {
                        if(stream.Length!=item.Bytes||File.GetLastWriteTimeUtc(stream.Name).Ticks!=item.Modified||
                            LocalShareFiles.SampleSha256(stream)!=item.Sample)throw new IOException(I18n.Diagnostic("An MTA selection file has been modified.", "dc3fd0f7ba8e"));
                        string hash=Convert.ToHexStringLower(await SHA256.HashDataAsync(stream,token).ConfigureAwait(false));
                        stream.Position=0;files.Add(new(item.Id,selected[index].Name,item.Bytes,hash,stream));
                        results[index]=results[index] with{Sha256=hash};
                    }
                    catch{stream.Dispose();throw;}
                }
            }
            token.ThrowIfCancellationRequested();
            using var listener=draft.Link.ListenTcp(draft.View.Port);
            async Task Ready(int port,string fingerprint,CancellationToken ct)
            {
                Change(current=>current with{State="negotiating",Port=port,Fingerprint=fingerprint});
                if(group!=null)await group.Arm(ct).ConfigureAwait(false);
                if(credentials!=null&&draft.View.BluetoothAddress!=null)
                {
                    await BluetoothAction(cancellation=>
                    {
                        MtaBluetooth.Offer(draft.View.BluetoothAddress,draft.BluetoothType!,draft.View.BluetoothFingerprint,draft.Legacy,
                            credentials with{Port=port},cancellation);return true;
                    },ct).ConfigureAwait(false);
                }
            }
            async Task<IPAddress> SelectPeer(CancellationToken ct)
            {
                if(group==null)throw new IOException(I18n.Diagnostic("The MTA-WLAN group is missing.", "9edfc77caee0"));
                Change(current=>current with{State="waiting-peer"});
                var selected=await group.Peer(ct).ConfigureAwait(false);
                if(expectedPeer!=null&&!expectedPeer.Equals(selected))
                    throw new IOException(I18n.Diagnostic("The joining Wi-Fi device is not the confirmed MTA receiver.", "2a6f1162d2b6"));
                historyPeer=selected.ToString();Change(current=>current with{Peer=historyPeer});
                return selected;
            }
            await MtaSender.Send(draft.Link,draft.Peer,listener,draft.Name,files,draft.Text,Ready,
                state=>Change(current=>current with{State=state}),(index,bytes,acknowledged)=>
                {
                    results[index]=results[index] with{SentBytes=bytes,State=acknowledged?"acknowledged":"sending"};
                    Change(current=>current with{Bytes=results.Sum(item=>item.SentBytes),Completed=results.Count(item=>item.State=="acknowledged")});
                },token,group==null?null:SelectPeer).ConfigureAwait(false);
            final="acknowledged";
        }
        catch(OperationCanceledException){final=token.IsCancellationRequested?"cancelled":"failed";issue="MTA transmission terminated or time limit reached.";}
        catch(Exception error)when(error is not OutOfMemoryException){issue=TvLibrary.Title(error.Message,240);}
        finally
        {
            await guard.CancelAsync().ConfigureAwait(false);await watcher.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            foreach(var file in files)file.Input.Dispose();
            for(int index=0;index<results.Length;index++)if(results[index].State!="acknowledged")results[index]=results[index] with{State="not-confirmed"};
            if(group!=null)await group.DisposeAsync().ConfigureAwait(false);
            MtaFinish(operation,draft.Profile,"send",historyPeer,started,final,results,issue);
        }
    }
    private async Task RunMtaReceive(MtaOperation operation,MtaReceiveDraft draft,PrivateWifiGroup? group=null)
    {
        var started=DateTimeOffset.UtcNow;
        var token=operation.Stop.Token;
        var files=new List<LocalSendFileResult>();
        string final="failed";string? issue=null;
        using var guard=CancellationTokenSource.CreateLinkedTokenSource(token);
        var watcher=MtaGuard(operation,draft.Profile,draft.Link,"fetch",guard.Token,group==null?null:()=>group.Available(draft.Link.View.Address));
        void Change(Func<MtaShareStatus,MtaShareStatus> change)=>MtaChange(operation,change);
        try
        {
            Change(current=>current with{State="connecting"});
            string pin=draft.View.Fingerprint??await MtaReceiver.CertificateFingerprint(draft.Link,draft.Peer,draft.View.Port,token).ConfigureAwait(false);
            Change(current=>current with{Fingerprint=pin});
            if(draft.View.Fingerprint==null)
            {
                Change(current=>current with{State="awaiting-key"});
                await operation.KeyDecision.Task.WaitAsync(TimeSpan.FromSeconds(45),token).ConfigureAwait(false);
            }
            Change(current=>current with{State="listening"});
            async Task<bool> Approve(MtaProtocol.Offer incoming,CancellationToken ct)
            {
                var offer=new MtaIncomingOffer(BroadcastRevision(new{draft.View.Revision,operation.Id,Pin=pin,Incoming=incoming.Task,
                    incoming.Sender,incoming.Name,incoming.Count,incoming.Bytes,TextHash=incoming.Text==null?null:Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(incoming.Text)))}),
                    incoming.Sender,incoming.Name,incoming.Count,incoming.Bytes,incoming.Text!=null);
                Change(current=>current with{State="approval",Offer=offer,TotalBytes=offer.Bytes,Total=offer.FileCount});
                bool accepted=await operation.FileDecision.Task.WaitAsync(TimeSpan.FromMinutes(2),ct).ConfigureAwait(false);
                if(accepted)Change(current=>current with{State="receiving"});
                return accepted;
            }
            await MtaReceiver.Receive(draft.Link,draft.Peer,draft.View.Port,pin,draft.Directory,draft.View.Bytes,Approve,
                (path,file,hash,ct)=>PublishPrivateReceivedFile(draft.Profile,draft.Directory,path,file,hash,null,"mta","Mutual Transmission Alliance",ct),
                bytes=>Change(current=>current with{Bytes=bytes}),file=>
                {
                    files.Add(file);Change(current=>current with{Completed=files.Count});
                },token).ConfigureAwait(false);
            final="received";
        }
        catch(OperationCanceledException){final=token.IsCancellationRequested?"cancelled":"failed";issue="MTA reception is terminated or time limit reached.";}
        catch(Exception error)when(error is not OutOfMemoryException){issue=TvLibrary.Title(error.Message,240);}
        finally
        {
            await guard.CancelAsync().ConfigureAwait(false);await watcher.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(group!=null)await group.DisposeAsync().ConfigureAwait(false);
            MtaFinish(operation,draft.Profile,"receive",draft.View.Peer,started,final,files.ToArray(),issue);
        }
    }
    private async Task FinishMtaShare()
    {
        Task? pending;lock(gate)pending=mtaShare?.Work;
        if(pending!=null)await pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
