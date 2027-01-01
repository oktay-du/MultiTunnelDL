using System.Net;
using System.Security.Cryptography;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace MultiTunnelDL.Core;

internal sealed record SshFileProfile(string Id,string Name,string Adapter,string AdapterId,string Peer,int Port,string Root,string User,
    string Password,string? KeyFile,string? KeyHash,string Passphrase,string Fingerprint,bool Legacy,bool Scp)
{
    public override string ToString()=>Name;
    internal SshFileProfileView View=>new(Id,Name,Adapter,AdapterId,Peer,Port,Root,User,Password.Length>0,KeyFile,Passphrase.Length>0,Fingerprint,Legacy,Scp);
}
public sealed record SshFileProfileView(string Id,string Name,string Adapter,string AdapterId,string Peer,int Port,string Root,string User,
    bool HasPassword,string? KeyFile,bool HasPassphrase,string Fingerprint,bool Legacy,bool Scp);
public sealed record SshFileProfileRequest(string Name,string Adapter,string Peer,string User,string Fingerprint,string Root="/",int Port=22,
    string? Password=null,string? KeyFile=null,string? Passphrase=null,bool Legacy=false,bool Scp=false,string? Id=null,string? AdapterId=null,bool Confirm=false);
public sealed record SshFileProbeRequest(string Adapter,string Peer,int Port=22,bool Legacy=false,string? AdapterId=null,bool Confirm=false);
public sealed record SshFileFingerprint(string Algorithm,string Sha256);
public sealed record SshFileForget(string Id,bool Confirm=false);
public sealed record SshFileListRequest(string Profile,string? Path=null,bool Confirm=false);
public sealed record SshFileEntry(string Path,string Name,bool Directory,long Bytes,DateTimeOffset? Modified);
public sealed record SshFileDirectory(string Protocol,string HostKeyAlgorithm,SshFileEntry[] Entries);
public sealed record SshFileRequest(string Profile,string Path,string? Directory=null,string? Item=null,string? LocalPath=null,long? Bytes=null,
    DateTimeOffset? Modified=null,long MaximumBytes=1073741824,string? Revision=null,bool Confirm=false);
public sealed record SshFileReview(string Revision,string Profile,string Peer,string Path,bool Upload,string Name,long? Bytes,
    DateTimeOffset? Modified,long MaximumBytes,string Fingerprint,string Protocol);
public sealed record SshFileStatus(string? Id=null,string State="idle",string? Profile=null,string? Name=null,bool Upload=false,
    long Bytes=0,long? Total=null,string? Protocol=null,string? Issue=null,bool Tree=false,
    int FilesCompleted=0,int TotalFiles=0,string? CurrentFile=null,string? Staging=null);
public sealed record SshFileStop(string Id,bool Confirm=false);
public sealed record SshFileReceipt(string Id,string Direction,string Peer,DateTimeOffset Started,DateTimeOffset Finished,string State,
    LocalSendFileResult? File,string Protocol,string? Issue=null,LocalSendFileResult[]? Files=null,string? TreeTarget=null,string? Staging=null);

