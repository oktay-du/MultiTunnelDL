using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Security;
using static MultiTunnelDL.Core.HuaweiShareWire;

namespace MultiTunnelDL.Core;

internal static class HuaweiShareReceiver
{
    internal sealed record Offer(string Fingerprint,int Count,long Bytes,bool DesktopSender);

    private static int Port(Socket listener)=>((IPEndPoint)listener.LocalEndPoint!).Port;

    private static async Task<(HuaweiShareSession Session,Offer Offer)> Authenticate(Stream control,HuaweiShareIdentity identity,
        string? expectedKey,CancellationToken token)
    {
        Frame opening=await Read(control,token).ConfigureAwait(false);
        using(var parsed=ParseJson(opening.Body))
        {
            var value=parsed.RootElement;
            if(opening.Module!=8||HuaweiDiscovery.Number(value,"CODE")!=4||
                HuaweiDiscovery.Text(value,"DST_BUS_NAME")!=AuthBus||
                HuaweiDiscovery.Text(value,"PKG_NAME")!=Package)
                throw new IOException(I18n.Diagnostic("Request is not a Huawei share authentication channel.", "d77a011995ae"));
        }
        string id=identity.Id.ToLowerInvariant();
        byte[] accepted=Json(new{CODE=4,DEVICE_ID=id,PEER_NETWORK_ID=id,PKG_NAME=Package,SRC_BUS_NAME=AuthBus,
            DST_BUS_NAME=AuthBus,REQ_ID="0",API_VERSION=2,MTU_SIZE=39968,ROUTE_TYPE=2},true);
        await Write(control,FrameBytes(new(Magic,8,0,1,accepted)),token).ConfigureAwait(false);
        var capabilities=DecodeFields(Unwrap(HuaweiShareSender.AuthBody(await Read(control,token).ConfigureAwait(false),0),2));
        bool desktop=capabilities.TryGetValue(2,out var version)&&Text(version)=="1.0.0"&&
            capabilities.TryGetValue(4,out var architecture)&&Text(architecture) is "AMD64" or "x86_64" or "arm64" or "ARM64";
        await Write(control,HuaweiShareSender.AppFrame(identity,0,0,[],Field(3,Field(1,Array.Empty<byte>()))),token).ConfigureAwait(false);
        byte[] peerDer=Unwrap(Unwrap(HuaweiShareSender.AuthBody(await Read(control,token).ConfigureAwait(false),0),6),1);
        string fingerprint=Convert.ToHexString(SHA256.HashData(peerDer));
        if(expectedKey!=null&&expectedKey!=fingerprint)throw new CryptographicException(I18n.Diagnostic("The Huawei transmitter key has been changed.", "82ca0d5ac3a8"));
        var peerKey=PublicKeyFactory.CreateKey(peerDer);
        await Write(control,HuaweiShareSender.AppFrame(identity,0,0,[],Field(6,Field(2,identity.Public))),token).ConfigureAwait(false);
        byte[] challenge=Unwrap(Unwrap(identity.Decrypt(HuaweiShareSender.AuthBody(await Read(control,token).ConfigureAwait(false),3),false),6),3);
        if(challenge.Length!=48)throw new CryptographicException(I18n.Diagnostic("The Huawei Key Request is invalid.", "a811699815a9"));
        byte[] key=RandomNumberGenerator.GetBytes(32);
        var session=new HuaweiShareSession(key,identity.Hash);
        try
        {
            byte[] temporary=challenge[16..];
            byte[] reply;
            try{reply=RsaTransform(true,peerKey,false,Field(6,Field(4,Crypt(true,temporary,challenge[..16],key))));}
            finally{CryptographicOperations.ZeroMemory(temporary);CryptographicOperations.ZeroMemory(challenge);}
            await Write(control,HuaweiShareSender.AppFrame(identity,3,0,Field(1,RandomNumberGenerator.GetBytes(8)),reply),token).ConfigureAwait(false);
            Frame request=await Read(control,token,45).ConfigureAwait(false);
            if(request.Module!=9)throw new IOException(I18n.Diagnostic("Huawei Share did not send a file offer.", "97baf1e04a3c"));
            var fields=DecodeFields(Unwrap(session.OpenMessage(request.Body),7));
            if(!int.TryParse(Text(Required(fields,3)),out int count)||count is <1 or >32||
                !long.TryParse(Text(Required(fields,4)),out long total)||total<0)
                throw new IOException(I18n.Diagnostic("The Huawei file offer is invalid.", "fdc59b9819e9"));
            return (session,new(fingerprint,count,total,desktop));
        }
        catch{session.Dispose();throw;}
    }

    private static byte[] Key(JsonElement message)
    {
        byte[] key=Convert.FromBase64String(HuaweiDiscovery.Text(message,"SESSION_KEY"));
        if(key.Length!=32)throw new CryptographicException(I18n.Diagnostic("Huawei channel key is invalid.", "96bf60af31e8"));
        return key;
    }

