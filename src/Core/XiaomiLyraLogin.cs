using System.Buffers.Binary;
using System.Formats.Asn1;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

// Explicit QR authorization with Xiaomi. The provided HttpClient belongs to
// the selected protected route. Redirects and cookies are handled within this
// provider so credentials never leave the allowed Xiaomi HTTPS endpoints.
internal sealed class XiaomiLyraLogin(HttpClient http,string region,Func<bool> allowed)
{
    private static readonly Uri Account=new("https://account.xiaomi.com/");
    private readonly CookieContainer cookies=new();
    private sealed record Credential(string UserId,string CUserId,string Security,string ServiceToken);
    internal static readonly string[] Regions=["cn","sg","de","ru","i2","us"];
    internal static Uri Endpoint(string region)=>new("https://"+(region=="cn"?"":region+"-")+"idm.api.io.mi.com/");
    private static string Required(JsonElement root,string name)
    {
        string value=HuaweiDiscovery.Text(root,name);
        if(value.Length is <1 or >65536||value.Any(char.IsControl))throw new IOException((I18n.Diagnostic("Xiaomi registration does not report a valid field", "e55f8a08e7e2") + " ")+name+".");
        return value;
    }
    private static Uri Trusted(Uri uri)
    {
        string host=uri.IdnHost.ToLowerInvariant();
        bool known=host=="mi.com"||host.EndsWith(".mi.com",StringComparison.Ordinal)||
            host=="xiaomi.com"||host.EndsWith(".xiaomi.com",StringComparison.Ordinal);
        if(!known||uri.Scheme!="https"||uri.Port!=443||uri.UserInfo.Length!=0||uri.Fragment.Length!=0||uri.AbsoluteUri.Length>8192)
            throw new IOException(I18n.Diagnostic("Xiaomi login refers to an unsupported HTTPS address.", "85c213e81124"));
        return uri;
    }
    private static Uri Query(Uri address,IEnumerable<KeyValuePair<string,string>> fields)
    {
        var builder=new UriBuilder(address);
        string parameters=string.Join("&",fields.Select(pair=>Uri.EscapeDataString(pair.Key)+"="+Uri.EscapeDataString(pair.Value)));
        builder.Query=address.Query.TrimStart('?') is {Length:>0} current?current+"&"+parameters:parameters;
        return Trusted(builder.Uri);
    }
    private static Uri Query(Uri address,params (string Key,string Value)[] fields)=>Query(address,fields.Select(field=>new KeyValuePair<string,string>(field.Key,field.Value)));

