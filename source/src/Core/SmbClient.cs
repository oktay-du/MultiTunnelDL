using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed record SmbProfile(string Id,string Name,string Adapter,string AdapterId,string Peer,int Port,string Server,string Share,
    string Root,string User,string Domain,string Secret,bool RequireEncryption,bool AllowLegacy,Guid? ServerId,string[]? DfsTargetProfiles=null,
    string Authentication="ntlm",bool AllowWindowsAuthentication=false,SmbChannelRoute[]? ChannelRoutes=null)
{
    public override string ToString()=>Name;
    internal SmbProfileView View=>new(Id,Name,Adapter,AdapterId,Peer,Port,Server,Share,Root,User,Domain,Secret.Length>0,RequireEncryption,AllowLegacy,
        ServerId,DfsTargetProfiles?.ToArray(),Authentication,AllowWindowsAuthentication,ChannelRoutes?.ToArray());
}
public sealed record SmbProfileView(string Id,string Name,string Adapter,string AdapterId,string Peer,int Port,string Server,string Share,
    string Root,string User,string Domain,bool HasPassword,bool RequireEncryption,bool AllowLegacy,Guid? ServerId,string[]? DfsTargetProfiles=null,
    string Authentication="ntlm",bool AllowWindowsAuthentication=false,SmbChannelRoute[]? ChannelRoutes=null);
public sealed record SmbProfileRequest(string Name,string Adapter,string Peer,string Share,string User,string Domain="",string? Password=null,
    string? Server=null,string Root="",int Port=445,bool RequireEncryption=true,bool AllowLegacy=false,Guid? ServerId=null,string? Id=null,
    string? AdapterId=null,bool Confirm=false,string[]? DfsTargetProfiles=null,
    string? Authentication=null,bool? AllowWindowsAuthentication=null,SmbChannelRoute[]? ChannelRoutes=null);
public sealed record SmbProbeRequest(string Adapter,string Peer,int Port=445,bool AllowLegacy=false,string? AdapterId=null,bool Confirm=false);
public sealed record SmbProbeResult(string Version,Guid ServerId,bool Encryption,int ReadSize,int WriteSize,int TransactionSize,bool Multichannel=false);
public sealed record SmbChannelRoute(string Adapter,string Peer,int Port=445,string? AdapterId=null);
public sealed record SmbChannelView(SmbChannelRoute Route,string State,long Bytes=0,string? Issue=null);
public sealed record SmbChannelPolicyRequest(string Profile,SmbChannelRoute[]? Routes=null,string? Revision=null,bool Confirm=false);
public sealed record SmbChannelPolicyReview(string Revision,SmbProfileView Profile,SmbChannelRoute[] Routes);
public sealed record SmbForget(string Id,bool Confirm=false);
public sealed record SmbListRequest(string Profile,string? Path=null,bool Confirm=false);
public sealed record SmbEntry(string Path,string Name,bool Directory,long Bytes,DateTimeOffset? Modified,bool ReferralPossible=false);
public sealed record SmbResolvedTarget(string Profile,string Peer,string Server,string Share,string Path);
public sealed record SmbDirectory(string Dialect,string Security,Guid ServerId,SmbEntry[] Entries,SmbResolvedTarget[]? Targets=null,
    string? Authentication=null,SmbChannelView[]? Channels=null);
public sealed record SmbFileRequest(string Profile,string Path,string? Directory=null,string? Item=null,string? LocalPath=null,long? Bytes=null,
    DateTimeOffset? Modified=null,long MaximumBytes=1073741824,string? Revision=null,bool Confirm=false);
public sealed record SmbFileReview(string Revision,string Profile,string Peer,string Share,string Path,bool Upload,string Name,long? Bytes,
    DateTimeOffset? Modified,long MaximumBytes,bool RequireEncryption,bool AllowLegacy,SmbProfileView[]? DfsTargets=null,
    SmbChannelRoute[]? Channels=null);
public sealed record SmbFileStatus(string? Id=null,string State="idle",string? Profile=null,string? Name=null,bool Upload=false,
    long Bytes=0,long? Total=null,string? Dialect=null,string? Security=null,string? Issue=null,SmbResolvedTarget? Target=null,
    string? Authentication=null,SmbChannelView[]? Channels=null,bool Tree=false,int FilesCompleted=0,int TotalFiles=0,
    string? CurrentFile=null,string? Staging=null);
public sealed record SmbStop(string Id,bool Confirm=false);
public sealed record SmbReceipt(string Id,string Direction,string Peer,string Share,DateTimeOffset Started,DateTimeOffset Finished,string State,
    LocalSendFileResult? File,string? Dialect=null,string? Security=null,string? Issue=null,SmbResolvedTarget[]? Targets=null,
    string? Authentication=null,SmbChannelView[]? Channels=null,LocalSendFileResult[]? Files=null,string? TreeTarget=null,string? Staging=null);