    private static async Task Preview(Socket listener,LocalLink link,IPAddress peer,HuaweiShareSession session,
        HuaweiShareIdentity identity,Offer offer,TaskCompletionSource<string[]> accepted,Action<string[]> namesReady,CancellationToken token)
    {
        byte[]? key=null;
        try
        {
            using var stream=await link.AcceptTcp(listener,peer,token).ConfigureAwait(false);
            Frame request=await Read(stream,token).ConfigureAwait(false);
            using(var opened=ParseJson(session.OpenChannel(request.Body)))
            {
                var value=opened.RootElement;
                if(request.Module!=6||request.Flags is not (0x90 or 0x94)||HuaweiDiscovery.Number(value,"CODE")!=1||
                    HuaweiDiscovery.Text(value,"BUS_NAME")!="IShareReceiverBytesSession"||
                    HuaweiDiscovery.Text(value,"PKG_NAME")!=Package)
                    throw new IOException(I18n.Diagnostic("The Huawei counterpart does not open a preview channel.", "8927ca75c95b"));
                key=Key(value);
            }
            byte[] response=Json(new{CODE=1,API_VERSION=2,MTU_SIZE=4194304,DEVICE_ID=identity.NodeId,PKG_NAME=Package,
                TRANS_CAPABILITY=0,AUTH_STATE=""},true);
            await Write(stream,session.Inner(request with{Flags=request.Flags|1},response),token).ConfigureAwait(false);
            var message=await HuaweiShareSender.ReadByteMessage(stream,key,token).ConfigureAwait(false);
            var fields=DecodeFields(Unwrap(session.OpenMessage(message),8));
            string[] names=Text(Required(fields,11)).Split('|');
            if(names.Length!=offer.Count||names.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=names.Length)
                throw new IOException(I18n.Diagnostic("The Huawei file preview contradicts the confirmed offer.", "5d45801421dc"));
            foreach(string name in names)_=LocalSendProtocol.FileName(name);
            namesReady(names);
            await Write(stream,HuaweiShareSender.ByteMessage(key,session.Message(Command(8,"previewOK"))),token).ConfigureAwait(false);
            accepted.TrySetResult(names);
            try{await Task.Delay(Timeout.InfiniteTimeSpan,token).ConfigureAwait(false);}
            catch(OperationCanceledException)when(token.IsCancellationRequested){}
        }
        catch(Exception error){accepted.TrySetException(error);throw;}
        finally
        {
            listener.Dispose();
            if(key!=null)CryptographicOperations.ZeroMemory(key);
        }
    }