    private async Task<(byte[] Bytes,Uri Final)> Request(Uri initial,CancellationToken owner,int seconds=30,int maximum=1024*1024,
        string? payload=null,string? explicitCookie=null)
    {
        Uri address=Trusted(initial);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        var token=timeout.Token;
        try
        {
            for(int redirects=0;redirects<=6;redirects++)
            {
                if(!allowed())throw new IOException(I18n.Diagnostic("Xiaomi application has been revoked.", "327f2c015f47"));
                using var request=new HttpRequestMessage(payload==null?HttpMethod.Get:HttpMethod.Post,address);
                request.Options.Set(Transport.NoRedirect,true);
                request.Headers.UserAgent.ParseAdd(payload==null?"MultiTunnelDL/0.8.35 (Windows)":"IDM");
                string cookie=explicitCookie??cookies.GetCookieHeader(address);
                if(cookie.Length>0)
                {
                    if(cookie.Length>32768||cookie.Any(char.IsControl))throw new IOException(I18n.Diagnostic("Xiaomi registration cookie is invalid.", "2e180c518145"));
                    request.Headers.TryAddWithoutValidation("Cookie",cookie);
                }
                if(payload!=null)
                {
                    request.Content=new StringContent(payload,Encoding.UTF8,"application/x-www-form-urlencoded");
                    request.Headers.TryAddWithoutValidation("X-XIAOMI-PROTOCAL-FLAG","PROTOCAL-HTTPS");
                    request.Headers.TryAddWithoutValidation("MIOT-ENCRYPT-ALGORITHM","ENCRYPT-AES");
                    request.Headers.TryAddWithoutValidation("SHA-ALGORITHM","HASH-SHA256");
                }
                using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
                if(response.Headers.TryGetValues("Set-Cookie",out var values))
                    foreach(string item in values)
                        try{cookies.SetCookies(address,item);}catch(CookieException){}
                if((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
                {
                    if(payload!=null||response.Headers.Location==null||redirects==6)
                        throw new IOException(I18n.Diagnostic("Xiaomi registration reports an unsupported forwarding.", "b21d235bcb1a"));
                    address=Trusted(new Uri(address,response.Headers.Location));
                    continue;
                }
                if(!response.IsSuccessStatusCode)throw new IOException((I18n.Diagnostic("Xiaomi sign-up reports HTTP", "2d188064018b") + " ")+(int)response.StatusCode+".");
                if(response.Content.Headers.ContentLength>maximum)throw new IOException(I18n.Diagnostic("Xiaomi sign-up response is too big.", "d552c5421be7"));
                await using var stream=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                using var output=new MemoryStream();
                byte[] buffer=new byte[16384];
                while(true)
                {
                    int read=await stream.ReadAsync(buffer.AsMemory(),token).ConfigureAwait(false);
                    if(read==0)break;
                    if(output.Length+read>maximum)throw new IOException(I18n.Diagnostic("Xiaomi sign-up response is too big.", "d552c5421be7"));
                    output.Write(buffer,0,read);
                }
                return (output.ToArray(),address);
            }
            throw new IOException(I18n.Diagnostic("Too many Xiaomi sign-up forwards.", "55c9024aecf0"));
        }
        catch(HttpRequestException error)
        {throw new IOException(I18n.Diagnostic("Xiaomi HTTPS request failed", "ed6a446fb666")+(error.StatusCode==null?".":" ("+(int)error.StatusCode.Value+")."));}
    }
    private static JsonDocument Json(byte[] bytes)
    {
        ReadOnlyMemory<byte> document=bytes;
        if(bytes.AsSpan().StartsWith("&&&START&&&"u8))document=bytes.AsMemory(11);
        var parsed=JsonDocument.Parse(document,new JsonDocumentOptions{MaxDepth=24});
        if(parsed.RootElement.ValueKind==JsonValueKind.Object)return parsed;
        parsed.Dispose();throw new IOException(I18n.Diagnostic("Invalid Xiaomi registration reply.", "7600c2544499"));
    }
    private static void Success(JsonElement value)
    {
        int code=HuaweiDiscovery.Number(value,"code");
        if(code!=0)throw new IOException((I18n.Diagnostic("Xiaomi account request not confirmed (code)", "3b9535e30faf") + " ")+code+").");
    }
    private async Task<Credential> Authenticate(string locale,Action<byte[],DateTimeOffset> showCode,CancellationToken token)
    {
        using var initial=Json((await Request(Query(new Uri(Account,"pass/serviceLogin"),("sid","miconnect"),("_json","true")),token).ConfigureAwait(false)).Bytes);
        var parameters=new Dictionary<string,string>();
        foreach(string field in new[]{"sid","qs","callback","serviceParam","_sign"})parameters[field]=Required(initial.RootElement,field);
        parameters["_qrsize"]="400";parameters["_locale"]=locale.Replace('-','_');parameters["_hasLogo"]="false";
        using var qr=Json((await Request(Query(new Uri(Account,"longPolling/loginUrl"),parameters),token).ConfigureAwait(false)).Bytes);
        Success(qr.RootElement);
        int lifetime=HuaweiDiscovery.Number(qr.RootElement,"timeout");
        if(lifetime is <10 or >600)throw new IOException(I18n.Diagnostic("Xiaomi has not reported a valid QR registration period.", "77100f416f96"));
        Uri poll=Trusted(new Uri(Required(qr.RootElement,"lp")));
        byte[] image=(await Request(Trusted(new Uri(Required(qr.RootElement,"qr"))),token,maximum:512*1024).ConfigureAwait(false)).Bytes;
        if(image.Length<24||!image.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10})||
            !image.AsSpan(12,4).SequenceEqual("IHDR"u8)||BinaryPrimitives.ReadUInt32BigEndian(image.AsSpan(16)) is 0 or >1024||
            BinaryPrimitives.ReadUInt32BigEndian(image.AsSpan(20)) is 0 or >1024)
            throw new IOException(I18n.Diagnostic("Xiaomi has not provided a valid QR image.", "8aad8dd4cb4c"));
        DateTimeOffset expires=DateTimeOffset.UtcNow.AddSeconds(lifetime);
        showCode(image,expires);
        while(DateTimeOffset.UtcNow<expires)
        {
            token.ThrowIfCancellationRequested();
            byte[] response;
            try
            {
                int remaining=(int)Math.Clamp((expires-DateTimeOffset.UtcNow).TotalSeconds,1,50);
                response=(await Request(poll,token,remaining).ConfigureAwait(false)).Bytes;
            }
            catch(OperationCanceledException)when(!token.IsCancellationRequested){continue;}
            using var authorization=Json(response);
            Success(authorization.RootElement);
            var root=authorization.RootElement;
            string user=HuaweiDiscovery.Text(root,"userId");
            if(user.Length==0&&root.TryGetProperty("userId",out var numeric)&&numeric.ValueKind==JsonValueKind.Number)user=numeric.GetRawText();
            if(user.Length is <1 or >128||user.Any(char.IsControl))throw new IOException(I18n.Diagnostic("Xiaomi registration does not contain a valid account identifier.", "1657d1a53fde"));
            string cUser=HuaweiDiscovery.Text(root,"cUserId"),security=Required(root,"ssecurity");
            Uri callback=Trusted(new Uri(Required(root,"location")));
            var exchanged=await Request(callback,token).ConfigureAwait(false);
            string? specific=null,generic=null;
            foreach(Uri address in new[]{callback,exchanged.Final,Endpoint(region),Endpoint("cn")})
                foreach(Cookie cookie in cookies.GetCookies(address))
                {
                    if(cookie.Name=="miconnect_serviceToken")specific=cookie.Value;
                    else if(cookie.Name=="serviceToken")generic=cookie.Value;
                }
            string? service=specific??generic;
            if(string.IsNullOrWhiteSpace(service)||service.Length>16384||cUser.Length>4096||service.Any(char.IsControl)||cUser.Any(char.IsControl)||
                service.Contains(';')||cUser.Contains(';'))
                throw new IOException(I18n.Diagnostic("Xiaomi has not issued valid HyperConnect service access.", "b3ff1f32d0c7"));
            return new(user,cUser,security,service);
        }
        throw new TimeoutException(I18n.Diagnostic("The Xiaomi QR code has expired.", "211eb2aee16f"));
    }

