using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace MultiTunnelDL.Core;

internal static class MtaReceiver
{
    private sealed record Staged(string Id,string Name,long Bytes,string Path,string Hash);
    internal static async Task<string> CertificateFingerprint(LocalLink link,IPAddress peer,int port,CancellationToken owner)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);timeout.CancelAfter(TimeSpan.FromSeconds(15));
        string? fingerprint=null;
        using var connection=await link.Connect(peer,port,timeout.Token).ConfigureAwait(false);
        using var tls=new SslStream(connection,false,(_,certificate,_,_)=>certificate!=null&&
            (fingerprint=Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData())))!=null);
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost=peer.ToString(),EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
            CertificateRevocationCheckMode=X509RevocationMode.NoCheck,
            CertificateChainPolicy=new X509ChainPolicy{DisableCertificateDownloads=true,RevocationMode=X509RevocationMode.NoCheck},
            AllowTlsResume=false
        },timeout.Token).ConfigureAwait(false);
        return fingerprint??throw new AuthenticationException(I18n.Diagnostic("MTA counterpart has not provided a certificate.", "3e251ee4aa2b"));
    }
    private static SocketsHttpHandler Handler(LocalLink link,IPAddress peer,int port,string fingerprint)
    {
        byte[] expected=Convert.FromHexString(LocalSendProtocol.Pin(fingerprint));
        return new SocketsHttpHandler
        {
            AllowAutoRedirect=false,UseProxy=false,UseCookies=false,AutomaticDecompression=DecompressionMethods.None,
            ConnectTimeout=TimeSpan.FromSeconds(15),
            SslOptions=new SslClientAuthenticationOptions
            {
                EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,AllowTlsResume=false,
                CertificateRevocationCheckMode=X509RevocationMode.NoCheck,
                CertificateChainPolicy=new X509ChainPolicy{DisableCertificateDownloads=true,RevocationMode=X509RevocationMode.NoCheck},
                RemoteCertificateValidationCallback=(_,certificate,_,_)=>certificate!=null&&
                    CryptographicOperations.FixedTimeEquals(expected,SHA256.HashData(certificate.GetRawCertData()))
            },
            ConnectCallback=async(context,token)=>
            {
                if(context.DnsEndPoint.Port!=port||context.DnsEndPoint.Host!=peer.ToString())
                    throw new IOException(I18n.Diagnostic("MTA file channel has changed the confirmed counterpart.", "9732a901c564"));
                return await link.Connect(peer,port,token).ConfigureAwait(false);
            }
        };
    }
    private static async Task Download(HttpClient http,Uri address,FileStream output,long limit,CancellationToken owner)
    {
        using var opening=CancellationTokenSource.CreateLinkedTokenSource(owner);opening.CancelAfter(TimeSpan.FromSeconds(30));
        using var response=await http.GetAsync(address,HttpCompletionOption.ResponseHeadersRead,opening.Token).ConfigureAwait(false);
        if(response.StatusCode!=HttpStatusCode.OK||response.Content.Headers.ContentLength>limit||
            response.Content.Headers.ContentEncoding.Count!=0)throw new IOException(I18n.Diagnostic("MTA file server reports an invalid archive response.", "316d088c1911"));
        await using var input=await response.Content.ReadAsStreamAsync(owner).ConfigureAwait(false);
        byte[] buffer=new byte[65536];
        while(true)
        {
            using var idle=CancellationTokenSource.CreateLinkedTokenSource(owner);idle.CancelAfter(TimeSpan.FromSeconds(60));
            int count=await input.ReadAsync(buffer.AsMemory(),idle.Token).ConfigureAwait(false);
            if(count==0)break;
            if(count>limit-output.Length)throw new IOException(I18n.Diagnostic("MTA archive exceeds the confirmed size limit.", "4603a3c8b3d3"));
            await output.WriteAsync(buffer.AsMemory(0,count),owner).ConfigureAwait(false);
        }
        if(output.Length==0||response.Content.Headers.ContentLength is {} expected&&expected!=output.Length)
            throw new IOException(I18n.Diagnostic("MTA archive is incomplete.", "b8ff929a1421"));
        await output.FlushAsync(owner).ConfigureAwait(false);output.Flush(true);
    }
    private static async Task<Staged[]> Extract(FileStream archive,MtaProtocol.Offer offer,string directory,Action<long> progress,CancellationToken token)
    {
        archive.Position=0;
        using var zip=new ZipArchive(archive,ZipArchiveMode.Read,leaveOpen:true);
        if(zip.Entries.Count!=offer.Count)throw new IOException(I18n.Diagnostic("MTA archive contains a different number of files than confirmed.", "aa91b0d93a1d"));
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries=new List<(ZipArchiveEntry Entry,string Name)>();
        long length=0;
        foreach(var entry in zip.Entries)
        {
            // Android MTA ZIPs use an ordinal directory prefix. Never create paths
            // from that prefix or any archive metadata on the receiving system.
            string[] parts=entry.FullName.Split('/');
            if(parts.Length is <1 or >2||parts.Length==2&&(parts[0].Length==0||!parts[0].All(char.IsAsciiDigit))||
                entry.Name.Length==0||entry.Length<0||entry.Length>offer.Bytes-length||
                (entry.ExternalAttributes&(int)FileAttributes.ReparsePoint)!=0||
                ((entry.ExternalAttributes>>16)&0xf000)==0xa000)
                throw new IOException(I18n.Diagnostic("MTA archive contains a non-permissible file structure.", "71d0aff1f377"));
            string name=LocalSendProtocol.FileName(parts[^1]);
            if(!names.Add(name))throw new IOException(I18n.Diagnostic("MTA archive contains duplicate file names.", "5cc1caca2616"));
            entries.Add((entry,name));length+=entry.Length;
        }
        if(length!=offer.Bytes||entries[0].Name!=offer.Name)
            throw new IOException(I18n.Diagnostic("MTA archive does not correspond to the confirmed offer.", "887c7c43d5c2"));
        var staged=new List<Staged>();
        var owned=new List<string>();
        try
        {
            long done=0;
            for(int index=0;index<entries.Count;index++)
            {
                var item=entries[index];
                if(LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory)throw new IOException(I18n.Diagnostic("MTA reception folder has been changed.", "f4e2095d5e86"));
                string path=Path.Combine(directory,".mtdl-mta-"+Guid.NewGuid().ToString("N")+".part");
                await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous);
                owned.Add(path);
                await using var input=item.Entry.Open();
                using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var crc=new Crc32Accumulator();
                byte[] buffer=new byte[65536];long written=0;
                while(true)
                {
                    int size=await input.ReadAsync(buffer.AsMemory(),token).ConfigureAwait(false);
                    if(size==0)break;
                    if(size>item.Entry.Length-written)throw new IOException(I18n.Diagnostic("MTA archive entry is larger than announced.", "5907f7b52103"));
                    await output.WriteAsync(buffer.AsMemory(0,size),token).ConfigureAwait(false);
                    sha.AppendData(buffer,0,size);crc.Append(buffer.AsSpan(0,size));written+=size;progress(done+written);
                }
                if(written!=item.Entry.Length||crc.Value!=item.Entry.Crc32)
                    throw new IOException(I18n.Diagnostic("MTA archive entry has an invalid CRC32 checksum.", "3f07c14b7e95"));
                await output.FlushAsync(token).ConfigureAwait(false);output.Flush(true);
                done+=written;
                staged.Add(new((index+1).ToString(),item.Name,written,path,Convert.ToHexStringLower(sha.GetHashAndReset())));
            }
            return staged.ToArray();
        }
        catch
        {
            foreach(string path in owned)try{File.Delete(path);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
            throw;
        }
    }
    internal static async Task Receive(LocalLink link,IPAddress peer,int port,string fingerprint,string directory,long maximum,
        Func<MtaProtocol.Offer,CancellationToken,Task<bool>> approve,Func<string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish,
        Action<long> progress,Action<LocalSendFileResult> completed,CancellationToken token)
    {
        using var handler=Handler(link,peer,port,fingerprint);
        using var invoker=new HttpMessageInvoker(handler,false);
        using var http=new HttpClient(handler,false){Timeout=Timeout.InfiniteTimeSpan};
        OfflineTestGuard.RequireLive();
        using var ws=new ClientWebSocket();
        ws.Options.HttpVersion=HttpVersion.Version11;
        ws.Options.HttpVersionPolicy=HttpVersionPolicy.RequestVersionExact;
        using(var opening=CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            opening.CancelAfter(TimeSpan.FromSeconds(30));
            await ws.ConnectAsync(new UriBuilder("wss",peer.ToString(),port,"/websocket").Uri,invoker,opening.Token).ConfigureAwait(false);
        }
        var version=await MtaProtocol.Read(ws,token).ConfigureAwait(false);
        if(!version.Is("action",MtaProtocol.Version))throw new IOException(I18n.Diagnostic("MTA counterpart does not start a version agreement.", "57b291d0023d"));
        int protocol=HuaweiDiscovery.Number(version.Payload,"version");
        if(protocol<1)throw new IOException(I18n.Diagnostic("MTA version is invalid.", "96746d5d1904"));
        await MtaProtocol.Ack(ws,version,new{version=1,threadLimit=1},token).ConfigureAwait(false);
        var message=await MtaProtocol.Read(ws,token).ConfigureAwait(false);
        if(!message.Is("action",MtaProtocol.Request))throw new IOException(I18n.Diagnostic("MTA counterpart did not send a file offer.", "060d736f7a99"));
        var offer=MtaProtocol.ParseOffer(message.Payload);
        await MtaProtocol.Ack(ws,message,null,token).ConfigureAwait(false);
        if(offer.Bytes>maximum)
        {
            await MtaProtocol.Send(ws,"action",100,MtaProtocol.Status,MtaProtocol.Result(offer.Task,3,"user refuse"),token).ConfigureAwait(false);
            throw new IOException(I18n.Diagnostic("MTA file offering exceeds the confirmed storage limit.", "8523043ec671"));
        }
        long archiveLimit=checked(offer.Bytes+Math.Max(16*1024*1024,offer.Bytes/10));
        long required=offer.Text==null?checked(archiveLimit+offer.Bytes):offer.Bytes;
        if(new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<required||
            !await approve(offer,token).ConfigureAwait(false))
        {
            await MtaProtocol.Send(ws,"action",100,MtaProtocol.Status,MtaProtocol.Result(offer.Task,3,"user refuse"),token).ConfigureAwait(false);
            throw new IOException(I18n.Diagnostic("MTA file offer was rejected or the storage space is not enough.", "6b5ad6335243"));
        }
        string? archivePath=null;
        var staged=new List<Staged>();
        try
        {
            if(offer.Text!=null)
            {
                string path=Path.Combine(directory,".mtdl-mta-"+Guid.NewGuid().ToString("N")+".part");
                byte[] bytes=Encoding.UTF8.GetBytes(offer.Text);
                await using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.Asynchronous))
                {
                    staged.Add(new("text",offer.Name,bytes.Length,path,Convert.ToHexStringLower(SHA256.HashData(bytes))));
                    await output.WriteAsync(bytes,token).ConfigureAwait(false);await output.FlushAsync(token).ConfigureAwait(false);output.Flush(true);
                }
                progress(bytes.Length);
            }
            else
            {
                if(LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory)throw new IOException(I18n.Diagnostic("MTA reception folder has been changed.", "f4e2095d5e86"));
                string path=Path.Combine(directory,".mtdl-mta-archive-"+Guid.NewGuid().ToString("N")+".part");
                await using(var archive=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,
                    FileOptions.Asynchronous|FileOptions.RandomAccess))
                {
                    archivePath=path;
                    Uri url=new UriBuilder("https",peer.ToString(),port,"/download"){Query="taskId="+Uri.EscapeDataString(offer.Task)}.Uri;
                    await Download(http,url,archive,archiveLimit,token).ConfigureAwait(false);
                    staged.AddRange(await Extract(archive,offer,directory,progress,token).ConfigureAwait(false));
                }
                File.Delete(archivePath);archivePath=null;
            }
            foreach(var file in staged)
            {
                token.ThrowIfCancellationRequested();
                completed(publish(file.Path,new LocalSendIncomingFile(file.Id,file.Name,file.Bytes,LocalSendProtocol.FileType(file.Name),null),file.Hash,token));
            }
            await MtaProtocol.Send(ws,"action",100,MtaProtocol.Status,MtaProtocol.Result(offer.Task,1,"ok"),token).ConfigureAwait(false);
            var accepted=await MtaProtocol.Read(ws,token,15).ConfigureAwait(false);
            if(!accepted.Is("ack",MtaProtocol.Status)||accepted.Id!=100)throw new IOException(I18n.Diagnostic("MTA counterpart did not confirm the file completion.", "3fa937505294"));
        }
        finally
        {
            if(archivePath!=null)try{File.Delete(archivePath);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
            foreach(var file in staged)try{File.Delete(file.Path);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
        }
    }
}
