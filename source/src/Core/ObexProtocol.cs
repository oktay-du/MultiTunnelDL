using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

// Bluetooth Object Push, using the packet framing and header classes of OBEX.
internal static class ObexProtocol
{
    internal const int MaximumPacket=32768;
    internal const byte Connect=0x80,Disconnect=0x81,Put=0x02,PutFinal=0x82,Abort=0xff,
        Continue=0x90,Success=0xa0,BadRequest=0xc0,Forbidden=0xc3,MethodNotAllowed=0xc5,TooLarge=0xcd;
    internal const byte Name=0x01,Type=0x42,Length=0xc3,Body=0x48,EndBody=0x49,Connection=0xcb;
    private static readonly Encoding Unicode=new UnicodeEncoding(true,false,true);
    internal sealed record Packet(byte Code,byte[] Data);
    internal sealed record Header(byte Id,byte[] Value)
    {
        internal uint Number=>Value.Length==4?BinaryPrimitives.ReadUInt32BigEndian(Value):throw Invalid();
        internal string Text
        {
            get
            {
                if(Value.Length==0)return "";
                if(Value.Length<2 || Value.Length%2!=0 || Value[^1]!=0 || Value[^2]!=0)throw Invalid();
                try
                {
                    string text=Unicode.GetString(Value,0,Value.Length-2);
                    if(text.Contains('\0'))throw Invalid();return text;
                }
                catch(DecoderFallbackException){throw Invalid();}
            }
        }
        internal string Mime
        {
            get
            {
                if(Value.Length is <2 or >128 || Value[^1]!=0 || Value.Take(Value.Length-1).Any(value=>value is <32 or >126))throw Invalid();
                return Encoding.ASCII.GetString(Value,0,Value.Length-1);
            }
        }
    }
    internal static IOException Invalid()=>new("Invalid OBEX package.");
    internal static async Task<Packet> Read(Stream stream,int maximum,CancellationToken token)
    {
        byte[] header=new byte[3];await stream.ReadExactlyAsync(header,token).ConfigureAwait(false);
        int count=BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(1));
        if(count<3 || count>maximum)throw Invalid();
        byte[] data=new byte[count-3];await stream.ReadExactlyAsync(data,token).ConfigureAwait(false);return new(header[0],data);
    }
    internal static async Task Write(Stream stream,byte code,int maximum,CancellationToken token,params byte[][] fields)
    {
        int total=3+fields.Sum(field=>field.Length);
        if(total>maximum || total>ushort.MaxValue)throw Invalid();
        byte[] packet=new byte[total];packet[0]=code;BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(1),(ushort)total);
        int offset=3;foreach(var field in fields){field.CopyTo(packet,offset);offset+=field.Length;}
        await stream.WriteAsync(packet,token).ConfigureAwait(false);await stream.FlushAsync(token).ConfigureAwait(false);
    }
    internal static byte[] ConnectFields(int size)
    {
        var data=new byte[]{0x10,0,0,0};
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2),(ushort)size);return data;
    }
    internal static int ConnectMaximum(Packet packet)
    {
        if(packet.Data.Length<4 || (packet.Data[0]>>4)!=1 || packet.Data[1]!=0)throw Invalid();
        int size=BinaryPrimitives.ReadUInt16BigEndian(packet.Data.AsSpan(2));
        if(size<255)throw Invalid();return size;
    }
    internal static Header[] Parse(byte[] data,int offset=0)
    {
        var result=new List<Header>();var seen=new HashSet<byte>();
        while(offset<data.Length)
        {
            if(result.Count>=64)throw Invalid();
            byte id=data[offset++];int type=id>>6,length;
            if(type<=1)
            {
                if(data.Length-offset<2)throw Invalid();
                length=BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset))-3;offset+=2;
            }
            else length=type==2?1:4;
            if(length<0 || length>data.Length-offset || id is not (Body or EndBody) && !seen.Add(id))throw Invalid();
            result.Add(new(id,data.AsSpan(offset,length).ToArray()));offset+=length;
            if(id==EndBody && offset!=data.Length)throw Invalid();
        }
        return result.ToArray();
    }
    internal static byte[] Octets(byte id,byte[] data)
    {
        if(data.Length>65532 || id>>6>1)throw Invalid();var field=new byte[data.Length+3];
        field[0]=id;BinaryPrimitives.WriteUInt16BigEndian(field.AsSpan(1),(ushort)field.Length);data.CopyTo(field,3);return field;
    }
    internal static byte[] Filename(string value)=>Octets(Name,Unicode.GetBytes(LocalSendProtocol.FileName(value)+"\0"));
    internal static byte[] MediaType(string value)
    {
        if(value.Length is <1 or >120 || value.Any(item=>item<32 || item>126))throw Invalid();
        return Octets(Type,Encoding.ASCII.GetBytes(value+"\0"));
    }
    internal static byte[] Number(byte id,uint value)
    {
        if(id>>6!=3)throw Invalid();
        var field=new byte[5];field[0]=id;BinaryPrimitives.WriteUInt32BigEndian(field.AsSpan(1),value);return field;
    }
}

