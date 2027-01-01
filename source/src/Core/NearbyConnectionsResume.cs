using System.Security.Cryptography;
using System.Text;
using static MultiTunnelDL.Core.NearbyWire;

namespace MultiTunnelDL.Core;

// The Connections v1 wire format has separate reconnect (type 11) and
// payload-resume (type 10) frames. The published reconnect implementation
// uses a new UKEY2 handshake after the cleartext introduction/ACK.
internal sealed class NearbyConnectionsResume:IDisposable
{
    internal const int Version=4,ReconnectVersion=3,ReconnectType=11,ResumeType=10;
    internal const int Introduction=1,IntroductionAck=2,Start=1,Ack=2;
    internal const int ChunkBytes=64*1024;
    private const int PrivateCapabilityField=1001,PrivateProofField=1002,ManifestField=50002;
    private const string PrivateCapability="MultiTunnelDL-Connections-Recovery-2";
    internal sealed record Signal(int Event,long Payload,int NextIndex,int Version);
    private sealed record SentFile(long Total,string Hash,int HighestAttempt=-1);
    private readonly Dictionary<long,SentFile> outgoing=[];
    private readonly Dictionary<long,int> confirmedIndices=[];
    private readonly byte[]? binding;
    internal string LocalEndpoint{get;}
    internal string? RemoteEndpoint{get;}
    internal bool IsInitiator{get;}
    internal bool PrivatePeer{get;}
    internal bool Bluetooth{get;}
    internal int NegotiatedVersion{get;}
    internal bool CanResumePayloads=>NegotiatedVersion>=Version;
    private int disposed;

    internal static Field Capability()=>Text(PrivateCapabilityField,PrivateCapability);
    internal static bool SupportsPrivate(NearbyWire frame)=>
        frame.String(PrivateCapabilityField,false)==PrivateCapability;
    internal static Field Manifest(QuickShareTransport.Attachment[] files,IReadOnlyDictionary<long,string> hashes)
    {
        if(files.Length is <1 or >32||files.Any(item=>item.TextType!=0))throw new FormatException(I18n.Diagnostic("Check Google Connections file list.", "2c69198760ea"));
        var fields=new List<Field>{Text(1,PrivateCapability)};
        foreach(var file in files)
        {
            if(!hashes.TryGetValue(file.Id,out var hash)||hash.Length!=64||!hash.All(char.IsAsciiHexDigit))
                throw new FormatException(I18n.Diagnostic("Google Connections file checksum is missing.", "ca011a83a66b"));
            fields.Add(Data(2,Write(Integer(1,file.Id),Data(2,Convert.FromHexString(hash)))));
        }
        return Data(ManifestField,Write(fields.ToArray()));
    }
    internal static Dictionary<long,string> ReadManifest(NearbyWire introduction,QuickShareTransport.Attachment[] files)
    {
        if(!introduction.Has(ManifestField))throw new FormatException(I18n.Diagnostic("The confirmed Google Connections file checksum list is missing.", "153fa0ee04dd"));
        var manifest=introduction.Message(ManifestField,limit:8192);
        if(manifest.String(1,false)!=PrivateCapability)throw new FormatException(I18n.Diagnostic("Invalid Google Connections file identity.", "10048d604b7a"));
        var rows=manifest.Repeated(2);
        if(rows.Length!=files.Length||rows.Length is <1 or >32)throw new FormatException(I18n.Diagnostic("Google Connections file checksums do not match.", "0cc772e2ff97"));
        var hashes=new Dictionary<long,string>();
        for(int i=0;i<rows.Length;i++)
        {
            var row=Read(rows[i],128);long id=row.Number(1);byte[] hash=row.Bytes(2);
            if(id!=files[i].Id||files[i].TextType!=0||hash.Length!=32||!hashes.TryAdd(id,Convert.ToHexStringLower(hash)))
                throw new FormatException(I18n.Diagnostic("Invalid Google Connections file checksum entry.", "cf82faa6a770"));
        }
        return hashes;
    }
    internal static bool ValidEndpoint(string? value)=>value is {Length:>=1 and <=32}&&value.All(char.IsAsciiLetterOrDigit);
    internal NearbyConnectionsResume(QuickShareTransport connection,bool initiator,bool bluetooth)
    {
        if(!connection.ConnectionsReconnectAvailable||!ValidEndpoint(connection.LocalEndpoint)||
            !initiator&&!ValidEndpoint(connection.PeerEndpoint))
            throw new FormatException(I18n.Diagnostic("The Google Connections continuation was not agreed.", "50665f2cbaa2"));
        LocalEndpoint=connection.LocalEndpoint;RemoteEndpoint=connection.PeerEndpoint;IsInitiator=initiator;
        PrivatePeer=connection.PrivateConnectionsResume;Bluetooth=bluetooth;
        NegotiatedVersion=connection.ConnectionsVersion;
        if(!PrivatePeer&&!Bluetooth)
            throw new FormatException(I18n.Diagnostic("The continuation requires a confirmed Bluetooth device or the session proof.", "ff79206429bf"));
        if(PrivatePeer)binding=connection.ResumeKey();
    }
    private string SenderEndpoint=>IsInitiator?LocalEndpoint:RemoteEndpoint!;
    private byte[] ProofContext(bool initiator)=>Encoding.ASCII.GetBytes("Connections recovery 2\n"+SenderEndpoint+"\n"+
        (initiator?"initiator":"acceptor"));