internal static partial class SshFileClient
{
    internal static string PathName(string? path)
    {
        if(path=="/")return "/";
        if(string.IsNullOrEmpty(path)||!path.StartsWith('/')||path.StartsWith("//",StringComparison.Ordinal)||path.Contains('\\'))
            throw new FormatException(I18n.Diagnostic("Specify an absolute SFTP/SCP path.", "f1b819487925"));
        return "/"+LocalSendProtocol.RelativeName(path[1..].TrimEnd('/'));
    }
    internal static string Resource(SshFileProfile profile,string? raw)
    {
        string path=PathName(raw),root=profile.Root;
        if(root!="/" && path!=root && !path.StartsWith(root+"/",StringComparison.Ordinal))
            throw new FormatException(I18n.Diagnostic("The SSH file is outside the stored root folder.", "00b64d674ce0"));
        return path;
    }
    internal static string Parent(string path){int index=path.LastIndexOf('/');return index<=0?"/":path[..index];}
    internal static string Child(string parent,string name)=>parent.TrimEnd('/')+"/"+LocalSendProtocol.FileName(name);
    internal static string KeyHash(string path)
    {
        using var input=LocalShareFiles.Open(path);
        if(input.Length is <1 or >262144)throw new FormatException(I18n.Diagnostic("The SSH key file is too large or empty.", "6abf8d881ed8"));
        return Convert.ToHexStringLower(SHA256.HashData(input));
    }
    private static ConnectionInfo Connection(IPAddress peer,int port,string user,SshLocalBridge bridge,bool legacy,params AuthenticationMethod[] methods)
    {
        var info=new ConnectionInfo(peer.ToString(),port,user,ProxyTypes.Socks5,"127.0.0.1",bridge.ProxyPort,bridge.User,bridge.Password,methods)
        {Timeout=TimeSpan.FromSeconds(15),ChannelCloseTimeout=TimeSpan.FromSeconds(5)};
        if(!legacy)
        {
            foreach(string key in info.KeyExchangeAlgorithms.Keys.Where(key=>key.Contains("sha1",StringComparison.OrdinalIgnoreCase)).ToArray())
                info.KeyExchangeAlgorithms.Remove(key);
            foreach(string key in info.HostKeyAlgorithms.Keys.Where(key=>key is "ssh-rsa" or "ssh-dss" || key.StartsWith("ssh-rsa-cert",StringComparison.Ordinal)).ToArray())
                info.HostKeyAlgorithms.Remove(key);
            foreach(string key in info.Encryptions.Keys.Where(key=>key.Contains("-cbc",StringComparison.Ordinal)||key.Contains("3des",StringComparison.Ordinal)).ToArray())
                info.Encryptions.Remove(key);
            foreach(string key in info.HmacAlgorithms.Keys.Where(key=>key.Contains("md5",StringComparison.Ordinal)||key.Contains("sha1",StringComparison.Ordinal)).ToArray())
                info.HmacAlgorithms.Remove(key);
        }
        return info;
    }
    private static string Fingerprint(HostKeyEventArgs args)=>Convert.ToHexStringLower(SHA256.HashData(args.HostKey));
    internal static string NormalizeFingerprint(string? value)
    {
        value=(value??"").Trim();
        if(value.StartsWith("SHA256:",StringComparison.OrdinalIgnoreCase))
        {
            string encoded=value[7..];
            if(encoded.Length==43)encoded+="=";
            try
            {
                byte[] bytes=Convert.FromBase64String(encoded);
                if(bytes.Length==32)return Convert.ToHexStringLower(bytes);
            }
            catch(FormatException){}
            throw new FormatException(I18n.Diagnostic("Invalid SSH-SHA-256 fingerprint.", "ada9fa5c9933"));
        }
        string hex=value.Replace(":","").Replace(" ","").ToLowerInvariant();
        if(hex.Length!=64||!hex.All(char.IsAsciiHexDigit))throw new FormatException(I18n.Diagnostic("Indicate the confirmed SHA-256 SSH fingerprint.", "df308f3204e4"));
        return hex;
    }
    internal static async Task<SshFileFingerprint> Probe(LocalLink link,IPAddress peer,int port,bool legacy,Func<bool> allowed,CancellationToken token)
    {
        await using var bridge=new SshLocalBridge(link,peer,port,allowed,token);
        using var client=new SshClient(Connection(peer,port,"mtdl",bridge,legacy,new NoneAuthenticationMethod("mtdl")));
        SshFileFingerprint? observed=null;
        client.HostKeyReceived+=(_,args)=>{observed=new(args.HostKeyName,Fingerprint(args));args.CanTrust=false;};
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(18));
        try{await client.ConnectAsync(deadline.Token).ConfigureAwait(false);}
        catch(SshException)when(observed!=null){}
        return observed??throw new IOException(I18n.Diagnostic("SSH counterpart did not provide a verifiable host key.", "d9d1c64e5589"));
    }
    internal sealed class Session<T>(T client,SshLocalBridge bridge,PrivateKeyFile? key):IAsyncDisposable where T:BaseClient
    {
        internal T Client{get;}=client;
        public async ValueTask DisposeAsync()
        {
            // Close the restricted relay before disposing the SSH channels so
            // revoked operations cannot send further requests.
            try{await bridge.DisposeAsync().ConfigureAwait(false);}
            finally
            {
                try{Client.Dispose();}catch(SshException){}
                finally{key?.Dispose();}
            }
        }
    }
    private static async Task<Session<T>> Open<T>(SshFileProfile profile,LocalLink link,IPAddress peer,Func<bool> allowed,
        Func<ConnectionInfo,T> factory,CancellationToken token,Func<PrivateKeyFile>? memoryKey=null) where T:BaseClient
    {
        var bridge=new SshLocalBridge(link,peer,profile.Port,allowed,token);PrivateKeyFile? key=null;T? client=null;
        try
        {
            var methods=new List<AuthenticationMethod>();
            if(memoryKey!=null)
            {
                key=memoryKey();methods.Add(new PrivateKeyAuthenticationMethod(profile.User,key));
            }
            else if(profile.KeyFile!=null)
            {
                using var file=LocalShareFiles.Open(profile.KeyFile);
                if(file.Length is <1 or >262144)throw new IOException(I18n.Diagnostic("SSH key file is not available.", "2a803a063e2f"));
                byte[] data=new byte[(int)file.Length];file.ReadExactly(data);
                try
                {
                    if(Convert.ToHexStringLower(SHA256.HashData(data))!=profile.KeyHash)throw new IOException("SSH key file has been changed.");
                    using var stream=new MemoryStream(data,false);key=new PrivateKeyFile(stream,profile.Passphrase);
                }
                finally{CryptographicOperations.ZeroMemory(data);}
                methods.Add(new PrivateKeyAuthenticationMethod(profile.User,key));
            }
            if(profile.Password.Length>0)methods.Add(new PasswordAuthenticationMethod(profile.User,profile.Password));
            if(methods.Count==0)throw new IOException(I18n.Diagnostic("SSH application method is missing.", "6f6b3439837c"));
            var connection=Connection(peer,profile.Port,profile.User,bridge,profile.Legacy,methods.ToArray());
            client=factory(connection);client.HostKeyReceived+=(_,args)=>args.CanTrust=allowed()&&Fingerprint(args)==profile.Fingerprint;
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(25));
            await client.ConnectAsync(deadline.Token).ConfigureAwait(false);
            if(!allowed())throw new OperationCanceledException(token);
            return new(client,bridge,key);
        }
        catch{await bridge.DisposeAsync().ConfigureAwait(false);client?.Dispose();key?.Dispose();throw;}
    }
    internal static Task<Session<SftpClient>> OpenSftp(SshFileProfile profile,LocalLink link,IPAddress peer,Func<bool> allowed,CancellationToken token,Func<PrivateKeyFile>? memoryKey=null)=>
        Open(profile,link,peer,allowed,info=>new SftpClient(info){OperationTimeout=TimeSpan.FromSeconds(30),BufferSize=65536},token,memoryKey);
    private static Task<Session<ScpClient>> OpenScp(SshFileProfile profile,LocalLink link,IPAddress peer,Func<bool> allowed,CancellationToken token)=>
        Open(profile,link,peer,allowed,info=>new ScpClient(info,RemotePathTransformation.ShellQuote){OperationTimeout=TimeSpan.FromSeconds(30),BufferSize=65536},token);
    private static async Task VerifyFolder(SftpClient client,string root,string path,CancellationToken token)
    {
        if(path!=root&&root!="/"&&!path.StartsWith(root+"/",StringComparison.Ordinal))
            throw new IOException(I18n.Diagnostic("SSH folder is located outside the stored root folder.", "375cf8096688"));
        var attributes=await client.GetAttributesAsync(root,token).ConfigureAwait(false);
        if(!attributes.IsDirectory||attributes.IsSymbolicLink)throw new IOException(I18n.Diagnostic("SFTP root folder is not available.", "6d9b680c46b1"));
        if(path==root)return;
        string relative=root=="/"?path.TrimStart('/'):path[(root.Length+1)..];
        string current=root;
        foreach(string component in relative.Split('/'))
        {
            bool found=false;int count=0;
            await foreach(var item in client.ListDirectoryAsync(current,token).ConfigureAwait(false))
            {
                if(++count>8192)throw new IOException(I18n.Diagnostic("SSH folder query exceeds the entry limit.", "b1ada7bf6813"));
                if(item.Name==component){found=item.IsDirectory&&!item.IsSymbolicLink;break;}
            }
            if(!found)throw new IOException(I18n.Diagnostic("SSH folder is not available or a symbolic link.", "c4636e46c677"));
            current=Child(current,component);
        }
    }
    private static async Task<SshFileEntry> VerifyFile(SftpClient client,SshFileProfile profile,SshFileReview review,CancellationToken token)
    {
        string parent=Parent(review.Path);
        await VerifyFolder(client,profile.Root,parent,token).ConfigureAwait(false);
        int count=0;SshFileEntry? found=null;
        await foreach(var item in client.ListDirectoryAsync(parent,token).ConfigureAwait(false))
        {
            if(++count>8192)throw new IOException(I18n.Diagnostic("SSH folder query exceeds the entry limit.", "b1ada7bf6813"));
            if(item.Name==review.Name)
            {
                if(!item.IsRegularFile||item.IsSymbolicLink)throw new IOException(I18n.Diagnostic("The SSH resource is not a regular file.", "4d9577a30031"));
                found=new(review.Path,item.Name,false,item.Length,new DateTimeOffset(item.LastWriteTimeUtc));break;
            }
        }
        if(found==null || found.Bytes>review.MaximumBytes || review.Bytes.HasValue && review.Bytes.Value!=found.Bytes ||
            review.Modified.HasValue && review.Modified!=found.Modified)throw new IOException(I18n.Diagnostic("The SSH file is not available or has been changed since the preview.", "d9dc47e8618a"));
        return found;
    }
    internal static async Task<SshFileDirectory> List(SshFileProfile profile,LocalLink link,IPAddress peer,string path,Func<bool> allowed,CancellationToken token,Func<PrivateKeyFile>? memoryKey=null)
    {
        path=Resource(profile,path);
        await using var session=await OpenSftp(profile,link,peer,allowed,token,memoryKey).ConfigureAwait(false);
        await VerifyFolder(session.Client,profile.Root,path,token).ConfigureAwait(false);
        var result=new List<SshFileEntry>();int count=0;
        await foreach(var item in session.Client.ListDirectoryAsync(path,token).ConfigureAwait(false))
        {
            if(++count>4096)throw new IOException(I18n.Diagnostic("The SSH folder contains more than 4096 entries.", "9a5d8fbc954c"));
            if(item.Name is "." or ".." || item.IsSymbolicLink || !item.IsDirectory&&!item.IsRegularFile)continue;
            try
            {
                string child=Child(path,item.Name);
                result.Add(new(child,item.Name,item.IsDirectory,item.IsDirectory?0:item.Length,new DateTimeOffset(item.LastWriteTimeUtc)));
            }
            catch(FormatException){}
        }
        return new("SFTP",session.Client.ConnectionInfo.CurrentHostKeyAlgorithm??"",
            result.OrderByDescending(item=>item.Directory).ThenBy(item=>item.Name,StringComparer.CurrentCultureIgnoreCase).ToArray());
    }
    private sealed class BoundedOutput(Stream output,long maximum,long? expected,Action<long> progress,Func<bool> allowed,CancellationToken token):Stream
    {
        private readonly IncrementalHash digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private long bytes;
        public override bool CanRead=>false;public override bool CanSeek=>false;public override bool CanWrite=>true;
        public override long Length=>bytes;public override long Position{get=>bytes;set=>throw new NotSupportedException();}
        public override void Write(byte[] buffer,int offset,int count)
        {
            Check(count);output.Write(buffer,offset,count);digest.AppendData(buffer,offset,count);bytes+=count;progress(bytes);
        }
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,CancellationToken cancellationToken=default)
        {
            Check(buffer.Length);await output.WriteAsync(buffer,cancellationToken).ConfigureAwait(false);
            digest.AppendData(buffer.Span);bytes+=buffer.Length;progress(bytes);
        }
        private void Check(int count)
        {
            token.ThrowIfCancellationRequested();if(!allowed())throw new OperationCanceledException(token);
            if(count>maximum-bytes || expected.HasValue&&count>expected.Value-bytes)throw new IOException(I18n.Diagnostic("SSH file exceeds the size tested.", "7455426de74a"));
        }
        internal string Finish()
        {
            if(expected.HasValue&&bytes!=expected.Value)throw new EndOfStreamException(I18n.Diagnostic("SSH file is incomplete.", "12ffd509c7bf"));
            return Convert.ToHexStringLower(digest.GetHashAndReset());
        }
        protected override void Dispose(bool disposing){if(disposing)digest.Dispose();base.Dispose(disposing);}
        public override void Flush()=>output.Flush();
        public override int Read(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
    }
    private sealed class CountingInput(Stream input,long size,Action<long> progress,Func<bool> allowed,CancellationToken token):Stream
    {
        private readonly IncrementalHash digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private long bytes;
        public override bool CanRead=>true;public override bool CanSeek=>false;public override bool CanWrite=>false;
        public override long Length=>size;public override long Position{get=>bytes;set=>throw new NotSupportedException();}
        public override int Read(byte[] buffer,int offset,int count)
        {
            token.ThrowIfCancellationRequested();if(!allowed())throw new OperationCanceledException(token);
            int read=input.Read(buffer,offset,(int)Math.Min(count,size-bytes));
            digest.AppendData(buffer,offset,read);bytes+=read;progress(bytes);return read;
        }
        internal string Finish()
        {
            if(bytes!=size)throw new EndOfStreamException(I18n.Diagnostic("SSH source file is incomplete.", "f0d1523b763b"));
            return Convert.ToHexStringLower(digest.GetHashAndReset());
        }
        protected override void Dispose(bool disposing){if(disposing)digest.Dispose();base.Dispose(disposing);}
        public override void Flush(){}
        public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
    }
    internal static async Task<string> Download(SshFileProfile profile,LocalLink link,IPAddress peer,SshFileReview review,Stream output,
        Action<long> progress,Func<bool> allowed,CancellationToken token,Func<PrivateKeyFile>? memoryKey=null)
    {
        if(profile.Scp)
        {
            if(review.Modified.HasValue)
            {
                await using var metadata=await OpenSftp(profile,link,peer,allowed,token,memoryKey).ConfigureAwait(false);
                _=await VerifyFile(metadata.Client,profile,review,token).ConfigureAwait(false);
            }
            using var limited=new BoundedOutput(output,review.MaximumBytes,review.Bytes,progress,allowed,token);
            await using var session=await OpenScp(profile,link,peer,allowed,token).ConfigureAwait(false);
            await Task.Run(()=>session.Client.Download(review.Path,limited),token).ConfigureAwait(false);
            return limited.Finish();
        }
        await using var sftp=await OpenSftp(profile,link,peer,allowed,token,memoryKey).ConfigureAwait(false);
        var remote=await VerifyFile(sftp.Client,profile,review,token).ConfigureAwait(false);
        using var destination=new BoundedOutput(output,review.MaximumBytes,remote.Bytes,progress,allowed,token);
        await using var input=await sftp.Client.OpenAsync(review.Path,FileMode.Open,FileAccess.Read,token).ConfigureAwait(false);
        await input.CopyToAsync(destination,65536,token).ConfigureAwait(false);
        return destination.Finish();
    }
    internal static async Task<string> Upload(SshFileProfile profile,LocalLink link,IPAddress peer,SshFileReview review,Stream input,
        Action<long> progress,Action<string?> temporary,Func<bool> allowed,CancellationToken token)
    {
        string parent=Parent(review.Path),staging=Child(parent,".mtdl-"+Guid.NewGuid().ToString("N")+".part"),hash;
        // The SFTP control session checks the destination and performs the
        // ordinary (non-POSIX-overwrite) RENAME after either transfer method.
        await using var sftp=await OpenSftp(profile,link,peer,allowed,token).ConfigureAwait(false);
        await VerifyFolder(sftp.Client,profile.Root,parent,token).ConfigureAwait(false);
        if(await sftp.Client.ExistsAsync(review.Path,token).ConfigureAwait(false))throw new IOException(I18n.Diagnostic("SSH target file already exists.", "bd5d27d33020"));
        bool created=false,renamed=false;
        try
        {
            if(profile.Scp)
            {
                // Reserve the random staging name exclusively over SFTP before SCP writes to it.
                await using(var reservation=await sftp.Client.OpenAsync(staging,FileMode.CreateNew,FileAccess.Write,token).ConfigureAwait(false))
                {created=true;temporary(staging);}
                using var counted=new CountingInput(input,review.Bytes!.Value,progress,allowed,token);
                await using(var scp=await OpenScp(profile,link,peer,allowed,token).ConfigureAwait(false))
                    await Task.Run(()=>scp.Client.Upload(counted,staging),token).ConfigureAwait(false);
                hash=counted.Finish();
            }
            else
            {
                await using var output=await sftp.Client.OpenAsync(staging,FileMode.CreateNew,FileAccess.Write,token).ConfigureAwait(false);
                created=true;temporary(staging);
                using var bounded=new BoundedOutput(output,review.Bytes!.Value,review.Bytes,progress,allowed,token);
                await input.CopyToAsync(bounded,65536,token).ConfigureAwait(false);
                hash=bounded.Finish();await output.FlushAsync(token).ConfigureAwait(false);
            }
            var attributes=await sftp.Client.GetAttributesAsync(staging,token).ConfigureAwait(false);
            if(!attributes.IsRegularFile || attributes.IsSymbolicLink || attributes.Size!=review.Bytes ||
                await sftp.Client.ExistsAsync(review.Path,token).ConfigureAwait(false))throw new IOException(I18n.Diagnostic("SSH target file is occupied or the temporary file is incomplete.", "fdacee880f95"));
            await sftp.Client.RenameFileAsync(staging,review.Path,token).ConfigureAwait(false);
            renamed=true;temporary(null);return hash;
        }
        finally
        {
            if(created&&!renamed&&!token.IsCancellationRequested&&allowed())
            {
                using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(4));
                try{await sftp.Client.DeleteFileAsync(staging,cleanup.Token).ConfigureAwait(false);temporary(null);}
                catch(Exception error)when(error is IOException or SshException or OperationCanceledException){}
            }
        }
    }
}
