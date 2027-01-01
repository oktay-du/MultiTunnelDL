using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record AppleAfcEntry(string Name,string Path,string Kind,long? Bytes,string? Modified);
public sealed record AppleAfcPage(string Serial,string Path,int Start,int Total,AppleAfcEntry[] Entries,string? AppIdentifier=null);
public sealed record AppleAfcBrowseRequest(string Serial,string Path="/",int Start=0,int Count=64,string? PairRecordPath=null,bool Confirm=false,
    string? AppIdentifier=null);
public sealed record AppleAfcDownloadRequest(string Serial,AppleAfcEntry Entry,string Directory,long MaximumBytes=1073741824,
    string? PairRecordPath=null,bool Confirm=false,string? AppIdentifier=null);
public sealed record AppleIpaInstallRequest(string Serial,string Path,string Sha256,bool AllowUpgrade=false,string? PairRecordPath=null,bool Confirm=false);
public sealed record AppleUsbTransferStatus(string? Id=null,string State="idle",string? Serial=null,string? Name=null,long Bytes=0,
    long? Total=null,int? Percent=null,string? Detail=null,string? RemotePath=null,bool Tree=false,int? TotalFiles=null,
    int FilesCompleted=0,string? CurrentFile=null,string? Staging=null,string? Sha256=null,string? AppIdentifier=null);

