using System.Globalization;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

// Mutual Transmission Alliance file-transfer wire format. Compatible phones
// use BLE to convey Wi-Fi Direct session information and WSS/HTTPS for files.
internal static class MtaProtocol
{
    internal const string ServiceUuid="00009955-0000-1000-8000-00805f9b34fb",
        AdvertisementUuid="00003331-0000-1000-8000-008123456789",
        StatusUuid="00009954-0000-1000-8000-00805f9b34fb",
        P2pUuid="00009953-0000-1000-8000-00805f9b34fb";
    internal const string Version="versionNegotiation",Request="sendRequest",Status="status";
    internal sealed record Message(string Type,int Id,string Name,JsonElement Payload)
    {
        internal bool Is(string type,string name)=>Type==type&&Name.Equals(name,StringComparison.OrdinalIgnoreCase);
    }
    internal sealed record Offer(string Task,string Sender,string Name,string Mime,int Count,long Bytes,string? Text);
    internal sealed record Credentials(string Ssid,string Password,string Mac,int Port,string? Id,string? PublicKey);
    internal sealed record PeerStatus(int State,string Mac,string? PublicKey,string? Fingerprint);

    internal static Message Decode(string text)
    {
        int first=text.IndexOf(':'),second=first<0?-1:text.IndexOf(':',first+1);
        if(first<1||second<=first+1||second+1>=text.Length)throw new IOException(I18n.Diagnostic("Invalid MTA control message.", "0e121b100642"));
        string type=text[..first];
        if(type is not ("action" or "ack")||!int.TryParse(text.AsSpan(first+1,second-first-1),NumberStyles.None,
            CultureInfo.InvariantCulture,out int id)||id<0)throw new IOException(I18n.Diagnostic("Invalid MTA tax code.", "e126560ec1b0"));
        int question=text.IndexOf('?',second+1);
        string name=question<0?text[(second+1)..]:text[(second+1)..question];
        if(name.Length is <1 or >64||name.Any(character=>!char.IsAsciiLetterOrDigit(character)))
            throw new IOException(I18n.Diagnostic("Invalid MTA action.", "1035388347ca"));
        using var json=JsonDocument.Parse(question<0||question==text.Length-1?"{}":text[(question+1)..],new JsonDocumentOptions{MaxDepth=12});
        if(json.RootElement.ValueKind!=JsonValueKind.Object)throw new IOException(I18n.Diagnostic("MTA expects a JSON object.", "b657a6787243"));
        return new(type,id,name,json.RootElement.Clone());
    }
    internal static async Task Send(WebSocket socket,string type,int id,string name,object? data,CancellationToken token)
    {
        string message=type+":"+id.ToString(CultureInfo.InvariantCulture)+":"+name+
            (data==null?"":"?"+JsonSerializer.Serialize(data));
        byte[] bytes=Encoding.UTF8.GetBytes(message);
        if(bytes.Length>256*1024)throw new IOException(I18n.Diagnostic("MTA message is too big.", "58fd14170c1f"));
        await socket.SendAsync(bytes.AsMemory(),WebSocketMessageType.Text,true,token).ConfigureAwait(false);
    }
    internal static Task Ack(WebSocket socket,Message message,object? data,CancellationToken token)=>
        Send(socket,"ack",message.Id,message.Name,data,token);
    internal static async Task<Message> Read(WebSocket socket,CancellationToken owner,int seconds=120)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        using var output=new MemoryStream();
        byte[] buffer=new byte[16384];
        while(true)
        {
            var received=await socket.ReceiveAsync(buffer.AsMemory(),timeout.Token).ConfigureAwait(false);
            if(received.MessageType is not (WebSocketMessageType.Text or WebSocketMessageType.Binary))
                throw new IOException(I18n.Diagnostic("MTA counterpart has closed the control channel.", "15d7c6311167"));
            if(output.Length+received.Count>256*1024)throw new IOException(I18n.Diagnostic("MTA control message is too big.", "08e290441606"));
            output.Write(buffer,0,received.Count);
            if(received.EndOfMessage)return Decode(new UTF8Encoding(false,true).GetString(output.ToArray()));
        }
    }
    internal static string TaskId(JsonElement root)
    {
        string id=HuaweiDiscovery.Text(root,"taskId");
        if(id.Length==0)id=HuaweiDiscovery.Text(root,"id");
        if(id.Length==0&&(root.TryGetProperty("taskId",out var numeric)||root.TryGetProperty("id",out numeric))&&
            numeric.ValueKind==JsonValueKind.Number)id=numeric.GetRawText();
        if(id.Length is <1 or >80||id.Any(character=>!char.IsAsciiLetterOrDigit(character)&&character is not ('-' or '_')))
            throw new IOException(I18n.Diagnostic("Invalid MTA order identifier.", "a0b5f30b3bfc"));
        return id;
    }
    internal static Offer ParseOffer(JsonElement root)
    {
        string task=TaskId(root);
        string sender=TvLibrary.Title(HuaweiDiscovery.Text(root,"senderName"),100);
        string name=HuaweiDiscovery.Text(root,"fileName"),mime=HuaweiDiscovery.Text(root,"mimeType");
        int count=HuaweiDiscovery.Number(root,"fileCount");
        bool text=root.TryGetProperty("catShareText",out var value)&&value.ValueKind==JsonValueKind.String;
        string? message=text?value.GetString():null;
        if(message!=null)
        {
            if(Encoding.UTF8.GetByteCount(message)>16384||message.Contains('\0'))throw new IOException("MTA text message is too big.");
            return new(task,sender,"Nachricht.txt","text/plain",1,Encoding.UTF8.GetByteCount(message),message);
        }
        if(count is <1 or >32||!root.TryGetProperty("totalSize",out var size)||size.ValueKind!=JsonValueKind.Number||
            !size.TryGetInt64(out long bytes)||bytes<0)throw new IOException(I18n.Diagnostic("Invalid MTA file offer.", "f2fba519eda3"));
        return new(task,sender,LocalSendProtocol.FileName(name),TvLibrary.Title(mime,100),count,bytes,null);
    }
    internal static object TransferOffer(string task,string sender,string name,int count,long bytes,string mime,string? text=null)
    {
        var body=new Dictionary<string,object?>{["taskId"]=task,["id"]=task,["senderId"]=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(2)),
            ["senderName"]=sender,["fileName"]=name,["fileCount"]=count,["totalSize"]=bytes,["mimeType"]=mime};
        if(text!=null)body["catShareText"]=text;
        return body;
    }
    internal static object Result(string task,int type,string reason)=>new{taskId=task,id=task,type,reason};

    internal static PeerStatus ReadStatus(byte[] data)
    {
        if(data.Length is <2 or >4096)throw new IOException(I18n.Diagnostic("MTA-GATT status is invalid.", "25294e4863bb"));
        using var json=JsonDocument.Parse(data,new JsonDocumentOptions{MaxDepth=8});
        var root=json.RootElement;
        string mac=HuaweiDiscovery.Text(root,"mac");
        if(!ValidMac(mac))throw new IOException(I18n.Diagnostic("MTA counterpart reports an invalid WLAN address.", "28551a4b232d"));
        string key=HuaweiDiscovery.Text(root,"key");
        if(key.Length==0)return new(HuaweiDiscovery.Number(root,"state"),mac,null,null);
        using var publicKey=ECDiffieHellman.Create();
        byte[] der=Convert.FromBase64String(key);
        publicKey.ImportSubjectPublicKeyInfo(der,out int read);
        if(read!=der.Length||publicKey.KeySize!=256)throw new CryptographicException(I18n.Diagnostic("MTA counterpart does not report a P-256 key.", "e42a1955084f"));
        return new(HuaweiDiscovery.Number(root,"state"),mac,key,Convert.ToHexString(SHA256.HashData(der)));
    }
    private static bool ValidMac(string value)=>value.Length==17&&value.Split(':').All(part=>part.Length==2&&part.All(Uri.IsHexDigit));
    private static byte[] Shared(ECDiffieHellman own,string encoded)
    {
        byte[] der=Convert.FromBase64String(encoded);
        using var peer=ECDiffieHellman.Create();
        peer.ImportSubjectPublicKeyInfo(der,out int count);
        if(count!=der.Length||peer.KeySize!=256)throw new CryptographicException(I18n.Diagnostic("MTA key exchange is invalid.", "e49f355c5af7"));
        return own.DeriveRawSecretAgreement(peer.PublicKey);
    }
    private static byte[] Ctr(byte[] key,byte[] input)
    {
        using var aes=Aes.Create();aes.Key=key;aes.Mode=CipherMode.ECB;aes.Padding=PaddingMode.None;
        using var encryptor=aes.CreateEncryptor();
        byte[] counter="0102030405060708"u8.ToArray(),block=new byte[16],output=new byte[input.Length];
        for(int offset=0;offset<input.Length;offset+=16)
        {
            _=encryptor.TransformBlock(counter,0,16,block,0);
            for(int index=0;index<Math.Min(16,input.Length-offset);index++)output[offset+index]=(byte)(input[offset+index]^block[index]);
            for(int index=counter.Length-1;index>=0;index--)if(++counter[index]!=0)break;
        }
        CryptographicOperations.ZeroMemory(block);
        return output;
    }
    internal static byte[] EncodeCredentials(Credentials value,PeerStatus peer,bool allowLegacy)
    {
        ValidateCredentials(value);
        if(peer.PublicKey==null)
        {
            if(!allowLegacy)throw new CryptographicException(I18n.Diagnostic("This MTA counterpart does not support an encrypted BLE key exchange.", "a9a573fd6775"));
            return JsonSerializer.SerializeToUtf8Bytes(new{ssid=value.Ssid,psk=value.Password,mac=value.Mac,port=value.Port,id=value.Id});
        }
        using var own=ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        byte[] secret=Shared(own,peer.PublicKey);
        try
        {
            string Encode(string plain)=>Convert.ToBase64String(Ctr(secret,Encoding.UTF8.GetBytes(plain)));
            return JsonSerializer.SerializeToUtf8Bytes(new{ssid=Encode(value.Ssid),psk=Encode(value.Password),mac=Encode(value.Mac),
                port=value.Port,id=value.Id,key=Convert.ToBase64String(own.ExportSubjectPublicKeyInfo())});
        }
        finally{CryptographicOperations.ZeroMemory(secret);}
    }
    internal static Credentials DecodeCredentials(byte[] data,ECDiffieHellman own,bool allowLegacy)
    {
        int offset=Array.IndexOf(data,(byte)'{');
        if(offset<0||offset>16||data.Length>4096)throw new IOException(I18n.Diagnostic("Invalid MTA-BLE request.", "ed073e7a4895"));
        using var document=JsonDocument.Parse(data.AsMemory(offset),new JsonDocumentOptions{MaxDepth=8});
        var root=document.RootElement;
        string ssid=HuaweiDiscovery.Text(root,"ssid"),password=HuaweiDiscovery.Text(root,"psk"),mac=HuaweiDiscovery.Text(root,"mac");
        string remote=HuaweiDiscovery.Text(root,"key");
        if(remote.Length>0)
        {
            byte[] secret=Shared(own,remote);
            try
            {
                string Decode(string encrypted)=>new UTF8Encoding(false,true).GetString(Ctr(secret,Convert.FromBase64String(encrypted)));
                ssid=Decode(ssid);password=Decode(password);mac=Decode(mac);
            }
            finally{CryptographicOperations.ZeroMemory(secret);}
        }
        else if(!allowLegacy)throw new CryptographicException(I18n.Diagnostic("The MTA counterpart has offered unencrypted WLAN data.", "7626791d74fa"));
        var value=new Credentials(ssid,password,mac,HuaweiDiscovery.Number(root,"port"),HuaweiDiscovery.Text(root,"id"),
            remote.Length==0?null:remote);
        ValidateCredentials(value);
        return value;
    }
    private static void ValidateCredentials(Credentials value)
    {
        if(value.Ssid.Length is <1 or >32||Encoding.UTF8.GetByteCount(value.Ssid)>32||value.Password.Length is <8 or >63||
            value.Ssid.Any(char.IsControl)||value.Password.Any(char.IsControl)||!ValidMac(value.Mac)||value.Port is <1 or >65535||
            value.Id is {Length:>80})throw new FormatException(I18n.Diagnostic("Check MTA-Wi-Fi-Direct group data.", "0561900fdf94"));
    }
    internal static X509Certificate2 Certificate(System.Net.IPAddress address)
    {
        using var rsa=RSA.Create(2048);
        var request=new CertificateRequest("CN=MultiTunnelDL MTA",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        var san=new SubjectAlternativeNameBuilder();san.AddIpAddress(address);
        request.CertificateExtensions.Add(san.Build());
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5),DateTimeOffset.UtcNow.AddDays(1));
    }
}