internal sealed class ObexSender(Stream stream,Func<bool> allowed):IAsyncDisposable
{
    private int maximum=ObexProtocol.MaximumPacket;
    private byte[] connection=[];
    private bool connected;
    private void Permit(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();if(!allowed())throw new IOException(I18n.Diagnostic("Bluetooth OBEX release has been revoked.", "6d9ea1ebc0f1"));
    }
    internal async Task Connect(CancellationToken token)
    {
        Permit(token);using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(30));
        await ObexProtocol.Write(stream,ObexProtocol.Connect,maximum,deadline.Token,ObexProtocol.ConnectFields(maximum)).ConfigureAwait(false);
        var response=await ObexProtocol.Read(stream,maximum,deadline.Token).ConfigureAwait(false);
        if(response.Code!=ObexProtocol.Success)throw new IOException($"{I18n.Diagnostic("Bluetooth device has rejected the OBEX session (0x)", "0558d1a25868")}{response.Code:X2}).");
        maximum=Math.Min(maximum,ObexProtocol.ConnectMaximum(response));
        var headers=ObexProtocol.Parse(response.Data,4);
        if(headers.Any(header=>header.Id is 0x4d or 0x4e))throw new IOException(I18n.Diagnostic("The Bluetooth OBEX service requires an additional password login.", "24503aba9dc1"));
        if(headers.FirstOrDefault(header=>header.Id==ObexProtocol.Connection) is {} id)
            connection=ObexProtocol.Number(ObexProtocol.Connection,id.Number);
        connected=true;
    }
    internal async Task<bool> Put(string name,long length,Stream source,Action<long> progress,CancellationToken token)
    {
        if(!connected || length is <0 or >uint.MaxValue || source.Length!=length)throw ObexProtocol.Invalid();
        Permit(token);
        using(var consent=CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            consent.CancelAfter(TimeSpan.FromSeconds(120));
            await ObexProtocol.Write(stream,ObexProtocol.Put,maximum,consent.Token,connection,ObexProtocol.Filename(name),
                ObexProtocol.MediaType(LocalSendProtocol.FileType(name)),ObexProtocol.Number(ObexProtocol.Length,(uint)length)).ConfigureAwait(false);
            var response=await ObexProtocol.Read(stream,ObexProtocol.MaximumPacket,consent.Token).ConfigureAwait(false);
            if(response.Code==ObexProtocol.Forbidden || response.Code==0xc1)return false;
            if(response.Code!=ObexProtocol.Continue)throw new IOException($"{I18n.Diagnostic("Bluetooth device has rejected the file offer (0x)", "b4b40c46de97")}{response.Code:X2}).");
        }
        long offset=0;var buffer=new byte[maximum-6-connection.Length];
        do
        {
            Permit(token);
            using var idle=CancellationTokenSource.CreateLinkedTokenSource(token);idle.CancelAfter(TimeSpan.FromSeconds(45));
            int count=(int)Math.Min(buffer.Length,length-offset);
            await source.ReadExactlyAsync(buffer.AsMemory(0,count),idle.Token).ConfigureAwait(false);
            bool final=offset+count==length;
            await ObexProtocol.Write(stream,final?ObexProtocol.PutFinal:ObexProtocol.Put,maximum,idle.Token,connection,
                ObexProtocol.Octets(final?ObexProtocol.EndBody:ObexProtocol.Body,buffer.AsSpan(0,count).ToArray())).ConfigureAwait(false);
            var response=await ObexProtocol.Read(stream,ObexProtocol.MaximumPacket,idle.Token).ConfigureAwait(false);
            if(response.Code==ObexProtocol.Forbidden || response.Code==0xc1)return false;
            if(response.Code!=(final?ObexProtocol.Success:ObexProtocol.Continue))
                throw new IOException($"{I18n.Diagnostic("Bluetooth device did not confirm the file area (0x)", "fd6b52620eda")}{response.Code:X2}).");
            offset+=count;progress(offset);
        }while(offset<length);
        return true;
    }
    public async ValueTask DisposeAsync()
    {
        if(connected && allowed())
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                await ObexProtocol.Write(stream,ObexProtocol.Disconnect,maximum,deadline.Token,connection).ConfigureAwait(false);
                _=await ObexProtocol.Read(stream,ObexProtocol.MaximumPacket,deadline.Token).ConfigureAwait(false);
            }
            catch(Exception error)when(error is IOException or OperationCanceledException or ObjectDisposedException){}
        }
        stream.Dispose();
    }
}
