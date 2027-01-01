using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

internal static class ObexFtpProtocol
{
    internal const byte GetFinal=0x83,SetPath=0x85,Action=0x86,Target=0x46,Who=0x4a,Challenge=0x4d,AuthResponse=0x4e,
        ActionId=0x94,Destination=0x15;
    internal const string Listing="x-obex/folder-listing";
    internal static readonly byte[] TargetId=Convert.FromHexString("F9EC7BC4953C11D2984E525400DC9E09");
    private static readonly Encoding Unicode=new UnicodeEncoding(true,false,true);
    internal static string Segment(string? value)
    {
        if(string.IsNullOrWhiteSpace(value)||value.Length>240||value is "." or ".."||
            value.Any(character=>char.IsControl(character)||character is '/' or '\\'))
            throw new FormatException(I18n.Diagnostic("Select a single Bluetooth file or folder name.", "4300940c53b3"));
        return value;
    }
    internal static string[] Path(string[]? value)
    {
        if(value is {Length:>32})throw new FormatException(I18n.Diagnostic("The Bluetooth folder path is too deep.", "f224b140e8d9"));
        return (value??[]).Select(Segment).ToArray();
    }
    internal static byte[] Name(string value,byte header=ObexProtocol.Name)=>ObexProtocol.Octets(header,value.Length==0?[]:Unicode.GetBytes(Segment(value)+"\0"));
    internal static byte[] Authentication(byte[] challenge,string user,string password)
    {
        byte[]? nonce=null;byte options=0;var seen=new HashSet<byte>();
        for(int offset=0;offset<challenge.Length;)
        {
            if(challenge.Length-offset<2)throw ObexProtocol.Invalid();
            byte tag=challenge[offset++];int length=challenge[offset++];
            if(length>challenge.Length-offset||!seen.Add(tag))throw ObexProtocol.Invalid();
            if(tag==0&&length==16)nonce=challenge.AsSpan(offset,length).ToArray();
            else if(tag==1&&length==1)options=challenge[offset];
            else if(tag==0||tag==1)throw ObexProtocol.Invalid();
            offset+=length;
        }
        if(nonce==null||(options&~3)!=0||password.Length==0||(options&1)!=0&&user.Length==0)
            throw new IOException(I18n.Diagnostic("Bluetooth file server requires the appropriate OBEX password login.", "6a7ed763d7ba"));
        byte[] secret=Encoding.UTF8.GetBytes(password),username=Encoding.UTF8.GetBytes(user);
        if(username.Length>20)throw new FormatException(I18n.Diagnostic("The OBEX username shall contain a maximum of 20 UTF-8 bytes.", "27fa3e58fc0f"));
        byte[] digestInput=[..nonce,(byte)':',..secret];byte[] digest=MD5.HashData(digestInput);
        CryptographicOperations.ZeroMemory(secret);CryptographicOperations.ZeroMemory(digestInput);
        byte[] response=username.Length==0?[0,16,..digest,2,16,..nonce]:[0,16,..digest,1,(byte)username.Length,..username,2,16,..nonce];
        return ObexProtocol.Octets(AuthResponse,response);
    }
    internal static ObexFtpRow[] ParseListing(byte[] bytes)
    {
        using var source=new MemoryStream(bytes,false);
        using var reader=XmlReader.Create(source,new XmlReaderSettings{DtdProcessing=DtdProcessing.Ignore,XmlResolver=null,
            MaxCharactersInDocument=2*1024*1024,MaxCharactersFromEntities=0,IgnoreComments=true,IgnoreProcessingInstructions=true});
        var document=XDocument.Load(reader,LoadOptions.None);
        if(document.Root==null||document.Root.Name!="folder-listing")throw new IOException(I18n.Diagnostic("Bluetooth FTP does not report a valid folder directory.", "dcd52abb5740"));
        var rows=new List<ObexFtpRow>();var names=new HashSet<string>(StringComparer.Ordinal);
        foreach(var item in document.Root.Elements())
        {
            if(item.Name!="file"&&item.Name!="folder")continue;
            if(rows.Count>=4096)throw new IOException(I18n.Diagnostic("Bluetooth FTP folder contains too many entries.", "b53c5621fcca"));
            string name=Segment((string?)item.Attribute("name"));
            if(!names.Add(name))throw new IOException(I18n.Diagnostic("Bluetooth FTP folder contains duplicate names.", "308f32f967d1"));
            bool directory=item.Name=="folder";
            long? size=directory?null:long.TryParse((string?)item.Attribute("size"),NumberStyles.None,CultureInfo.InvariantCulture,out long value)&&
                value>=0?value:null;
            string? modified=(string?)item.Attribute("modified"),permissions=(string?)item.Attribute("user-perm"),type=(string?)item.Attribute("type");
            string? Bound(string? text,int length)=>text!=null&&text.Length<=length&&!text.Any(char.IsControl)?text:null;
            rows.Add(new(name,directory,size,Bound(modified,32),Bound(permissions,12),Bound(type,120)));
        }
        return rows.OrderByDescending(item=>item.Directory).ThenBy(item=>item.Name,StringComparer.OrdinalIgnoreCase).ToArray();
    }
}