    private async Task<JsonElement> AccountPost(Credential credential,string path,byte[] value,CancellationToken token)
    {
        byte[] nonce=new byte[12];RandomNumberGenerator.Fill(nonce.AsSpan(0,8));
        BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(8),(uint)(DateTimeOffset.UtcNow.ToUnixTimeSeconds()/60));
        byte[] security=Convert.FromBase64String(credential.Security);
        if(security.Length is <16 or >64)throw new CryptographicException(I18n.Diagnostic("Xiaomi account key is invalid.", "2c21c3a7a57a"));
        byte[] key=SHA256.HashData([..security,..nonce]);
        CryptographicOperations.ZeroMemory(security);
        try
        {
            string encrypted=Convert.ToBase64String(XiaomiLyraCrypto.Seal(key,value));
            const string alphabet="abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
            string random=new(Enumerable.Range(0,10).Select(_=>alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)]).ToArray());
            string signature=Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("POST&"+path+"&data="+encrypted+
                "&rc4_hash__="+random+"&"+Convert.ToBase64String(key))));
            string form=string.Join("&",new[]{("_nonce",Convert.ToBase64String(nonce)),("data",encrypted),("rc4_hash__",random),("signature",signature)}
                .Select(pair=>Uri.EscapeDataString(pair.Item1)+"="+Uri.EscapeDataString(pair.Item2)));
            string cookie="serviceToken="+credential.ServiceToken+"; cUserId="+credential.CUserId;
            byte[] raw=(await Request(new Uri(Endpoint(region),"app"+path),token,25,payload:form,explicitCookie:cookie).ConfigureAwait(false)).Bytes;
            byte[] clear=raw.AsSpan().StartsWith("{"u8)?raw:XiaomiLyraCrypto.Open(key,Convert.FromBase64String(Encoding.ASCII.GetString(raw)));
            using var result=Json(clear);
            Success(result.RootElement);
            if(!result.RootElement.TryGetProperty("result",out var body)||body.ValueKind!=JsonValueKind.Object)
                throw new IOException(I18n.Diagnostic("Xiaomi does not report a valid registration certificate.", "3c089eff8958"));
            return body.Clone();
        }
        finally{CryptographicOperations.ZeroMemory(key);}
    }

    internal async Task Register(int[] types,string profile,string locale,Action<byte[],DateTimeOffset> qr,
        Action<int> registering,Action<XiaomiLyraIdentityView> saved,CancellationToken token)
    {
        if(!Regions.Contains(region)||types.Length is <1 or >2||types.Any(type=>type is not (4 or 21))||types.Distinct().Count()!=types.Length)
            throw new FormatException(I18n.Diagnostic("Select Xiaomi region and device identities.", "763f90205922"));
        const string service="/appgateway/miot/miconnect_server/MiconnectService/common/";
        var credential=await Authenticate(locale,qr,token).ConfigureAwait(false);
        var authorityResponse=await AccountPost(credential,service+"lv2Cert","{}"u8.ToArray(),token).ConfigureAwait(false);
        using var authority=X509Certificate2.CreateFromPem(Required(authorityResponse,"cert"));
        foreach(int type in types)
        {
            if(!allowed())throw new IOException(I18n.Diagnostic("Xiaomi application has been revoked.", "327f2c015f47"));
            registering(type);
            var material=XiaomiLyraIdentity.RegistrationKey(credential.UserId,type,profile);
            try
            {
                using var key=ECDsa.Create();
                key.ImportPkcs8PrivateKey(material.Key,out int used);
                if(used!=material.Key.Length||key.KeySize!=256)throw new CryptographicException(I18n.Diagnostic("Xiaomi device key is invalid.", "cfb00d1a247c"));
                var dn=new AsnWriter(AsnEncodingRules.DER);
                using(dn.PushSequence())using(dn.PushSetOf())using(dn.PushSequence())
                {
                    dn.WriteObjectIdentifier("2.5.4.3");
                    dn.WriteCharacterString(UniversalTagNumber.UTF8String,XiaomiLyraIdentity.DeviceSubject(credential.UserId,material.DeviceId,type));
                }
                var request=new CertificateRequest(new X500DistinguishedName(dn.Encode()),key,HashAlgorithmName.SHA256);
                string csr=request.CreateSigningRequestPem();
                byte[] payload=[..JsonSerializer.SerializeToUtf8Bytes(new{did=XiaomiLyraIdentity.DeviceHash(material.DeviceId),deviceType=type,csr}),10];
                var response=await AccountPost(credential,service+"lyra/getCert",payload,token).ConfigureAwait(false);
                using var certificate=X509Certificate2.CreateFromPem(Required(response,"cert"));
                token.ThrowIfCancellationRequested();
                if(!allowed())throw new IOException(I18n.Diagnostic("Xiaomi application has been revoked.", "327f2c015f47"));
                saved(XiaomiLyraIdentity.SaveRegistered(credential.UserId,material.DeviceId,type,material.Key,authority.RawData,certificate.RawData,profile));
            }
            finally{CryptographicOperations.ZeroMemory(material.Key);}
        }
    }
}
