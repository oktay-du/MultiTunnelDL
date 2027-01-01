using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Renci.SshNet;

namespace MultiTunnelDL.Core;

public sealed record KdeSftpRequest(string Session,bool Legacy=false,bool Confirm=false);
public sealed record KdeSftpRoot(string Id,string Name,string Path);
public sealed record KdeSftpStatus(string State="idle",string? Offer=null,string? Fingerprint=null,
    KdeSftpRoot[]? Roots=null,DateTimeOffset? Expires=null,string? Issue=null);
public sealed record KdeSftpListRequest(string Session,string Offer,string Root,string? Path=null,bool Confirm=false);
public sealed record KdeSftpDirectory(string Offer,string Root,string Path,SshFileEntry[] Entries);
public sealed record KdeSftpFileRequest(string Session,string Offer,string Root,string Path,string? Revision=null,bool Confirm=false);
public sealed record KdeSftpFileReview(string Session,string Offer,string Root,string Path,string Name,long Bytes,
    DateTimeOffset? Modified,string Fingerprint,string Revision);
public sealed record KdeSftpClose(string Session,bool Confirm=false);

internal sealed partial class KdeConnectSession
{
    private sealed record SftpOffer(string Id,int Port,string User,string Password,string Fingerprint,KdeSftpRoot[] Roots,
        DateTimeOffset Expires,bool Legacy)
    {
        public override string ToString()=>Id;
    }
    private readonly SemaphoreSlim sftpActions=new(1,1);
    private DateTimeOffset sftpRequested;
    private bool sftpLegacy;
    private SftpOffer? sftpOffer;
    private KdeSftpDirectory? sftpListing;
    private void ClearSftp()
    {
        lock(gate)
        {
            sftpRequested=default;sftpOffer=null;sftpListing=null;
            status=status with{Sftp=new()};
        }
    }
    private void RefreshSftp()
    {
        lock(gate)
        {
            var expires=sftpOffer?.Expires??sftpRequested;
            if(expires!=default&&expires<=DateTimeOffset.UtcNow)
            {
                sftpRequested=default;sftpOffer=null;sftpListing=null;
                status=status with{Sftp=new("expired",Issue:"File access expired.")};
            }
        }
    }
    internal async Task<bool> RequestSftp(KdeSftpRequest request,CancellationToken token)
    {
        if(!request.Confirm||!review.RemoteSftp)throw new FormatException(I18n.Diagnostic("Confirm file access to this paired device.", "055c522a609d"));
        RequireCapability(request.Session,KdeConnectWire.SftpRequest);
        await sftpActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            RequireCapability(request.Session,KdeConnectWire.SftpRequest);
            lock(gate)
            {
                sftpOffer=null;sftpListing=null;sftpLegacy=request.Legacy;sftpRequested=DateTimeOffset.UtcNow.AddSeconds(30);
                status=status with{Sftp=new("requesting",Expires:sftpRequested)};
            }
            try{await Write(KdeConnectWire.SftpRequest,new{startBrowsing=true},token).ConfigureAwait(false);}
            catch{ClearSftp();throw;}
            return true;
        }
        finally{sftpActions.Release();}
    }
    private static string SshCertificateFingerprint(System.Security.Cryptography.X509Certificates.X509Certificate2 cert)
    {
        using var rsa=cert.GetRSAPublicKey()??throw new IOException(I18n.Diagnostic("KDE Connect device key is not an RSA key.", "35429c69d652"));
        var values=rsa.ExportParameters(false);
        using var wire=new MemoryStream();
        void Field(ReadOnlySpan<byte> value,bool integer=false)
        {
            if(integer)while(value.Length>1&&value[0]==0)value=value[1..];
            bool pad=integer&&value.Length>0&&(value[0]&128)!=0;
            Span<byte> size=stackalloc byte[4];BinaryPrimitives.WriteInt32BigEndian(size,value.Length+(pad?1:0));
            wire.Write(size);if(pad)wire.WriteByte(0);wire.Write(value);
        }
        Field("ssh-rsa"u8);Field(values.Exponent!,true);Field(values.Modulus!,true);
        return Convert.ToHexStringLower(SHA256.HashData(wire.ToArray()));
    }
    private static string[] SftpStrings(KdePacket packet,string key,int max)
    {
        if(!packet.Body.TryGetProperty(key,out var array)||array.ValueKind!=JsonValueKind.Array)return [];
        if(array.GetArrayLength()>max)throw new IOException(I18n.Diagnostic("Too many shared KDE Connect folders.", "6d8fa93009ba"));
        return array.EnumerateArray().Select(item=>item.ValueKind==JsonValueKind.String?item.GetString()??"":throw new IOException(I18n.Diagnostic("Invalid folder information.", "3686816a353b"))).ToArray();
    }
    private void ReceiveSftp(KdePacket packet)
    {
        lock(gate)
        {
            if(!status.Paired||sftpRequested<=DateTimeOffset.UtcNow)return;
            sftpRequested=default;sftpOffer=null;sftpListing=null;
            try
            {
                if(packet.Has("errorMessage"))throw new IOException(I18n.Diagnostic("The coupled device has refused file access.", "c17fd85a3ebb"));
                long port=packet.Number("port");
                string user=packet.Text("user"),password=packet.Text("password");
                if(port is <1716 or >1764||user.Length is <1 or >128||user.Any(char.IsControl)||password.Length>1024)
                    throw new IOException(I18n.Diagnostic("Invalid SFTP offer.", "9e87544e8919"));
                string ip=packet.Text("ip");
                if(ip.Length!=0&&(!IPAddress.TryParse(ip,out var advertised)||!link.IsPeer(advertised,peer)))
                    throw new IOException(I18n.Diagnostic("SFTP offer refers to another device.", "b3552b5e9eb7"));
                var paths=SftpStrings(packet,"multiPaths",64);var names=SftpStrings(packet,"pathNames",64);
                if(paths.Length==0)paths=[packet.Text("path")];
                var roots=new List<KdeSftpRoot>();
                foreach(string path in paths)
                {
                    string normalized=SshFileClient.PathName(path);
                    if(roots.Any(root=>root.Path==normalized))continue;
                    int index=Array.IndexOf(paths,path);
                    string name=index<names.Length?TvLibrary.Title(names[index],100):normalized;
                    roots.Add(new(Guid.NewGuid().ToString("N"),name.Length>0?name:normalized,normalized));
                }
                var expiry=DateTimeOffset.UtcNow.AddMinutes(5);
                string fingerprint=SshCertificateFingerprint(remote??throw new IOException(I18n.Diagnostic("Device certificate is missing.", "4716853d57da")));
                sftpOffer=new(Guid.NewGuid().ToString("N"),(int)port,user,password,fingerprint,roots.ToArray(),expiry,sftpLegacy);
                status=status with{Sftp=new("ready",sftpOffer.Id,fingerprint,roots.ToArray(),expiry)};
            }
            catch(Exception error)when(error is IOException or FormatException or CryptographicException)
            {status=status with{Sftp=new("failed",Issue:error is CryptographicException?"Device keys could not be checked.":TvLibrary.Title(error.Message,180))};}
        }
    }
    private PrivateKeyFile SftpPrivateKey()
    {
        byte[] pfx=Convert.FromBase64String(identity.Certificate);
        try
        {
            using var cert=System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12(pfx,null,
                System.Security.Cryptography.X509Certificates.X509KeyStorageFlags.EphemeralKeySet|
                System.Security.Cryptography.X509Certificates.X509KeyStorageFlags.Exportable);
            using var rsa=cert.GetRSAPrivateKey()??throw new IOException(I18n.Diagnostic("Own KDE Connect key is missing.", "f5f9120bd547"));
            byte[] der=rsa.ExportRSAPrivateKey();
            try
            {
                char[] pem=PemEncoding.Write("RSA PRIVATE KEY",der);
                byte[] data=Encoding.ASCII.GetBytes(pem);
                Array.Clear(pem);
                try{using var input=new MemoryStream(data,false);return new PrivateKeyFile(input);}
                finally{CryptographicOperations.ZeroMemory(data);}
            }
            finally{CryptographicOperations.ZeroMemory(der);}
        }
        finally{CryptographicOperations.ZeroMemory(pfx);}
    }
    private bool SftpAllowed(SftpOffer offer)
    {
        if(!Allowed())return false;
        lock(gate)return SftpOfferCurrent(offer);
    }
    private bool SftpOfferCurrent(SftpOffer offer)=>status.Paired&&sftpOffer==offer&&offer.Expires>DateTimeOffset.UtcNow;
    private (SftpOffer Offer,KdeSftpRoot Root,SshFileProfile Profile) SftpContext(string session,string offerId,string rootId)
    {
        RequireSession(session);
        lock(gate)
        {
            var offer=sftpOffer;
            if(!review.RemoteSftp||offer==null||offer.Id!=offerId||!SftpOfferCurrent(offer))
                throw new IOException(I18n.Diagnostic("KDE Connect file sharing has expired.", "c27050e3174a"));
            var root=offer.Roots.SingleOrDefault(root=>root.Id==rootId)??throw new FormatException(I18n.Diagnostic("Select shared folders.", "39b2ded30045"));
            var profile=new SshFileProfile(offer.Id,"KDE Connect",review.Adapter,review.AdapterId,peer.ToString(),offer.Port,root.Path,
                offer.User,offer.Password,null,null,"",offer.Fingerprint,offer.Legacy,false);
            return (offer,root,profile);
        }
    }
    internal async Task<KdeSftpDirectory> ListSftp(KdeSftpListRequest request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm folder query.", "b9c465d89002"));
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(stop.Token,token);
        linked.CancelAfter(TimeSpan.FromSeconds(40));
        await sftpActions.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            var (offer,root,profile)=SftpContext(request.Session,request.Offer,request.Root);
            string path=SshFileClient.Resource(profile,request.Path??root.Path);
            bool AllowedHere()=>SftpAllowed(offer);
            var list=await SshFileClient.List(profile,link,peer,path,AllowedHere,linked.Token,SftpPrivateKey).ConfigureAwait(false);
            lock(gate)
            {
                if(!SftpOfferCurrent(offer))throw new OperationCanceledException(linked.Token);
                return sftpListing=new(offer.Id,root.Id,path,list.Entries);
            }
        }
        finally{sftpActions.Release();}
    }
    internal KdeSftpFileReview PreviewSftp(KdeSftpFileRequest request)
    {
        var (offer,root,profile)=SftpContext(request.Session,request.Offer,request.Root);
        string path=SshFileClient.Resource(profile,request.Path);
        lock(gate)
        {
            if(!SftpOfferCurrent(offer)||sftpListing?.Offer!=offer.Id||sftpListing.Root!=root.Id)
                throw new IOException(I18n.Diagnostic("Show folders first.", "d42108f6ef9d"));
            var file=sftpListing.Entries.SingleOrDefault(entry=>entry.Path==path&&!entry.Directory)
                ??throw new IOException(I18n.Diagnostic("File is not in the current folder list.", "a059aaff5acf"));
            if(file.Bytes<0||file.Bytes>review.MaximumBytes)throw new IOException(I18n.Diagnostic("File exceeds the reception limit.", "722063eafd70"));
            string revision=Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
                {Session=Id,Offer=offer.Id,Root=root.Id,File=file,offer.Fingerprint,Directory=directory})));
            return new(Id,offer.Id,root.Id,path,file.Name,file.Bytes,file.Modified,offer.Fingerprint,revision);
        }
    }
    internal async Task<LocalSendFileResult> DownloadSftp(KdeSftpFileRequest request,CancellationToken token)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(stop.Token,token);
        await sftpActions.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            var file=PreviewSftp(request);
            if(!request.Confirm||request.Revision!=file.Revision)throw new FormatException(I18n.Diagnostic("Confirm the selected file.", "03520938b5ae"));
            var (offer,root,profile)=SftpContext(request.Session,request.Offer,request.Root);
            if(LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory||!Directory.Exists(directory)||
                new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<file.Bytes)
                throw new IOException(I18n.Diagnostic("The local reception destination is not available.", "3ccd793a2ff9"));
            string transfer=Guid.NewGuid().ToString("N"),staging=Path.Combine(directory,".mtdl-kde-sftp-"+transfer+".part");
            var start=DateTimeOffset.UtcNow;bool created=false;LocalSendFileResult? result=null;
            string outcome="failed";string? issue=null;
            bool AllowedHere()=>SftpAllowed(offer);
            try
            {
                string hash;
                Update(old=>old with{Transfer=file.Name,Bytes=0,TotalBytes=file.Bytes});
                await using(var output=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous))
                {
                    created=true;
                    var transferReview=new SshFileReview(file.Revision,offer.Id,peer.ToString(),file.Path,false,file.Name,file.Bytes,
                        file.Modified,review.MaximumBytes,offer.Fingerprint,"SFTP");
                    hash=await SshFileClient.Download(profile,link,peer,transferReview,output,
                        bytes=>Update(old=>old with{Bytes=bytes}),AllowedHere,linked.Token,SftpPrivateKey).ConfigureAwait(false);
                    await output.FlushAsync(linked.Token).ConfigureAwait(false);output.Flush(true);
                }
                if(!AllowedHere())throw new OperationCanceledException(linked.Token);
                result=publish(staging,new(transfer,file.Name,file.Bytes,LocalSendProtocol.FileType(file.Name),null),hash,linked.Token);
                created=false;outcome="received";return result;
            }
            catch(OperationCanceledException){outcome="cancelled";throw;}
            catch(IOException error){issue=TvLibrary.Title(error.Message,180);throw;}
            finally
            {
                if(created)try{File.Delete(staging);}catch(IOException){}catch(UnauthorizedAccessException){}
                history(new(transfer,"receive",peer.ToString(),offer.Fingerprint,start,DateTimeOffset.UtcNow,outcome,
                    result==null?[]:[result],"sftp",issue));
                Update(old=>old with{Transfer=null,Issue=issue??old.Issue});
            }
        }
        finally{sftpActions.Release();}
    }
    internal bool CloseSftp(KdeSftpClose request)
    {
        RequireSession(request.Session);
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("End Confirm File Access.", "ed89d3e65128"));
        ClearSftp();return true;
    }
}
