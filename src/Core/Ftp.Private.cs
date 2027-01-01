using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

internal sealed record PrivateFtpProfile(string Id,string Name,string Adapter,string AdapterId,string Peer,int Port,string Root,
    string Mode,string DataMode,string User,string Password,string? CertificatePin,string? TlsName,bool AtomicUpload)
{
    internal string Scheme=>Mode switch{"implicit"=>"ftpsi","explicit"=>"ftps",_=>"ftp"};
    internal PrivateFtpProfileView View=>new(Id,Name,Adapter,AdapterId,Peer,Port,Root,Mode,DataMode,User,Password.Length>0,CertificatePin,TlsName,AtomicUpload);
    public override string ToString()=>Name;
}
public sealed record PrivateFtpProfileView(string Id,string Name,string Adapter,string AdapterId,string Peer,int Port,string Root,
    string Mode,string DataMode,string User,bool HasPassword,string? CertificatePin,string? TlsName,bool AtomicUpload);
public sealed record PrivateFtpProfileRequest(string Name,string Adapter,string Peer,string User="anonymous",string? Password=null,
    string Root="/",int Port=21,string Mode="explicit",string DataMode="passive",string? CertificatePin=null,string? TlsName=null,
    string? AdapterId=null,string? Id=null,bool Confirm=false,bool AllowPlain=false,bool AtomicUpload=true);
public sealed record PrivateFtpProbeRequest(string Adapter,string Peer,int Port=21,string Mode="explicit",string? AdapterId=null,
    string? TlsName=null,bool Confirm=false);
public sealed record PrivateFtpCertificate(string Subject,string Sha256,DateTime NotBefore,DateTime NotAfter,bool NameMatches);
public sealed record PrivateFtpForget(string Id,bool Confirm=false);
public sealed record PrivateFtpListRequest(string Profile,string? Path=null,bool Confirm=false);
public sealed record PrivateFtpEntry(string Path,string Name,bool Directory,long? Bytes,string? Modified);
public sealed record PrivateFtpDirectory(string Path,PrivateFtpEntry[] Entries,string DataMode);
public sealed record PrivateFtpRequest(string Profile,string Path,string? Directory=null,string? Item=null,string? LocalPath=null,
    long? Bytes=null,string? Modified=null,long MaximumBytes=1073741824,string? Revision=null,bool Confirm=false,bool ReplaceExisting=false);
public sealed record PrivateFtpReview(string Revision,string Profile,string Peer,string Path,string Name,bool Upload,long? Bytes,
    string? Modified,long MaximumBytes,string Mode,string DataMode,bool AtomicUpload,bool ReplaceExisting=false);
public sealed record PrivateFtpStatus(string? Id=null,string State="idle",string? Profile=null,string? Name=null,bool Upload=false,
    long Bytes=0,long? Total=null,string? DataMode=null,string? Issue=null,bool Tree=false,int FilesCompleted=0,int TotalFiles=0,
    string? CurrentFile=null,string? Staging=null);
public sealed record PrivateFtpStop(string Id,bool Confirm=false);
public sealed record PrivateFtpReceipt(string Id,string Direction,string Peer,DateTimeOffset Started,DateTimeOffset Finished,
    string State,LocalSendFileResult? File,string Mode,string? DataMode,string? Issue=null,LocalSendFileResult[]? Files=null,
    string? TreeTarget=null,string? Staging=null);

