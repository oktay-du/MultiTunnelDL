using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record AresDhtContact(string Udp,string NodeId,ushort TcpPort,byte Kind);
public sealed record AresDhtContacts(int Received,int Rejected,int Duplicates,AresDhtContact[] Nodes);
public sealed record AresDhtBootstrap(string Route,AresDhtContacts Reply)
{
    public object Summary()=>new {Reply.Received,Reply.Rejected,Reply.Duplicates,Accepted=Reply.Nodes.Length};
}
public sealed record AresDhtSources(string Route,string Sha1,string[] Candidates,int Rejected,int Duplicates)
{
    public object Summary()=>new {Accepted=Candidates.Length,Rejected,Duplicates};
}

// Ares uses its own packet family and IPv4 order. Neither eMule nodes.dat nor BitTorrent mdhtnodes.dat is compatible.
internal static class AresDht
{
    internal const int MaxSaved=200;
    private const int EntrySize=25;
    internal const string FileFormat="Ares · DHTnodes.dat";
    internal static byte[] BootstrapRequest()
    {
        var packet=new byte[27];
        packet[0]=0xe9;packet[1]=0x50;
        RandomNumberGenerator.Fill(packet.AsSpan(2,16));
        // No listener is advertised. Do not send a local address, port or persistent machine identifier.
        return packet;
    }

    internal static byte[] SourceRequest(string sha1)
    {
        if(sha1 is not {Length:40} || !sha1.All(char.IsAsciiHexDigit))
            throw new FormatException(I18n.Diagnostic("For Ares source search, a 40 hexadecimal character SHA-1 is required.", "c73d8800203f"));
        return [0xe9,0x80,..Convert.FromHexString(sha1)];
    }

    private static byte[] Payload(byte[] wire,byte opcode,int max)
    {
        if(wire.Length is <3 or >16384 || wire[1]!=opcode || wire[0] is not (0xe9 or 0xea))
            throw new InvalidDataException(I18n.Diagnostic("Unexpected Ares-DHT response type.", "4eecf1496179"));
        if(wire[0]==0xe9)
        {
            if(wire.Length>max+2)throw new InvalidDataException(I18n.Diagnostic("Ares answer too big.", "7fae02b73ad9"));
            return wire[2..];
        }
        using var raw=new MemoryStream(wire,2,wire.Length-2,false);
        using var z=new ZLibStream(raw,CompressionMode.Decompress);
        byte[] buffer=new byte[max+1];
        int length=z.ReadAtLeast(buffer,buffer.Length,false);
        if(length==0 || length>max)throw new InvalidDataException(I18n.Diagnostic("Compressed Ares response outside the bounds.", "0c8343254c6f"));
        return buffer[..length];
    }

    internal static AresDhtContacts Bootstrap(byte[] wire)
    {
        var payload=Payload(wire,0x51,2+21*EntrySize);
        if(payload.Length<2)throw new InvalidDataException(I18n.Diagnostic("Ares response without contact number.", "c117a70adced"));
        int count=BinaryPrimitives.ReadUInt16LittleEndian(payload);
        if(count is <1 or >21)throw new InvalidDataException(I18n.Diagnostic("Ares response with unexpected contact number.", "6cf44f40b3ee"));
        return DecodeContacts(payload.AsSpan(2),count);
    }

    internal static AresDhtContacts ReadNodeFile(ReadOnlySpan<byte> data)
    {
        if(data.Length<4 || BinaryPrimitives.ReadUInt32LittleEndian(data)>MaxSaved)
            throw new FormatException(I18n.Diagnostic("Unknown Ares node format or more than 200 contacts.", "02ac900ea4c8"));
        try{return DecodeContacts(data[4..],BinaryPrimitives.ReadInt32LittleEndian(data));}
        catch(InvalidDataException ex){throw new FormatException(ex.Message,ex);}
    }

    private static AresDhtContacts DecodeContacts(ReadOnlySpan<byte> records,int count)
    {
        if(records.Length!=count*EntrySize)throw new InvalidDataException(I18n.Diagnostic("The contact number and length of the Ares list do not match.", "a67f40171937"));
        var seen=new HashSet<string>(StringComparer.Ordinal);
        var identifiers=new HashSet<string>(StringComparer.Ordinal);
        var result=new List<AresDhtContact>();
        int rejected=0,duplicates=0;
        while(!records.IsEmpty)
        {
            var contact=records[..EntrySize];
            records=records[EntrySize..];
            var ip=new IPAddress(contact[16..20]);
            var udp=BinaryPrimitives.ReadUInt16LittleEndian(contact[20..]);
            var tcp=BinaryPrimitives.ReadUInt16LittleEndian(contact[22..]);
            if(!Gnutella.PublicPeer(ip,udp)||contact[24]>=4||contact[..16].IndexOfAnyExcept((byte)0)<0)
            {rejected++;continue;}
            string id=Convert.ToHexStringLower(contact[..16]);
            string endpoint=new IPEndPoint(ip,udp).ToString();
            if(seen.Contains(endpoint)||identifiers.Contains(id)){duplicates++;continue;}
            seen.Add(endpoint);identifiers.Add(id);
            result.Add(new(endpoint,id,tcp,contact[24]));
        }
        return new(count,rejected,duplicates,result.ToArray());
    }

    internal static AresDhtSources Sources(byte[] wire,string hash,string route)
    {
        var request=SourceRequest(hash);
        var payload=Payload(wire,0x81,16382);
        if(payload.Length<22 || !payload.AsSpan(0,20).SequenceEqual(request.AsSpan(2)))
            throw new InvalidDataException(I18n.Diagnostic("The Ares response does not belong to the requested file.", "ea44e0a9e10c"));
        int count=payload[21],rejected=0,duplicates=0;
        var payloadRows=payload.AsSpan(22);
        var unique=new HashSet<string>(StringComparer.Ordinal);
        var matches=new List<string>();
        for(int i=0;i<count;i++)
        {
            if(payloadRows.Length<5 || payloadRows.Length<5+payloadRows[4])
                throw new InvalidDataException(I18n.Diagnostic("Ares source incomplete.", "eb28cf26ab29"));
            var ip=new IPAddress(payloadRows[..4]);
            var info=payloadRows.Slice(5,payloadRows[4]);
            payloadRows=payloadRows[(5+info.Length)..];
            // Bytes 0..3 of info contain a LAN address. Never return or follow it or the optional server hints.
            if(info.Length<6){rejected++;continue;}
            int port=BinaryPrimitives.ReadUInt16LittleEndian(info[4..]);
            if(!Gnutella.PublicPeer(ip,port)){rejected++;continue;}
            string target=new IPEndPoint(ip,port).ToString();
            if(!unique.Add(target)){duplicates++;continue;}
            matches.Add(target);
        }
        if(!payloadRows.IsEmpty)throw new InvalidDataException(I18n.Diagnostic("Additional data after the Ares source list.", "8fc045bb61fe"));
        return new(route,hash,matches.ToArray(),rejected,duplicates);
    }
}

