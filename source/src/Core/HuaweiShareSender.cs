using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Security;
using static MultiTunnelDL.Core.HuaweiShareWire;

namespace MultiTunnelDL.Core;

internal static class HuaweiShareSender
{
    internal static async Task<HuaweiShareSession> Authenticate(Stream control,HuaweiShareIdentity identity,
        Func<string,CancellationToken,Task> approve,CancellationToken token)
    {
        byte[] open=Json(new{CODE=4,DEVICE_ID=identity.SenderId,PEER_NETWORK_ID=identity.SenderId,
            PKG_NAME=Package,SRC_BUS_NAME=AuthBus,DST_BUS_NAME=AuthBus,REQ_ID="0",API_VERSION=2,MTU_SIZE=39968,ROUTE_TYPE=2},true);
        await Write(control,FrameBytes(new(Magic,8,1,0,open)),token).ConfigureAwait(false);
        Frame response=await Read(control,token).ConfigureAwait(false);
        using(var answer=ParseJson(response.Body))
            if(response.Module!=8||response.Flags!=1||HuaweiDiscovery.Number(answer.RootElement,"CODE")!=4)
                throw new IOException(I18n.Diagnostic("The Huawei counterpart does not open an authentication channel.", "eca5d5aa7590"));
        byte[] caps=Fields((1,"1"u8.ToArray()),(2,"1.0.0"u8.ToArray()),(3,"15.0"u8.ToArray()),(4,"AMD64"u8.ToArray()));
        await Write(control,AppFrame(identity,0,2,[],Field(2,caps)),token).ConfigureAwait(false);
        var capability=DecodeFields(Unwrap(AuthBody(await Read(control,token).ConfigureAwait(false),0),3));
        string version=Text(Required(capability,1));
        bool oldMask=false;
        if(version.Length>0)
        {
            if(!uint.TryParse(version,out uint protocol))throw new IOException(I18n.Diagnostic("The Huawei counterpart reports an unknown version.", "950dfc754fa0"));
            oldMask=(protocol&1)!=0;
        }
        await Write(control,AppFrame(identity,0,3,[],Field(6,Field(1,identity.Public))),token).ConfigureAwait(false);
        byte[] remoteDer=Unwrap(Unwrap(AuthBody(await Read(control,token,30).ConfigureAwait(false),0),6),2);
        var publicKey=PublicKeyFactory.CreateKey(remoteDer);
        string fingerprint=Convert.ToHexString(SHA256.HashData(remoteDer));
        await approve(fingerprint,token).ConfigureAwait(false);
        byte[] nonce=RandomNumberGenerator.GetBytes(16),temporary=RandomNumberGenerator.GetBytes(32);
        try
        {
            byte[] challenge=Field(6,Field(3,[..nonce,..temporary]));
            byte[] cipher=RsaTransform(true,publicKey,oldMask,challenge);
            CryptographicOperations.ZeroMemory(challenge);
            await Write(control,AppFrame(identity,3,4,Field(1,RandomNumberGenerator.GetBytes(8)),cipher),token).ConfigureAwait(false);
            byte[] reply=identity.Decrypt(AuthBody(await Read(control,token).ConfigureAwait(false),3),oldMask);
            byte[] key=Crypt(false,temporary,nonce,Unwrap(Unwrap(reply,6),4));
            CryptographicOperations.ZeroMemory(reply);
            return new HuaweiShareSession(key,identity.Hash);
        }
        finally{CryptographicOperations.ZeroMemory(temporary);}
    }

    internal static byte[] AppFrame(HuaweiShareIdentity identity,int mode,ulong sequence,byte[] metadata,byte[] body)=>
        FrameBytes(new(Magic,9,sequence,0,Wrap(identity.Hash,mode,metadata,body)));
    internal static byte[] AuthBody(Frame frame,int mode)
    {
        if(frame.Module!=9)throw new IOException(I18n.Diagnostic("Unexpected Huawei authentication framework.", "5db5cc363387"));
        var envelope=Open(frame.Body);
        if(envelope.Mode!=mode)throw new CryptographicException(I18n.Diagnostic("Huawei authentication uses unexpected encryption.", "4cd85683ebd8"));
        return envelope.Body;
    }