    internal static async Task Receive(Stream control,LocalLink link,IPAddress peer,HuaweiShareIdentity identity,
        string name,string directory,string? fingerprint,long maximum,Func<Offer,CancellationToken,Task<bool>> approve,
        Action<string[]> namesReady,Func<string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish,
        Action<long> progress,Action<LocalSendFileResult> published,CancellationToken owner)
    {
        var authenticated=await Authenticate(control,identity,fingerprint,owner).ConfigureAwait(false);
        using var session=authenticated.Session;
        Offer offer=authenticated.Offer;
        var volume=new DriveInfo(Path.GetPathRoot(directory)!);
        if(offer.Bytes>maximum||volume.AvailableFreeSpace<offer.Bytes+16*1024*1024||
            !await approve(offer,owner).ConfigureAwait(false))
        {
            await Write(control,session.App(Command(1,"user_reject"),0),owner).ConfigureAwait(false);
            throw new IOException(I18n.Diagnostic("Huawei file offer has been rejected or storage space is not enough.", "4a39bb796cdd"));
        }
        await Write(control,session.App(Command(1,"user_confirm"),0),owner).ConfigureAwait(false);
        using var transfer=CancellationTokenSource.CreateLinkedTokenSource(owner);
        var token=transfer.Token;
        Socket? byteListener=null,fileListener=null;
        Task? bytesTask=null,fileTask=null;
        var names=new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool metaSent=false,lanReady=false;
        byte[] local=Encoding.ASCII.GetBytes(link.Address.ToString());
        byte[] meta=Json(new{DEVICE_NAME=name,DEVICE_TYPE_ID=12,META_NODE_ID=identity.NodeId,FLAG=100},true);
        async Task SendMeta()
        {
            if(metaSent)return;
            metaSent=true;
            await Write(control,session.Channel(new(Meta,5,0,0,[]),meta,0),token).ConfigureAwait(false);
        }
        try
        {
            for(int step=0;step<64;step++)
            {
                token.ThrowIfCancellationRequested();
                link.RequireAvailable();
                var read=Read(control,token,fileTask==null?60:14400);
                if(fileTask!=null)
                {
                    Task finished=await Task.WhenAny(read,fileTask).ConfigureAwait(false);
                    if(finished==fileTask)
                    {
                        await transfer.CancelAsync().ConfigureAwait(false);
                        await ((Task)read).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                        await fileTask.ConfigureAwait(false);
                        return;
                    }
                }
                Frame frame;
                try{frame=await read.ConfigureAwait(false);}
                catch(IOException error)when(fileTask!=null&&(error is EndOfStreamException||error.InnerException is SocketException))
                {
                    await fileTask.ConfigureAwait(false);
                    return;
                }
                if(frame.Module==9)
                {
                    byte[] body=session.OpenMessage(frame.Body);
                    if(Refused(body))throw new IOException(I18n.Diagnostic("The Huawei subsection has broken off.", "c720d063d6a0"));
                    var commands=DecodeFields(body);
                    if(commands.TryGetValue(4,out var request))
                    {
                        var parameters=DecodeFields(request);
                        if(parameters.TryGetValue(4,out var sender)&&sender.Length>0&&Text(sender)!=peer.ToString())
                            throw new IOException(I18n.Diagnostic("Huawei Share demands another transmitter.", "b4ce4eb1429c"));
                        byte[] answer=Field(5,Fields((1,[]),(2,[]),(3,"true"u8.ToArray()),(4,local)));
                        await Write(control,session.App(answer,0),token).ConfigureAwait(false);
                    }
                    if(commands.TryGetValue(10,out var peerAddress))
                    {
                        if(Text(Unwrap(peerAddress,1))!=peer.ToString())throw new IOException(I18n.Diagnostic("Huawei Share reports another channel.", "9888e0660b20"));
                        lanReady=true;
                        await Write(control,session.App(Field(10,Field(1,local)),0),token).ConfigureAwait(false);
                        if(offer.DesktopSender)await SendMeta().ConfigureAwait(false);
                    }
                    continue;
                }
                if(frame.Module!=21||!lanReady)throw new IOException(I18n.Diagnostic("Huawei channel opens before the confirmed counter address.", "b62d276ccfd2"));
                Frame inner=session.OpenInner(frame.Body);
                if(inner.Magic==Meta)
                {
                    using var info=ParseJson(inner.Body);
                    await SendMeta().ConfigureAwait(false);
                    await Write(control,session.Channel(new(MetaAck,5,inner.Sequence,0,[]),"META_DEVICE_INFO_ACK\0"u8.ToArray(),0),token).ConfigureAwait(false);
                    continue;
                }
                if(inner.Magic==MetaAck&&inner.Body.AsSpan().SequenceEqual("META_DEVICE_INFO_ACK\0"u8))continue;
                if(inner.Magic!=Channel||inner.Flags!=0)throw new IOException(I18n.Diagnostic("Unknown Huawei channel opening.", "d85a190965ea"));
                using var doc=ParseJson(inner.Body);
                var value=doc.RootElement;
                if(inner.Module==16&&byteListener==null&&HuaweiDiscovery.Number(value,"CODE")==3&&
                    HuaweiDiscovery.Text(value,"P2P_IP")==peer.ToString())
                {
                    byteListener=link.ListenTcp(0);
                    byte[] answer=Json(new{CODE=3,P2P_IP=link.Address.ToString(),P2P_PORT=Port(byteListener),PROTOCOL_TYPE=4},true);
                    bytesTask=Preview(byteListener,link,peer,session,identity,offer,names,namesReady,token);
                    await Write(control,session.Channel(inner with{Flags=1},answer,0),token).ConfigureAwait(false);
                    continue;
                }
                if(inner.Module==17&&fileListener==null&&byteListener!=null&&HuaweiDiscovery.Number(value,"CODE")==1538&&
                    HuaweiDiscovery.Text(value,"MY_IP")==peer.ToString()&&HuaweiDiscovery.Text(value,"BUS_NAME")=="IShareReceiverFileSession"&&
                    HuaweiDiscovery.Number(value,"BUSINESS_TYPE")==3)
                {
                    byte[] key=Key(value);
                    fileListener=link.ListenTcp(0);
                    byte[] answer=Json(new{MY_CHANNEL_ID=1,P2P_PORT=Port(fileListener),MY_IP=link.Address.ToString(),CODE=1538,
                        STREAM_TYPE=255,PKG_NAME=Package,BUSINESS_TYPE=3,API_VERSION=0,TRANS_CAPABILITY=0,UDP_CHANNEL_CAPABILITY=0},true);
                    async Task ReceiveFiles()
                    {
                        try
                        {
                            using var stream=await link.AcceptTcp(fileListener,peer,token).ConfigureAwait(false);
                            fileListener.Dispose();
                            await HuaweiDFile.Receive(stream,key,offer.Count,offer.Bytes,directory,names.Task,publish,progress,published,token).ConfigureAwait(false);
                        }
                        finally{CryptographicOperations.ZeroMemory(key);}
                    }
                    fileTask=ReceiveFiles();
                    await Write(control,session.Channel(inner with{Flags=1},answer,0),token).ConfigureAwait(false);
                    continue;
                }
                throw new IOException(I18n.Diagnostic("Huawei channel opens outside of the confirmed order.", "412a7f29eac4"));
            }
            throw new IOException(I18n.Diagnostic("Huawei channel negotiation has not been completed.", "7ba509547a59"));
        }
        finally
        {
            await transfer.CancelAsync().ConfigureAwait(false);
            byteListener?.Dispose();fileListener?.Dispose();
            if(bytesTask!=null)await bytesTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(fileTask!=null)await fileTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(names.Task.IsFaulted)_=names.Task.Exception;
        }
    }
}
