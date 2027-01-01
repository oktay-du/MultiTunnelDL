using System.Formats.Asn1;
using System.Net;
using System.Net.Http;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Paddings;
using Org.BouncyCastle.Crypto.Parameters;

namespace MultiTunnelDL.Core;

// ShareMe's older QR protocol. The DES control channel cannot authenticate
// the peer. The caller must enable legacy mode, select one address and approve
// each offer. File downloads stay on that exact private adapter and address.
internal static partial class XiaomiShareMe
{
    private const string Namespace="http://www.xiaomi.com/midrop",DhOid="1.2.840.113549.1.3.1";
    internal sealed record FileOffer(string Id,string Name,long Bytes,string? Md5,string Type,int Port,string Path);
    internal sealed record Offer(string Sender,FileOffer[] Files,long Bytes);

    internal static string QrPayload(string address,int port,string name,string mac,string ssid,string password)
    {
        if(!IPAddress.TryParse(address,out var ip)||!LocalLink.Private(ip)||ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork||
            port is <1 or >65535||name.Length is <1 or >60||ssid.Length>64||password.Length>128||
            name.Any(char.IsControl)||ssid.Any(char.IsControl)||password.Any(char.IsControl)||
            mac.Length!=17||!mac.Split(':').All(part=>part.Length==2&&part.All(Uri.IsHexDigit)))
            throw new FormatException(I18n.Diagnostic("Check Xiaomi QR device data.", "b370f85fdc18"));
        string access=Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new{ss=ssid,pd=password,ip=address,pt=port}));
        string radio=Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string,object>
        {["ad"]=mac,["5g"]=1,["p2"]=1}));
        string id=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..10];
        return Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new{ap=access,bt=radio,ic=1,id,nm=name,rq=0,sa=1,vs=34805}));
    }

    private static (string Public,byte[] Key) Exchange(string encoded)
    {
        if(encoded.Length>4096)throw new CryptographicException(I18n.Diagnostic("Xiaomi key pair is too big.", "df47d581e2bb"));
        var envelope=new AsnReader(Convert.FromBase64String(encoded),AsnEncodingRules.DER);
        var outer=envelope.ReadSequence();
        var algorithm=outer.ReadSequence();
        if(algorithm.ReadObjectIdentifier()!=DhOid)throw new CryptographicException(I18n.Diagnostic("Xiaomi key group is not supported.", "52a5fcf7471d"));
        var parameters=algorithm.ReadSequence();
        BigInteger p=parameters.ReadInteger(),g=parameters.ReadInteger();
        if(parameters.HasData)_=parameters.ReadInteger(); // PKCS#3 optional privateValueLength
        parameters.ThrowIfNotEmpty();algorithm.ThrowIfNotEmpty();
        byte[] bytes=outer.ReadBitString(out int unused);
        var remote=new AsnReader(bytes,AsnEncodingRules.DER);
        BigInteger y=remote.ReadInteger();
        remote.ThrowIfNotEmpty();outer.ThrowIfNotEmpty();envelope.ThrowIfNotEmpty();
        if(unused!=0||p.GetBitLength() is <256 or >4096||p.IsEven||g<2||y<2||g>p-2||y>p-2||
            !new Org.BouncyCastle.Math.BigInteger(1,p.ToByteArray(true,true)).IsProbablePrime(40))
            throw new CryptographicException(I18n.Diagnostic("Invalid Xiaomi Diffie Hellman parameters.", "ef6e5f7115d3"));
        // Uniform random exponent limited to a large, nonzero range. Legacy
        // group width determines the padded shared-secret representation.
        int width=(int)((p.GetBitLength()+7)/8);
        byte[] randomness=RandomNumberGenerator.GetBytes(Math.Min(width+16,528));
        BigInteger exponent=new BigInteger(randomness,true,true)%(p-3)+2;
        CryptographicOperations.ZeroMemory(randomness);
        BigInteger own=BigInteger.ModPow(g,exponent,p),shared=BigInteger.ModPow(y,exponent,p);
        if(own<2||shared<2||own>=p-1||shared>=p-1)throw new CryptographicException(I18n.Diagnostic("Invalid Xiaomi DH key exchange.", "db6afdd1e7ec"));
        byte[] raw=shared.ToByteArray(true,true),secret=new byte[width];
        raw.CopyTo(secret,width-raw.Length);
        byte[] key=secret[..8];
        CryptographicOperations.ZeroMemory(raw);CryptographicOperations.ZeroMemory(secret);
        var publicValue=new AsnWriter(AsnEncodingRules.DER);publicValue.WriteInteger(own);
        var writer=new AsnWriter(AsnEncodingRules.DER);
        using(writer.PushSequence())
        {
            using(writer.PushSequence())
            {
                writer.WriteObjectIdentifier(DhOid);
                using(writer.PushSequence()){writer.WriteInteger(p);writer.WriteInteger(g);}
            }
            writer.WriteBitString(publicValue.Encode());
        }
        return (Convert.ToBase64String(writer.Encode()),key);
    }

    private static byte[] LegacyCipher(bool encrypt,byte[] key,byte[] data)
    {
        var cipher=new PaddedBufferedBlockCipher(new DesEngine(),new Pkcs7Padding());
        cipher.Init(encrypt,new KeyParameter(key));
        return cipher.DoFinal(data);
    }
    private static JsonDocument Object(byte[] bytes)
    {
        var result=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=20});
        if(result.RootElement.ValueKind==JsonValueKind.Object)return result;
        result.Dispose();throw new IOException(I18n.Diagnostic("Xiaomi message is not an object.", "86cd91a8b3be"));
    }
    private static JsonElement Element(JsonElement value,string name)=>value.ValueKind==JsonValueKind.Object&&
        value.TryGetProperty(name,out var field)?field:default;
    private static string Text(JsonElement value,string name)=>Element(value,name) is {ValueKind:JsonValueKind.String} field?field.GetString()??"":"";
    private static int Integer(JsonElement value,string name,int fallback)=>Element(value,name) is {ValueKind:JsonValueKind.Number} field&&
        field.TryGetInt32(out int number)?number:fallback;
    private static JsonDocument Parameters(JsonElement iq)=>Object(Encoding.UTF8.GetBytes(Uri.UnescapeDataString(Text(iq,"param"))));

    private sealed class Lines(Stream stream)
    {
        private readonly byte[] buffer=new byte[16384];
        private int offset,length;
        internal async Task<string> Read(CancellationToken token)
        {
            using var output=new MemoryStream();
            while(output.Length<=1024*1024)
            {
                if(offset==length)
                {
                    length=await stream.ReadAsync(buffer,token).ConfigureAwait(false);offset=0;
                    if(length==0)throw new EndOfStreamException(I18n.Diagnostic("Xiaomi control connection terminated.", "d8507b15c100"));
                }
                int newline=Array.IndexOf(buffer,(byte)'\n',offset,length-offset);
                int count=newline<0?length-offset:newline-offset;
                output.Write(buffer,offset,count);offset+=count;
                if(output.Length>1024*1024)break;
                if(newline>=0)
                {
                    offset++;
                    return new UTF8Encoding(false,true).GetString(output.ToArray()).TrimEnd('\r','\0');
                }
            }
            throw new IOException(I18n.Diagnostic("Xiaomi tax message is too big.", "31c0d5612ad4"));
        }
        internal Task Write(string line,CancellationToken token)=>HuaweiShareWire.Write(stream,Encoding.UTF8.GetBytes(line+"\n"),token);
    }

    private static FileOffer[] Files(IPAddress peer,JsonElement value)
    {
        var list=Element(value,"list");
        if(list.ValueKind!=JsonValueKind.Array||list.GetArrayLength() is <1 or >32)
            throw new IOException(I18n.Diagnostic("Xiaomi file offer contains too many or no files.", "5a4eda1e0818"));
        var result=new List<FileOffer>();
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var item in list.EnumerateArray())
        {
            if(Element(item,"is_dir").ValueKind==JsonValueKind.True)continue;
            string name=LocalSendProtocol.FileName(Text(item,"name"));
            if(!names.Add(name))throw new IOException(I18n.Diagnostic("Xiaomi file offer contains duplicate names.", "b8ced14f60d0"));
            var size=Element(item,"sze");
            if(size.ValueKind!=JsonValueKind.Number||!size.TryGetInt64(out long bytes)||bytes<0)
                throw new IOException(I18n.Diagnostic("Xiaomi file offer does not contain a valid file size.", "e29d4e94683a"));
            string? md5=Text(item,"md5");
            if(md5.Length==0)md5=null;
            else if(md5.Length!=32||md5.Any(character=>!Uri.IsHexDigit(character)))throw new IOException("Xiaomi file offering contains an invalid MD5 checksum.");
            string target=Text(item,"uri");
            if(target.Length>8192||target.Length==0||target.Any(character=>character<=' '||character=='\\'||character=='#'||character==127))
                throw new IOException(I18n.Diagnostic("Invalid Xiaomi file address.", "de8c183a6aae"));
            if(target.StartsWith(':'))target="http://"+peer+target;
            if(!Uri.TryCreate(target,UriKind.Absolute,out var uri)||uri.Scheme!="http"||!IPAddress.TryParse(uri.Host,out var address)||
                !address.Equals(peer)||uri.Port is <1 or >65535||uri.UserInfo.Length!=0)
                throw new IOException(I18n.Diagnostic("The Xiaomi file is outside the selected transmitter device.", "73ad12716895"));
            result.Add(new((result.Count+1).ToString(),name,bytes,md5,LocalSendProtocol.FileType(name),uri.Port,uri.PathAndQuery));
        }
        if(result.Count==0)throw new IOException(I18n.Diagnostic("No Xiaomi files on offer.", "4665dd75ecc0"));
        return result.ToArray();
    }

    private static async Task<string> Download(LocalLink link,IPAddress peer,FileOffer file,FileStream output,Action<long> progress,CancellationToken token)
    {
        using var handler=new SocketsHttpHandler
        {
            AllowAutoRedirect=false,UseCookies=false,UseProxy=false,AutomaticDecompression=DecompressionMethods.None,
            ConnectTimeout=TimeSpan.FromSeconds(15),
            ConnectCallback=async(context,ct)=>
            {
                if(context.DnsEndPoint.Host!=peer.ToString()||context.DnsEndPoint.Port!=file.Port)
                    throw new IOException(I18n.Diagnostic("The Xiaomi file channel has changed the confirmed device.", "5ef20afe4703"));
                return await link.Connect(peer,file.Port,ct).ConfigureAwait(false);
            }
        };
        using var client=new HttpClient(handler){Timeout=Timeout.InfiniteTimeSpan};
        using var message=new HttpRequestMessage(HttpMethod.Get,new Uri("http://"+peer+":"+file.Port+file.Path))
        {Version=HttpVersion.Version10,VersionPolicy=HttpVersionPolicy.RequestVersionExact};
        message.Headers.ConnectionClose=true;
        using var headerWait=CancellationTokenSource.CreateLinkedTokenSource(token);
        headerWait.CancelAfter(TimeSpan.FromSeconds(20));
        using var response=await client.SendAsync(message,HttpCompletionOption.ResponseHeadersRead,headerWait.Token).ConfigureAwait(false);
        if(response.StatusCode!=HttpStatusCode.OK||response.Headers.TransferEncoding.Count!=0||
            response.Content.Headers.ContentEncoding.Count!=0||
            response.Content.Headers.ContentLength is {} length&&length!=file.Bytes)
            throw new IOException(I18n.Diagnostic("Xiaomi file server provides an unexpected response.", "832ec8ba0789"));
        await using var input=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var md5=file.Md5==null?null:IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        long received=0;byte[] buffer=new byte[65536];
        while(received<file.Bytes)
        {
            using var idle=CancellationTokenSource.CreateLinkedTokenSource(token);
            idle.CancelAfter(TimeSpan.FromSeconds(60));
            int amount=await input.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,file.Bytes-received)),idle.Token).ConfigureAwait(false);
            if(amount==0)throw new EndOfStreamException(I18n.Diagnostic("Xiaomi file is incomplete.", "45c303ee770e"));
            await output.WriteAsync(buffer.AsMemory(0,amount),token).ConfigureAwait(false);
            sha.AppendData(buffer,0,amount);md5?.AppendData(buffer,0,amount);
            received+=amount;progress(received);
        }
        if(response.Content.Headers.ContentLength==null)
        {
            using var idle=CancellationTokenSource.CreateLinkedTokenSource(token);idle.CancelAfter(TimeSpan.FromSeconds(15));
            if(await input.ReadAsync(buffer.AsMemory(0,1),idle.Token).ConfigureAwait(false)!=0)
                throw new IOException(I18n.Diagnostic("The Xiaomi file is larger than confirmed.", "1712a6e4c753"));
        }
        if(md5!=null&&!Convert.ToHexStringLower(md5.GetHashAndReset()).Equals(file.Md5,StringComparison.OrdinalIgnoreCase))
            throw new CryptographicException(I18n.Diagnostic("Xiaomi MD5 checksum is not correct.", "45420fe552c8"));
        await output.FlushAsync(token).ConfigureAwait(false);output.Flush(true);
        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }

    internal static async Task Receive(Stream control,LocalLink link,IPAddress peer,string directory,long maximum,
        Func<Offer,CancellationToken,Task<bool>> approve,Func<string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish,
        Action<long> progress,Action<LocalSendFileResult> completed,CancellationToken owner)
    {
        var lines=new Lines(control);
        using var begin=CancellationTokenSource.CreateLinkedTokenSource(owner);
        begin.CancelAfter(TimeSpan.FromSeconds(60));
        using var hello=Object(Encoding.UTF8.GetBytes(await lines.Read(begin.Token).ConfigureAwait(false)));
        var iq=Element(hello.RootElement,"iq");
        if(Text(iq,"action")!="send_pk"||Text(iq,"xmlns")!=Namespace)throw new IOException(I18n.Diagnostic("The counterpart does not offer an encrypted ShareMe session.", "80c12a0463d6"));
        string sender=TvLibrary.Title(Text(iq,"from"),96);
        using var parameters=Parameters(iq);
        var (publicKey,key)=Exchange(Text(parameters.RootElement,"pk"));
        using var transfer=CancellationTokenSource.CreateLinkedTokenSource(owner);
        var token=transfer.Token;
        var staging=new List<(FileOffer File,string Path,string? Hash)>();
        Task? monitor=null;
        async Task<JsonDocument> NextOffer(CancellationToken cancellation)
        {
            while(true)
            {
                string line=await lines.Read(cancellation).ConfigureAwait(false);
                var document=Object(LegacyCipher(false,key,Convert.FromBase64String(line)));
                var root=document.RootElement;
                var ping=Element(root,"ping");
                if(ping.ValueKind==JsonValueKind.Object)
                {
                    try
                    {
                        var id=Element(ping,"id");
                        byte[] pong=JsonSerializer.SerializeToUtf8Bytes(new{pong=new{type="pong",id}});
                        await lines.Write(Convert.ToBase64String(LegacyCipher(true,key,pong)),cancellation).ConfigureAwait(false);
                    }
                    finally{document.Dispose();}
                    continue;
                }
                var offer=Element(root,"iq");
                if(Text(offer,"action")=="send_files2")
                {
                    try{return Parameters(offer);}
                    finally{document.Dispose();}
                }
                document.Dispose();
                throw new IOException(I18n.Diagnostic("Unexpected ShareMe control message.", "a59bbffdd847"));
            }
        }
        try
        {
            string param=Uri.EscapeDataString(JsonSerializer.Serialize(new{pk=publicKey}));
            string answer=JsonSerializer.Serialize(new{iq=new{type="set",xmlns=Namespace,action="send_pk_ack",
                param,profile=Integer(iq,"profile",1),versionCode=Integer(iq,"versionCode",34805)}});
            await lines.Write(answer,begin.Token).ConfigureAwait(false);
            using var offerDoc=await NextOffer(begin.Token).ConfigureAwait(false);
            var files=Files(peer,offerDoc.RootElement);
            long bytes=files.Sum(file=>file.Bytes);
            if(bytes>maximum||new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<bytes+16*1024*1024)
                throw new IOException(I18n.Diagnostic("Xiaomi file offering exceeds the confirmed storage limit.", "083d272a7dd7"));
            monitor=Task.Run(async()=>
            {
                try
                {
                    using var unexpected=await NextOffer(token).ConfigureAwait(false);
                    await transfer.CancelAsync().ConfigureAwait(false);
                }
                catch(OperationCanceledException)when(token.IsCancellationRequested){}
                catch(Exception error)when(error is not OutOfMemoryException){await transfer.CancelAsync().ConfigureAwait(false);}
            },CancellationToken.None);
            if(!await approve(new(sender,files,bytes),token).ConfigureAwait(false))
                throw new IOException(I18n.Diagnostic("Xiaomi file offer was rejected.", "ea164cc69444"));
            long done=0;
            foreach(var file in files)
            {
                if(LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory)
                    throw new IOException(I18n.Diagnostic("The Xiaomi reception folder has been changed.", "6950ca0b4fad"));
                string path=Path.Combine(directory,".mtdl-shareme-"+Guid.NewGuid().ToString("N")+".part");
                await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous);
                staging.Add((file,path,null));
                string hash=await Download(link,peer,file,output,current=>progress(done+current),token).ConfigureAwait(false);
                staging[^1]=(file,path,hash);
                done+=file.Bytes;
            }
            foreach(var item in staging)
            {
                token.ThrowIfCancellationRequested();
                completed(publish(item.Path,new LocalSendIncomingFile(item.File.Id,item.File.Name,item.File.Bytes,item.File.Type,null),
                    item.Hash!,token));
            }
        }
        finally
        {
            await transfer.CancelAsync().ConfigureAwait(false);
            if(monitor!=null)await monitor.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            foreach(var item in staging)
                try{File.Delete(item.Path);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
            CryptographicOperations.ZeroMemory(key);
        }
    }
}