internal sealed partial class AppleAfc(Stream transport,Func<bool> allowed,string? scope=null):IAsyncDisposable
{
    private static readonly UTF8Encoding Utf8=new(false,true);
    private const int Header=40,Maximum=4*1024*1024,Chunk=256*1024;
    private ulong sequence;
    private sealed record Packet(ulong Operation,byte[] Data);
    private sealed class AfcError(ulong status):IOException("Apple-Dateidienst: "+StatusMessage(status))
    {internal ulong Status{get;}=status;}
    private static string StatusMessage(ulong status)=>status switch
    {
        1=>"Unknown error",4=>"Reading error",5=>"Writing errors",7=>"Invalid argument",8=>"File or folder not found",
        9=>"Folders instead of files",10=>"Access denied",11=>"Separate connection",12=>"Timeout",13=>"Too much data",14=>"File end date",15=>"Unsupported function",
        16=>"Object is present",17=>"Object in use",18=>"No storage space",33=>"Folder not empty",_=>"Status "+status.ToString(CultureInfo.InvariantCulture)
    };
    internal static string PathName(string value)
    {
        if(value.Length is <1 or >1024||!value.StartsWith('/')||value.Contains('\\')||value.Any(char.IsControl)||
            value!="/"&&value[1..].Split('/').Any(x=>x.Length==0||x is "." or ".."))
            throw new FormatException(I18n.Diagnostic("Choose an absolute path within the USB media area.", "9d0e8d14d82a"));
        return value;
    }
    private static string Child(string parent,string name)
    {
        if(name.Length is <1 or >255||name.Contains('/')||name.Contains('\\')||name.Any(char.IsControl)||name is "." or "..")
            throw new FormatException(I18n.Diagnostic("Invalid name in the Apple file service.", "6331c9ad5a27"));
        return PathName(parent=="/"?"/"+name:parent+"/"+name);
    }
    private string Physical(string path)=>scope==null?PathName(path):PathName(path)=="/"?scope:scope+path;
    private static byte[] Terminated(string value)=>Utf8.GetBytes(value+"\0");
    private static byte[] Words(params ulong[] words)
    {
        byte[] data=new byte[8*words.Length];
        for(int i=0;i<words.Length;i++)BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(i*8),words[i]);
        return data;
    }
    private static ulong ReadWord(byte[] bytes,int offset=0)=>BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(offset));
    private async Task<Packet> Request(ulong operation,byte[] arguments,ReadOnlyMemory<byte> payload,CancellationToken token)
    {
        if(!allowed())throw new IOException(I18n.Diagnostic("The USB file access has been revoked.", "557f74aae78a"));
        if(arguments.Length+payload.Length>Maximum)throw new IOException(I18n.Diagnostic("The Apple file service message is too big.", "7df89d6930f2"));
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);stop.CancelAfter(TimeSpan.FromSeconds(30));
        byte[] header=new byte[Header];"CFA6LPAA"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(8),(ulong)(Header+arguments.Length+payload.Length));
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(16),(ulong)(Header+arguments.Length));
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(24),++sequence);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(32),operation);
        await transport.WriteAsync(header,stop.Token).ConfigureAwait(false);
        if(arguments.Length>0)await transport.WriteAsync(arguments,stop.Token).ConfigureAwait(false);
        if(payload.Length>0)await transport.WriteAsync(payload,stop.Token).ConfigureAwait(false);
        await transport.ReadExactlyAsync(header,stop.Token).ConfigureAwait(false);
        ulong length=ReadWord(header,8),part=ReadWord(header,16),number=ReadWord(header,24),response=ReadWord(header,32);
        if(!header.AsSpan(0,8).SequenceEqual("CFA6LPAA"u8)||length<Header||length>Header+Maximum||part<Header||part>length||number!=sequence)
            throw new IOException(I18n.Diagnostic("Invalid Apple File Service Response.", "877c5ef776ad"));
        byte[] bytes=new byte[(int)length-Header];
        await transport.ReadExactlyAsync(bytes,stop.Token).ConfigureAwait(false);
        if(response==1)
        {
            if(bytes.Length!=8)throw new IOException(I18n.Diagnostic("Invalid Apple File Service status.", "627e1b5f1898"));
            ulong status=ReadWord(bytes);
            if(status!=0)throw new AfcError(status);
        }
        return new(response,bytes);
    }
    private Task<Packet> Request(ulong operation,byte[] arguments,CancellationToken token)=>Request(operation,arguments,ReadOnlyMemory<byte>.Empty,token);
    private static string[] Strings(Packet response)
    {
        if(response.Operation!=2)throw new IOException(I18n.Diagnostic("The Apple file service does not report any data.", "5c6fbf25d069"));
        if(response.Data.Length==0)return [];
        if(response.Data[^1]!=0)throw new IOException(I18n.Diagnostic("Incomplete Apple file service string.", "d0bfa241301a"));
        return Utf8.GetString(response.Data).Split('\0')[..^1];
    }
    private static void Status(Packet response)
    {if(response.Operation!=1)throw new IOException(I18n.Diagnostic("The Apple file service does not report a status.", "6c059ea92816"));}
    internal async Task<AppleAfcEntry> Info(string name,CancellationToken token)
    {
        string[] fields=Strings(await Request(0xA,Terminated(Physical(name)),token).ConfigureAwait(false));
        if(fields.Length%2!=0||fields.Length>256)throw new IOException(I18n.Diagnostic("Invalid Apple file attributes.", "708cf3cb3f1f"));
        var values=new Dictionary<string,string>(StringComparer.Ordinal);
        for(int i=0;i<fields.Length;i+=2)if(!values.TryAdd(fields[i],fields[i+1]))throw new IOException(I18n.Diagnostic("Duplicate Apple file attributes.", "5eff467d9abf"));
        string kind=values.GetValueOrDefault("st_ifmt") switch
        {"S_IFREG"=>"file","S_IFDIR"=>"directory","S_IFLNK"=>"link",_=>"other"};
        long? bytes=long.TryParse(values.GetValueOrDefault("st_size"),NumberStyles.None,CultureInfo.InvariantCulture,out long value)&&value>=0?value:null;
        return new(name=="/"?"/":name.Split('/')[^1],name,kind,bytes,values.GetValueOrDefault("st_mtime"));
    }
    internal async Task ValidateParents(string path,CancellationToken token)
    {
        _=PathName(path);string parent="";
        if(scope!=null&&(await Info("/",token).ConfigureAwait(false)).Kind!="directory")
            throw new IOException(I18n.Diagnostic("The shared document folder has been changed.", "f2b1b2f896ac"));
        foreach(string part in path.Split('/',StringSplitOptions.RemoveEmptyEntries).SkipLast(1))
        {
            parent+="/"+part;
            if((await Info(parent,token).ConfigureAwait(false)).Kind!="directory")throw new IOException(I18n.Diagnostic("Apple file path contains a shortcut or file.", "ddfb58a9c815"));
        }
    }
    internal async Task<AppleAfcPage> Browse(string serial,string path,int start,int count,CancellationToken token)
    {
        if(start<0||count is <1 or >128)throw new FormatException(I18n.Diagnostic("Invalid file page area.", "01cd37463760"));
        await ValidateParents(path,token).ConfigureAwait(false);
        if((await Info(path,token).ConfigureAwait(false)).Kind!="directory")throw new IOException(I18n.Diagnostic("Select an existing Apple Media folder.", "2ce6bc99068b"));
        string[] names=Strings(await Request(3,Terminated(Physical(path)),token).ConfigureAwait(false))
            .Where(x=>x is not ("." or "..")&&x.Length>0).Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        if(names.Length>100000)throw new IOException(I18n.Diagnostic("Too many Apple media files.", "e803036b5722"));
        var entries=new List<AppleAfcEntry>();
        foreach(string name in names.Skip(start).Take(count))
        {
            string child;
            try{child=Child(path,name);}catch(FormatException){continue;}
            try{entries.Add(await Info(child,token).ConfigureAwait(false));}
            catch(AfcError error)when(error.Status==8){}
        }
        return new(serial,path,start,names.Length,entries.ToArray());
    }
    private async Task<ulong> Open(string path,ulong mode,CancellationToken token)
    {
        byte[] arguments=[..Words(mode),..Terminated(Physical(path))];
        var response=await Request(0xD,arguments,token).ConfigureAwait(false);
        if(response.Operation!=0xE||response.Data.Length!=8||ReadWord(response.Data)==0)
            throw new IOException(I18n.Diagnostic("The Apple file service does not report a file handle.", "e78bc3d6ba17"));
        return ReadWord(response.Data);
    }
    private async Task Close(ulong handle,CancellationToken token)
        =>Status(await Request(0x14,Words(handle),token).ConfigureAwait(false));
    private async Task<Packet> Read(ulong handle,int count,CancellationToken token)
    {
        try
        {
            var response=await Request(0xF,Words(handle,(ulong)count),token).ConfigureAwait(false);
            if(response.Operation!=2||response.Data.Length>count)throw new IOException(I18n.Diagnostic("Invalid Apple file read length.", "a24346658eaa"));
            return response;
        }
        catch(AfcError error)when(error.Status==14){return new(2,[]);}
    }
    internal async Task<(long Bytes,string Hash)> Download(AppleAfcEntry reviewed,string staging,long maximum,Action<long> progress,CancellationToken token)
    {
        await using var output=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous);
        var result=await CopyTo(reviewed,output,maximum,progress,token).ConfigureAwait(false);
        await output.FlushAsync(token).ConfigureAwait(false);
        return result;
    }
    internal async Task<(long Bytes,string Hash)> CopyTo(AppleAfcEntry reviewed,Stream output,long maximum,Action<long> progress,CancellationToken token)
    {
        await ValidateParents(reviewed.Path,token).ConfigureAwait(false);
        var actual=await Info(reviewed.Path,token).ConfigureAwait(false);
        if(actual!=reviewed||actual.Kind!="file"||actual.Bytes is not long expected||expected>maximum)
            throw new IOException(I18n.Diagnostic("The selected file has been modified or exceeds the confirmed limit.", "49cd70a6ffbf"));
        ulong handle=await Open(actual.Path,1,token).ConfigureAwait(false);
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long bytes=0;bool closed=false;
        try
        {
            while(bytes<expected)
            {
                var response=await Read(handle,(int)Math.Min(Chunk,expected-bytes),token).ConfigureAwait(false);
                if(response.Data.Length==0)throw new IOException(I18n.Diagnostic("Apple file is shorter than expected.", "366f8564973a"));
                await output.WriteAsync(response.Data,token).ConfigureAwait(false);
                digest.AppendData(response.Data);bytes+=response.Data.Length;progress(bytes);
            }
            if((await Read(handle,1,token).ConfigureAwait(false)).Data.Length!=0)throw new IOException(I18n.Diagnostic("The Apple file was enlarged during the transfer.", "97542d2f168c"));
            await Close(handle,token).ConfigureAwait(false);closed=true;
            if(await Info(actual.Path,token).ConfigureAwait(false)!=actual)
                throw new IOException(I18n.Diagnostic("The Apple file was changed during the transfer.", "1134546cf41d"));
            return (bytes,Convert.ToHexStringLower(digest.GetHashAndReset()));
        }
        finally
        {
            if(!closed)try{using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(1));await Close(handle,stop.Token).ConfigureAwait(false);}
                catch(Exception error)when(error is not OutOfMemoryException){}
        }
    }
    internal async Task EnsureStaging(CancellationToken token)
    {
        if(scope!=null)throw new FormatException(I18n.Diagnostic("App package installation requires the general Apple media section.", "d66222e41411"));
        const string folder="/PublicStaging";
        try{if((await Info(folder,token).ConfigureAwait(false)).Kind!="directory")throw new IOException(I18n.Diagnostic("Apple PublicStaging is not a folder.", "a511c9ca19fa"));}
        catch(AfcError error)when(error.Status==8)
        {
            Status(await Request(9,Terminated(folder),token).ConfigureAwait(false));
            if((await Info(folder,token).ConfigureAwait(false)).Kind!="directory")throw new IOException(I18n.Diagnostic("Apple PublicStaging could not be created.", "3df1c84f2b94"));
        }
    }
    internal async Task UploadIpa(string path,FileStream file,string expectedHash,Action created,Action<long> progress,CancellationToken token)
    {
        if(!path.StartsWith("/PublicStaging/mtdl-",StringComparison.Ordinal)||!path.EndsWith(".ipa",StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Invalid temporary app package path.", "7ee4f3321d40"));
        await EnsureStaging(token).ConfigureAwait(false);
        try{_=await Info(path,token).ConfigureAwait(false);throw new IOException(I18n.Diagnostic("The temporary Apple app package already exists.", "4036cfb748b0"));}
        catch(AfcError error)when(error.Status==8){}
        ulong handle=await Open(path,3,token).ConfigureAwait(false);
        created();
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer=new byte[Chunk];long bytes=0;bool closed=false;
        try
        {
            while(true)
            {
                int n=await file.ReadAsync(buffer,token).ConfigureAwait(false);if(n==0)break;
                Status(await Request(0x10,Words(handle),buffer.AsMemory(0,n),token).ConfigureAwait(false));
                digest.AppendData(buffer,0,n);bytes+=n;progress(bytes);
            }
            await Close(handle,token).ConfigureAwait(false);closed=true;
            if(bytes!=file.Length||!Convert.ToHexStringLower(digest.GetHashAndReset()).Equals(expectedHash,StringComparison.OrdinalIgnoreCase))
                throw new IOException(I18n.Diagnostic("The local IPA package has been changed.", "fe4bb9d59637"));
            var remote=await Info(path,token).ConfigureAwait(false);
            if(remote.Kind!="file"||remote.Bytes!=bytes)throw new IOException(I18n.Diagnostic("The Apple staging file is incomplete.", "692090bd26c8"));
        }
        finally
        {
            if(!closed)try{using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(1));await Close(handle,stop.Token).ConfigureAwait(false);}
                catch(Exception error)when(error is not OutOfMemoryException){}
        }
    }
    internal async Task VerifyIpa(string path,long length,string expectedHash,Action<long> progress,CancellationToken token)
    {
        ulong handle=await Open(path,1,token).ConfigureAwait(false);
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);long bytes=0;bool closed=false;
        try
        {
            while(bytes<length)
            {
                var data=(await Read(handle,(int)Math.Min(Chunk,length-bytes),token).ConfigureAwait(false)).Data;
                if(data.Length==0)throw new IOException(I18n.Diagnostic("Apple staging file is incomplete.", "f9fb594ec7a8"));
                digest.AppendData(data);bytes+=data.Length;progress(bytes);
            }
            if((await Read(handle,1,token).ConfigureAwait(false)).Data.Length!=0||
                !Convert.ToHexStringLower(digest.GetHashAndReset()).Equals(expectedHash,StringComparison.OrdinalIgnoreCase))
                throw new IOException(I18n.Diagnostic("The Apple staging file does not match the verified IPA.", "72a916f868ea"));
            await Close(handle,token).ConfigureAwait(false);closed=true;
        }
        finally
        {
            if(!closed)try{using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(1));await Close(handle,stop.Token).ConfigureAwait(false);}
                catch(Exception error)when(error is not OutOfMemoryException){}
        }
    }
    internal async Task RemoveStagedIpa(string path,CancellationToken token)
    {
        if(!path.StartsWith("/PublicStaging/mtdl-",StringComparison.Ordinal)||!path.EndsWith(".ipa",StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Invalid temporary Apple staging file.", "1a2bd2079a6c"));
        await ValidateParents(path,token).ConfigureAwait(false);
        try{if((await Info(path,token).ConfigureAwait(false)).Kind=="file")Status(await Request(8,Terminated(path),token).ConfigureAwait(false));}
        catch(AfcError error)when(error.Status==8){}
    }
    public ValueTask DisposeAsync()=>transport.DisposeAsync();
}
