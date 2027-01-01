using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;

namespace MultiTunnelDL.Core;

internal static class HuaweiDFile
{
    internal const int ChunkSize=1422;
    internal const long MaximumFile=(long)ChunkSize*(1L<<32);
    private const int Transaction=1;
    private const byte Headers=1,Request=2,RequestAgain=3,Data=4,Ack=5,Done=6,DoneAck=7,Settings=8,Reset=9,Heartbeat=11;
    private static readonly byte[] Aad=Enumerable.Repeat((byte)'A',64).ToArray();
    internal sealed record Source(string Name,FileStream Stream,long Length);
    private sealed record Packet(byte Type,byte Flags,ushort Session,ushort Transaction,byte[] Body);

    private static byte[] Encode(Packet packet)
    {
        if(packet.Body.Length>14720)throw new IOException(I18n.Diagnostic("The DFile frame is too large.", "71bb7d5267d6"));
        byte[] data=new byte[8+packet.Body.Length];
        data[0]=packet.Type;
        data[1]=packet.Flags;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2),packet.Session);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(4),packet.Transaction);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(6),(ushort)packet.Body.Length);
        packet.Body.CopyTo(data,8);
        return data;
    }
    private static Packet Control(byte type,byte[] body)=>new(type,0,0,Transaction,body);
    private static async Task<Packet> Read(Stream input,CancellationToken token)
    {
        byte[] header=new byte[8];
        await input.ReadExactlyAsync(header,token).ConfigureAwait(false);
        int size=BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(6));
        if(header[0] is <1 or >14||size>14720)throw new IOException(I18n.Diagnostic("Invalid DFile frame.", "4346dd8e4d91"));
        byte[] body=new byte[size];
        await input.ReadExactlyAsync(body,token).ConfigureAwait(false);
        return new(header[0],header[1],BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2)),
            BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4)),body);
    }
    private static byte[] Seal(byte[] key,byte[] plain)
    {
        byte[] nonce=RandomNumberGenerator.GetBytes(12);
        return [..HuaweiShareWire.Crypt(true,key,nonce,plain,Aad),..nonce];
    }
    private static byte[] Open(byte[] key,byte[] seal)
    {
        if(seal.Length<28)throw new CryptographicException(I18n.Diagnostic("Incomplete DFile encryption.", "0d19305559fe"));
        return HuaweiShareWire.Crypt(false,key,seal[^12..],seal[..^12],Aad);
    }
    private static byte[] SealControl(byte[] key,Packet packet)
    {
        byte[] encoded=Encode(packet);
        var timestamp=new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(timestamp,(long)(Stopwatch.GetTimestamp()*(1000000.0/Stopwatch.Frequency)));
        return Encode(packet with{Body=Seal(key,[..timestamp,..encoded])});
    }
    private static byte[] OpenControl(byte[] key,Packet packet)
    {
        byte[] plain=Open(key,packet.Body);
        if(plain.Length<16)throw new IOException(I18n.Diagnostic("DFile control message is incomplete.", "57b8fe632ab3"));
        byte[] body=plain[16..];
        byte[] expected=Encode(packet with{Body=body});
        if(!plain.AsSpan(8,8).SequenceEqual(expected.AsSpan(0,8)))
            throw new CryptographicException(I18n.Diagnostic("DFile control head is changed.", "95a6c46d5e95"));
        return body;
    }
    private static byte[] SettingsPacket()
    {
        byte[] body=new byte[100];
        BinaryPrimitives.WriteUInt16BigEndian(body,1472);
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(2),2);
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(4),1);
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(16),1472);
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(20),0x100);
        body[91]=1;
        body[99]=1;
        return Encode(new(Settings,0,0,0,body));
    }
    private static void ValidateSettings(Packet packet)
    {
        byte[] value=packet.Body;
        if(packet.Type!=Settings||packet.Session!=0||value.Length<100||
            BinaryPrimitives.ReadUInt16BigEndian(value.AsSpan(2))!=2||
            (value[22]&1)==0||value[91]!=1||(value[99]&1)==0)
            throw new IOException(I18n.Diagnostic("The counterpart does not offer a suitable encrypted DFile profile.", "efa8eec835bc"));
    }
    private static IEnumerable<byte[]> HeaderParts(IReadOnlyList<Source> sources)
    {
        var count=new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(count,(ushort)sources.Count);
        using var buffer=new MemoryStream();
        buffer.Write(count);
        for(int i=0;i<sources.Count;i++)
        {
            Source source=sources[i];
            byte[] name=Encoding.UTF8.GetBytes(source.Name);
            byte[] entry=new byte[12+name.Length];
            BinaryPrimitives.WriteUInt16BigEndian(entry,(ushort)(i+1));
            BinaryPrimitives.WriteInt64BigEndian(entry.AsSpan(2),source.Length);
            BinaryPrimitives.WriteUInt16BigEndian(entry.AsSpan(10),(ushort)name.Length);
            name.CopyTo(entry,12);
            if(buffer.Length+entry.Length>1400&&buffer.Length>2)
            {
                yield return buffer.ToArray();
                buffer.SetLength(0);
                buffer.Write(count);
            }
            buffer.Write(entry);
        }
        if(buffer.Length>2)yield return buffer.ToArray();
    }
    private static ushort[] ReadIds(byte[] body,int count)
    {
        if(body.Length==0||body.Length%2!=0||body.Length>count*2)
            throw new IOException(I18n.Diagnostic("Invalid DFile file list.", "4e0e1892b463"));
        var ids=new HashSet<ushort>();
        for(int offset=0;offset<body.Length;offset+=2)
        {
            ushort id=BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(offset));
            if(id==0||id>count||!ids.Add(id))throw new IOException(I18n.Diagnostic("Unknown DFile file identifier.", "f1f3b39b36ca"));
        }
        return ids.ToArray();
    }
    private static byte[] Chunk(byte[] key,ushort id,uint sequence,byte flags,ReadOnlySpan<byte> data)
    {
        byte[] plain=new byte[8+data.Length];
        BinaryPrimitives.WriteUInt16BigEndian(plain,id);
        BinaryPrimitives.WriteUInt32BigEndian(plain.AsSpan(2),sequence);
        BinaryPrimitives.WriteUInt16BigEndian(plain.AsSpan(6),Transaction);
        data.CopyTo(plain.AsSpan(8));
        return Encode(new(Data,flags,0,Transaction,[..plain[..6],..Seal(key,plain)]));
    }

    private static async Task SendFile(Stream destination,byte[] key,Source source,ushort id,Action<long> progress,CancellationToken token)
    {
        source.Stream.Position=0;
        byte[] bytes=new byte[ChunkSize];
        long remaining=source.Length;
        uint sequence=0;
        while(remaining>0)
        {
            int amount=(int)Math.Min(bytes.Length,remaining);
            await source.Stream.ReadExactlyAsync(bytes.AsMemory(0,amount),token).ConfigureAwait(false);
            remaining-=amount;
            byte flags=remaining==0?(byte)3:sequence==0?(byte)0:(byte)1;
            byte[] frame=Chunk(key,id,sequence,flags,bytes.AsSpan(0,amount));
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            await destination.WriteAsync(frame,timeout.Token).ConfigureAwait(false);
            if(remaining>0)sequence=checked(sequence+1);
            progress(amount);
        }
        if(source.Stream.Length!=source.Length)throw new IOException(I18n.Diagnostic("The selected file has been changed.", "e50b1f6e948e"));
        await destination.FlushAsync(token).ConfigureAwait(false);
    }

    internal static async Task Send(Stream transport,byte[] sessionKey,IReadOnlyList<Source> sources,
        Func<CancellationToken,Task> ready,Action<int,long,bool> progress,CancellationToken owner)
    {
        if(sources.Count is <1 or >32||sessionKey.Length!=32||sources.Any(source=>
            source.Length<0||source.Length>MaximumFile||Encoding.UTF8.GetByteCount(source.Name)>1024))
            throw new FormatException(I18n.Diagnostic("DFile file selection is outside the supported limits.", "0578b0d31fbb"));
        byte[] key=sessionKey[..16];
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(owner);
        var token=stop.Token;
        var controls=System.Threading.Channels.Channel.CreateBounded<Packet>(new BoundedChannelOptions(128)
        {SingleReader=true,SingleWriter=true,FullMode=BoundedChannelFullMode.Wait});
        Task? readTask=null;
        try
        {
            await HuaweiShareWire.Write(transport,SettingsPacket(),token).ConfigureAwait(false);
            using(var handshake=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                handshake.CancelAfter(TimeSpan.FromSeconds(10));
                ValidateSettings(await Read(transport,handshake.Token).ConfigureAwait(false));
            }
            await ready(token).ConfigureAwait(false);
            readTask=Task.Run(async()=>
            {
                try
                {
                    while(!token.IsCancellationRequested)
                    {
                        Packet packet=await Read(transport,token).ConfigureAwait(false);
                        if(packet.Type!=Ack&&packet.Type!=Heartbeat)
                            await controls.Writer.WriteAsync(packet,token).ConfigureAwait(false);
                    }
                    controls.Writer.TryComplete();
                }
                catch(Exception error){controls.Writer.TryComplete(error);}
            },CancellationToken.None);
            foreach(byte[] part in HeaderParts(sources))
                await HuaweiShareWire.Write(transport,SealControl(key,Control(Headers,part)),token).ConfigureAwait(false);
            var copies=new int[sources.Count];
            var completed=new bool[sources.Count];
            int completeCount=0;
            while(completeCount<sources.Count)
            {
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(60));
                var message=await controls.Reader.ReadAsync(timeout.Token).ConfigureAwait(false);
                if(message.Type==Reset)throw new IOException(I18n.Diagnostic("The opposite office has broken off DFile.", "18f9e6b9e08e"));
                if(message.Transaction!=Transaction||message.Session!=0||message.Flags!=0||
                    message.Type is not (Request or RequestAgain or Done))
                    throw new IOException(I18n.Diagnostic("Unexpected DFile control message.", "c0c31d860646"));
                if(message.Type==Request&&message.Body.Length==0)continue;
                foreach(ushort id in ReadIds(OpenControl(key,message),sources.Count))
                {
                    int i=id-1;
                    if(message.Type==Done)
                    {
                        if(copies[i]==0)throw new IOException(I18n.Diagnostic("DFile reports an unsent file as finished.", "e26576249bce"));
                        if(!completed[i])
                        {
                            completed[i]=true;
                            completeCount++;
                            progress(i,sources[i].Length,true);
                        }
                    }
                    else if(!completed[i]&&(copies[i]==0||message.Type==RequestAgain))
                    {
                        if(++copies[i]>3)throw new IOException(I18n.Diagnostic("DFile requests the same file again too often.", "3bae9e27ff62"));
                        long position=0;
                        await SendFile(transport,key,sources[i],id,amount=>
                        {
                            position+=amount;
                            progress(i,position,false);
                        },token).ConfigureAwait(false);
                    }
                }
            }
            await HuaweiShareWire.Write(transport,SealControl(key,Control(DoneAck,[])),token).ConfigureAwait(false);
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            if(readTask!=null)await readTask.ConfigureAwait(false);
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private sealed class Incoming:IDisposable
    {
        internal readonly ushort Id;
        internal readonly string Name,Path;
        internal readonly long Length;
        internal readonly FileStream Output;
        internal readonly IncrementalHash Digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        internal long Received;
        internal uint Sequence;
        internal bool Published;
        internal Incoming(ushort id,string name,long length,string directory)
        {
            Id=id;Name=name;Length=length;
            Path=System.IO.Path.Combine(directory,".mtdl-huawei-"+Guid.NewGuid().ToString("N")+".part");
            Output=new FileStream(Path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous);
        }
        public void Dispose()
        {
            Output.Dispose();Digest.Dispose();
            if(!Published)
                try{File.Delete(Path);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
        }
    }

    private static byte[] IdBytes(IEnumerable<ushort> ids)
    {
        ushort[] list=ids.ToArray();
        byte[] body=new byte[list.Length*2];
        for(int index=0;index<list.Length;index++)BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(index*2),list[index]);
        return body;
    }

    internal static async Task Receive(Stream transport,byte[] sessionKey,int count,long total,string directory,
        Task<string[]> preview,Func<string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish,
        Action<long> progress,Action<LocalSendFileResult> published,CancellationToken token)
    {
        if(sessionKey.Length!=32||count is <1 or >32||total<0)throw new IOException(I18n.Diagnostic("Invalid DFile Reception Release.", "97cf87a446dc"));
        byte[] key=sessionKey[..16];
        var files=new Dictionary<ushort,Incoming>();
        ushort transaction=0;
        bool started=false;
        long received=0,declared=0;
        try
        {
            using(var opening=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                opening.CancelAfter(TimeSpan.FromSeconds(15));
                ValidateSettings(await Read(transport,opening.Token).ConfigureAwait(false));
                await HuaweiShareWire.Write(transport,SettingsPacket(),opening.Token).ConfigureAwait(false);
            }
            string[] names=await preview.WaitAsync(TimeSpan.FromSeconds(90),token).ConfigureAwait(false);
            if(names.Length!=count||names.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=count)
                throw new IOException(I18n.Diagnostic("Huawei file preview does not match the confirmed offer.", "cde0a429dd47"));
            var availableNames=names.ToHashSet(StringComparer.Ordinal);
            while(files.Count<count||files.Values.Any(file=>file.Received!=file.Length))
            {
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(60));
                Packet packet=await Read(transport,deadline.Token).ConfigureAwait(false);
                if(packet.Type==Heartbeat)continue;
                if(packet.Type==Reset)throw new IOException(I18n.Diagnostic("The Huawei counterpart has reset DFile.", "1fcaa509db2c"));
                if(packet.Session!=0||(started&&packet.Transaction!=transaction))throw new IOException(I18n.Diagnostic("Unknown DFile transaction.", "aa761a848626"));
                if(packet.Type==Headers&&packet.Flags==0)
                {
                    if(!started){started=true;transaction=packet.Transaction;}
                    byte[] body=OpenControl(key,packet);
                    if(body.Length<14||BinaryPrimitives.ReadUInt16BigEndian(body)!=count)
                        throw new IOException(I18n.Diagnostic("DFile head contradicts the confirmed file number.", "2897e1f8228d"));
                    var ids=new List<ushort>();
                    for(int position=2;position<body.Length;)
                    {
                        if(body.Length-position<12)throw new IOException(I18n.Diagnostic("Incomplete DFile file header.", "410fe8c09afd"));
                        ushort id=BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(position));
                        long length=BinaryPrimitives.ReadInt64BigEndian(body.AsSpan(position+2));
                        int nameLength=BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(position+10));
                        position+=12;
                        if(id==0||id>count||ids.Contains(id)||length<0||length>MaximumFile||
                            nameLength<1||nameLength>body.Length-position)
                            throw new IOException(I18n.Diagnostic("Invalid DFile header.", "1bfba121aa92"));
                        string name=LocalSendProtocol.FileName(HuaweiShareWire.Text(body.AsSpan(position,nameLength).ToArray()));
                        position+=nameLength;
                        ids.Add(id);
                        if(files.TryGetValue(id,out var old))
                        {
                            if(old.Name!=name||old.Length!=length)throw new IOException(I18n.Diagnostic("The Huawei file description has been changed.", "d7e2ab5eceb8"));
                            continue;
                        }
                        if(!availableNames.Remove(name)||length>total-declared)throw new IOException(I18n.Diagnostic("Unconfirmed Huawei file.", "adf20bb252de"));
                        if(LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory)
                            throw new IOException(I18n.Diagnostic("The Huawei reception folder has been changed.", "30e07f8ce65f"));
                        files.Add(id,new Incoming(id,name,length,directory));
                        declared+=length;
                    }
                    if(files.Count==count&&declared!=total)throw new IOException(I18n.Diagnostic("Huawei file sizes do not match the offer.", "190401c36adc"));
                    if(ids.Count==0)throw new IOException(I18n.Diagnostic("DFile contains an empty file header.", "4baa08a713ca"));
                    await HuaweiShareWire.Write(transport,SealControl(key,new(Request,0,0,transaction,IdBytes(ids))),token).ConfigureAwait(false);
                    continue;
                }
                if(packet.Type!=Data||!started||packet.Body.Length<43)
                    throw new IOException(I18n.Diagnostic("Unexpected DFile data frame.", "e798f1c723c8"));
                ushort fileId=BinaryPrimitives.ReadUInt16BigEndian(packet.Body);
                uint sequence=BinaryPrimitives.ReadUInt32BigEndian(packet.Body.AsSpan(2));
                if(!files.TryGetValue(fileId,out var file)||file.Sequence!=sequence||file.Received>=file.Length)
                    throw new IOException(I18n.Diagnostic("Unknown or repeated DFile block.", "b0fd0ca162a5"));
                byte[] plain=Open(key,packet.Body[6..]);
                if(plain.Length<9||!plain.AsSpan(0,6).SequenceEqual(packet.Body.AsSpan(0,6))||
                    BinaryPrimitives.ReadUInt16BigEndian(plain.AsSpan(6))!=transaction)
                    throw new CryptographicException(I18n.Diagnostic("DFile block does not belong to the confirmed file.", "0796a4fc4f10"));
                int size=plain.Length-8;
                long remaining=file.Length-file.Received;
                bool last=size==remaining;
                byte flag=last?(byte)3:sequence==0?(byte)0:(byte)1;
                if(size>ChunkSize||size>remaining||(!last&&size!=ChunkSize)||packet.Flags!=flag)
                    throw new IOException(I18n.Diagnostic("DFile block size or block position is invalid.", "d1a76226b105"));
                await file.Output.WriteAsync(plain.AsMemory(8),token).ConfigureAwait(false);
                file.Digest.AppendData(plain,8,size);
                file.Received+=size;
                if(!last)file.Sequence=checked(file.Sequence+1);
                received+=size;progress(received);
            }
            if(files.Count!=count||received!=total||declared!=total)throw new IOException(I18n.Diagnostic("Huawei file offering was not fully received.", "28890c9d440d"));
            foreach(var file in files.Values.OrderBy(item=>item.Id))
            {
                await file.Output.FlushAsync(token).ConfigureAwait(false);
                file.Output.Flush(true);file.Output.Dispose();
                string hash=Convert.ToHexStringLower(file.Digest.GetHashAndReset());
                var result=publish(file.Path,new LocalSendIncomingFile(file.Id.ToString(),file.Name,file.Length,
                    LocalSendProtocol.FileType(file.Name),null),hash,token);
                file.Published=true;
                published(result);
            }
            await HuaweiShareWire.Write(transport,SealControl(key,new(Done,0,0,transaction,IdBytes(files.Keys.Order()))),token).ConfigureAwait(false);
            using var ending=CancellationTokenSource.CreateLinkedTokenSource(token);
            ending.CancelAfter(TimeSpan.FromSeconds(30));
            while(true)
            {
                Packet reply=await Read(transport,ending.Token).ConfigureAwait(false);
                if(reply.Type==Heartbeat)continue;
                if(reply.Type!=DoneAck||reply.Session!=0||reply.Transaction!=transaction||reply.Flags!=0||OpenControl(key,reply).Length!=0)
                    throw new IOException(I18n.Diagnostic("The Huawei counterparty has not confirmed the conclusion.", "e6f8c2f92227"));
                return;
            }
        }
        finally
        {
            foreach(var file in files.Values)file.Dispose();
            CryptographicOperations.ZeroMemory(key);
        }
    }
}
