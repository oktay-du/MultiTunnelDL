using System.Buffers.Binary;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed record SyncthingIdentity(string Certificate)
{
    public override string ToString()=>"Syncthing device identity";
    internal static SyncthingIdentity Create()
    {
        using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request=new CertificateRequest("CN=syncthing",key,HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature,true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection{new("1.3.6.1.5.5.7.3.1"),new("1.3.6.1.5.5.7.3.2")},false));
        using var certificate=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddYears(20));
        byte[] pfx=certificate.Export(X509ContentType.Pkcs12);
        try{return new(Convert.ToBase64String(pfx));}finally{CryptographicOperations.ZeroMemory(pfx);}
    }
    internal X509Certificate2 Open()
    {
        byte[] pfx=Convert.FromBase64String(Certificate);
        try{return X509CertificateLoader.LoadPkcs12(pfx,null,OperatingSystem.IsWindows()?X509KeyStorageFlags.UserKeySet:X509KeyStorageFlags.EphemeralKeySet);}
        finally{CryptographicOperations.ZeroMemory(pfx);}
    }
}
internal static class SyncthingDeviceId
{
    private const string Alphabet="ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    private static char Check(ReadOnlySpan<char> group)
    {
        int sum=0,factor=1;
        foreach(char c in group)
        {
            int value=Alphabet.IndexOf(c);if(value<0)throw new FormatException("Invalid Syncthing Device ID.");
            int product=value*factor;sum+=product/32+product%32;factor=3-factor;
        }
        return Alphabet[(32-sum%32)%32];
    }
    internal static string Format(byte[] hash)
    {
        if(hash.Length!=32)throw new FormatException(I18n.Diagnostic("Invalid Syncthing Device ID.", "b153cfdc0113"));
        var raw=new StringBuilder(52);int bits=0,buffer=0;
        foreach(byte value in hash)
        {
            buffer=(buffer<<8)|value;bits+=8;
            while(bits>=5){bits-=5;raw.Append(Alphabet[(buffer>>bits)&31]);}
        }
        if(bits>0)raw.Append(Alphabet[(buffer<<(5-bits))&31]);
        string unpadded=raw.ToString();var checkedId=new StringBuilder(56);
        for(int i=0;i<52;i+=13){var group=unpadded.AsSpan(i,13);checkedId.Append(group);checkedId.Append(Check(group));}
        return string.Join("-",Enumerable.Range(0,8).Select(i=>checkedId.ToString(i*7,7)));
    }
    internal static byte[] Parse(string value)
    {
        string id=value.Trim().Replace("-","").Replace(" ","").ToUpperInvariant();
        if(id.Length!=56)throw new FormatException(I18n.Diagnostic("The complete syncthing device ID with check digits.", "4ee320ae2004"));
        byte[] result=new byte[32];int bits=0,buffer=0,offset=0;
        for(int i=0;i<56;i+=14)
        {
            var group=id.AsSpan(i,13);if(Check(group)!=id[i+13])throw new FormatException(I18n.Diagnostic("Syncthing Device ID has an incorrect check digit.", "a012a8e2687f"));
            foreach(char c in group)
            {
                buffer=(buffer<<5)|Alphabet.IndexOf(c);bits+=5;
                if(bits>=8){bits-=8;result[offset++]=(byte)(buffer>>bits);}
            }
        }
        if(offset!=32||(buffer&15)!=0)throw new FormatException(I18n.Diagnostic("Invalid Syncthing Device ID.", "b153cfdc0113"));
        return result;
    }
}
internal sealed record BepBlock(long Offset,int Size,byte[] Hash);
internal sealed record BepFile(string Name,long Size,bool Directory,long Modified,int Nanos,long Sequence,int BlockSize,byte[] Version,
    BepBlock[] Blocks,string Revision,WebDavLocalEntry? Local=null,ulong ModifiedBy=0,bool Deleted=false,bool Invalid=false,
    bool LocalDivergence=false,bool NeverAdvertise=false);