    private static byte[] Offer(string name,IReadOnlyList<HuaweiDFile.Source> files)
    {
        var extensions=new SortedDictionary<string,int>(StringComparer.Ordinal);
        foreach(var file in files)
        {
            string extension=Path.GetExtension(file.Name).ToLowerInvariant();
            extensions[extension]=extensions.GetValueOrDefault(extension)+1;
        }
        // The generic file offer avoids invoking photo-specific preview modes.
        string count=files.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string bytes=files.Sum(file=>file.Length).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Field(7,Fields((1,"3"u8.ToArray()),(2,Encoding.UTF8.GetBytes(name)),(3,Encoding.ASCII.GetBytes(count)),
            (4,Encoding.ASCII.GetBytes(bytes)),(5,"0"u8.ToArray()),(6,Encoding.ASCII.GetBytes(count)),
            (7,Json(extensions)),(16,"0"u8.ToArray())));
    }

    internal static byte[] ByteMessage(byte[] key,byte[] body)
    {
        byte[] nonce=RandomNumberGenerator.GetBytes(12);
        Array.Clear(nonce,0,4);
        byte[] encrypted=[..nonce,..Crypt(true,key,nonce,body)];
        byte[] packet=new byte[16+encrypted.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(packet,Magic);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(12),encrypted.Length);
        encrypted.CopyTo(packet,16);
        return packet;
    }
    internal static async Task<byte[]> ReadByteMessage(Stream stream,byte[] key,CancellationToken owner)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(owner);
        stop.CancelAfter(TimeSpan.FromSeconds(20));
        byte[] header=new byte[16];
        await stream.ReadExactlyAsync(header,stop.Token).ConfigureAwait(false);
        int length=BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(12));
        if(BinaryPrimitives.ReadUInt32LittleEndian(header)!=Magic||BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8))!=0||
            length is <28 or >4194332)throw new IOException(I18n.Diagnostic("Invalid Huawei preview message.", "8a05eaecd411"));
        byte[] encrypted=new byte[length];
        await stream.ReadExactlyAsync(encrypted,stop.Token).ConfigureAwait(false);
        return Crypt(false,key,encrypted[..12],encrypted[12..]);
    }

    private static int PeerPort(System.Text.Json.JsonElement message,IPAddress peer,string address,int code)
    {
        int port=HuaweiDiscovery.Number(message,"P2P_PORT");
        if(HuaweiDiscovery.Number(message,"CODE")!=code||HuaweiDiscovery.Text(message,address)!=peer.ToString()||port is <1 or >65535)
            throw new IOException(I18n.Diagnostic("The Huawei counterpart has offered an invalid channel endpoint.", "f6d98f2815ca"));
        return port;
    }

    private static async Task<NetworkStream> OpenBytes(LocalLink link,IPAddress peer,int port,HuaweiShareIdentity identity,
        HuaweiShareSession session,byte[] key,CancellationToken token)
    {
        var connection=await link.Connect(peer,port,token).ConfigureAwait(false);
        try
        {
            byte[] opening=Json(new{CODE=1,API_VERSION=2,BUS_NAME="IShareReceiverBytesSession",
                CLIENT_BUS_NAME="IShareSenderBytesSession",PKG_NAME=Package,MTU_SIZE=4194304,TRANS_CAPABILITY=0,
                ROUTE_TYPE=2,DEVICE_ID=identity.SenderId,BUSINESS_TYPE=1,TRANS_FLAGS=2,SESSION_KEY=Convert.ToBase64String(key)},true);
            await Write(connection,session.Inner(new(Magic,6,RandomSequence(),0x94,[]),opening),token).ConfigureAwait(false);
            Frame reply=await Read(connection,token).ConfigureAwait(false);
            using var message=ParseJson(session.OpenChannel(reply.Body));
            if(reply.Module!=6||reply.Flags!=0x95||HuaweiDiscovery.Number(message.RootElement,"CODE")!=1||
                message.RootElement.TryGetProperty("ERR_CODE",out var error)&&error.ValueKind!=System.Text.Json.JsonValueKind.Null)
                throw new IOException(I18n.Diagnostic("The Huawei counterpart refuses the preview channel.", "131be098e252"));
            return connection;
        }
        catch{connection.Dispose();throw;}
    }

    internal static async Task Send(LocalLink link,IPAddress peer,int port,string name,HuaweiShareIdentity identity,
        IReadOnlyList<HuaweiDFile.Source> files,Func<string,CancellationToken,Task> approve,
        Action<string> status,Action<int,long,bool> progress,CancellationToken owner)
    {
        using var control=await link.Connect(peer,port,owner).ConfigureAwait(false);
        using var session=await Authenticate(control,identity,approve,owner).ConfigureAwait(false);
        ulong sequence=5;
        await Write(control,session.App(Offer(name,files),sequence),owner).ConfigureAwait(false);
        status("awaiting-recipient");
        using var negotiate=CancellationTokenSource.CreateLinkedTokenSource(owner);
        negotiate.CancelAfter(TimeSpan.FromMinutes(2));
        var token=negotiate.Token;
        byte[] byteKey=RandomNumberGenerator.GetBytes(32),fileKey=RandomNumberGenerator.GetBytes(32);
        NetworkStream? bytes=null;
        bool accepted=false,logical=false,metadata=false,asked=false,fileAsked=false;
        byte[] local=Encoding.ASCII.GetBytes(link.Address.ToString());
        byte[] meta=Json(new{DEVICE_NAME=name,DEVICE_TYPE_ID=12,META_NODE_ID=identity.NodeId,FLAG=100});
        try
        {
            for(int step=0;step<64;step++)
            {
                token.ThrowIfCancellationRequested();
                link.RequireAvailable();
                if(logical&&!metadata)
                {
                    var when=DateTimeOffset.UtcNow.AddSeconds(3);
                    while(!control.DataAvailable&&DateTimeOffset.UtcNow<when)
                        await Task.Delay(50,token).ConfigureAwait(false);
                    if(!control.DataAvailable)
                    {
                        await Write(control,session.Channel(new(Meta,5,0,0,[]),meta,++sequence),token).ConfigureAwait(false);
                        metadata=true;
                    }
                }
                Frame frame=await Read(control,token,60).ConfigureAwait(false);
                if(frame.Module==9)
                {
                    byte[] body=session.OpenMessage(frame.Body);
                    if(Refused(body))throw new IOException(I18n.Diagnostic("The Huawei counterpart has refused or terminated the transfer.", "4b36ffe55e83"));
                    if(body.AsSpan().SequenceEqual(Command(1,"user_confirm"))&&!accepted)
                    {
                        accepted=true;
                        status("negotiating");
                        await Write(control,session.App(Field(4,Fields((1,[]),(2,[]),(3,[]),(4,local))),++sequence),token).ConfigureAwait(false);
                    }
                    var fields=DecodeFields(body);
                    if(fields.TryGetValue(5,out var answer)&&accepted&&!logical)
                    {
                        var network=DecodeFields(answer);
                        if(network.TryGetValue(4,out var address)&&address.Length>0&&Text(address)!=peer.ToString())
                            throw new IOException(I18n.Diagnostic("The Huawei counterpart has changed the local network.", "fb8a5fd7072d"));
                        await Write(control,session.App(Field(10,Field(1,local)),++sequence),token).ConfigureAwait(false);
                        logical=true;
                    }
                    if(fields.TryGetValue(10,out var peerLink)&&Text(Unwrap(peerLink,1))!=peer.ToString())
                        throw new IOException(I18n.Diagnostic("Huawei Share reports another local recipient.", "feb24b4b5814"));
                    continue;
                }
                if(frame.Module!=21||!logical)throw new IOException(I18n.Diagnostic("Huawei channel negotiation has an unexpected order.", "3eba977557e5"));
                Frame inner=session.OpenInner(frame.Body);
                if(inner.Magic==Meta)
                {
                    using var info=ParseJson(inner.Body);
                    if(!metadata)
                    {
                        await Write(control,session.Channel(inner,meta,++sequence),token).ConfigureAwait(false);
                        metadata=true;
                    }
                    continue;
                }
                if(inner.Magic==MetaAck&&inner.Body.AsSpan().SequenceEqual("META_DEVICE_INFO_ACK\0"u8))
                {
                    await Write(control,session.Channel(inner,inner.Body,++sequence),token).ConfigureAwait(false);
                    if(!asked)
                    {
                        asked=true;
                        using var reserved=link.NewSocket(SocketType.Stream,ProtocolType.Tcp);
                        reserved.Bind(new IPEndPoint(link.Address,0));
                        int askPort=((IPEndPoint)reserved.LocalEndPoint!).Port;
                        byte[] ask=Json(new{CODE=3,P2P_IP=link.Address.ToString(),P2P_PORT=askPort,PROTOCOL_TYPE=4},true);
                        await Write(control,session.Channel(new(Channel,16,RandomSequence(),0,[]),ask,++sequence),token).ConfigureAwait(false);
                    }
                    continue;
                }
                if(inner.Magic!=Channel||inner.Flags!=1)throw new IOException(I18n.Diagnostic("Unknown Huawei channel.", "51c51dd6fe9d"));
                using var channel=ParseJson(inner.Body);
                if(inner.Module==16&&asked&&!fileAsked&&bytes==null)
                {
                    int previewPort=PeerPort(channel.RootElement,peer,"P2P_IP",3);
                    bytes=await OpenBytes(link,peer,previewPort,identity,session,byteKey,token).ConfigureAwait(false);
                    fileAsked=true;
                    byte[] request=Json(new{MY_CHANNEL_ID=1,MY_IP=link.Address.ToString(),DEVICE_ID=identity.SenderId,
                        CODE=1538,API_VERSION=2,BUSINESS_TYPE=3,STREAM_TYPE=255,CHANNEL_TYPE=1,UDP_CONN_TYPE=1,
                        BUS_NAME="IShareReceiverFileSession",CLIENT_BUS_NAME="IShareSenderFileSession",PKG_NAME=Package,
                        TRANS_CAPABILITY=0,SESSION_KEY=Convert.ToBase64String(fileKey)},true);
                    await Write(control,session.Channel(new(Channel,17,RandomSequence(),0,[]),request,++sequence),token).ConfigureAwait(false);
                    continue;
                }
                if(inner.Module==17&&fileAsked&&bytes!=null)
                {
                    int filePort=PeerPort(channel.RootElement,peer,"MY_IP",1538);
                    using var data=await link.Connect(peer,filePort,token).ConfigureAwait(false);
                    negotiate.CancelAfter(Timeout.InfiniteTimeSpan);
                    status("sending");
                    async Task ShowNames(CancellationToken cancellation)
                    {
                        byte[] dates=Json(new{date_added=files.Select(_=>-1).ToArray(),date_taken=files.Select(_=>-1).ToArray(),
                            detail_time=files.Select(_=>"").ToArray()});
                        byte[] preview=Field(8,Fields((11,Encoding.UTF8.GetBytes(string.Join("|",files.Select(item=>item.Name)))),(13,dates)));
                        await Write(bytes,ByteMessage(byteKey,session.Message(preview)),cancellation).ConfigureAwait(false);
                        for(int count=0;count<4;count++)
                        {
                            byte[] confirmation=session.OpenMessage(await ReadByteMessage(bytes,byteKey,cancellation).ConfigureAwait(false));
                            if(confirmation.AsSpan().SequenceEqual(Command(8,"previewOK")))return;
                            if(Refused(confirmation))throw new IOException(I18n.Diagnostic("The Huawei counterpart has rejected the file preview.", "42badf8f1efa"));
                        }
                        throw new IOException(I18n.Diagnostic("The Huawei counterpart did not confirm the file names.", "9e0a04b1363d"));
                    }
                    using var transfer=CancellationTokenSource.CreateLinkedTokenSource(owner);
                    // The control connection may end before the separate file channel.
                    // Only an authenticated cancellation message cancels that channel.
                    var monitor=Task.Run(async()=>
                    {
                        try
                        {
                            while(!transfer.IsCancellationRequested)
                            {
                                Frame next=await Read(control,transfer.Token,180).ConfigureAwait(false);
                                if(next.Module==9&&Refused(session.OpenMessage(next.Body)))
                                {
                                    await transfer.CancelAsync().ConfigureAwait(false);
                                    return;
                                }
                            }
                        }
                        catch(Exception error)when(error is IOException or OperationCanceledException or CryptographicException or SocketException){}
                    },CancellationToken.None);
                    try{await HuaweiDFile.Send(data,fileKey,files,ShowNames,progress,transfer.Token).ConfigureAwait(false);}
                    finally{await transfer.CancelAsync().ConfigureAwait(false);await monitor.ConfigureAwait(false);}
                    return;
                }
                throw new IOException(I18n.Diagnostic("Huawei Share has offered a channel outside of the confirmed order.", "325eecec4b15"));
            }
            throw new IOException(I18n.Diagnostic("Huawei channel negotiation has not been completed.", "7ba509547a59"));
        }
        finally
        {
            bytes?.Dispose();
            CryptographicOperations.ZeroMemory(byteKey);
            CryptographicOperations.ZeroMemory(fileKey);
        }
    }
}