internal static partial class SmbClient
{
    internal static string ServerName(IPAddress peer,string? value)
    {
        if(!string.IsNullOrWhiteSpace(value))
        {
            string name=value.Trim();
            if(name.Length>253 || !name.All(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or '-' or '_'))
                throw new FormatException(I18n.Diagnostic("SMB server name is invalid.", "f4b9d8263f76"));
            return name;
        }
        return peer.AddressFamily==System.Net.Sockets.AddressFamily.InterNetworkV6?
            peer.ToString().Replace(':','-').Replace('%','s')+".ipv6-literal.net":peer.ToString();
    }
    internal static string PathName(string? raw)
    {
        if(string.IsNullOrEmpty(raw))return "";
        if(raw.Length>1024 || raw.Contains('\\') || raw.StartsWith('/') || raw.EndsWith('/'))throw new FormatException("SMB path within the release.");
        return LocalSendProtocol.RelativeName(raw);
    }
    internal static string Resource(SmbProfile profile,string? raw)
    {
        string name=PathName(raw),root=profile.Root;
        if(root.Length>0 && !name.Equals(root,StringComparison.OrdinalIgnoreCase) &&
            !name.StartsWith(root+"/",StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("SMB resource is outside the stored root folder.", "ba2eadd10316"));
        return name;
    }
    internal static string Parent(string path)=>WebDavProtocol.Parent(path);
    internal static Task<SmbSession> Open(SmbProfile profile,LocalLink link,IPAddress peer,Func<bool> allowed,CancellationToken token)
        =>SmbSession.Connect(link,peer,profile.Port,profile.Share,profile.Server,profile.User,profile.Domain,profile.Secret,
            profile.AllowLegacy,profile.RequireEncryption,profile.ServerId,allowed,token,
            authentication:profile.Authentication,allowWindowsAuthentication:profile.AllowWindowsAuthentication,multichannel:profile.ChannelRoutes is {Length:>0});
    private static readonly UnicodeEncoding StrictUnicode=new(false,false,true);
    private static List<SmbEntry> DirectoryEntries(byte[] data,string path,bool dfsShare,bool strict)
    {
        int position=0;var result=new List<SmbEntry>();
        while(position<data.Length)
        {
            if(data.Length-position<64)throw SmbWire.Invalid();
            var record=data.AsSpan(position);
            uint next=SmbWire.U32(record,0),nameBytes=SmbWire.U32(record,60),attributes=SmbWire.U32(record,56);
            ulong length=SmbWire.U64(record,40);
            if(nameBytes==0 || nameBytes>480 || (nameBytes&1)!=0 || nameBytes>record.Length-64 || length>long.MaxValue ||
                next!=0 && (next<64+nameBytes || next>record.Length || (next&7)!=0))throw SmbWire.Invalid();
            string? name=null;
            try
            {
                string decoded=StrictUnicode.GetString(record.Slice(64,(int)nameBytes));
                if(decoded is not ("." or ".."))
                {
                    if(strict&&(attributes&0x440)!=0)throw new FormatException(I18n.Diagnostic("SMB folder contains a file system redirect or device.", "452464845b2a"));
                    if((attributes&0x400)==0||dfsShare&&(attributes&0x10)!=0)name=LocalSendProtocol.FileName(decoded);
                }
            }
            catch(FormatException)when(!strict){}
            catch(DecoderFallbackException)when(!strict){}
            if(name!=null)
            {
                bool directory=(attributes&0x10)!=0;
                result.Add(new(path.Length==0?name:path+"/"+name,name,directory,directory?0:(long)length,SmbWire.FileTime(SmbWire.U64(record,24)),
                    (attributes&0x400)!=0));
            }
            if(next==0)break;
            position+=(int)next;
        }
        return result;
    }
    internal static async Task<SmbDirectory> List(SmbSession session,string path,string namespacePath,SmbWire.Opened? opened,
        SmbResolvedTarget[]? targets,Func<bool> allowed,CancellationToken token,bool strict=false)
    {
        var channel=session.TransferChannel();
        var folder=opened??await channel.OpenFile(path,true,false,token).ConfigureAwait(false);
        try
        {
            var entries=new List<SmbEntry>();bool restart=true,finished=false;
            for(int i=0;i<256;i++)
            {
                byte[] packet=await channel.Query(folder.FileId,restart,token).ConfigureAwait(false);restart=false;
                uint status=SmbWire.U32(packet,8);
                if(status is SmbWire.NoMoreFiles or SmbWire.NoSuchFile){finished=true;break;}
                if(packet.Length<72 || SmbWire.U16(packet,64)!=9)throw SmbWire.Invalid();
                byte[] data=SmbWire.Buffer(packet,SmbWire.U16(packet,66),SmbWire.U32(packet,68),SmbWire.Chunk);
                if(data.Length==0){finished=true;break;}
                entries.AddRange(DirectoryEntries(data,namespacePath,session.IsDfsShare,strict));
                if(entries.Count>4096)throw new IOException(I18n.Diagnostic("The SMB folder contains more than 4096 entries.", "2348a41119a7"));
            }
            if(!finished)throw new IOException(I18n.Diagnostic("SMB folder listing exceeds the query limit.", "3d4fbf7ea0f6"));
            if(strict&&entries.Select(item=>item.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=entries.Count)
                throw new IOException(I18n.Diagnostic("SMB folder contains ambiguous resources.", "087aaece9dc2"));
            return new(session.Negotiated.Version,session.Security,session.Negotiated.Server,
                entries.DistinctBy(item=>item.Path,StringComparer.OrdinalIgnoreCase).OrderByDescending(item=>item.Directory)
                    .ThenBy(item=>item.Name,StringComparer.CurrentCultureIgnoreCase).ToArray(),targets,session.Authentication,session.ChannelViews());
        }
        finally
        {
            if(!token.IsCancellationRequested && allowed())
                try{await session.TransferChannel().Close(folder.FileId,token).ConfigureAwait(false);}catch(Exception error)when(error is IOException or OperationCanceledException){}
        }
    }
    internal static async Task<string> Download(SmbSession session,SmbFileReview review,Stream output,Action<long> progress,CancellationToken token,
        SmbWire.Opened? opened=null)
    {
        var remote=opened??await session.TransferChannel().OpenFile(review.Path,false,false,token).ConfigureAwait(false);
        try
        {
            if(remote.Size>review.MaximumBytes || review.Bytes.HasValue && remote.Size!=review.Bytes.Value ||
                review.Modified.HasValue && remote.Modified!=review.Modified)
                throw new IOException(I18n.Diagnostic("The SMB file has changed since the preview.", "3f93b08598d9"));
            using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);long received=0;
            while(received<remote.Size)
            {
                var batch=await session.ReadBatch(remote.FileId,received,remote.Size-received,token).ConfigureAwait(false);
                foreach(byte[] data in batch)
                {
                    await output.WriteAsync(data,token).ConfigureAwait(false);
                    digest.AppendData(data);received+=data.Length;progress(received);
                }
            }
            return Convert.ToHexStringLower(digest.GetHashAndReset());
        }
        finally
        {
            if(!token.IsCancellationRequested)
                try{await session.TransferChannel().Close(remote.FileId,token).ConfigureAwait(false);}catch(Exception error)when(error is IOException or OperationCanceledException){}
        }
    }
    internal static async Task<string> Upload(SmbSession session,SmbFileReview review,Stream input,Action<long> progress,
        Action<string?> temporary,Func<bool> allowed,CancellationToken token)
    {
        string parent=Parent(review.Path),part=".mtdl-"+Guid.NewGuid().ToString("N")+".part";
        string path=parent.Length==0?part:parent+"/"+part;
        var initial=session.TransferChannel();
        temporary(path);
        SmbWire.Opened remote;
        try{remote=await initial.OpenFile(path,false,true,token).ConfigureAwait(false);}
        catch(SmbSession.SmbStatusException){temporary(null);throw;}
        bool renamed=false,closed=false,publicationUncertain=false;
        try
        {
            long size=review.Bytes!.Value,sent=0;
            byte[] buffer=new byte[Math.Max(65536,session.WriteBatchCapacity)];
            using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            while(sent<size)
            {
                int count=await input.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,size-sent)),token).ConfigureAwait(false);
                if(count==0)throw new EndOfStreamException(I18n.Diagnostic("The SMB source file has been changed.", "b428b182957c"));
                await session.WriteBatch(remote.FileId,sent,buffer.AsMemory(0,count),token).ConfigureAwait(false);
                digest.AppendData(buffer,0,count);sent+=count;progress(sent);
            }
            await session.FlushShared(remote.FileId,token).ConfigureAwait(false);
            var publisher=session.TransferChannel();
            token.ThrowIfCancellationRequested();
            try{await publisher.Rename(remote.FileId,review.Path,token).ConfigureAwait(false);}
            catch(SmbSession.SmbStatusException){throw;}
            catch(Exception error)when(error is not OutOfMemoryException)
            {
                publicationUncertain=true;
                throw new IOException(I18n.Diagnostic("The SMB release has not been confirmed. Temporary path and destination path check before re-offering.", "b230dc9d1fe1"),error);
            }
            renamed=true;temporary(null);
            try{await session.TransferChannel().Close(remote.FileId,token).ConfigureAwait(false);closed=true;}
            catch(Exception error)when(error is IOException or System.Net.Sockets.SocketException or OperationCanceledException){}
            return Convert.ToHexStringLower(digest.GetHashAndReset());
        }
        finally
        {
            if(!closed && !token.IsCancellationRequested && allowed())
            {
                using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(4));
                try
                {
                    var channel=session.TransferChannel();
                    if(!renamed&&!publicationUncertain)await channel.Delete(remote.FileId,cleanup.Token).ConfigureAwait(false);
                    await channel.Close(remote.FileId,cleanup.Token).ConfigureAwait(false);
                    if(!renamed&&!publicationUncertain)temporary(null);
                }
                catch(Exception error)when(error is IOException or System.Net.Sockets.SocketException or OperationCanceledException){}
            }
        }
    }
}