internal static class SyncthingBep
{
    internal const int Cluster=0,Index=1,IndexUpdate=2,Request=3,Response=4,Progress=5,Ping=6,Close=7;
    internal const int MaximumMessage=32*1024*1024,MinimumBlock=128*1024,MaximumBlock=16*1024*1024;
    private static readonly SslApplicationProtocol Alpn=new("bep/1.0");
    internal static string Folder(string value)
    {
        if(string.IsNullOrWhiteSpace(value)||value.Length>64||!value.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_' or '.'))
            throw new FormatException(I18n.Diagnostic("Provide a syncthing folder ID.", "5cfdc19720a9"));
        return value;
    }
    internal static byte[] Hash(X509Certificate certificate)=>SHA256.HashData(certificate.GetRawCertData());
    internal static async Task<SslStream> Secure(Stream stream,bool server,X509Certificate2 own,byte[] expected,CancellationToken token)
    {
        var tls=new SslStream(stream,false,(_,certificate,_,_)=>
            certificate!=null&&CryptographicOperations.FixedTimeEquals(Hash(certificate),expected));
        try
        {
            if(server)
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate=own,ClientCertificateRequired=true,EnabledSslProtocols=SslProtocols.Tls13,
                    ApplicationProtocols=[Alpn],CertificateRevocationCheckMode=X509RevocationMode.NoCheck
                },token).ConfigureAwait(false);
            else
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost="syncthing",ClientCertificates=new X509CertificateCollection{own},EnabledSslProtocols=SslProtocols.Tls13,
                    ApplicationProtocols=[Alpn],CertificateRevocationCheckMode=X509RevocationMode.NoCheck
                },token).ConfigureAwait(false);
            if(!tls.IsMutuallyAuthenticated||!tls.IsEncrypted||tls.NegotiatedApplicationProtocol!=Alpn)
                throw new IOException(I18n.Diagnostic("Syncthing-BEP-TLS was not negotiated.", "88f7dae4d2d6"));
            return tls;
        }
        catch{await tls.DisposeAsync().ConfigureAwait(false);throw;}
    }
    internal static async Task<string> Hello(Stream stream,string name,CancellationToken token)
    {
        byte[] hello=NearbyWire.Write(NearbyWire.Text(1,name),NearbyWire.Text(2,"MultiTunnelDL"),
            NearbyWire.Text(3,typeof(Engine).Assembly.GetName().Version?.ToString(3)??"0.0.0"));
        byte[] head=new byte[6];BinaryPrimitives.WriteUInt32BigEndian(head,0x2EA7D90B);
        BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(4),(ushort)hello.Length);
        await stream.WriteAsync(head,token).ConfigureAwait(false);await stream.WriteAsync(hello,token).ConfigureAwait(false);
        await stream.ReadExactlyAsync(head,token).ConfigureAwait(false);
        int length=BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(4));
        if(BinaryPrimitives.ReadUInt32BigEndian(head)!=0x2EA7D90B||length>8192)throw new IOException(I18n.Diagnostic("Invalid syncthing hello message.", "564f855cf8ec"));
        byte[] data=new byte[length];await stream.ReadExactlyAsync(data,token).ConfigureAwait(false);
        return AirDropProtocol.DisplayName(NearbyWire.Read(data,8192).String(1,false),80);
    }
    private static byte[] Device(byte[] id,string name,long sequence,ulong index)=>NearbyWire.Write(NearbyWire.Data(1,id),NearbyWire.Text(2,name),
        NearbyWire.Integer(4,1),NearbyWire.Integer(6,sequence),NearbyWire.Integer(8,unchecked((long)index)));
    internal static byte[] Config(string folder,string label,string name,byte[] own,byte[] peer,long sequence,ulong index,bool send,bool receive)
    {
        var info=NearbyWire.Write(NearbyWire.Text(1,folder),NearbyWire.Text(2,label),NearbyWire.Integer(3,send&&receive?0:send?1:2),
            NearbyWire.Data(16,Device(own,name,sequence,index)),NearbyWire.Data(16,Device(peer,"",0,0)));
        return NearbyWire.Write(NearbyWire.Data(1,info));
    }
    internal static bool ConfirmFolder(byte[] data,string folder,byte[] own,byte[] peer)
    {
        var config=NearbyWire.Read(data,MaximumMessage,2048);
        foreach(byte[] raw in config.Repeated(1))
        {
            var entry=NearbyWire.Read(raw);
            if(entry.String(1,false)!=folder||entry.Number(7,false)!=0||entry.Number(3,false)==3)continue;
            var devices=entry.Repeated(16).Select(raw=>NearbyWire.Read(raw)).ToArray();
            if(devices.Any(item=>item.Bytes(10,false).Length!=0))continue;
            if(devices.Any(item=>item.Bytes(1,false).AsSpan().SequenceEqual(own))&&devices.Any(item=>item.Bytes(1,false).AsSpan().SequenceEqual(peer)))return true;
        }
        return false;
    }
    internal static byte[] File(BepFile file,ulong shortId)
    {
        if(file.NeverAdvertise)throw new InvalidOperationException(I18n.Diagnostic("Only locally existing changes may not be announced.", "de2230eaaade"));
        if(file.LocalDivergence)
            file=file with{Size=0,Blocks=[],Modified=0,Nanos=0,BlockSize=MinimumBlock,Deleted=false,Invalid=true};
        var fields=new List<NearbyWire.Field>{NearbyWire.Text(1,file.Name),NearbyWire.Integer(2,file.Directory?1:0),NearbyWire.Integer(3,file.Size),
            NearbyWire.Integer(4,438),NearbyWire.Integer(5,file.Modified),NearbyWire.Integer(8,1),NearbyWire.Data(9,file.Version),
            NearbyWire.Integer(10,file.Sequence),NearbyWire.Integer(11,file.Nanos),NearbyWire.Integer(12,unchecked((long)(file.ModifiedBy==0?shortId:file.ModifiedBy))),
            NearbyWire.Integer(13,file.BlockSize)};
        if(file.Deleted)fields.Add(NearbyWire.Integer(6,1));
        if(file.Invalid)fields.Add(NearbyWire.Integer(7,1));
        foreach(var block in file.Blocks)fields.Add(NearbyWire.Data(16,NearbyWire.Write(NearbyWire.Integer(1,block.Offset),
            NearbyWire.Integer(2,block.Size),NearbyWire.Data(3,block.Hash))));
        return NearbyWire.Write(fields.ToArray());
    }
    internal static byte[] IndexMessage(string folder,IEnumerable<byte[]> files)
        =>NearbyWire.Write([NearbyWire.Text(1,folder),..files.Select(file=>NearbyWire.Data(2,file))]);
    internal static int FileBlockSize(long bytes)
    {int size=MinimumBlock;while(bytes/size>4096&&size<MaximumBlock)size*=2;return size;}
    internal static BepFile? ParseFile(byte[] raw,out string name)
    {
        var message=NearbyWire.Read(raw,MaximumMessage,65536);
        name=LocalSendProtocol.RelativeName(message.String(1)).Normalize(NormalizationForm.FormC);
        bool deleted=message.Number(6,false)!=0,invalid=message.Number(7,false)!=0;
        ulong modifiedBy=unchecked((ulong)message.Number(12,false));
        long type=message.Number(2,false),size=message.Number(3,false),modified=message.Number(5,false),sequence=message.Number(10,false),
            nanos=message.Number(11,false),blockSize=message.Number(13,false,MinimumBlock);
        if(blockSize==0)blockSize=MinimumBlock;
        if(type is not (0 or 1))return null;
        if(size<0||size>1099511627776L||type==1&&size!=0||deleted&&size!=0||nanos is <0 or >=1000000000||sequence<0||
            blockSize<MinimumBlock||blockSize>MaximumBlock||(blockSize&(blockSize-1))!=0)throw new IOException(I18n.Diagnostic("Invalid syncthing file metadata.", "0e3b949a4257"));
        _=DateTimeOffset.FromUnixTimeSeconds(modified);byte[] version=message.Bytes(9,false);
        if(version.Length>65536)throw new IOException(I18n.Diagnostic("Syncthing file version is too large.", "8aa2a956cfb9"));
        var blocks=new List<BepBlock>();long offset=0;
        foreach(var item in message.Repeated(16))
        {
            var block=NearbyWire.Read(item,512);
            long position=block.Number(1,false),length=block.Number(2,false);byte[] hash=block.Bytes(3);
            if(position!=offset||length<0||length>blockSize||length>size-offset||hash.Length!=32||
                length==0&&(size!=0||!SHA256.HashData(Array.Empty<byte>()).AsSpan().SequenceEqual(hash))||
                length!=blockSize&&offset+length!=size||blocks.Count>=65535)
                throw new IOException(I18n.Diagnostic("Invalid syncthing block list.", "c3669e261135"));
            blocks.Add(new(position,(int)length,hash));offset+=length;
        }
        if((type==1||deleted)&&blocks.Count!=0||!invalid&&offset!=size||size==0&&blocks.Count>1)
            throw new IOException(I18n.Diagnostic("Syncthing block list is incomplete.", "7f6c53bf8927"));
        return new(name,size,type==1,modified,(int)nanos,sequence,(int)blockSize,version,blocks.ToArray(),
            Convert.ToHexStringLower(SHA256.HashData(raw)),ModifiedBy:modifiedBy,Deleted:deleted,Invalid:invalid);
    }
    internal static async Task<BepFile> Build(WebDavLocalEntry entry,ulong shortId,long sequence,long version,CancellationToken token,int? requestedBlockSize=null)
    {
        string name=entry.Name.Normalize(NormalizationForm.FormC);
        byte[] vector=NearbyWire.Write(NearbyWire.Data(1,NearbyWire.Write(NearbyWire.Integer(1,unchecked((long)shortId)),NearbyWire.Integer(2,version))));
        var modified=entry.Modified>0?new DateTimeOffset(entry.Modified,TimeSpan.Zero):DateTimeOffset.UtcNow;
        int blockSize=requestedBlockSize??FileBlockSize(entry.Bytes);
        if(blockSize<MinimumBlock||blockSize>MaximumBlock||(blockSize&(blockSize-1))!=0)
            throw new IOException(I18n.Diagnostic("Invalid syncthing block size.", "d38e2a62558f"));
        var blocks=new List<BepBlock>();
        if(!entry.Directory)
        {
            using var input=LocalShareFiles.Open(entry.File!);
            if(input.Length!=entry.Bytes||System.IO.File.GetLastWriteTimeUtc(input.Name).Ticks!=entry.Modified||LocalShareFiles.SampleSha256(input)!=entry.Sample)
                throw new IOException(I18n.Diagnostic("Syncthing share file has been changed.", "83b1013375c1"));
            byte[] buffer=new byte[blockSize];long offset=0;
            while(offset<entry.Bytes)
            {
                int count=(int)Math.Min(buffer.Length,entry.Bytes-offset);
                await input.ReadExactlyAsync(buffer.AsMemory(0,count),token).ConfigureAwait(false);
                blocks.Add(new(offset,count,SHA256.HashData(buffer.AsSpan(0,count))));offset+=count;
            }
            if(entry.Bytes==0)blocks.Add(new(0,0,SHA256.HashData(Array.Empty<byte>())));
            if(input.Length!=entry.Bytes||System.IO.File.GetLastWriteTimeUtc(input.Name).Ticks!=entry.Modified)
                throw new IOException(I18n.Diagnostic("Syncthing share file was changed during indexing.", "8ebb1cd3c8b2"));
        }
        return new(name,entry.Bytes,entry.Directory,modified.ToUnixTimeSeconds(),(int)(modified.Ticks%TimeSpan.TicksPerSecond)*100,
            sequence,blockSize,vector,blocks.ToArray(),"",entry,shortId);
    }
    internal static async Task Write(Stream stream,int type,byte[] data,CancellationToken token)
    {
        if(data.Length>MaximumMessage)throw new IOException(I18n.Diagnostic("Syncthing message too big.", "20128bf7d817"));
        byte[] header=NearbyWire.Write(NearbyWire.Integer(1,type));
        byte[] head=new byte[2+header.Length+4];BinaryPrimitives.WriteUInt16BigEndian(head,(ushort)header.Length);header.CopyTo(head,2);
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(2+header.Length),(uint)data.Length);
        await stream.WriteAsync(head,token).ConfigureAwait(false);if(data.Length>0)await stream.WriteAsync(data,token).ConfigureAwait(false);
    }
    internal static async Task<(int Type,byte[] Data)> Read(Stream stream,CancellationToken token)
    {
        byte[] size=new byte[4];await stream.ReadExactlyAsync(size.AsMemory(0,2),token).ConfigureAwait(false);
        int headLength=BinaryPrimitives.ReadUInt16BigEndian(size);if(headLength>1024)throw new IOException(I18n.Diagnostic("Syncthing head is too big.", "6d981b33d5c0"));
        byte[] header=new byte[headLength];await stream.ReadExactlyAsync(header,token).ConfigureAwait(false);
        var parsed=NearbyWire.Read(header,1024);long type=parsed.Number(1,false),compression=parsed.Number(2,false);
        await stream.ReadExactlyAsync(size,token).ConfigureAwait(false);uint length=BinaryPrimitives.ReadUInt32BigEndian(size);
        if(type is <0 or >7||compression is <0 or >1||length>MaximumMessage)throw new IOException(I18n.Diagnostic("Unsupported syncthing message.", "f63b12968334"));
        byte[] data=new byte[(int)length];await stream.ReadExactlyAsync(data,token).ConfigureAwait(false);
        return ((int)type,compression==1?Lz4(data):data);
    }
    private static byte[] Lz4(byte[] data)
    {
        if(data.Length<4)throw new IOException(I18n.Diagnostic("Invalid Syncthing-LZ4 block.", "d4f829a39425"));
        uint expected=BinaryPrimitives.ReadUInt32BigEndian(data);if(expected>MaximumMessage)throw new IOException(I18n.Diagnostic("Syncthing-LZ4 block is too large.", "f6e2048146e9"));
        byte[] result=new byte[(int)expected];int input=4,output=0;
        int Extend(int size)
        {
            if(size!=15)return size;
            byte more;do{if(input>=data.Length)throw new IOException(I18n.Diagnostic("Cut-off Syncthing LZ4 block.", "6d710ce6b10d"));more=data[input++];size=checked(size+more);}
            while(more==255);return size;
        }
        while(input<data.Length)
        {
            byte token=data[input++];int literals=Extend(token>>4);
            if(literals>data.Length-input||literals>result.Length-output)throw new IOException(I18n.Diagnostic("Invalid Syncthing LZ4 length.", "fb7d0488db86"));
            data.AsSpan(input,literals).CopyTo(result.AsSpan(output));input+=literals;output+=literals;
            if(input==data.Length)break;
            if(data.Length-input<2)throw new IOException(I18n.Diagnostic("Invalid Syncthing-LZ4 distance.", "a3b4ab5635b0"));
            int distance=BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(input));input+=2;
            int match=Extend(token&15)+4;
            if(distance==0||distance>output||match>result.Length-output)throw new IOException(I18n.Diagnostic("Invalid Syncthing LZ4 copy.", "f13b78dd4563"));
            for(int i=0;i<match;i++){result[output]=result[output-distance];output++;}
        }
        if(output!=result.Length)throw new IOException(I18n.Diagnostic("Incomplete syncthing LZ4 block.", "4a4c2614a99f"));return result;
    }
}
