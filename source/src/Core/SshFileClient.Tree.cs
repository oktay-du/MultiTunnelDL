using Renci.SshNet;

namespace MultiTunnelDL.Core;

internal static partial class SshFileClient
{
    internal static string TreeChild(SshFileProfile service,string root,string relative)=>
        Resource(service,relative==""?root:root.TrimEnd('/')+"/"+LocalSendProtocol.RelativeName(relative));

    internal static async Task<SshFileEntry[]> ReadTree(SftpClient client,SshFileProfile service,string path,CancellationToken token)
    {
        string root=Resource(service,path);
        await VerifyFolder(client,service.Root,root,token).ConfigureAwait(false);
        var rootAttributes=await client.GetAttributesAsync(root,token).ConfigureAwait(false);
        if(!rootAttributes.IsDirectory||rootAttributes.IsSymbolicLink)throw new IOException(I18n.Diagnostic("SFTP source folder is not available.", "2272a28f58f6"));
        var result=new List<SshFileEntry>{new(root,"",true,0,new DateTimeOffset(rootAttributes.LastWriteTimeUtc))};
        var pending=new Stack<(string Path,string Relative)>();pending.Push((root,""));
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase){""};
        while(pending.TryPop(out var folder))
        {
            token.ThrowIfCancellationRequested();
            await VerifyFolder(client,root,folder.Path,token).ConfigureAwait(false);
            int count=0;
            await foreach(var item in client.ListDirectoryAsync(folder.Path,token).ConfigureAwait(false))
            {
                if(++count>4096)throw new IOException(I18n.Diagnostic("The SFTP folder list exceeds the entry limit.", "10dfdd347b3c"));
                if(item.Name is "." or "..")continue;
                if(item.IsSymbolicLink||!item.IsDirectory&&!item.IsRegularFile)
                    throw new IOException(I18n.Diagnostic("The SFTP folder contains symbolic links or special files.", "8d0554d53165"));
                string relative=LocalSendProtocol.RelativeName(folder.Relative==""?item.Name:folder.Relative+"/"+item.Name);
                string child=TreeChild(service,root,relative);
                if(result.Count>=1024||!names.Add(relative)||item.Length<0&&!item.IsDirectory)
                    throw new IOException(I18n.Diagnostic("The SFTP folder is too large or contains ambiguous resources.", "c865163c6932"));
                result.Add(new(child,relative,item.IsDirectory,item.IsDirectory?0:item.Length,new DateTimeOffset(item.LastWriteTimeUtc)));
                if(item.IsDirectory)pending.Push((child,relative));
            }
        }
        return result.OrderBy(item=>item.Name,StringComparer.Ordinal).ToArray();
    }

    internal static async Task EnsureNewTreeTarget(SftpClient client,SshFileProfile service,string path,CancellationToken token)
    {
        path=Resource(service,path);
        if(path==service.Root)throw new FormatException(I18n.Diagnostic("Select a new SFTP subfolder.", "8aec479640ff"));
        string parent=Parent(path),name=path.Split('/')[^1];
        await VerifyFolder(client,service.Root,parent,token).ConfigureAwait(false);
        int count=0;
        await foreach(var item in client.ListDirectoryAsync(parent,token).ConfigureAwait(false))
        {
            if(++count>8192)throw new IOException(I18n.Diagnostic("SFTP destination folder contains too many entries.", "1865652c5b92"));
            if(item.Name==name)throw new IOException(I18n.Diagnostic("The SFTP target is already in place.", "9f75c2639004"));
        }
    }

    internal static async Task CreateTreeFolder(SftpClient client,SshFileProfile service,string path,CancellationToken token)
    {
        await EnsureNewTreeTarget(client,service,path,token).ConfigureAwait(false);
        await client.CreateDirectoryAsync(path,token).ConfigureAwait(false);
    }

    internal static async Task<string> ReadTreeFile(SftpClient client,SshFileProfile service,SshFileEntry file,Stream output,
        Action<long> progress,Func<bool> allowed,CancellationToken token)
    {
        var review=new SshFileReview("",service.Id,service.Peer,file.Path,false,file.Path.Split('/')[^1],file.Bytes,
            file.Modified,Math.Max(1,file.Bytes),service.Fingerprint,"SFTP");
        var before=await VerifyFile(client,service,review,token).ConfigureAwait(false);
        using var bounded=new BoundedOutput(output,Math.Max(1,file.Bytes),file.Bytes,progress,allowed,token);
        await using(var input=await client.OpenAsync(file.Path,FileMode.Open,FileAccess.Read,token).ConfigureAwait(false))
            await input.CopyToAsync(bounded,65536,token).ConfigureAwait(false);
        var after=await VerifyFile(client,service,review,token).ConfigureAwait(false);
        if(before!=after)throw new IOException(I18n.Diagnostic("The SFTP file was changed during retrieval.", "ba1baf804557"));
        return bounded.Finish();
    }

    internal static async Task<string> WriteTreeFile(SftpClient client,SshFileProfile service,string path,Stream input,long bytes,
        Action<long> progress,Func<bool> allowed,CancellationToken token)
    {
        await EnsureNewTreeTarget(client,service,path,token).ConfigureAwait(false);
        string hash;
        await using(var output=await client.OpenAsync(path,FileMode.CreateNew,FileAccess.Write,token).ConfigureAwait(false))
        {
            using var bounded=new BoundedOutput(output,Math.Max(1,bytes),bytes,progress,allowed,token);
            await input.CopyToAsync(bounded,65536,token).ConfigureAwait(false);
            hash=bounded.Finish();await output.FlushAsync(token).ConfigureAwait(false);
        }
        var attributes=await client.GetAttributesAsync(path,token).ConfigureAwait(false);
        if(!attributes.IsRegularFile||attributes.IsSymbolicLink||attributes.Size!=bytes)
            throw new IOException(I18n.Diagnostic("The temporary SFTP file is incomplete.", "01ced163f7b9"));
        return hash;
    }

    internal static async Task PublishTree(SftpClient client,SshFileProfile service,string stage,string target,CancellationToken token)
    {
        await VerifyFolder(client,service.Root,stage,token).ConfigureAwait(false);
        await EnsureNewTreeTarget(client,service,target,token).ConfigureAwait(false);
        // Normal SFTP RENAME preserves the exclusive destination check. The
        // POSIX overwrite extension is deliberately not used for publication.
        var timeout=client.OperationTimeout;
        try
        {
            client.OperationTimeout=TimeSpan.FromHours(4);
            await client.RenameFileAsync(stage,target,token).ConfigureAwait(false);
        }
        finally{client.OperationTimeout=timeout;}
    }
}
