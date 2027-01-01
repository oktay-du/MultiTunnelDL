using System.Buffers.Binary;

namespace MultiTunnelDL.Core;

internal static class OncRpcServer
{
    internal const int Maximum=1024*1024;
    internal sealed record Call(uint Xid,uint Program,uint Version,uint Procedure,RpcIdentity? Identity,XdrReader Arguments);
    internal sealed class AuthException:IOException{}
    internal static Call Parse(byte[] packet)
    {
        var reader=new XdrReader(packet);
        uint xid=reader.UInt();
        if(reader.UInt()!=0||reader.UInt()!=2)throw new IOException(I18n.Diagnostic("Invalid ONC-RPC request.", "5fa7f9a87841"));
        uint program=reader.UInt(),version=reader.UInt(),procedure=reader.UInt();
        uint flavor=reader.UInt();byte[] credential=reader.Opaque(400);
        RpcIdentity? identity=null;
        if(flavor==1)
        {
            var auth=new XdrReader(credential);
            _=auth.UInt();_=auth.String(255);
            uint uid=auth.UInt(),gid=auth.UInt(),count=auth.UInt();
            if(count>16)throw new AuthException();
            uint[] groups=new uint[count];for(int index=0;index<groups.Length;index++)groups[index]=auth.UInt();
            if(auth.Remaining!=0)throw new AuthException();
            identity=new(uid,gid,groups);
        }
        else if(flavor!=0||credential.Length!=0)throw new AuthException();
        if(reader.UInt()!=0||reader.Opaque(400).Length!=0)throw new AuthException();
        return new(xid,program,version,procedure,identity,reader);
    }
    internal static byte[] Accepted(uint xid,XdrWriter result)=>new XdrWriter().UInt(xid).UInt(1).UInt(0).UInt(0).Opaque([]).UInt(0)
        .Raw(result.Bytes()).Bytes();
    internal static byte[] Error(uint xid,uint status,uint lowest=0,uint highest=0)
    {
        var reply=new XdrWriter().UInt(xid).UInt(1).UInt(0).UInt(0).Opaque([]).UInt(status);
        if(status==2)reply.UInt(lowest).UInt(highest);
        return reply.Bytes();
    }
    internal static byte[] Denied(uint xid,uint status=1)=>new XdrWriter().UInt(xid).UInt(1).UInt(1).UInt(1).UInt(status).Bytes();
    internal static async Task<byte[]> Receive(Stream stream,CancellationToken token,int minimum=24)
    {
        byte[] marker=new byte[4];using var data=new MemoryStream();
        for(int fragment=0;fragment<64;fragment++)
        {
            await stream.ReadExactlyAsync(marker,token).ConfigureAwait(false);
            uint record=BinaryPrimitives.ReadUInt32BigEndian(marker),length=record&0x7fffffff;
            if(length>Maximum-data.Length)throw new IOException(I18n.Diagnostic("ONC-RPC request is too large.", "2c18f379af1e"));
            byte[] part=new byte[(int)length];await stream.ReadExactlyAsync(part,token).ConfigureAwait(false);data.Write(part);
            if((record&0x80000000)!=0)
            {
                if(data.Length<minimum)throw new IOException(I18n.Diagnostic("ONC-RPC data is incomplete.", "aa3e6249f08a"));
                return data.ToArray();
            }
        }
        throw new IOException(I18n.Diagnostic("ONC-RPC request is too fragmented.", "ec781bbdcdf7"));
    }
    internal static async Task Send(Stream stream,byte[] response,CancellationToken token)
    {
        if(response.Length>Maximum)throw new IOException(I18n.Diagnostic("ONC-RPC response is too big.", "011e9578603b"));
        byte[] marker=new byte[4];BinaryPrimitives.WriteUInt32BigEndian(marker,(uint)response.Length|0x80000000);
        await stream.WriteAsync(marker,token).ConfigureAwait(false);await stream.WriteAsync(response,token).ConfigureAwait(false);
    }
    internal static void End(XdrReader reader){if(reader.Remaining!=0)throw new IOException(I18n.Diagnostic("Unexpected XDR request data.", "1950a378e34f"));}
}
