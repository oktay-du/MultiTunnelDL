using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

public sealed record ObexFtpShareRequest(string Peer,string Folder,bool Authenticated=true,int Minutes=15,long MaximumBytes=1073741824,
    bool AllowUpload=false,bool AllowManage=false,string? Password=null,string? Revision=null,bool Confirm=false);
public sealed record ObexFtpShareReview(string Revision,string Peer,string Folder,bool Authenticated,int Minutes,long MaximumBytes,
    bool AllowUpload,bool AllowManage,bool HasPassword);
public sealed record ObexFtpOffer(string Id,string Revision,string Action,string Name,string RelativeFolder,string? Target,long? Bytes,DateTimeOffset Until);
public sealed record ObexFtpShareStatus(string? Id=null,string State="idle",string? Peer=null,string? Folder=null,DateTimeOffset? Until=null,
    bool Authenticated=true,int Sent=0,int Received=0,long Bytes=0,ObexFtpOffer? Offer=null,string? Issue=null,
    int StagedFiles=0,int StagedFolders=0);
public sealed record ObexFtpShareApproval(string Id,string Offer,string Revision,bool Accept,bool Confirm=false);
public sealed record ObexFtpShareStop(string Id,bool Confirm=false);

internal sealed class ObexFtpShareServer:IAsyncDisposable
{
    private sealed record Pending(ObexFtpOffer View,TaskCompletionSource<bool> Decision);
    private sealed class Incoming(string name,string directory,string stage,long? length,FileStream file):IDisposable
    {
        internal readonly string Name=name,Directory=directory,Stage=stage;
        internal long? Length=length;
        internal readonly FileStream File=file;
        internal readonly IncrementalHash Hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        internal long Bytes;
        internal bool End;
        public void Dispose()
        {
            File.Dispose();Hash.Dispose();
            try{if(System.IO.File.Exists(Stage))System.IO.File.Delete(Stage);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
    private sealed class Outgoing(Stream stream,long length):IDisposable
    {
        internal readonly Stream Stream=stream;internal readonly long Length=length;
        internal long Bytes;internal bool First=true;
        public void Dispose()=>Stream.Dispose();
    }
    private readonly ObexFtpShareReview review;
    private readonly string password;
    private readonly IPrivatePeerListener listener;
    private readonly Func<bool> allowed;
    private readonly Func<string,string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish;
    private readonly Func<string,List<LocalSendFileResult>,CancellationToken,bool> index;
    private readonly CancellationTokenSource stop;
    private readonly Task work;
    private readonly object gate=new();
    private Pending? pending;
    private readonly Dictionary<string,LocalSendFileResult> stagedUploads=new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> stagedFolders=new(StringComparer.OrdinalIgnoreCase);
    private ObexFtpShareStatus status;
    private bool disposed;
    internal string Id{get;}=Guid.NewGuid().ToString("N");
    internal bool Active=>!disposed&&!stop.IsCancellationRequested&&!work.IsCompleted;
    internal ObexFtpShareServer(ObexFtpShareReview review,string password,IPrivatePeerListener listener,Func<bool> allowed,
        Func<string,string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish,
        Func<string,List<LocalSendFileResult>,CancellationToken,bool> index,CancellationToken owner)
    {
        this.review=review;this.password=password;this.listener=listener;this.allowed=allowed;this.publish=publish;this.index=index;
        stop=CancellationTokenSource.CreateLinkedTokenSource(owner);stop.CancelAfter(TimeSpan.FromMinutes(review.Minutes));
        status=new(Id,"listening",review.Peer,review.Folder,DateTimeOffset.UtcNow.AddMinutes(review.Minutes),review.Authenticated);
        work=Serve(stop.Token);
    }
    private bool Allowed()=>!stop.IsCancellationRequested&&allowed();
    private void Guard(CancellationToken token)
    {token.ThrowIfCancellationRequested();if(!Allowed())throw new IOException(I18n.Diagnostic("Bluetooth file sharing has been revoked.", "733ec6ec5222"));}
    private void Update(Func<ObexFtpShareStatus,ObexFtpShareStatus> change){lock(gate)status=change(status);}
    private void ReportStaged()=>Update(current=>current with{StagedFiles=stagedUploads.Count,StagedFolders=stagedFolders.Count});
    internal ObexFtpShareStatus View(){lock(gate)return status with{Offer=pending?.View};}
    internal bool Approve(ObexFtpShareApproval request)
    {
        if(!request.Confirm||request.Id!=Id||!Allowed())throw new FormatException(I18n.Diagnostic("Confirm the exact Bluetooth file offer.", "ef471b317b4f"));
        lock(gate)
        {
            return pending is {} offer&&offer.View.Id==request.Offer&&offer.View.Revision==request.Revision&&offer.View.Until>DateTimeOffset.UtcNow&&
                offer.Decision.TrySetResult(request.Accept);
        }
    }
    private async Task<bool> Consent(string action,string name,string directory,string? target,long? bytes,CancellationToken token)
    {
        if(!Allowed())return false;
        string relative=Path.GetRelativePath(review.Folder,directory).Replace('\\','/');
        var offer=new Pending(new(Guid.NewGuid().ToString("N"),Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(),
            action,name,relative=="."?"":relative,target,bytes,DateTimeOffset.UtcNow.AddSeconds(90)),new(TaskCreationOptions.RunContinuationsAsynchronously));
        lock(gate){pending=offer;status=status with{State="approval",Issue=null};}
        bool accepted=false;
        try{accepted=await offer.Decision.Task.WaitAsync(TimeSpan.FromSeconds(90),token).ConfigureAwait(false);}
        catch(TimeoutException){}
        finally{lock(gate){if(pending==offer)pending=null;status=status with{State="connected"};}}
        return accepted&&Allowed();
    }
    private string SafeDirectory(string directory)
    {
        string root=LocalShareFiles.ValidatePath(review.Folder);
        string path=LocalShareFiles.ValidateLocalOutputDirectory(directory);
        if(!Directory.Exists(path)||!Within(root,path))throw new IOException(I18n.Diagnostic("Bluetooth Share Folder is not available.", "d2f06bac3e39"));
        return path;
    }
    private static bool Within(string root,string path)=>string.Equals(root,path,StringComparison.OrdinalIgnoreCase)||
        path.StartsWith(Path.TrimEndingDirectorySeparator(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||
        root.EndsWith(Path.DirectorySeparatorChar)&&path.StartsWith(root,StringComparison.OrdinalIgnoreCase);
    private string Child(string directory,string name)
    {
        if(name.StartsWith(".mtdl-obexftp-receive-",StringComparison.OrdinalIgnoreCase))
            throw new IOException(I18n.Diagnostic("Internal Bluetooth intermediate name.", "a5d28cdc2e48"));
        string path=Path.Combine(SafeDirectory(directory),LocalSendProtocol.FileName(name));
        if(!Within(review.Folder,path))throw new IOException(I18n.Diagnostic("Bluetooth object is outside the sharing folder.", "5f87a8e5d967"));
        try{_=File.GetAttributes(path);_=LocalShareFiles.ValidatePath(path);}
        catch(Exception error)when(error is FileNotFoundException or DirectoryNotFoundException){}
        return path;
    }
    private byte[] Listing(string directory)
    {
        directory=SafeDirectory(directory);
        var root=new XElement("folder-listing",new XAttribute("version","1.0"));
        if(!string.Equals(directory,review.Folder,StringComparison.OrdinalIgnoreCase))root.Add(new XElement("parent-folder"));
        int count=0;
        foreach(string path in Directory.EnumerateFileSystemEntries(directory))
        {
            if(++count>4096)throw new IOException(I18n.Diagnostic("Bluetooth folder contains too many entries.", "9f4f39299b71"));
            string name=Path.GetFileName(path);
            if(name.StartsWith(".mtdl-obexftp-receive-",StringComparison.Ordinal))continue;
            try{_=LocalSendProtocol.FileName(name);_=LocalShareFiles.ValidatePath(path);}
            catch(Exception error)when(error is IOException or FormatException or UnauthorizedAccessException){continue;}
            FileAttributes attributes=File.GetAttributes(path);
            bool folder=(attributes&FileAttributes.Directory)!=0;
            var element=new XElement(folder?"folder":"file",new XAttribute("name",name),
                new XAttribute("modified",File.GetLastWriteTimeUtc(path).ToString("yyyyMMdd'T'HHmmss'Z'",CultureInfo.InvariantCulture)),
                new XAttribute("user-perm",review.AllowManage?"RDW":review.AllowUpload?"RW":"R"));
            if(!folder)
            {
                long size=new FileInfo(path).Length;
                element.Add(new XAttribute("size",size),new XAttribute("type",LocalSendProtocol.FileType(name)));
            }
            root.Add(element);
        }
        var document=new XDocument(new XDeclaration("1.0","UTF-8",null),new XDocumentType("folder-listing",null,"obex-folder-listing.dtd",null),root);
        using var output=new MemoryStream();
        using(var writer=XmlWriter.Create(output,new XmlWriterSettings{Encoding=new UTF8Encoding(false),Indent=false}))document.Save(writer);
        if(output.Length>2*1024*1024)throw new IOException(I18n.Diagnostic("The Bluetooth folder list is too large.", "bd0a98c5c516"));
        return output.ToArray();
    }
    private bool ValidateAuthentication(byte[] nonce,byte[] answer)
    {
        byte[]? digest=null;var seen=new HashSet<byte>();
        for(int offset=0;offset<answer.Length;)
        {
            if(answer.Length-offset<2)return false;
            byte tag=answer[offset++];int length=answer[offset++];
            if(length>answer.Length-offset||!seen.Add(tag))return false;
            if(tag==0){if(length!=16)return false;digest=answer.AsSpan(offset,length).ToArray();}
            if(tag==2&&(length!=16||!CryptographicOperations.FixedTimeEquals(answer.AsSpan(offset,length),nonce)))return false;
            offset+=length;
        }
        if(digest==null)return false;
        byte[] secret=Encoding.UTF8.GetBytes(password),input=[..nonce,(byte)':',..secret];
        byte[] expected=MD5.HashData(input);
        CryptographicOperations.ZeroMemory(secret);CryptographicOperations.ZeroMemory(input);
        return CryptographicOperations.FixedTimeEquals(digest,expected);
    }
    private async Task Serve(CancellationToken token)
    {
        async Task WatchPermission()
        {
            try
            {
                while(Allowed())await Task.Delay(500,token).ConfigureAwait(false);
                if(!token.IsCancellationRequested)await stop.CancelAsync().ConfigureAwait(false);
            }
            catch(OperationCanceledException){}
        }
        var watch=WatchPermission();
        try
        {
            while(Allowed())
            {
                using var connection=await listener.Accept(token).ConfigureAwait(false);
                try{await Session(connection,token).ConfigureAwait(false);}
                catch(Exception error)when(error is IOException or FormatException or XmlException or OperationCanceledException or UnauthorizedAccessException)
                {if(Allowed())Update(current=>current with{Issue=TvLibrary.Title(error.Message,180)});}
                if(Allowed())Update(current=>current with{State="listening"});
            }
        }
        catch(Exception error)when(error is IOException or OperationCanceledException or ObjectDisposedException)
        {if(Allowed())Update(current=>current with{Issue="Bluetooth file sharing has been interrupted."});}
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);await listener.DisposeAsync().ConfigureAwait(false);
            await watch.ConfigureAwait(false);
            Update(current=>current with{State="closed",Offer=null,
                Issue=stagedUploads.Count!=0||stagedFolders.Count!=0?"Bluetooth intermediate objects that have not yet been published are in the release folder.":current.Issue});
        }
    }
    private async Task<ObexProtocol.Packet> Read(Stream stream,CancellationToken token)
    {
        Guard(token);using var idle=CancellationTokenSource.CreateLinkedTokenSource(token);idle.CancelAfter(TimeSpan.FromMinutes(2));
        return await ObexProtocol.Read(stream,ObexProtocol.MaximumPacket,idle.Token).ConfigureAwait(false);
    }
    private async Task Session(Stream stream,CancellationToken token)
    {
        int maximum=ObexProtocol.MaximumPacket;
        uint id=BinaryPrimitives.ReadUInt32BigEndian(RandomNumberGenerator.GetBytes(4));if(id==0)id=1;
        byte[] connection=ObexProtocol.Number(ObexProtocol.Connection,id);
        var packet=await Read(stream,token).ConfigureAwait(false);
        bool authenticated=password.Length==0;
        if(!authenticated)
        {
            if(packet.Code!=ObexProtocol.Connect)throw ObexProtocol.Invalid();
            maximum=Math.Min(maximum,ObexProtocol.ConnectMaximum(packet));
            var connectFields=ObexProtocol.Parse(packet.Data,4);
            if(connectFields.FirstOrDefault(field=>field.Id==ObexFtpProtocol.Target) is not {} target||!target.Value.AsSpan().SequenceEqual(ObexFtpProtocol.TargetId))
                throw ObexProtocol.Invalid();
            byte[] nonce=RandomNumberGenerator.GetBytes(16);
            await ObexProtocol.Write(stream,0xc1,maximum,token,ObexProtocol.ConnectFields(ObexProtocol.MaximumPacket),
                ObexProtocol.Octets(ObexFtpProtocol.Challenge,[0,16,..nonce,1,1,0])).ConfigureAwait(false);
            packet=await Read(stream,token).ConfigureAwait(false);
            if(packet.Code==ObexProtocol.Connect&&ObexProtocol.Parse(packet.Data,4).FirstOrDefault(field=>field.Id==ObexFtpProtocol.AuthResponse) is {} auth)
                authenticated=ValidateAuthentication(nonce,auth.Value);
            if(!authenticated)
            {
                await ObexProtocol.Write(stream,0xc1,maximum,token,ObexProtocol.ConnectFields(ObexProtocol.MaximumPacket)).ConfigureAwait(false);
                return;
            }
        }
        if(packet.Code!=ObexProtocol.Connect)throw ObexProtocol.Invalid();
        maximum=Math.Min(ObexProtocol.MaximumPacket,ObexProtocol.ConnectMaximum(packet));
        var headers=ObexProtocol.Parse(packet.Data,4);
        if(headers.FirstOrDefault(field=>field.Id==ObexFtpProtocol.Target) is not {} who||!who.Value.AsSpan().SequenceEqual(ObexFtpProtocol.TargetId))
            throw ObexProtocol.Invalid();
        byte[] mutual=[];
        if(headers.FirstOrDefault(field=>field.Id==ObexFtpProtocol.Challenge) is {} challenge)
            mutual=ObexFtpProtocol.Authentication(challenge.Value,"",password);
        await ObexProtocol.Write(stream,ObexProtocol.Success,maximum,token,ObexProtocol.ConnectFields(ObexProtocol.MaximumPacket),
            ObexProtocol.Octets(ObexFtpProtocol.Who,ObexFtpProtocol.TargetId),connection,mutual).ConfigureAwait(false);
        string directory=SafeDirectory(review.Folder);
        Incoming? put=null;Outgoing? get=null;
        Update(current=>current with{State="connected",Issue=null});
        Task Reply(byte code,params byte[][] fields)=>ObexProtocol.Write(stream,code,maximum,token,fields);
        try
        {
            while(Allowed())
            {
                packet=await Read(stream,token).ConfigureAwait(false);
                int offset=packet.Code==ObexFtpProtocol.SetPath?2:0;
                if(packet.Data.Length<offset)throw ObexProtocol.Invalid();
                headers=ObexProtocol.Parse(packet.Data,offset);
                if(headers.Length==0||headers[0].Id!=ObexProtocol.Connection||headers[0].Number!=id)
                {await Reply(ObexProtocol.BadRequest).ConfigureAwait(false);return;}
                if(packet.Code==ObexProtocol.Disconnect){await Reply(ObexProtocol.Success).ConfigureAwait(false);return;}
                if(packet.Code==ObexProtocol.Abort)
                {
                    put?.Dispose();put=null;get?.Dispose();get=null;
                    Update(current=>current with{State="connected"});await Reply(ObexProtocol.Success).ConfigureAwait(false);continue;
                }
                if(put!=null&&packet.Code is not (ObexProtocol.Put or ObexProtocol.PutFinal)||get!=null&&packet.Code!=ObexFtpProtocol.GetFinal)
                {await Reply(ObexProtocol.BadRequest).ConfigureAwait(false);return;}
                try
                {
                    string? name=headers.FirstOrDefault(field=>field.Id==ObexProtocol.Name)?.Text;
                    if(packet.Code==ObexFtpProtocol.SetPath)
                    {
                        byte flags=packet.Data[0];
                        if(packet.Data[1]!=0||flags is not (0 or 2 or 3))throw ObexProtocol.Invalid();
                        if(flags==3)
                        {
                            if(!string.IsNullOrEmpty(name)||string.Equals(directory,review.Folder,StringComparison.OrdinalIgnoreCase))
                            {await Reply(0xc4).ConfigureAwait(false);continue;}
                            directory=SafeDirectory(Path.GetDirectoryName(directory)!);
                        }
                        else if(string.IsNullOrEmpty(name)&&flags==2)directory=SafeDirectory(review.Folder);
                        else
                        {
                            if(string.IsNullOrEmpty(name))throw ObexProtocol.Invalid();
                            string target=Child(directory,name);
                            if(!Directory.Exists(target))
                            {
                                if(flags!=0){await Reply(0xc4).ConfigureAwait(false);continue;}
                                if(!review.AllowManage||File.Exists(target)||!await Consent("mkdir",name,directory,null,null,token).ConfigureAwait(false))
                                {await Reply(ObexProtocol.Forbidden).ConfigureAwait(false);continue;}
                                target=Child(directory,name);if(File.Exists(target)||Directory.Exists(target))throw new IOException("Bluetooth target is already occupied.");
                                bool staged=TemporaryName(name,true);
                                if(staged&&stagedFolders.Count>=1024)throw new IOException(I18n.Diagnostic("Too many open Bluetooth interlinks.", "920817d7704b"));
                                Directory.CreateDirectory(target);
                                if(staged){stagedFolders.Add(target);ReportStaged();}
                            }
                            directory=SafeDirectory(target);
                        }
                        await Reply(ObexProtocol.Success).ConfigureAwait(false);
                    }
                    else if(packet.Code==ObexFtpProtocol.GetFinal)
                    {
                        if(get==null)
                        {
                            string? type=headers.FirstOrDefault(field=>field.Id==ObexProtocol.Type)?.Mime;
                            if(type==ObexFtpProtocol.Listing)
                            {
                                string target=string.IsNullOrEmpty(name)?directory:Child(directory,name);
                                byte[] data=Listing(target);get=new(new MemoryStream(data,false),data.Length);
                            }
                            else
                            {
                                if(string.IsNullOrEmpty(name))throw ObexProtocol.Invalid();
                                string target=Child(directory,name);
                                if(!File.Exists(target)){await Reply(0xc4).ConfigureAwait(false);continue;}
                                var file=LocalShareFiles.Open(target);
                                if(file.Length>review.MaximumBytes||file.Length>uint.MaxValue){file.Dispose();await Reply(ObexProtocol.TooLarge).ConfigureAwait(false);continue;}
                                get=new(file,file.Length);
                            }
                        }
                        else if(name!=null||headers.Any(field=>field.Id==ObexProtocol.Type))throw ObexProtocol.Invalid();
                        byte[] length=get.First?ObexProtocol.Number(ObexProtocol.Length,(uint)get.Length):[];
                        int count=(int)Math.Min(maximum-6-length.Length,get.Length-get.Bytes);
                        byte[] dataChunk=new byte[count];await get.Stream.ReadExactlyAsync(dataChunk,token).ConfigureAwait(false);
                        bool final=get.Bytes+count==get.Length;
                        await Reply(final?ObexProtocol.Success:ObexProtocol.Continue,length,
                            ObexProtocol.Octets(final?ObexProtocol.EndBody:ObexProtocol.Body,dataChunk)).ConfigureAwait(false);
                        get.First=false;get.Bytes+=count;
                        bool fileData=get.Stream is FileStream;
                        if(fileData)Update(current=>current with{State="sending",Bytes=current.Bytes+count});
                        if(final)
                        {
                            get.Dispose();get=null;
                            Update(current=>current with{State="connected",Sent=current.Sent+(fileData?1:0)});
                        }
                    }
                    else if(packet.Code is ObexProtocol.Put or ObexProtocol.PutFinal)
                    {
                        bool final=packet.Code==ObexProtocol.PutFinal;
                        long? length=headers.FirstOrDefault(field=>field.Id==ObexProtocol.Length)?.Number;
                        bool hasBody=headers.Any(field=>field.Id is ObexProtocol.Body or ObexProtocol.EndBody);
                        if(put==null&&final&&!hasBody&&length==null)
                        {
                            if(string.IsNullOrEmpty(name))throw ObexProtocol.Invalid();
                            if(!await Delete(directory,name,token).ConfigureAwait(false)){await Reply(ObexProtocol.Forbidden).ConfigureAwait(false);continue;}
                            await Reply(ObexProtocol.Success).ConfigureAwait(false);continue;
                        }
                        if(put==null)
                        {
                            if(string.IsNullOrEmpty(name)||!review.AllowUpload||length>review.MaximumBytes)
                            {await Reply(ObexProtocol.Forbidden).ConfigureAwait(false);continue;}
                            string target=Child(directory,name);
                            if(File.Exists(target)||Directory.Exists(target)){await Reply(0xc9).ConfigureAwait(false);continue;}
                            if(!await Consent("upload",name,directory,null,length,token).ConfigureAwait(false))
                            {await Reply(ObexProtocol.Forbidden).ConfigureAwait(false);continue;}
                            directory=SafeDirectory(directory);target=Child(directory,name);
                            if(File.Exists(target)||Directory.Exists(target)){await Reply(0xc9).ConfigureAwait(false);continue;}
                            if(new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<(length??Math.Min(review.MaximumBytes,32*1024*1024)))
                            {await Reply(ObexProtocol.TooLarge).ConfigureAwait(false);continue;}
                            string staging=Path.Combine(directory,".mtdl-obexftp-receive-"+Guid.NewGuid().ToString("N")+".part");
                            put=new(name,directory,staging,length,new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous));
                        }
                        if(name!=null&&name!=put.Name||length.HasValue&&put.Length.HasValue&&length!=put.Length||length>review.MaximumBytes)
                            throw ObexProtocol.Invalid();
                        put.Length??=length;
                        foreach(var field in headers.Where(field=>field.Id is ObexProtocol.Body or ObexProtocol.EndBody))
                        {
                            if(put.End)throw ObexProtocol.Invalid();
                            put.End=field.Id==ObexProtocol.EndBody;put.Bytes+=field.Value.Length;
                            if(put.Bytes>review.MaximumBytes||put.Length.HasValue&&put.Bytes>put.Length.Value||
                                new DriveInfo(Path.GetPathRoot(put.Directory)!).AvailableFreeSpace<field.Value.Length)
                                throw new IOException(I18n.Diagnostic("Bluetooth upload exceeds the file limit.", "fe12f8a9287b"));
                            Guard(token);await put.File.WriteAsync(field.Value,token).ConfigureAwait(false);put.Hash.AppendData(field.Value);
                            Update(current=>current with{State="receiving",Bytes=current.Bytes+field.Value.Length});
                        }
                        if(final)
                        {
                            if(!put.End||put.Length.HasValue&&put.Length!=put.Bytes)throw new IOException(I18n.Diagnostic("Bluetooth upload is incomplete.", "16b4144dfc0d"));
                            await put.File.FlushAsync(token).ConfigureAwait(false);put.File.Flush(true);put.File.Dispose();
                            string hash=Convert.ToHexString(put.Hash.GetHashAndReset()).ToLowerInvariant();
                            Guard(token);
                            PublishIncoming(put,hash,token);
                            put.Dispose();put=null;
                            Update(current=>current with{State="connected",Received=current.Received+1});
                        }
                        else if(put.End)throw ObexProtocol.Invalid();
                        await Reply(final?ObexProtocol.Success:ObexProtocol.Continue).ConfigureAwait(false);
                    }
                    else if(packet.Code==ObexFtpProtocol.Action)
                    {
                        string? destination=headers.FirstOrDefault(field=>field.Id==ObexFtpProtocol.Destination)?.Text;
                        byte[]? action=headers.FirstOrDefault(field=>field.Id==ObexFtpProtocol.ActionId)?.Value;
                        if(name==null||destination==null||action is not {Length:1}||action[0]>1||!review.AllowManage)
                        {await Reply(ObexProtocol.Forbidden).ConfigureAwait(false);continue;}
                        if(!await Manage(directory,name,destination,action[0]==0,token).ConfigureAwait(false))
                        {await Reply(ObexProtocol.Forbidden).ConfigureAwait(false);continue;}
                        await Reply(ObexProtocol.Success).ConfigureAwait(false);
                    }
                    else await Reply(ObexProtocol.MethodNotAllowed).ConfigureAwait(false);
                }
                catch(Exception error)when(error is IOException or FormatException or UnauthorizedAccessException)
                {
                    put?.Dispose();put=null;get?.Dispose();get=null;
                    Update(current=>current with{State="connected",Issue=TvLibrary.Title(error.Message,160)});
                    await Reply(ObexProtocol.BadRequest).ConfigureAwait(false);
                }
            }
        }
        finally{put?.Dispose();get?.Dispose();}
    }
    private async Task<bool> Delete(string directory,string name,CancellationToken token)
    {
        if(!review.AllowManage)return false;
        string target=Child(directory,name);bool folder=Directory.Exists(target);
        if(!folder&&!File.Exists(target)||folder&&Directory.EnumerateFileSystemEntries(target).Any())return false;
        long? size=folder?null:new FileInfo(target).Length;long modified=File.GetLastWriteTimeUtc(target).Ticks;
        if(!await Consent("delete",name,directory,null,size,token).ConfigureAwait(false))return false;
        Guard(token);target=Child(directory,name);
        if(File.GetLastWriteTimeUtc(target).Ticks!=modified||!folder&&(!File.Exists(target)||new FileInfo(target).Length!=size)||
            folder&&(!Directory.Exists(target)||Directory.EnumerateFileSystemEntries(target).Any()))return false;
        if(folder)Directory.Delete(target,false);else File.Delete(target);
        stagedUploads.Remove(target);stagedFolders.Remove(target);ReportStaged();
        return true;
    }
    private static bool TemporaryName(string name,bool folder)
    {
        string prefix=folder?".mtdl-tree-":".mtdl-",suffix=folder?".partial":".part";
        return name.StartsWith(prefix,StringComparison.Ordinal)&&name.EndsWith(suffix,StringComparison.Ordinal)&&
            name.Length==prefix.Length+32+suffix.Length&&name.AsSpan(prefix.Length,32).ToArray().All(Uri.IsHexDigit);
    }
    private void PublishIncoming(Incoming incoming,string hash,CancellationToken token)
    {
        Guard(token);string target=Child(incoming.Directory,incoming.Name);
        if(!TemporaryName(incoming.Name,false)&&!stagedFolders.Any(folder=>Within(folder,target)))
        {
            _=publish(incoming.Directory,incoming.Stage,
                new(Guid.NewGuid().ToString("N"),incoming.Name,incoming.Bytes,LocalSendProtocol.FileType(incoming.Name),null),hash,token);
            return;
        }
        if(stagedUploads.Count>=1024)throw new IOException(I18n.Diagnostic("Too many open Bluetooth intermediate objects.", "71eaac95c24e"));
        var result=new LocalSendFileResult(Guid.NewGuid().ToString("N"),incoming.Name,incoming.Bytes,incoming.Bytes,"staged",hash);
        File.Move(incoming.Stage,target,false);stagedUploads[target]=result;
        ReportStaged();
    }
    private async Task<List<(string Path,LocalSendFileResult File)>> VerifyStagedMove(string source,bool folder,CancellationToken token)
    {
        var files=stagedUploads.Where(item=>Within(source,item.Key)).Select(item=>(Path:item.Key,File:item.Value)).ToList();
        if(folder&&stagedFolders.Any(root=>!root.Equals(source,StringComparison.OrdinalIgnoreCase)&&Within(source,root)))
            throw new IOException(I18n.Diagnostic("Publish or remove a Bluetooth interlinker first.", "8b4b135993c9"));
        if(folder&&stagedFolders.Contains(source))
        {
            var actual=LocalSendProtocol.FolderMembers(source).Where(item=>!item.Directory).Select(item=>item.Path).ToArray();
            if(!actual.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(files.Select(item=>item.Path)))
                throw new IOException(I18n.Diagnostic("The Bluetooth interface contains modified or unconfirmed files.", "74012d23a10f"));
        }
        foreach(var item in files)
        {
            Guard(token);using var file=LocalShareFiles.Open(item.Path,true);
            if(file.Length!=item.File.Bytes||Convert.ToHexStringLower(await SHA256.HashDataAsync(file,token).ConfigureAwait(false))!=item.File.Sha256)
                throw new IOException(I18n.Diagnostic("A received Bluetooth cache file has been changed.", "89e6183a6a83"));
        }
        return files;
    }
    private void CompleteStagedMove(string source,string target,bool folder,List<(string Path,LocalSendFileResult File)> files,CancellationToken token)
    {
        bool remainsStaged=TemporaryName(Path.GetFileName(target),folder)||stagedFolders.Any(root=>!Within(source,root)&&Within(root,target));
        foreach(string root in stagedFolders.Where(root=>Within(source,root)).ToArray())
        {
            stagedFolders.Remove(root);
            if(remainsStaged)stagedFolders.Add(root.Equals(source,StringComparison.OrdinalIgnoreCase)?target:Path.Combine(target,Path.GetRelativePath(source,root)));
        }
        if(remainsStaged&&folder&&TemporaryName(Path.GetFileName(target),true))stagedFolders.Add(target);
        var published=new List<LocalSendFileResult>();
        foreach(var item in files)
        {
            stagedUploads.Remove(item.Path);
            string moved=folder?Path.Combine(target,Path.GetRelativePath(source,item.Path)):target;
            if(remainsStaged){stagedUploads[moved]=item.File with{Name=Path.GetFileName(moved)};continue;}
            string name=folder?Path.GetRelativePath(target,moved).Replace('\\','/'):Path.GetFileName(moved);
            published.Add(item.File with{Name=name,State="received",HashVerified=true});
        }
        if(published.Count>0)
        {
            try
            {
                if(!index(folder?target:Path.GetDirectoryName(target)!,published,token))
                    Update(current=>current with{Issue="Bluetooth files saved. Download history could not be updated."});
            }
            catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException)
            {Update(current=>current with{Issue="Bluetooth files saved. Download history could not be updated."});}
        }
        ReportStaged();
    }
    private async Task<bool> Manage(string directory,string name,string destination,bool copy,CancellationToken token)
    {
        string source=Child(directory,name),target=Child(directory,destination);bool folder=Directory.Exists(source);
        if(!folder&&!File.Exists(source)||File.Exists(target)||Directory.Exists(target)||copy&&folder)return false;
        long? size=folder?null:new FileInfo(source).Length;long modified=File.GetLastWriteTimeUtc(source).Ticks;
        if(size>review.MaximumBytes||!await Consent(copy?"copy":"rename",name,directory,destination,size,token).ConfigureAwait(false))return false;
        Guard(token);source=Child(directory,name);target=Child(directory,destination);
        if(File.Exists(target)||Directory.Exists(target)||File.GetLastWriteTimeUtc(source).Ticks!=modified||
            folder&&!Directory.Exists(source)||!folder&&(!File.Exists(source)||new FileInfo(source).Length!=size))return false;
        if(!copy)
        {
            var verified=await VerifyStagedMove(source,folder,token).ConfigureAwait(false);
            Guard(token);source=Child(directory,name);target=Child(directory,destination);
            if(folder)Directory.Move(source,target);else File.Move(source,target,false);
            CompleteStagedMove(source,target,folder,verified,token);
            return true;
        }
        if(new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<size)return false;
        string staging=Path.Combine(directory,".mtdl-obexftp-receive-"+Guid.NewGuid().ToString("N")+".part");
        try
        {
            await using(var input=LocalShareFiles.Open(source))
            await using(var output=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous))
            {
                byte[] buffer=new byte[65536];long written=0;
                while(true)
                {
                    Guard(token);int read=await input.ReadAsync(buffer.AsMemory(),token).ConfigureAwait(false);if(read==0)break;
                    written+=read;if(written>size)throw new IOException(I18n.Diagnostic("Bluetooth copy template has been changed.", "f2aaa19db7be"));
                    await output.WriteAsync(buffer.AsMemory(0,read),token).ConfigureAwait(false);
                }
                if(written!=size)throw new IOException(I18n.Diagnostic("Bluetooth copy template has been changed.", "f2aaa19db7be"));
                await output.FlushAsync(token).ConfigureAwait(false);output.Flush(true);
            }
            Guard(token);target=Child(directory,destination);File.Move(staging,target,false);return true;
        }
        finally{try{if(File.Exists(staging))File.Delete(staging);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    public async ValueTask DisposeAsync()
    {
        if(disposed)return;disposed=true;
        await stop.CancelAsync().ConfigureAwait(false);
        await listener.DisposeAsync().ConfigureAwait(false);
        await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        stop.Dispose();
    }
}
