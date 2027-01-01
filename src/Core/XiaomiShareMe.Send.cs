using System.Formats.Asn1;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal static partial class XiaomiShareMe
{
    internal sealed record RemoteQr(string Name,string Address,int Port,string Ssid,string Password)
    {public override string ToString()=>Name;}
    internal static RemoteQr ReadQr(string value)
    {
        if(string.IsNullOrWhiteSpace(value)||value.Length>16384)throw new FormatException(I18n.Diagnostic("Check ShareMe QR content.", "298979b2a92f"));
        using var root=Object(Convert.FromBase64String(value.Trim()));
        using var connection=Object(Convert.FromBase64String(Text(root.RootElement,"ap")));
        string address=Text(connection.RootElement,"ip"),ssid=Text(connection.RootElement,"ss"),password=Text(connection.RootElement,"pd");
        int port=Integer(connection.RootElement,"pt",-1);
        if(!IPAddress.TryParse(address,out var ip)||!LocalLink.Private(ip)||ip.AddressFamily!=AddressFamily.InterNetwork||
            port is <1 or >65535||ssid.Length>64||password.Length>128||ssid.Any(char.IsControl)||password.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("The ShareMe QR code does not contain a valid local counterpart.", "61c9ce7abf24"));
        return new(TvLibrary.Title(Text(root.RootElement,"nm"),60),ip.ToString(),port,ssid,password);
    }
    // RFC 3526 group 14. The ShareMe QR control channel uses PKCS#3 public
    // keys and the leading eight octets of the padded DH secret for legacy DES.
    private static readonly BigInteger SendPrime=new(Convert.FromHexString(
        "FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD129024E088A67CC74020BBEA63B139B225"+
        "14A08798E3404DDEF9519B3CD3A431B302B0A6DF25F14374FE1356D6D51C245E485B576625E7EC6"+
        "F44C42E9A637ED6B0BFF5CB6F406B7EDEE386BFB5A899FA5AE9F24117C4B1FE649286651ECE45B"+
        "3DC2007CB8A163BF0598DA48361C55D39A69163FA8FD24CF5F83655D23DCA3AD961C62F356208"+
        "552BB9ED529077096966D670C354E4ABC9804F1746C08CA18217C32905E462E36CE3BE39E772C18"+
        "0E86039B2783A2EC07A28FB5C55DF06F4C52C9DE2BCBF6955817183995497CEA956AE515D226189"+
        "8FA051015728E5A8AACAA68FFFFFFFFFFFFFFFF"),true,true);
    private sealed class SenderDh
    {
        private BigInteger exponent;
        internal SenderDh()
        {
            byte[] random=RandomNumberGenerator.GetBytes(40);
            try{exponent=new BigInteger(random,true,true)+2;}
            finally{CryptographicOperations.ZeroMemory(random);}
        }
        internal string Public()
        {
            var value=new AsnWriter(AsnEncodingRules.DER);value.WriteInteger(BigInteger.ModPow(2,exponent,SendPrime));
            var writer=new AsnWriter(AsnEncodingRules.DER);
            using(writer.PushSequence())
            {
                using(writer.PushSequence())
                {
                    writer.WriteObjectIdentifier(DhOid);
                    using(writer.PushSequence()){writer.WriteInteger(SendPrime);writer.WriteInteger(2);}
                }
                writer.WriteBitString(value.Encode());
            }
            return Convert.ToBase64String(writer.Encode());
        }
        internal byte[] Complete(string encoded)
        {
            if(encoded.Length>4096||exponent.IsZero)throw new CryptographicException(I18n.Diagnostic("Invalid ShareMe key answer.", "a06575f0593b"));
            var envelope=new AsnReader(Convert.FromBase64String(encoded),AsnEncodingRules.DER);
            var outer=envelope.ReadSequence();var algorithm=outer.ReadSequence();
            if(algorithm.ReadObjectIdentifier()!=DhOid)throw new CryptographicException(I18n.Diagnostic("Invalid ShareMe key group.", "885a13acefe2"));
            var parameters=algorithm.ReadSequence();
            if(parameters.ReadInteger()!=SendPrime||parameters.ReadInteger()!=2)throw new CryptographicException(I18n.Diagnostic("ShareMe counterpart changed the key group.", "2d159d06b4ad"));
            if(parameters.HasData)_=parameters.ReadInteger();
            parameters.ThrowIfNotEmpty();algorithm.ThrowIfNotEmpty();
            var reader=new AsnReader(outer.ReadBitString(out int unused),AsnEncodingRules.DER);BigInteger y=reader.ReadInteger();
            reader.ThrowIfNotEmpty();outer.ThrowIfNotEmpty();envelope.ThrowIfNotEmpty();
            if(unused!=0||y<2||y>SendPrime-2||BigInteger.ModPow(y,(SendPrime-1)/2,SendPrime)!=1)
                throw new CryptographicException(I18n.Diagnostic("Invalid ShareMe DH key.", "67ee03699024"));
            BigInteger shared=BigInteger.ModPow(y,exponent,SendPrime);exponent=BigInteger.Zero;
            if(shared<2||shared>=SendPrime-1)throw new CryptographicException(I18n.Diagnostic("Invalid ShareMe key exchange.", "782c3f700c8a"));
            byte[] raw=shared.ToByteArray(true,true),padded=new byte[256];
            try{raw.CopyTo(padded,padded.Length-raw.Length);return padded[..8];}
            finally{CryptographicOperations.ZeroMemory(raw);CryptographicOperations.ZeroMemory(padded);}
        }
    }
    internal sealed record SendSource(string Id,string Name,long Bytes,string Md5,string Sha256,FileStream Input);
    private sealed class Served(SendSource file,string path)
    {
        internal readonly SendSource File=file;
        internal readonly string Path=path;
        internal readonly List<(long First,long End)> Coverage=[];
        internal bool EmptyServed;
        internal long Covered=>Coverage.Sum(part=>part.End-part.First);
        internal bool Complete=>File.Bytes==0?EmptyServed:Covered==File.Bytes;
        internal void Mark(long offset,long count)
        {
            if(File.Bytes==0){EmptyServed=true;return;}
            if(count==0)return;
            (long First,long End) range=(offset,offset+count);
            int index=0;
            while(index<Coverage.Count&&Coverage[index].End<range.First)index++;
            while(index<Coverage.Count&&Coverage[index].First<=range.End)
            {
                range=(Math.Min(range.First,Coverage[index].First),Math.Max(range.End,Coverage[index].End));Coverage.RemoveAt(index);
            }
            if(Coverage.Count>=4096)throw new IOException(I18n.Diagnostic("Too many ShareMe sub-areas.", "3e9102db091c"));
            Coverage.Insert(index,range);
        }
    }
    private static (long First,long End)? SendRange(string? range,long bytes)
    {
        if(range==null)return (0,bytes);
        if(bytes==0||!range.StartsWith("bytes=",StringComparison.OrdinalIgnoreCase)||range.Contains(','))return null;
        string[] values=range[6..].Split('-');
        if(values.Length!=2)return null;
        bool Parse(string text,out long value)=>long.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out value);
        long first,last;
        if(values[0].Length==0)
        {
            if(!Parse(values[1],out long suffix)||suffix<=0)return null;
            return (Math.Max(0,bytes-suffix),bytes);
        }
        if(!Parse(values[0],out first)||first>=bytes)return null;
        if(values[1].Length==0)return (first,bytes);
        if(!Parse(values[1],out last)||last<first)return null;
        return (first,Math.Min(bytes-1,last)+1);
    }
    private static async Task SendHttp(Stream stream,Served[] files,Action<string,long,bool> progress,CancellationToken token)
    {
        using var opening=CancellationTokenSource.CreateLinkedTokenSource(token);opening.CancelAfter(TimeSpan.FromSeconds(20));
        byte[] first=new byte[1];await stream.ReadExactlyAsync(first,opening.Token).ConfigureAwait(false);
        string header=await AppGateway.ReadHeader(stream,first[0],opening.Token).ConfigureAwait(false);
        string[] rows=header.Split("\r\n");string[] request=rows[0].Split(' ',StringSplitOptions.RemoveEmptyEntries);
        async Task Response(string value)=>await HuaweiShareWire.Write(stream,Encoding.ASCII.GetBytes(value),opening.Token).ConfigureAwait(false);
        if(request.Length!=3||request[0] is not ("GET" or "HEAD")||request[2] is not ("HTTP/1.0" or "HTTP/1.1"))
        {await Response("HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");return;}
        var file=files.SingleOrDefault(value=>value.Path==request[1]);
        if(file==null){await Response("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");return;}
        var fields=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(string row in rows.Skip(1).Where(value=>value.Length!=0))
        {
            int colon=row.IndexOf(':');
            if(colon<=0||!fields.TryAdd(row[..colon].Trim(),row[(colon+1)..].Trim()))throw new IOException(I18n.Diagnostic("Invalid ShareMe HTTP request.", "8611c24984fc"));
        }
        if(fields.ContainsKey("Transfer-Encoding")||fields.GetValueOrDefault("Content-Length","0")!="0")throw new IOException(I18n.Diagnostic("ShareMe expects a request without content.", "1f24547069fd"));
        string? range=fields.GetValueOrDefault("Range");
        if(SendRange(range,file.File.Bytes) is not {} selected)
        {await Response($"HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */{file.File.Bytes}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");return;}
        long length=selected.End-selected.First;
        string status=range==null?"200 OK":"206 Partial Content";
        await Response($"HTTP/1.1 {status}\r\nContent-Type: application/octet-stream\r\nContent-Length: {length}\r\nAccept-Ranges: bytes\r\n"+
            (range==null?"":$"Content-Range: bytes {selected.First}-{selected.End-1}/{file.File.Bytes}\r\n")+"Connection: close\r\n\r\n");
        if(request[0]=="HEAD")return;
        byte[] buffer=new byte[65536];long position=selected.First;
        while(position<selected.End)
        {
            using var idle=CancellationTokenSource.CreateLinkedTokenSource(token);idle.CancelAfter(TimeSpan.FromSeconds(60));
            int count=await RandomAccess.ReadAsync(file.File.Input.SafeFileHandle,buffer.AsMemory(0,(int)Math.Min(buffer.Length,selected.End-position)),
                position,idle.Token).ConfigureAwait(false);
            if(count==0)throw new IOException(I18n.Diagnostic("ShareMe file has been modified.", "b2d695bd0d6b"));
            await stream.WriteAsync(buffer.AsMemory(0,count),idle.Token).ConfigureAwait(false);
            file.Mark(position,count);position+=count;progress(file.File.Id,file.Covered,false);
        }
        await stream.FlushAsync(token).ConfigureAwait(false);
        if(file.File.Bytes==0)file.Mark(0,0);
        progress(file.File.Id,file.Covered,file.Complete);
    }
    internal static async Task Send(LocalLink link,IPAddress peer,int port,string name,SendSource[] sources,
        Action<string> phase,Action<string,long,bool> progress,CancellationToken owner)
    {
        if(sources.Length is <1 or >32)throw new FormatException(I18n.Diagnostic("Select ShareMe files.", "a90f622ceaf0"));
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(owner);
        var token=stop.Token;byte[]? key=null;
        using var listener=link.ListenTcp(0);int httpPort=((IPEndPoint)listener.LocalEndPoint!).Port;
        var files=sources.Select(file=>new Served(file,"/share/"+Guid.NewGuid().ToString("N"))).ToArray();
        using var control=await link.Connect(peer,port,token).ConfigureAwait(false);
        var lines=new Lines(control);
        var dh=new SenderDh();
        string param=Uri.EscapeDataString(JsonSerializer.Serialize(new{pk=dh.Public()}));
        using var setup=CancellationTokenSource.CreateLinkedTokenSource(token);setup.CancelAfter(TimeSpan.FromSeconds(40));
        await lines.Write(JsonSerializer.Serialize(new{iq=new{type="set",xmlns=Namespace,action="send_pk",from=name,param,profile=1,versionCode=34805}}),
            setup.Token).ConfigureAwait(false);
        using var hello=Object(Encoding.UTF8.GetBytes(await lines.Read(setup.Token).ConfigureAwait(false)));
        var iq=Element(hello.RootElement,"iq");
        if(Text(iq,"action")!="send_pk_ack"||Text(iq,"xmlns")!=Namespace)throw new IOException(I18n.Diagnostic("ShareMe key exchange has not been confirmed.", "93eba574c4e3"));
        using var answer=Parameters(iq);key=dh.Complete(Text(answer.RootElement,"pk"));
        Task? monitor=null,heartbeat=null;
        using var writes=new SemaphoreSlim(1,1);
        try
        {
            async Task WriteEncrypted(object message,CancellationToken ct)
            {
                await writes.WaitAsync(ct).ConfigureAwait(false);
                try{await lines.Write(Convert.ToBase64String(LegacyCipher(true,key,JsonSerializer.SerializeToUtf8Bytes(message))),ct).ConfigureAwait(false);}
                finally{writes.Release();}
            }
            string offer=Uri.EscapeDataString(JsonSerializer.Serialize(new{list=files.Select(value=>new
            {name=value.File.Name,sze=value.File.Bytes,md5=value.File.Md5,is_dir=false,uri=$":{httpPort}{value.Path}"}).ToArray()}));
            await WriteEncrypted(new{iq=new{type="set",xmlns=Namespace,action="send_files2",from=name,param=offer,profile=1,versionCode=34805}},setup.Token).ConfigureAwait(false);
            phase("awaiting-recipient");
            bool complete=false;
            monitor=Task.Run(async()=>{
                try
                {
                    while(!token.IsCancellationRequested)
                    {
                        string line=await lines.Read(token).ConfigureAwait(false);
                        using var message=Object(LegacyCipher(false,key,Convert.FromBase64String(line)));
                        var ping=Element(message.RootElement,"ping");
                        if(ping.ValueKind==JsonValueKind.Object)
                            await WriteEncrypted(new{pong=new{type="pong",id=Element(ping,"id")}},token).ConfigureAwait(false);
                        var action=Text(Element(message.RootElement,"iq"),"action");
                        if(action is "cancel" or "reject")throw new IOException(I18n.Diagnostic("ShareMe object has declined.", "e75c0e788d1a"));
                    }
                }
                catch(OperationCanceledException)when(token.IsCancellationRequested){}
                catch(Exception error)when(error is not OutOfMemoryException){if(!Volatile.Read(ref complete))await stop.CancelAsync().ConfigureAwait(false);}
            });
            heartbeat=Task.Run(async()=>{
                try
                {
                    while(!token.IsCancellationRequested)
                    {
                        await Task.Delay(2500,token).ConfigureAwait(false);
                        await WriteEncrypted(new{ping=new{type="ping",id=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}},token).ConfigureAwait(false);
                    }
                }
                catch(OperationCanceledException)when(token.IsCancellationRequested){}
                catch(Exception error)when(error is not OutOfMemoryException){if(!Volatile.Read(ref complete))await stop.CancelAsync().ConfigureAwait(false);}
            });
            while(!files.All(file=>file.Complete))
            {
                using var idle=CancellationTokenSource.CreateLinkedTokenSource(token);idle.CancelAfter(TimeSpan.FromMinutes(2));
                using var stream=await link.AcceptTcp(listener,peer,idle.Token).ConfigureAwait(false);
                phase("sending");
                try{await SendHttp(stream,files,progress,token).ConfigureAwait(false);}
                catch(Exception error)when(error is IOException or SocketException or FormatException){}
            }
            Volatile.Write(ref complete,true);phase("served");
            // Legacy receivers have no authenticated completion receipt.
            // Keep the control channel open briefly for their final message.
            await Task.Delay(1000,owner).ConfigureAwait(false);
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            if(monitor!=null)await monitor.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(heartbeat!=null)await heartbeat.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(key!=null)CryptographicOperations.ZeroMemory(key);
        }
    }
}