internal static partial class Ftp
{
    internal static string PrivatePath(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return "/";
        if(value.Length>2048||!value.StartsWith('/')||value.Contains('\\')||value.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("Specify an absolute private FTP path.", "33a22281c6a0"));
        string[] parts=value.Split('/',StringSplitOptions.RemoveEmptyEntries);
        if(parts.Length>32)throw new FormatException(I18n.Diagnostic("The FTP path is too deep.", "ba7b7a6cbebe"));
        foreach(string part in parts) _=LocalSendProtocol.FileName(part);
        if(parts.Any(part=>part is "." or ".."))throw new FormatException(I18n.Diagnostic("Relative FTP paths are not allowed.", "fc25184373b1"));
        return "/"+string.Join("/",parts);
    }
    internal static string PrivateResource(PrivateFtpProfile profile,string? value)
    {
        string resource=PrivatePath(value??profile.Root);
        if(profile.Root!="/"&&resource!=profile.Root&&!resource.StartsWith(profile.Root+"/",StringComparison.Ordinal))
            throw new FormatException(I18n.Diagnostic("FTP resource is outside the confirmed parent folder.", "3c16920c3f93"));
        return resource;
    }
    internal static string PrivateTlsName(string? name,IPAddress peer)
    {
        if(string.IsNullOrWhiteSpace(name))return new IPAddress(peer.GetAddressBytes()).ToString();
        name=name.Trim();
        if(name.Length>253||name.Any(char.IsControl)||Uri.CheckHostName(name)==UriHostNameType.Unknown||name.Contains('%'))
            throw new FormatException(I18n.Diagnostic("Provide valid TLS server names or an IP address.", "775f237be7c1"));
        return name;
    }
    internal static async Task<PrivateFtpCertificate> InspectPrivateCertificate(LocalLink link,IPAddress peer,
        PrivateFtpProbeRequest request,Func<bool> allowed,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Private FTPS certificate");
        if(!request.Confirm||request.Mode is not ("explicit" or "implicit")||request.Port is <1 or >65535)
            throw new FormatException(I18n.Diagnostic("Confirm an encrypted private FTP counterpart.", "3d3dae2da1eb"));
        if(!allowed())throw new IOException(I18n.Diagnostic("FTP certificate examination has been revoked.", "e10c019a38c3"));
        using var setup=CancellationTokenSource.CreateLinkedTokenSource(token);setup.CancelAfter(TimeSpan.FromSeconds(15));
        await using var network=await link.Connect(peer,request.Port,setup.Token).ConfigureAwait(false);
        if(request.Mode=="explicit")
        {
            Require(await Reply(network,setup.Token).ConfigureAwait(false),220);
            await Command(network,"AUTH TLS",234,setup.Token).ConfigureAwait(false);
        }
        PrivateFtpCertificate? observed=null;
        await using var tls=new SslStream(network,true);
        var options=Transport.TlsOptions(PrivateTlsName(request.TlsName,peer));options.AllowTlsResume=false;
        options.RemoteCertificateValidationCallback=(_,certificate,_,errors)=>
        {
            if(certificate==null)return false;
            using var leaf=X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
            observed=new(leaf.Subject,Convert.ToHexStringLower(leaf.GetCertHash(HashAlgorithmName.SHA256)),
                leaf.NotBefore.ToUniversalTime(),leaf.NotAfter.ToUniversalTime(),(errors&SslPolicyErrors.RemoteCertificateNameMismatch)==0);
            // This connection is only for displaying the observed certificate.
            // No FTP user, password or file request is sent.
            return allowed();
        };
        await tls.AuthenticateAsClientAsync(options,setup.Token).ConfigureAwait(false);
        if(!allowed()||!link.Available()||observed==null)throw new IOException(I18n.Diagnostic("FTP certificate examination has been terminated.", "5ef06fd4d060"));
        return observed;
    }