internal sealed class ObexFtpClient(Stream stream,Func<bool> allowed):IAsyncDisposable
{
    private int maximum=ObexProtocol.MaximumPacket;
    private uint connectionId;
    private byte[] connection=[];
    private bool connected,inTransfer;
    private void Guard(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();if(!allowed())throw new IOException(I18n.Diagnostic("Bluetooth file server sharing has been revoked.", "4018548c3bd1"));
    }
    private static IOException Error(byte code)=>new($"Bluetooth File Server Reports OBEX 0x{code:X2}.");
    private void Verify(ObexProtocol.Header[] headers)
    {
        if(headers.FirstOrDefault(header=>header.Id==ObexProtocol.Connection) is {} id&&id.Number!=connectionId)throw ObexProtocol.Invalid();
        if(headers.Any(header=>header.Id is ObexFtpProtocol.Challenge or ObexFtpProtocol.AuthResponse))
            throw new IOException(I18n.Diagnostic("The Bluetooth file server requires a new authentication.", "498f938d079c"));
    }
    internal async Task Connect(ObexFtpProfile profile,CancellationToken token)
    {
        Guard(token);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(30));
        byte[] target=ObexProtocol.Octets(ObexFtpProtocol.Target,ObexFtpProtocol.TargetId),auth=[];
        for(int attempt=0;attempt<2;attempt++)
        {
            await ObexProtocol.Write(stream,ObexProtocol.Connect,maximum,deadline.Token,ObexProtocol.ConnectFields(maximum),target,auth).ConfigureAwait(false);
            var reply=await ObexProtocol.Read(stream,ObexProtocol.MaximumPacket,deadline.Token).ConfigureAwait(false);
            if(reply.Code is not (ObexProtocol.Success or 0xc1))throw Error(reply.Code);
            int peerMaximum=ObexProtocol.ConnectMaximum(reply);
            var fields=ObexProtocol.Parse(reply.Data,4);
            if(reply.Code==0xc1&&attempt==0&&fields.FirstOrDefault(header=>header.Id==ObexFtpProtocol.Challenge) is {} challenge)
            {
                auth=ObexFtpProtocol.Authentication(challenge.Value,profile.User,profile.Password);continue;
            }
            if(reply.Code!=ObexProtocol.Success)throw Error(reply.Code);
            if(fields.FirstOrDefault(header=>header.Id==ObexFtpProtocol.Who) is not {} who||!who.Value.AsSpan().SequenceEqual(ObexFtpProtocol.TargetId)||
                fields.FirstOrDefault(header=>header.Id==ObexProtocol.Connection) is not {} id)
                throw new IOException(I18n.Diagnostic("Bluetooth counterpart has not confirmed the OBEX file transfer service.", "5721f22c6675"));
            connectionId=id.Number;connection=ObexProtocol.Number(ObexProtocol.Connection,connectionId);maximum=Math.Min(maximum,peerMaximum);
            Verify(fields);connected=true;return;
        }
        throw new IOException(I18n.Diagnostic("Bluetooth file server login was rejected.", "ef0a47961a9f"));
    }
    private async Task<ObexProtocol.Packet> Exchange(byte code,CancellationToken token,params byte[][] headers)
    {
        Guard(token);using var idle=CancellationTokenSource.CreateLinkedTokenSource(token);idle.CancelAfter(TimeSpan.FromSeconds(45));
        await ObexProtocol.Write(stream,code,maximum,idle.Token,headers).ConfigureAwait(false);
        var response=await ObexProtocol.Read(stream,ObexProtocol.MaximumPacket,idle.Token).ConfigureAwait(false);
        return response;
    }
    private async Task Ok(byte code,CancellationToken token,params byte[][] fields)
    {
        var reply=await Exchange(code,token,fields).ConfigureAwait(false);
        if(reply.Code!=ObexProtocol.Success)throw Error(reply.Code);
        Verify(ObexProtocol.Parse(reply.Data));
    }
    internal async Task MoveTo(string[] path,CancellationToken token)
    {
        if(!connected)throw ObexProtocol.Invalid();
        await Ok(ObexFtpProtocol.SetPath,token,[2,0],connection,ObexFtpProtocol.Name("")).ConfigureAwait(false);
        foreach(string name in path)await Ok(ObexFtpProtocol.SetPath,token,[2,0],connection,ObexFtpProtocol.Name(name)).ConfigureAwait(false);
    }
    internal async Task CreateFolder(string name,CancellationToken token)
    {
        await Ok(ObexFtpProtocol.SetPath,token,[0,0],connection,ObexFtpProtocol.Name(name)).ConfigureAwait(false);
        await Ok(ObexFtpProtocol.SetPath,token,[3,0],connection).ConfigureAwait(false);
    }
    internal Task Delete(string name,CancellationToken token)=>Ok(ObexProtocol.PutFinal,token,connection,ObexFtpProtocol.Name(name));
    internal Task Rename(string name,string destination,bool copy,CancellationToken token)=>Ok(ObexFtpProtocol.Action,token,connection,
        [ObexFtpProtocol.ActionId,copy?(byte)0:(byte)1],ObexFtpProtocol.Name(name),ObexFtpProtocol.Name(destination,ObexFtpProtocol.Destination));
    private async Task<(long Bytes,string Hash)> Get(Stream destination,string? name,bool listing,long maximumBytes,long? expected,
        Action<long,long?> progress,CancellationToken token)
    {
        Guard(token);if(maximumBytes<0||expected>maximumBytes)throw new FormatException(I18n.Diagnostic("Check Bluetooth file size.", "aaa93e1d6cf1"));
        long transferred=0;long? length=expected;bool ended=false;inTransfer=true;
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[][] first=listing?[connection,ObexProtocol.MediaType(ObexFtpProtocol.Listing)]:[connection,ObexFtpProtocol.Name(name!)];
        var reply=await Exchange(ObexFtpProtocol.GetFinal,token,first).ConfigureAwait(false);
        int empty=0;
        while(true)
        {
            if(reply.Code is not (ObexProtocol.Continue or ObexProtocol.Success))throw Error(reply.Code);
            var fields=ObexProtocol.Parse(reply.Data);Verify(fields);
            long before=transferred;
            foreach(var field in fields)
            {
                if(field.Id==ObexProtocol.Length)
                {
                    long offered=field.Number;
                    if(offered>maximumBytes||offered<transferred||length.HasValue&&length!=offered)throw new IOException(I18n.Diagnostic("Bluetooth file size has been changed.", "145a31f9f9a2"));
                    length=offered;
                }
                if(field.Id is not (ObexProtocol.Body or ObexProtocol.EndBody))continue;
                if(ended)throw ObexProtocol.Invalid();
                if(field.Id==ObexProtocol.EndBody)ended=true;
                transferred+=field.Value.Length;
                if(transferred>maximumBytes||length.HasValue&&transferred>length.Value)throw new IOException(I18n.Diagnostic("Bluetooth file exceeds the confirmed limit.", "8b4904199934"));
                Guard(token);
                await destination.WriteAsync(field.Value,token).ConfigureAwait(false);hash.AppendData(field.Value);
                progress(transferred,length);
            }
            if(reply.Code==ObexProtocol.Success)
            {
                if(!ended&&!(length==0&&transferred==0)||length.HasValue&&length!=transferred)
                    throw new IOException(I18n.Diagnostic("Bluetooth file is incomplete.", "ec1d30596012"));
                inTransfer=false;return(transferred,Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
            }
            if(ended)throw ObexProtocol.Invalid();
            empty=before==transferred?empty+1:0;
            if(empty>8)throw new IOException(I18n.Diagnostic("Bluetooth file server does not provide any further data.", "998784dbe393"));
            reply=await Exchange(ObexFtpProtocol.GetFinal,token,connection).ConfigureAwait(false);
        }
    }
    internal async Task<ObexFtpRow[]> List(CancellationToken token)
    {
        using var bytes=new MemoryStream();
        await Get(bytes,null,true,2*1024*1024,null,(_,_)=>{},token).ConfigureAwait(false);
        return ObexFtpProtocol.ParseListing(bytes.ToArray());
    }
    internal Task<(long Bytes,string Hash)> Download(string name,Stream destination,long maximum,long? expected,Action<long,long?> progress,CancellationToken token)=>
        Get(destination,name,false,maximum,expected,progress,token);
    internal async Task<string> Upload(string name,Stream source,long size,Action<long> progress,CancellationToken token)
    {
        if(size is <0 or >uint.MaxValue||source.Length!=size)throw new FormatException(I18n.Diagnostic("Check Bluetooth file size.", "aaa93e1d6cf1"));
        inTransfer=true;
        var response=await Exchange(ObexProtocol.Put,token,connection,ObexFtpProtocol.Name(name),ObexProtocol.Number(ObexProtocol.Length,(uint)size)).ConfigureAwait(false);
        if(response.Code!=ObexProtocol.Continue)throw Error(response.Code);
        Verify(ObexProtocol.Parse(response.Data));
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer=new byte[maximum-6-connection.Length];long offset=0;
        do
        {
            Guard(token);int count=(int)Math.Min(buffer.Length,size-offset);
            await source.ReadExactlyAsync(buffer.AsMemory(0,count),token).ConfigureAwait(false);
            bool final=offset+count==size;
            byte[] data=buffer.AsSpan(0,count).ToArray();
            response=await Exchange(final?ObexProtocol.PutFinal:ObexProtocol.Put,token,connection,
                ObexProtocol.Octets(final?ObexProtocol.EndBody:ObexProtocol.Body,data)).ConfigureAwait(false);
            if(response.Code!=(final?ObexProtocol.Success:ObexProtocol.Continue))throw Error(response.Code);
            Verify(ObexProtocol.Parse(response.Data));hash.AppendData(data);offset+=count;progress(offset);
        }while(offset<size);
        inTransfer=false;return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }
    internal async Task Abort(CancellationToken token)
    {
        if(!inTransfer||!connected)return;
        await Ok(ObexProtocol.Abort,token,connection).ConfigureAwait(false);inTransfer=false;
    }
    public async ValueTask DisposeAsync()
    {
        if(connected&&allowed())
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                if(inTransfer)await Abort(deadline.Token).ConfigureAwait(false);
                await Ok(ObexProtocol.Disconnect,deadline.Token,connection).ConfigureAwait(false);
            }
            catch(Exception error)when(error is IOException or OperationCanceledException or ObjectDisposedException){}
        }
        stream.Dispose();
    }
}
