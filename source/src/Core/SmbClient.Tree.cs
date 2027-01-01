using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal static partial class SmbClient
{
    internal static string TreeChild(string root,string relative)=>PathName(relative==""?root:root==""?relative:root+"/"+relative);

    internal static async Task<SmbEntry[]> ReadTree(SmbSession session,string root,Func<bool> allowed,CancellationToken token)
    {
        root=PathName(root);
        var members=new List<SmbEntry>();
        var pending=new Stack<(string Path,string Relative,DateTimeOffset? Modified)>();
        pending.Push((root,"",null));
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase){""};
        while(pending.TryPop(out var folder))
        {
            token.ThrowIfCancellationRequested();
            if(!allowed())throw new OperationCanceledException(token);
            var opened=await session.TransferChannel().OpenFile(folder.Path,true,false,token).ConfigureAwait(false);
            if(folder.Modified.HasValue&&opened.Modified!=folder.Modified)
            {
                await session.TransferChannel().Close(opened.FileId,token).ConfigureAwait(false);
                throw new IOException(I18n.Diagnostic("An SMB folder was changed during the query.", "5eb9615e0d3a"));
            }
            var listing=await List(session,folder.Path,folder.Path,opened,null,allowed,token,true).ConfigureAwait(false);
            members.Add(new(folder.Path,folder.Relative,true,0,opened.Modified));
            foreach(var child in listing.Entries)
            {
                string relative=LocalSendProtocol.RelativeName(folder.Relative==""?child.Name:folder.Relative+"/"+child.Name);
                if(members.Count+pending.Count>=1024||names.Count>=1024||!names.Add(relative)||child.ReferralPossible)
                    throw new IOException(I18n.Diagnostic("SMB folder tree is too large, ambiguous or contains another redirect.", "5e9241eaa46d"));
                if(child.Directory)pending.Push((TreeChild(root,relative),relative,child.Modified));
                else members.Add(child with{Name=relative,Path=TreeChild(root,relative)});
            }
        }
        return members.OrderBy(item=>item.Name,StringComparer.Ordinal).ToArray();
    }

    internal static async Task EnsureNewTreeTarget(SmbSession session,string path,Func<bool> allowed,CancellationToken token)
    {
        path=PathName(path);if(path=="")throw new FormatException(I18n.Diagnostic("Select a new SMB subfolder.", "b25ab791f6e5"));
        string parent=Parent(path),name=path.Split('/')[^1];
        var listing=await List(session,parent,parent,null,null,allowed,token).ConfigureAwait(false);
        if(listing.Entries.Any(item=>item.Name.Equals(name,StringComparison.OrdinalIgnoreCase)))
            throw new IOException(I18n.Diagnostic("The SMB target is already in place.", "6272b35587c9"));
    }

    internal static async Task CreateTreeFolder(SmbSession session,string path,Func<bool> allowed,CancellationToken token)
    {
        await EnsureNewTreeTarget(session,path,allowed,token).ConfigureAwait(false);
        var opened=await session.TransferChannel().OpenFile(path,true,true,token).ConfigureAwait(false);
        await session.TransferChannel().Close(opened.FileId,token).ConfigureAwait(false);
    }

    internal static async Task<string> ReadTreeFile(SmbSession session,SmbEntry file,Stream output,Action<long> progress,CancellationToken token)
    {
        var review=new SmbFileReview("","","","",file.Path,false,file.Path.Split('/')[^1],file.Bytes,file.Modified,
            Math.Max(1,file.Bytes),false,false);
        string hash=await Download(session,review,output,progress,token).ConfigureAwait(false);
        var after=await session.TransferChannel().OpenFile(file.Path,false,false,token,attributesOnly:true).ConfigureAwait(false);
        try
        {
            if(after.Size!=file.Bytes||file.Modified.HasValue&&after.Modified!=file.Modified)
                throw new IOException(I18n.Diagnostic("The SMB file was changed during retrieval.", "6569493a38fb"));
        }
        finally{await session.TransferChannel().Close(after.FileId,token).ConfigureAwait(false);}
        return hash;
    }

    internal static async Task<string> WriteTreeFile(SmbSession session,string path,Stream input,long bytes,Action<long> progress,
        Func<bool> allowed,CancellationToken token)
    {
        await EnsureNewTreeTarget(session,path,allowed,token).ConfigureAwait(false);
        var remote=await session.TransferChannel().OpenFile(path,false,true,token).ConfigureAwait(false);
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            long sent=0;byte[] buffer=new byte[Math.Max(65536,session.WriteBatchCapacity)];
            while(sent<bytes)
            {
                token.ThrowIfCancellationRequested();if(!allowed())throw new OperationCanceledException(token);
                int count=await input.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,bytes-sent)),token).ConfigureAwait(false);
                if(count==0)throw new EndOfStreamException(I18n.Diagnostic("The SMB source file has been changed.", "b428b182957c"));
                await session.WriteBatch(remote.FileId,sent,buffer.AsMemory(0,count),token).ConfigureAwait(false);
                digest.AppendData(buffer,0,count);sent+=count;progress(sent);
            }
            await session.FlushShared(remote.FileId,token).ConfigureAwait(false);
        }
        finally
        {
            if(!token.IsCancellationRequested&&allowed())
                await session.TransferChannel().Close(remote.FileId,token).ConfigureAwait(false);
        }
        var attributes=await session.TransferChannel().OpenFile(path,false,false,token,attributesOnly:true).ConfigureAwait(false);
        try{if(attributes.Size!=bytes)throw new IOException(I18n.Diagnostic("The temporary SMB file is incomplete.", "d230873bdf97"));}
        finally{await session.TransferChannel().Close(attributes.FileId,token).ConfigureAwait(false);}
        return Convert.ToHexStringLower(digest.GetHashAndReset());
    }

    internal static async Task PublishTree(SmbSession session,string stage,string target,Func<bool> allowed,CancellationToken token)
    {
        await EnsureNewTreeTarget(session,target,allowed,token).ConfigureAwait(false);
        var folder=await session.TransferChannel().OpenFile(stage,true,false,token,renameDirectory:true).ConfigureAwait(false);
        bool published=false;
        try
        {
            token.ThrowIfCancellationRequested();
            await session.TransferChannel().Rename(folder.FileId,target,token,TimeSpan.FromHours(4)).ConfigureAwait(false);published=true;
        }
        finally
        {
            if(!token.IsCancellationRequested&&allowed())
            {
                try{await session.TransferChannel().Close(folder.FileId,token).ConfigureAwait(false);}
                catch(Exception error)when(published&&error is IOException or System.Net.Sockets.SocketException or OperationCanceledException){}
            }
        }
    }
}