    internal sealed partial class PrivateSession:IAsyncDisposable
    {
        private readonly PrivateFtpProfile profile;
        private readonly LocalLink link;
        private readonly IPAddress peer;
        private readonly Func<bool> allowed;
        private readonly Stream network,control;
        private readonly string tlsName;
        internal string DataMode{get;private set;}="none";
        private PrivateSession(PrivateFtpProfile profile,LocalLink link,IPAddress peer,Func<bool> allowed,Stream network,Stream control)
        {
            this.profile=profile;this.link=link;this.peer=peer;this.allowed=allowed;this.network=network;this.control=control;
            tlsName=PrivateTlsName(profile.TlsName,peer);
        }
        private void RequireActive()
        {
            if(!allowed())throw new IOException(I18n.Diagnostic("The private FTP connection was revoked.", "1f1bb1c9b24d"));
            link.RequireAvailable();
        }
        internal static async Task<PrivateSession> Connect(PrivateFtpProfile profile,LocalLink link,IPAddress peer,Func<bool> allowed,CancellationToken token)
        {
            OfflineTestGuard.RequireLive("Private FTP file access");
            if(!allowed())throw new IOException(I18n.Diagnostic("The private FTP connection was revoked.", "1f1bb1c9b24d"));
            using var setup=CancellationTokenSource.CreateLinkedTokenSource(token);setup.CancelAfter(TimeSpan.FromSeconds(25));
            var network=await link.Connect(peer,profile.Port,setup.Token).ConfigureAwait(false);Stream? control=null;
            try
            {
                control=await Start(network,PrivateTlsName(profile.TlsName,peer),profile.Port,profile.Scheme,profile.CertificatePin,setup.Token).ConfigureAwait(false);
                var login=await Login(control,setup.Token,new FtpLogin(profile.Peer,profile.Port,profile.Mode,"private",profile.User,profile.Password,profile.CertificatePin)).ConfigureAwait(false);
                if(login.Code is 530 or 532)throw new IOException(I18n.Diagnostic("FTP application was rejected.", "4aeafe1b35f8"));
                Require(login,230);
                if(profile.Mode!="plain")
                {
                    await Command(control,"PBSZ 0",200,setup.Token).ConfigureAwait(false);
                    await Command(control,"PROT P",200,setup.Token).ConfigureAwait(false);
                }
                await Command(control,"TYPE I",200,setup.Token).ConfigureAwait(false);
                if(!allowed()||!link.Available())throw new IOException(I18n.Diagnostic("Private FTP connection has been terminated.", "8b0a4eeb2c21"));
                return new(profile,link,peer,allowed,network,control);
            }
            catch
            {
                if(control!=null&&!ReferenceEquals(control,network))await control.DisposeAsync().ConfigureAwait(false);
                await network.DisposeAsync().ConfigureAwait(false);throw;
            }
        }
        private static bool Unsupported(int code)=>code is 500 or 501 or 502 or 504 or 522;
        private async Task<int?> NegotiatePassive(CancellationToken token)
        {
            await Send(control,"EPSV",token).ConfigureAwait(false);
            var reply=await Reply(control,token).ConfigureAwait(false);
            int port;
            if(reply.Code==229)
            {
                var match=Regex.Match(reply.Line,@"\((.)(?:\1){2}(\d{1,5})\1\)");
                if(!match.Success||!int.TryParse(match.Groups[2].Value,NumberStyles.None,CultureInfo.InvariantCulture,out port)||port is <1 or >65535)
                    throw new IOException(I18n.Diagnostic("Invalid FTP-EPSV response.", "e1b27a82c4d2"));
                return port;
            }
            if(!Unsupported(reply.Code))throw new IOException(I18n.Diagnostic("The FTP server has rejected the passive data channel.", "525d2db682d4"));
            if(link.IsIpv6)return null;
            await Send(control,"PASV",token).ConfigureAwait(false);
            reply=await Reply(control,token).ConfigureAwait(false);
            if(Unsupported(reply.Code))return null;
            Require(reply,227);
            var values=Regex.Match(reply.Line,@"\((?:\d{1,3},){4}(\d{1,3}),(\d{1,3})\)");
            if(!values.Success||!byte.TryParse(values.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out var high)||
                !byte.TryParse(values.Groups[2].Value,NumberStyles.None,CultureInfo.InvariantCulture,out var low)||
                (port=high*256+low)<1)throw new IOException(I18n.Diagnostic("Invalid FTP-PASV response.", "7089d626cd04"));
            return port;
        }
        private async Task<PrivateTcpPeerListener> NegotiateActive(CancellationToken token)
        {
            var listener=new PrivateTcpPeerListener(link,peer,0);
            try
            {
                if(listener.Port<1024)throw new IOException(I18n.Diagnostic("The local FTP data port is not allowed.", "b0cde4c094ca"));
                string address=new IPAddress(link.Address.GetAddressBytes()).ToString();
                await Send(control,"EPRT |"+(link.IsIpv6?"2":"1")+"|"+address+"|"+listener.Port.ToString(CultureInfo.InvariantCulture)+"|",token).ConfigureAwait(false);
                var reply=await Reply(control,token).ConfigureAwait(false);
                if(Unsupported(reply.Code)&&!link.IsIpv6)
                {
                    string port=string.Join(",",link.Address.GetAddressBytes())+","+listener.Port/256+","+listener.Port%256;
                    await Send(control,"PORT "+port,token).ConfigureAwait(false);reply=await Reply(control,token).ConfigureAwait(false);
                }
                Require(reply,200);return listener;
            }
            catch{await listener.DisposeAsync().ConfigureAwait(false);throw;}
        }
        private async Task Transfer(string command,Func<Stream,CancellationToken,Task> operation,CancellationToken token,Action<string>? modeChanged=null)
        {
            RequireActive();PrivateTcpPeerListener? listener=null;Stream? data=null;
            try
            {
                using var setup=CancellationTokenSource.CreateLinkedTokenSource(token);setup.CancelAfter(TimeSpan.FromSeconds(20));
                int? port=profile.DataMode=="active"?null:await NegotiatePassive(setup.Token).ConfigureAwait(false);
                if(port.HasValue)
                {
                    data=await link.Connect(peer,port.Value,setup.Token).ConfigureAwait(false);DataMode="passive";
                }
                else
                {
                    if(profile.DataMode=="passive")throw new IOException(I18n.Diagnostic("The FTP server does not support a passive data channel.", "c53506c0f09b"));
                    listener=await NegotiateActive(setup.Token).ConfigureAwait(false);port=listener.Port;DataMode="active";
                }
                modeChanged?.Invoke(DataMode);
                RequireActive();
                using(var opening=CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    opening.CancelAfter(TimeSpan.FromSeconds(command.StartsWith("STOR ",StringComparison.Ordinal)?60:20));
                    await Send(control,command,opening.Token).ConfigureAwait(false);
                    var start=await Reply(control,opening.Token).ConfigureAwait(false);
                    if(start.Code!=125)Require(start,150);
                }
                if(listener!=null)
                {
                    using var accept=CancellationTokenSource.CreateLinkedTokenSource(token);accept.CancelAfter(TimeSpan.FromSeconds(15));
                    data=await listener.Accept(accept.Token).ConfigureAwait(false);
                }
                if(data==null)throw new IOException(I18n.Diagnostic("FTP data channel is missing.", "ef4cca0a1208"));
                if(profile.Mode=="plain")await operation(data,token).ConfigureAwait(false);
                else
                {
                    using var secure=CancellationTokenSource.CreateLinkedTokenSource(token);secure.CancelAfter(TimeSpan.FromSeconds(15));
                    await using var tls=(SslStream)await Tls(data,tlsName,port.Value,"data",profile.CertificatePin,secure.Token).ConfigureAwait(false);
                    await operation(tls,token).ConfigureAwait(false);
                    if(command.StartsWith("STOR ",StringComparison.Ordinal))
                    {
                        using var close=CancellationTokenSource.CreateLinkedTokenSource(token);close.CancelAfter(TimeSpan.FromSeconds(5));
                        await tls.ShutdownAsync().WaitAsync(close.Token).ConfigureAwait(false);
                        if(await tls.ReadAsync(new byte[1],close.Token).ConfigureAwait(false)!=0)
                            throw new IOException(I18n.Diagnostic("Unexpected data after the end of the FTP upload.", "ad10f27e8208"));
                    }
                }
                await data.DisposeAsync().ConfigureAwait(false);data=null;
                using var finish=CancellationTokenSource.CreateLinkedTokenSource(token);finish.CancelAfter(TimeSpan.FromSeconds(20));
                var complete=await Reply(control,finish.Token).ConfigureAwait(false);
                if(complete.Code!=250)Require(complete,226);
                RequireActive();
            }
            finally
            {
                if(data!=null)await data.DisposeAsync().ConfigureAwait(false);
                if(listener!=null)await listener.DisposeAsync().ConfigureAwait(false);
            }
        }
        internal async Task<PrivateFtpDirectory> List(string path,CancellationToken token,bool strict=false)
        {
            path=PrivateResource(profile,path);RequireActive();
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(45));
            await Command(control,"CWD "+path,250,deadline.Token).ConfigureAwait(false);
            byte[] listing=[];
            await Transfer("MLSD",async(stream,ct)=>listing=await Torrent.ReadBounded(stream,2*1024*1024,ct).ConfigureAwait(false),deadline.Token).ConfigureAwait(false);
            return new(path,ParsePrivateListing(path,listing,strict),DataMode);
        }
        private async Task<(long? Size,string? Modified)> Metadata(string path,CancellationToken token)
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(15));
            await Send(control,"SIZE "+path,deadline.Token).ConfigureAwait(false);
            var size=await Reply(control,deadline.Token).ConfigureAwait(false);
            long? bytes=size.Code==213&&long.TryParse(size.Line.AsSpan(4),NumberStyles.None,CultureInfo.InvariantCulture,out long count)&&count>=0?count:null;
            await Send(control,"MDTM "+path,deadline.Token).ConfigureAwait(false);
            var modified=await Reply(control,deadline.Token).ConfigureAwait(false);
            return(bytes,modified.Code==213&&IsModificationTime(modified.Line[4..])?modified.Line[4..]:null);
        }
        internal async Task<string> Download(PrivateFtpReview review,Stream output,Action<long> progress,Action<string> dataMode,CancellationToken token)
        {
            string path=PrivateResource(profile,review.Path);var before=await Metadata(path,token).ConfigureAwait(false);
            if(review.Bytes.HasValue&&before.Size.HasValue&&review.Bytes!=before.Size||
                review.Modified!=null&&review.Modified!=before.Modified||before.Size>review.MaximumBytes)
                throw new IOException(I18n.Diagnostic("The FTP file has been changed since the selection.", "fd40cf210304"));
            long? expected=review.Bytes??before.Size;
            long bytes=0;using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await Transfer("RETR "+path,async(stream,ct)=>
            {
                byte[] buffer=new byte[65536];
                while(true)
                {
                    if(!allowed())throw new IOException(I18n.Diagnostic("FTP file access has been revoked.", "d73855d58a8f"));
                    using var idle=CancellationTokenSource.CreateLinkedTokenSource(ct);idle.CancelAfter(TimeSpan.FromSeconds(45));
                    int count=await stream.ReadAsync(buffer,idle.Token).ConfigureAwait(false);if(count==0)break;
                    if(count>(expected??review.MaximumBytes)-bytes)throw new IOException(I18n.Diagnostic("FTP file exceeds the confirmed size.", "578147adf90f"));
                    await output.WriteAsync(buffer.AsMemory(0,count),ct).ConfigureAwait(false);digest.AppendData(buffer,0,count);
                    bytes+=count;progress(bytes);
                }
                if(expected.HasValue&&bytes!=expected.Value)throw new EndOfStreamException(I18n.Diagnostic("FTP file is incomplete.", "0f4b4f4ad326"));
            },token,dataMode).ConfigureAwait(false);
            var after=await Metadata(path,token).ConfigureAwait(false);
            if(before.Size.HasValue&&after.Size!=before.Size||before.Modified!=null&&after.Modified!=before.Modified)
                throw new IOException(I18n.Diagnostic("The FTP file was changed during the download.", "f622ceb87f8d"));
            return Convert.ToHexStringLower(digest.GetHashAndReset());
        }
        internal async Task<string> Upload(PrivateFtpReview review,Stream input,Action<long> progress,Action<string> modeChanged,
            Action<string?> remotePart,CancellationToken token)
        {
            string destination=PrivateResource(profile,review.Path);
            if(input.Length!=review.Bytes||input.Length>review.MaximumBytes)throw new IOException(I18n.Diagnostic("The FTP source file has been changed.", "30fa119f7135"));
            await CheckUploadName(destination,review.ReplaceExisting,token).ConfigureAwait(false);
            string target=destination;
            if(profile.AtomicUpload)
            {
                int split=destination.LastIndexOf('/');
                target=destination[..(split+1)]+".mtdl-"+Guid.NewGuid().ToString("N")+".part";
                using var prepare=CancellationTokenSource.CreateLinkedTokenSource(token);prepare.CancelAfter(TimeSpan.FromSeconds(15));
                await Send(control,"OPTS MTDL STAGE "+Convert.ToBase64String(Encoding.UTF8.GetBytes(destination)),prepare.Token).ConfigureAwait(false);
                var reply=await Reply(control,prepare.Token).ConfigureAwait(false);
                if(reply.Code!=200&&!Unsupported(reply.Code))throw new IOException(I18n.Diagnostic("FTP server has rejected the intended upload release.", "9d06c54c79fb"));
            }
            remotePart(target);
            using(var allocation=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                allocation.CancelAfter(TimeSpan.FromSeconds(15));
                await Send(control,"ALLO "+input.Length.ToString(CultureInfo.InvariantCulture),allocation.Token).ConfigureAwait(false);
                var reply=await Reply(control,allocation.Token).ConfigureAwait(false);
                if(reply.Code is not (200 or 202)&&!Unsupported(reply.Code))throw new IOException(I18n.Diagnostic("The FTP server has rejected the file size.", "9eba3f3a7d1e"));
            }
            long bytes=0;using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await Transfer("STOR "+target,async(stream,ct)=>
            {
                byte[] buffer=new byte[65536];
                while(bytes<input.Length)
                {
                    if(!allowed())throw new IOException(I18n.Diagnostic("FTP file sharing has been revoked.", "0ccd21f9b708"));
                    using var idle=CancellationTokenSource.CreateLinkedTokenSource(ct);idle.CancelAfter(TimeSpan.FromSeconds(45));
                    int count=await input.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,input.Length-bytes)),idle.Token).ConfigureAwait(false);
                    if(count==0)throw new EndOfStreamException(I18n.Diagnostic("FTP source file has been changed.", "245ecdf0762b"));
                    await stream.WriteAsync(buffer.AsMemory(0,count),idle.Token).ConfigureAwait(false);
                    digest.AppendData(buffer,0,count);bytes+=count;progress(bytes);
                }
                await stream.FlushAsync(ct).ConfigureAwait(false);
            },token,modeChanged).ConfigureAwait(false);
            var uploaded=await Metadata(target,token).ConfigureAwait(false);
            if(uploaded.Size.HasValue&&uploaded.Size!=bytes)throw new IOException(I18n.Diagnostic("The FTP counterpart reports a different file size.", "d6abe90f8d13"));
            if(profile.AtomicUpload)
            {
                if(!uploaded.Size.HasValue)throw new IOException(I18n.Diagnostic("The FTP server does not confirm the temporary file.", "f9be295a2c2e"));
                await CheckUploadName(destination,review.ReplaceExisting,token).ConfigureAwait(false);
                using var rename=CancellationTokenSource.CreateLinkedTokenSource(token);rename.CancelAfter(TimeSpan.FromSeconds(15));
                await Command(control,"RNFR "+target,350,rename.Token).ConfigureAwait(false);
                // A lost response after RNTO is ambiguous. Never replay or
                // delete the remote names automatically.
                await Command(control,"RNTO "+destination,250,rename.Token).ConfigureAwait(false);
            }
            remotePart(null);
            return Convert.ToHexStringLower(digest.GetHashAndReset());
        }
        private async Task CheckUploadName(string destination,bool replace,CancellationToken token)
        {
            int split=destination.LastIndexOf('/');
            string parent=split==0?"/":destination[..split];
            var list=await List(parent,token).ConfigureAwait(false);
            var existing=list.Entries.FirstOrDefault(item=>item.Name.Equals(destination[(split+1)..],StringComparison.OrdinalIgnoreCase));
            if(existing!=null&&(existing.Directory||!replace))
                throw new IOException(I18n.Diagnostic("The FTP target name is already occupied.", "d44d6e50ad33"));
        }
        public async ValueTask DisposeAsync()
        {
            if(!ReferenceEquals(control,network))await control.DisposeAsync().ConfigureAwait(false);
            await network.DisposeAsync().ConfigureAwait(false);
        }
    }

    internal static PrivateFtpEntry[] ParsePrivateListing(string directory,byte[] listing,bool strict=false)
    {
        string text;
        try{text=new UTF8Encoding(false,true).GetString(listing);}
        catch(DecoderFallbackException error){throw new IOException(I18n.Diagnostic("FTP directory is not a valid UTF-8.", "7d3e1b507dd7"),error);}
        var entries=new Dictionary<string,PrivateFtpEntry>(StringComparer.Ordinal);
        foreach(string raw in text.Split('\n'))
        {
            string line=raw.TrimEnd('\r');int split=line.IndexOf(' ');if(split<=0)
            {if(strict&&line.Length>0)throw new IOException(I18n.Diagnostic("FTP reports an invalid MLSD resource.", "f095b498281e"));continue;}
            string name=line[(split+1)..];if(name is "." or "..")continue;
            string? kind=null,modified=null;long? size=null;
            foreach(string fact in line[..split].Split(';'))
            {
                int separator=fact.IndexOf('=');if(separator<1)continue;
                string key=fact[..separator].ToLowerInvariant(),value=fact[(separator+1)..];
                if(key=="type")kind=value.ToLowerInvariant();
                else if(key=="size"&&long.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out long count)&&count>=0)size=count;
                else if(key=="modify"&&IsModificationTime(value))modified=value;
            }
            if(kind is "cdir" or "pdir")continue;
            if(kind is not ("dir" or "file"))
            {if(strict)throw new IOException(I18n.Diagnostic("FTP folder contains a symbolic link, special file or incomplete resource.", "7e46dd0762e5"));continue;}
            try{_=LocalSendProtocol.FileName(name);}catch(FormatException)when(!strict){continue;}
            string path=PrivatePath(directory.TrimEnd('/')+"/"+name);
            if(!entries.TryAdd(path,new(path,name,kind=="dir",kind=="dir"?null:size,modified))&&strict)
                throw new IOException(I18n.Diagnostic("FTP server reports a dual resource.", "c6081d15866a"));
            if(entries.Count>5000)throw new IOException(I18n.Diagnostic("FTP directory contains too many files.", "3ba4bfe73dea"));
        }
        return entries.Values.OrderByDescending(item=>item.Directory).ThenBy(item=>item.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
}
