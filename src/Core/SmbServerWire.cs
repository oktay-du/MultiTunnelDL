using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal static class SmbServerWire
{
    internal const uint InvalidParameter=0xc000000d,AccessDenied=0xc0000022,NameNotFound=0xc0000034,NameCollision=0xc0000035,
        PathNotFound=0xc000003a,NotSupported=0xc00000bb,LogonFailure=0xc000006d,BadNetworkName=0xc00000cc,FileClosed=0xc0000128,
        NotDirectory=0xc0000103,IsDirectory=0xc00000ba,DiskFull=0xc000007f,SharingViolation=0xc0000043,BufferTooSmall=0xc0000023,
        BufferOverflow=0x80000005,RelatedFailure=0xc000041d;
    internal const ushort Echo=13,QueryInfo=16;
    private static readonly UnicodeEncoding Utf16=new(false,false,true);
    internal sealed record Negotiated(ushort Dialect,ushort Cipher,byte[] Body,Guid Client,bool Multichannel);
    internal sealed record SetupRequest(byte[] Security,bool Binding);
    internal sealed record Header(ushort Command,ulong Message,ulong Session,uint Tree,uint Flags,ushort CreditCharge,ushort CreditRequest,byte[] Packet);
    internal sealed record Result(uint Status,byte[] Body,byte[]? FileId=null,uint? Tree=null,bool Close=false);

    internal static Header[] Parse(byte[] packet)
    {
        var result=new List<Header>();int offset=0;
        while(offset<packet.Length)
        {
            var span=packet.AsSpan(offset);
            if(result.Count>=32||span.Length<SmbWire.HeaderSize||!span[..4].SequenceEqual(new byte[]{0xfe,83,77,66})||
                SmbWire.U16(span,4)!=SmbWire.HeaderSize||SmbWire.U16(span,10)!=0)
                throw SmbWire.Invalid();
            uint flags=SmbWire.U32(span,16),next=SmbWire.U32(span,20);
            if((flags&3)!=0||(flags&4)!=0&&result.Count==0||
                next!=0&&(next<64||next>=span.Length||(next&7)!=0))throw SmbWire.Invalid();
            int length=next==0?span.Length:(int)next;
            result.Add(new(SmbWire.U16(span,12),SmbWire.U64(span,24),SmbWire.U64(span,40),SmbWire.U32(span,36),flags,
                SmbWire.U16(span,6),SmbWire.U16(span,14),span[..length].ToArray()));
            offset+=length;
        }
        return result.ToArray();
    }
    internal static byte[] Response(Header request,Result result,ulong session,uint tree)
    {
        byte[] output=new byte[SmbWire.HeaderSize+result.Body.Length];
        output[0]=0xfe;"SMB"u8.CopyTo(output.AsSpan(1));
        SmbWire.U16(output,4,64);SmbWire.U16(output,6,request.CreditCharge);
        SmbWire.U32(output,8,result.Status);SmbWire.U16(output,12,request.Command);
        SmbWire.U16(output,14,(ushort)Math.Clamp((int)request.CreditRequest,1,16));
        SmbWire.U32(output,16,1|(request.Flags&4));SmbWire.U64(output,24,request.Message);
        SmbWire.U32(output,36,result.Tree??tree);SmbWire.U64(output,40,session);result.Body.CopyTo(output,64);
        return output;
    }
    internal static Result Error(uint status)
    {byte[] body=new byte[9];SmbWire.U16(body,0,9);return new(status,body);}
    internal static Result Success(int length,ushort structure)
    {byte[] body=new byte[length];SmbWire.U16(body,0,structure);return new(0,body);}
    internal static byte[] Body(Header request,int length,ushort structure)
    {
        if(request.Packet.Length<64+length||SmbWire.U16(request.Packet,64)!=structure)throw SmbWire.Invalid();
        return request.Packet[64..];
    }
    internal static string Name(byte[] packet,uint offset,uint length)
    {
        if(length%2!=0)throw SmbWire.Invalid();
        try{return Utf16.GetString(SmbWire.Buffer(packet,offset,length,4096));}
        catch(DecoderFallbackException error){throw new IOException(I18n.Diagnostic("Invalid SMB filename.", "98e552d82c42"),error);}
    }
    private static byte[] Context(ushort type,byte[] data)
    {
        byte[] output=new byte[SmbWire.Align(data.Length+8)];
        SmbWire.U16(output,0,type);SmbWire.U16(output,2,(ushort)data.Length);data.CopyTo(output,8);return output;
    }
    internal static Negotiated Negotiate(Header request,Guid server,bool requireEncryption,bool allowLegacy,bool multichannel=false,string mechanism=SmbSpnego.Ntlm)
    {
        byte[] body=Body(request,36,36);
        int count=SmbWire.U16(body,2);
        if(count is <1 or >64||36+count*2>body.Length||(SmbWire.U16(body,4)&1)==0)throw SmbWire.Invalid();
        ushort[] offered=new ushort[count];
        for(int index=0;index<count;index++)offered[index]=SmbWire.U16(body,36+index*2);
        ushort[] preference=allowLegacy&&!requireEncryption?[0x0311,0x0302,0x0300,0x0210,0x0202]:[0x0311,0x0302,0x0300];
        ushort dialect=preference.FirstOrDefault(offered.Contains);
        if(dialect==0)throw new IOException(I18n.Diagnostic("The SMB counterpart does not offer a permitted dialect.", "9282ea0cfddb"));
        Guid client=new(body.AsSpan(12,16));
        bool channels=multichannel&&dialect>=0x0300&&client!=Guid.Empty&&(SmbWire.U32(body,8)&8)!=0;
        ushort cipher=dialect>=0x0300&&(SmbWire.U32(body,8)&0x40)!=0?(ushort)1:(ushort)0;
        var contexts=new List<byte[]>();
        if(dialect==0x0311)
        {
            int contextsCount=SmbWire.U16(body,32);uint offset=SmbWire.U32(body,28);
            if(contextsCount is <1 or >32||offset<64+36+count*2||offset>request.Packet.Length||(offset&7)!=0)
                throw SmbWire.Invalid();
            var seen=new HashSet<ushort>();
            bool hashing=false;
            cipher=0;
            for(int index=0;index<contextsCount;index++)
            {
                if(offset>request.Packet.Length-8)throw SmbWire.Invalid();
                ushort type=SmbWire.U16(request.Packet,(int)offset),length=SmbWire.U16(request.Packet,(int)offset+2);
                var data=SmbWire.Buffer(request.Packet,offset+8,length,65535);
                if(!seen.Add(type))throw SmbWire.Invalid();
                if(type==1)
                {
                    if(data.Length<6)throw SmbWire.Invalid();
                    int hashes=SmbWire.U16(data,0),salt=SmbWire.U16(data,2);
                    if(hashes is <1 or >16||4+hashes*2+salt!=data.Length)throw SmbWire.Invalid();
                    hashing=Enumerable.Range(0,hashes).Any(item=>SmbWire.U16(data,4+item*2)==1);
                }
                else if(type is 2 or 8)
                {
                    if(data.Length<4)throw SmbWire.Invalid();
                    int algorithms=SmbWire.U16(data,0);
                    if(algorithms is <1 or >16||2+algorithms*2!=data.Length)throw SmbWire.Invalid();
                    ushort[] values=Enumerable.Range(0,algorithms).Select(item=>SmbWire.U16(data,2+item*2)).ToArray();
                    if(type==2)cipher=values.Contains((ushort)2)?(ushort)2:values.Contains((ushort)1)?(ushort)1:(ushort)0;
                    else if(!values.Contains((ushort)1))throw new IOException("SMB counterpart does not support AES-CMAC signature.");
                }
                offset+=(uint)SmbWire.Align(8+length);
            }
            if(!hashing)throw new IOException(I18n.Diagnostic("SMB counterpart does not support SHA-512 pre-authentication.", "4322d7137616"));
            byte[] preauth=new byte[38];SmbWire.U16(preauth,0,1);SmbWire.U16(preauth,2,32);
            SmbWire.U16(preauth,4,1);RandomNumberGenerator.Fill(preauth.AsSpan(6));contexts.Add(Context(1,preauth));
            if(cipher!=0)
            {
                byte[] encryption=new byte[4];SmbWire.U16(encryption,0,1);SmbWire.U16(encryption,2,cipher);contexts.Add(Context(2,encryption));
            }
            if(seen.Contains(8))contexts.Add(Context(8,[1,0,1,0]));
        }
        if(requireEncryption&&cipher==0)throw new IOException(I18n.Diagnostic("SMB counterpart does not support required SMB3 encryption.", "17f6ba6367b5"));
        byte[] security=SmbSpnego.ServerOffer(mechanism);
        int contextOffset=SmbWire.Align(128+security.Length);
        byte[] response=new byte[contexts.Count==0?64+security.Length:contextOffset-64+contexts.Sum(value=>value.Length)];
        SmbWire.U16(response,0,65);SmbWire.U16(response,2,3);SmbWire.U16(response,4,dialect);
        SmbWire.U16(response,6,(ushort)contexts.Count);server.ToByteArray().CopyTo(response,8);
        SmbWire.U32(response,24,(cipher==0?0U:0x40U)|(channels?8U:0));
        SmbWire.U32(response,28,SmbWire.Chunk);SmbWire.U32(response,32,SmbWire.Chunk);SmbWire.U32(response,36,SmbWire.Chunk);
        ulong time=(ulong)DateTime.UtcNow.ToFileTimeUtc();SmbWire.U64(response,40,time);SmbWire.U64(response,48,time);
        SmbWire.U16(response,56,128);SmbWire.U16(response,58,(ushort)security.Length);security.CopyTo(response,64);
        if(contexts.Count>0)
        {
            SmbWire.U32(response,60,(uint)contextOffset);int index=contextOffset-64;
            foreach(byte[] context in contexts){context.CopyTo(response,index);index+=context.Length;}
        }
        return new(dialect,cipher,response,client,channels);
    }
    internal static SetupRequest Setup(Header request)
    {
        byte[] body=Body(request,24,25);
        if(body[2]>1||SmbWire.U64(body,16)!=0)throw new IOException(I18n.Diagnostic("SMB re-registration is not supported.", "962bb7e35039"));
        return new(SmbWire.Buffer(request.Packet,SmbWire.U16(body,12),SmbWire.U16(body,14),65535),body[2]==1);
    }
    internal static byte[] SetupToken(Header request)
    {
        var setup=Setup(request);
        if(setup.Binding)throw new IOException(I18n.Diagnostic("SMB session binding was not released.", "bb6862a19616"));
        return setup.Security;
    }
    internal static byte[] SetupResponse(byte[] security,bool encryption)
    {
        byte[] body=new byte[8+security.Length];SmbWire.U16(body,0,9);SmbWire.U16(body,2,encryption?(ushort)4:(ushort)0);
        if(security.Length>0){SmbWire.U16(body,4,72);SmbWire.U16(body,6,(ushort)security.Length);security.CopyTo(body,8);}
        return body;
    }
    internal static Result InterfaceInformation(Header request,LocalLinkAdapter[] interfaces)
    {
        const uint code=0x001401fc;
        byte[] body=Body(request,56,57);
        if(body.AsSpan(8,16).IndexOfAnyExcept((byte)255)>=0||SmbWire.U32(body,28)!=0||SmbWire.U32(body,48)!=1)
            return Error(InvalidParameter);
        if(interfaces.Length==0)return Error(NotSupported);
        int size=checked(interfaces.Length*152);
        if(SmbWire.U32(body,44)<size)return Error(BufferTooSmall);
        OfflineTestGuard.RequireLive();
        var speeds=NetworkInterface.GetAllNetworkInterfaces().ToDictionary(adapter=>adapter.Id,adapter=>Math.Max(0L,adapter.Speed));
        byte[] output=new byte[48+size];
        SmbWire.U16(output,0,49);SmbWire.U32(output,4,code);output.AsSpan(8,16).Fill(255);
        SmbWire.U32(output,24,112);SmbWire.U32(output,32,112);SmbWire.U32(output,36,(uint)size);
        for(int i=0;i<interfaces.Length;i++)
        {
            var adapter=interfaces[i];var address=IPAddress.Parse(adapter.Address);
            int offset=48+i*152;
            SmbWire.U32(output,offset,i==interfaces.Length-1?0U:152U);
            SmbWire.U32(output,offset+4,(uint)adapter.InterfaceIndex);
            SmbWire.U64(output,offset+16,(ulong)speeds.GetValueOrDefault(adapter.Id));
            bool ipv6=address.AddressFamily==AddressFamily.InterNetworkV6;
            SmbWire.U16(output,offset+24,ipv6?(ushort)23:(ushort)2);
            address.GetAddressBytes().CopyTo(output,offset+(ipv6?32:28));
            if(ipv6)SmbWire.U32(output,offset+48,(uint)address.ScopeId);
        }
        return new(0,output);
    }
    internal static ulong FileTime(long ticks)
    {
        if(ticks<=0)return (ulong)DateTime.UtcNow.ToFileTimeUtc();
        try{return (ulong)new DateTime(ticks,DateTimeKind.Utc).ToFileTimeUtc();}
        catch(ArgumentOutOfRangeException){return 0;}
    }
    internal static uint Attributes(WebDavLocalEntry entry)=>entry.Directory?0x10U:0x80U;
    internal static ulong Allocation(long bytes)=>(ulong)((bytes+4095)&~4095L);
    internal static void FileAttributes(byte[] output,int offset,WebDavLocalEntry entry)
    {
        ulong time=FileTime(entry.Modified);
        for(int index=0;index<4;index++)SmbWire.U64(output,offset+index*8,time);
        SmbWire.U64(output,offset+32,Allocation(entry.Bytes));SmbWire.U64(output,offset+40,(ulong)entry.Bytes);
        SmbWire.U32(output,offset+48,Attributes(entry));
    }
    internal static byte[] Opened(WebDavLocalEntry entry,byte[] id,bool created)
    {
        byte[] body=new byte[88];SmbWire.U16(body,0,89);SmbWire.U32(body,4,created?2U:1U);
        FileAttributes(body,8,entry);id.CopyTo(body,64);return body;
    }
    internal static byte[] Closed(WebDavLocalEntry entry)
    {
        byte[] body=new byte[60];SmbWire.U16(body,0,60);SmbWire.U16(body,2,1);FileAttributes(body,8,entry);return body;
    }
    internal static byte[] DirectoryEntry(WebDavLocalEntry entry,string name,byte informationClass,uint index,ulong stableId)
    {
        int fixedSize=informationClass switch{1=>64,2=>68,3=>94,12=>12,37=>104,38=>80,60=>88,_=>0};
        if(fixedSize==0)throw new NotSupportedException(I18n.Diagnostic("SMB directory information class is not supported.", "59c743aa2f68"));
        byte[] bytes=Encoding.Unicode.GetBytes(name),output=new byte[SmbWire.Align(fixedSize+bytes.Length)];
        SmbWire.U32(output,4,index);
        if(informationClass==12)SmbWire.U32(output,8,(uint)bytes.Length);
        else
        {
            ulong time=FileTime(entry.Modified);
            for(int i=0;i<4;i++)SmbWire.U64(output,8+i*8,time);
            SmbWire.U64(output,40,(ulong)entry.Bytes);SmbWire.U64(output,48,Allocation(entry.Bytes));
            SmbWire.U32(output,56,Attributes(entry));SmbWire.U32(output,60,(uint)bytes.Length);
            if(informationClass==37)SmbWire.U64(output,96,stableId);
            else if(informationClass==38)SmbWire.U64(output,72,stableId);
            else if(informationClass==60)SmbWire.U64(output,72,stableId);
        }
        bytes.CopyTo(output,fixedSize);return output;
    }
    internal static byte[] BufferResponse(byte[] data)
    {
        byte[] body=new byte[8+data.Length];SmbWire.U16(body,0,9);SmbWire.U16(body,2,72);SmbWire.U32(body,4,(uint)data.Length);
        data.CopyTo(body,8);return body;
    }
    internal static byte[] Join(IReadOnlyList<byte[]> segments)
    {
        using var output=new MemoryStream();
        for(int index=0;index<segments.Count;index++)
        {
            byte[] segment=segments[index];
            output.Write(segment);
            if(index<segments.Count-1)
            {
                int padding=SmbWire.Align(segment.Length)-segment.Length;
                if(padding>0)output.Write(new byte[padding]);
            }
        }
        if(output.Length>SmbWire.Limit-52)throw new IOException(I18n.Diagnostic("SMB response exceeds the packet limit.", "64da74d2c9aa"));
        return output.ToArray();
    }
}
