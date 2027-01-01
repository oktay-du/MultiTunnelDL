using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal sealed partial class AppleAfc
{
    internal static string Parent(string path)
    {
        path=PathName(path);int cut=path.LastIndexOf('/');
        return cut>0?path[..cut]:"/";
    }
    internal static string RelativeChild(string parent,string relative)
    {
        parent=PathName(parent);
        if(relative.Length==0)return parent;
        foreach(string name in LocalSendProtocol.RelativeName(relative).Split('/'))parent=Child(parent,name);
        return parent;
    }
    internal async Task<AppleAfcEntry?> Find(string path,CancellationToken token)
    {
        try{return await Info(path,token).ConfigureAwait(false);}
        catch(AfcError error)when(error.Status==8){return null;}
    }
    internal async Task RequireAbsent(string path,CancellationToken token)
    {
        if(PathName(path)=="/")throw new FormatException(I18n.Diagnostic("Keep the root folder of Apple release.", "fcc4885128bd"));
        await ValidateParents(path,token).ConfigureAwait(false);
        if(await Find(path,token).ConfigureAwait(false)!=null)throw new IOException(I18n.Diagnostic("An object at the selected Apple target is already present.", "d0083d58dbbe"));
    }
    internal async Task RequireDirectory(string path,CancellationToken token)
    {
        await ValidateParents(path,token).ConfigureAwait(false);
        if((await Info(path,token).ConfigureAwait(false)).Kind!="directory")
            throw new IOException(I18n.Diagnostic("Select an existing Apple folder.", "4f09fe6a90f3"));
    }
    internal async Task<AppleAfcEntry[]> ListAll(string path,int maximum,CancellationToken token)
    {
        await RequireDirectory(path,token).ConfigureAwait(false);
        string[] names=Strings(await Request(3,Terminated(Physical(path)),token).ConfigureAwait(false))
            .Where(name=>name is not ("." or "..")&&name.Length>0).ToArray();
        if(names.Length>maximum||names.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=names.Length)
            throw new IOException(I18n.Diagnostic("The Apple folder contains too many or ambiguous entries.", "db85164f702b"));
        var entries=new List<AppleAfcEntry>(names.Length);
        foreach(string name in names.Order(StringComparer.Ordinal))
            entries.Add(await Info(Child(path,name),token).ConfigureAwait(false));
        return entries.ToArray();
    }
    internal async Task<AppleAfcEntry> MakeDirectory(string path,CancellationToken token)
    {
        await RequireAbsent(path,token).ConfigureAwait(false);
        Status(await Request(9,Terminated(Physical(path)),token).ConfigureAwait(false));
        var entry=await Info(path,token).ConfigureAwait(false);
        if(entry.Kind!="directory")throw new IOException(I18n.Diagnostic("The Apple folder could not be confirmed.", "c3f48a7917e9"));
        return entry;
    }
    internal async Task<AppleAfcEntry> RenameNew(AppleAfcEntry reviewed,string target,CancellationToken token)
    {
        if(reviewed.Path=="/"||reviewed.Kind is not ("file" or "directory"))
            throw new FormatException(I18n.Diagnostic("Select a regular file or folder.", "7104f7d61cad"));
        await ValidateParents(reviewed.Path,token).ConfigureAwait(false);
        if(await Info(reviewed.Path,token).ConfigureAwait(false)!=reviewed)
            throw new IOException(I18n.Diagnostic("The selected Apple resource has been changed.", "843b042eab63"));
        await RequireAbsent(target,token).ConfigureAwait(false);
        if(Parent(reviewed.Path)!=Parent(target))throw new FormatException(I18n.Diagnostic("Apple renaming requires the same parent folder.", "21f2022edeb4"));
        Status(await Request(0x18,[..Terminated(Physical(reviewed.Path)),..Terminated(Physical(target))],token).ConfigureAwait(false));
        var renamed=await Info(target,token).ConfigureAwait(false);
        if(renamed.Kind!=reviewed.Kind||reviewed.Kind=="file"&&renamed.Bytes!=reviewed.Bytes||
            await Find(reviewed.Path,token).ConfigureAwait(false)!=null)
            throw new IOException(I18n.Diagnostic("The Apple renaming could not be confirmed.", "d724cdc0ce65"));
        return renamed;
    }
    internal async Task Remove(AppleAfcEntry reviewed,CancellationToken token)
    {
        if(reviewed.Path=="/"||reviewed.Kind is not ("file" or "directory"))
            throw new FormatException(I18n.Diagnostic("Select a regular file or an empty folder.", "3a6552ed7377"));
        await ValidateParents(reviewed.Path,token).ConfigureAwait(false);
        if(await Info(reviewed.Path,token).ConfigureAwait(false)!=reviewed)
            throw new IOException(I18n.Diagnostic("The selected Apple resource has been changed.", "843b042eab63"));
        if(reviewed.Kind=="directory"&&(await ListAll(reviewed.Path,1,token).ConfigureAwait(false)).Length!=0)
            throw new IOException(I18n.Diagnostic("Only remove empty folders individually.", "7d43b5449500"));
        Status(await Request(8,Terminated(Physical(reviewed.Path)),token).ConfigureAwait(false));
        if(await Find(reviewed.Path,token).ConfigureAwait(false)!=null)
            throw new IOException(I18n.Diagnostic("The removal of the Apple resource could not be confirmed.", "24237677103c"));
    }
    internal async Task<string> UploadNew(string path,Stream input,long length,Action<long> progress,CancellationToken token)
    {
        if(length<0)throw new FormatException(I18n.Diagnostic("Invalid Apple upload size.", "90d13188c81d"));
        await RequireAbsent(path,token).ConfigureAwait(false);
        ulong handle=await Open(path,3,token).ConfigureAwait(false);
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer=new byte[Chunk];long bytes=0;bool closed=false;
        try
        {
            while(bytes<length)
            {
                int count=await input.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,length-bytes)),token).ConfigureAwait(false);
                if(count==0)throw new IOException(I18n.Diagnostic("The local source file is shorter than confirmed.", "40af91db9277"));
                Status(await Request(0x10,Words(handle),buffer.AsMemory(0,count),token).ConfigureAwait(false));
                digest.AppendData(buffer,0,count);bytes+=count;progress(bytes);
            }
            if(await input.ReadAsync(buffer.AsMemory(0,1),token).ConfigureAwait(false)!=0)
                throw new IOException(I18n.Diagnostic("The local source file has been enlarged.", "e05bba3dc66f"));
            await Close(handle,token).ConfigureAwait(false);closed=true;
            var remote=await Info(path,token).ConfigureAwait(false);
            if(remote.Kind!="file"||remote.Bytes!=length)throw new IOException(I18n.Diagnostic("The Apple clip is incomplete.", "794afe1c17dc"));
            return Convert.ToHexStringLower(digest.GetHashAndReset());
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer);
            if(!closed)try{using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(1));await Close(handle,stop.Token).ConfigureAwait(false);}
                catch(Exception error)when(error is not OutOfMemoryException){}
        }
    }
}