    internal async Task<NearbySecureChannel> Handshake(Stream network,bool authenticatedBluetooth,Func<bool> allowed,CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed)!=0,this);
        if(!allowed()||!PrivatePeer&&(!Bluetooth||!authenticatedBluetooth))
            throw new IOException(I18n.Diagnostic("The confirmed Google Connections reconnection path is not available.", "25195252777e"));
        var sender=SenderEndpoint;
        if(IsInitiator)
        {
            await WriteFrame(network,Frame(ReconnectType,Write(Text(1,sender),Integer(2,Introduction))),token).ConfigureAwait(false);
            var ack=ParseFrame(await ReadFrame(network,token,8192).ConfigureAwait(false));
            if(ack.Type!=ReconnectType||ack.Body.Number(2)!=IntroductionAck||
                ack.Body.Has(1)&&!ValidEndpoint(ack.Body.String(1,false))||
                ack.Body.Has(3)&&!ValidEndpoint(ack.Body.String(3,false)))
                throw new IOException(I18n.Diagnostic("Google Connections reconnection has not been confirmed.", "8230197098e9"));
        }
        else
        {
            var intro=ParseFrame(await ReadFrame(network,token,8192).ConfigureAwait(false));
            if(intro.Type!=ReconnectType||intro.Body.Number(2)!=Introduction||
                intro.Body.String(1,false)!=sender||
                intro.Body.Has(3)&&intro.Body.String(3,false)!=sender)
                throw new CryptographicException(I18n.Diagnostic("The Google Connections item does not match the confirmed session.", "6d1d15d28ccf"));
            await WriteFrame(network,Frame(ReconnectType,Write(Integer(2,IntroductionAck))),token).ConfigureAwait(false);
        }
        if(!allowed())throw new IOException(I18n.Diagnostic("Google Connections release has been revoked.", "adef6c172fdc"));
        var secure=await NearbyUkey2.Exchange(network,IsInitiator,token).ConfigureAwait(false);
        try
        {
            // The historical Bluetooth reconnect trusts an already paired
            // radio. Our optional LAN recovery also proves possession of the
            // original, user-confirmed session key on the fresh channel.
            // This extension is used only when both sides advertised it.
            if(binding!=null)
            {
                byte[] proof=secure.ResumeProof(binding,ProofContext(IsInitiator));
                try
                {
                    await secure.Send(Frame(ReconnectType,Write(Integer(2,IntroductionAck),Data(PrivateProofField,proof))),token)
                        .ConfigureAwait(false);
                }
                finally{CryptographicOperations.ZeroMemory(proof);}
                var answer=ParseFrame(await secure.Receive(token).ConfigureAwait(false));
                byte[] expected=secure.ResumeProof(binding,ProofContext(!IsInitiator));
                try
                {
                    if(answer.Type!=ReconnectType||answer.Body.Number(2)!=IntroductionAck||
                        !CryptographicOperations.FixedTimeEquals(answer.Body.Bytes(PrivateProofField,false),expected))
                        throw new CryptographicException(I18n.Diagnostic("Google Connections session proof is invalid.", "422457b7928c"));
                }
                finally{CryptographicOperations.ZeroMemory(expected);}
            }
            if(!allowed())throw new IOException(I18n.Diagnostic("Google Connections release has been revoked.", "adef6c172fdc"));
            return secure;
        }
        catch{secure.Dispose();throw;}
    }
    internal static byte[] EncodeSignal(int kind,long id,int next)
    {
        if(kind is not (Start or Ack)||next<0)throw new FormatException(I18n.Diagnostic("Invalid Google Connections file status.", "4724bd16b393"));
        return Frame(ResumeType,Write(Integer(1,kind),Integer(2,id),Integer(3,next),Integer(4,1)));
    }
    internal static Signal DecodeSignal(NearbyWire data)
    {
        long kind=data.Number(1),id=data.Number(2),index=data.Number(3),version=data.Number(4,false);
        if(kind is not (Start or Ack)||index is <0 or >int.MaxValue||version is <0 or >1)
            throw new IOException(I18n.Diagnostic("Invalid Google Connections continuation framework.", "d9aa05036bb4"));
        return new((int)kind,id,(int)index,(int)version);
    }
    internal static int DataChunks(long total)
    {
        if(total<0||total>(int.MaxValue-2L)*ChunkBytes)
            throw new FormatException(I18n.Diagnostic("File exceeds the Google Connections block counter.", "cf6b071c6fb3"));
        return checked((int)(total/ChunkBytes+(total%ChunkBytes==0?0:1)));
    }
    internal static int IndexAt(long total,long position)
    {
        if(position<0||position>total||position!=total&&position%ChunkBytes!=0)
            throw new FormatException(I18n.Diagnostic("Invalid Google Connections block position.", "40af92af13fe"));
        return position==total?DataChunks(total):checked((int)(position/ChunkBytes));
    }
    internal void RegisterOutgoing(QuickShareTransport.Attachment attachment,string hash)
    {
        _=DataChunks(attachment.Bytes);
        if(attachment.TextType!=0||hash.Length!=64||!hash.All(char.IsAsciiHexDigit)||
            !outgoing.TryAdd(attachment.Id,new(attachment.Bytes,hash)))
            throw new FormatException(I18n.Diagnostic("Invalid Google Connections file identity.", "10048d604b7a"));
    }
    internal string Hash(long id)=>outgoing.TryGetValue(id,out var file)?file.Hash:
        throw new FormatException(I18n.Diagnostic("Unknown Google Connections file.", "b5a9f33f2796"));
    internal void Attempt(long id,int index)
    {
        if(!outgoing.TryGetValue(id,out var file)||index<0||index>DataChunks(file.Total)||index>file.HighestAttempt+1)
            throw new FormatException(I18n.Diagnostic("Invalid Google Connections block index.", "876a9b6ccd7b"));
        if(index>file.HighestAttempt)outgoing[id]=file with{HighestAttempt=index};
    }
    internal bool CanReconnect(Func<long,bool> acknowledged)=>
        CanResumePayloads||outgoing.All(item=>item.Value.HighestAttempt<0||acknowledged(item.Key));
    private QuickShareResume.Offset AcceptIndex(long id,int next,bool acknowledged)
    {
        if(!outgoing.TryGetValue(id,out var file)||next<0||next>file.HighestAttempt+1||next>DataChunks(file.Total)+1||
            next<confirmedIndices.GetValueOrDefault(id))
            throw new IOException(I18n.Diagnostic("The counterpart reports a Google Connections block that has not yet been sent.", "e15c1470688f"));
        bool complete=next==DataChunks(file.Total)+1;
        if(acknowledged&&!complete)throw new IOException(I18n.Diagnostic("An already confirmed file is missing on resumption.", "6bbc20ac1b18"));
        long position=Math.Min(file.Total,(long)next*ChunkBytes);
        return new(id,position,complete);
    }
    internal async Task<QuickShareResume.Offset[]> ResumeSender(QuickShareTransport connection,QuickShareTransport.Attachment[] files,
        Func<long,bool> acknowledged,CancellationToken token)
    {
        if(!CanResumePayloads)
        {
            // Level 3 can replace the connection but has no published
            // chunk checkpoint exchange. Continue only at acknowledged
            // file boundaries, never guess what a peer received.
            if(!CanReconnect(acknowledged))throw new IOException(I18n.Diagnostic("Google Connections version 3 cannot continue a started file block.", "254e5d7caa76"));
            return files.Select(file=>acknowledged(file.Id)?AcceptIndex(file.Id,DataChunks(file.Bytes)+1,true):
                new QuickShareResume.Offset(file.Id,0,false)).ToArray();
        }
        var offsets=new Dictionary<long,QuickShareResume.Offset>();
        var started=new HashSet<long>();var answers=new HashSet<long>();
        foreach(var file in files)
        {
            if(!outgoing.TryGetValue(file.Id,out var state)||state.Total!=file.Bytes)
                throw new FormatException(I18n.Diagnostic("The Google Connections file list has been changed.", "5bd534689cf2"));
            if(acknowledged(file.Id))
            {
                offsets[file.Id]=AcceptIndex(file.Id,DataChunks(file.Bytes)+1,true);continue;
            }
            if(state.HighestAttempt<0)
            {
                offsets[file.Id]=new(file.Id,0,false);continue;
            }
            started.Add(file.Id);
            await connection.SendConnectionsSignal(Start,file.Id,state.HighestAttempt+1,token).ConfigureAwait(false);
        }
        // Both sides may announce a pending payload after reconnection.
        // Only the receiver's checkpoint may advance the sender's file.
        while(answers.Count<started.Count)
        {
            var message=await connection.Next(token).ConfigureAwait(false);
            if(message.Type==102)
            {
                if(outgoing.TryGetValue(message.Id,out var file)&&file.HighestAttempt==DataChunks(file.Total))
                {
                    offsets[message.Id]=AcceptIndex(message.Id,file.HighestAttempt+1,acknowledged(message.Id));
                    if(started.Contains(message.Id))answers.Add(message.Id);
                }
                continue;
            }
            if(message.Type!=104||message.Sharing==null)
                throw new IOException(I18n.Diagnostic("Google Connections file continuation has been interrupted.", "59d2290149b6"));
            var signal=DecodeSignal(message.Sharing);
            var offset=AcceptIndex(signal.Payload,signal.NextIndex,acknowledged(signal.Payload));
            if(offsets.TryGetValue(signal.Payload,out var prior)&&(offset.Bytes<prior.Bytes||prior.Complete&&!offset.Complete))
                throw new IOException(I18n.Diagnostic("The Google Connections counterpart has reported a conflicting file status.", "e6518f9c58db"));
            offsets[signal.Payload]=offset;
            if(signal.Event==Start)
                await connection.SendConnectionsSignal(Ack,signal.Payload,signal.NextIndex,token).ConfigureAwait(false);
            if(started.Contains(signal.Payload))answers.Add(signal.Payload);
        }
        var result=files.Select(file=>offsets[file.Id]).ToArray();
        foreach(var offset in result)
        {
            var file=outgoing[offset.Id];
            confirmedIndices[offset.Id]=offset.Complete?DataChunks(file.Total)+1:IndexAt(file.Total,offset.Bytes);
        }
        return result;
    }
    public void Dispose()
    {
        if(Interlocked.Exchange(ref disposed,1)==0&&binding!=null)CryptographicOperations.ZeroMemory(binding);
    }
}
