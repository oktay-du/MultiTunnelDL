using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

// Streaming, deliberately narrow CPIO support for AirDrop. Only the accepted
// regular files and directory trees are materialized. No generic extractor,
// links, device nodes, absolute paths or permissions from the peer are used.
internal static class AirDropArchive
{
    private const int Regular=0x8000,DirectoryMode=0x4000,ModeMask=0xf000;
    private static readonly UTF8Encoding Utf8=new(false,true);
    private const long MetadataAllowance=8L*1024*1024;
    internal sealed record Source(string Name,Stream Content,long Bytes);
    internal sealed record Staged(string Name,string Path,long Bytes,string Hash);
    internal sealed record Received(Staged[] Files,string[] Directories,long Bytes);
    private sealed record Entry(string Name,long Bytes,int Mode,long Links,uint? Check,bool Aligned);
    private sealed record OutputEntry(string Name,long Bytes,int Mode,Source? Source);
    internal static long MaximumArchive(long payload)=>checked(payload+MetadataAllowance);

    private static OutputEntry[] Entries(Source[] files,string[] directories)
    {
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var parents=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(string directory in directories)
        {
            string relative=AirDropProtocol.SafePath(directory);
            parents.Add(relative);
            for(int i=relative.IndexOf('/');i>=0;i=relative.IndexOf('/',i+1))parents.Add(relative[..i]);
        }
        foreach(var file in files)
        {
            string name=AirDropProtocol.SafePath(file.Name);
            if(name!=file.Name || !names.Add(name) || file.Bytes is <0 or >AirDropProtocol.MaxFileBytes)
                throw new FormatException(I18n.Diagnostic("Invalid or duplicate AirDrop archive name.", "a24b98219cc5"));
            for(int i=name.IndexOf('/');i>=0;i=name.IndexOf('/',i+1))parents.Add(name[..i]);
        }
        if(files.Length>AirDropProtocol.MaxFiles || parents.Count>AirDropProtocol.MaxFiles ||
            parents.Overlaps(names) || files.Sum(file=>file.Bytes)>AirDropProtocol.MaxBytes)
            throw new FormatException(I18n.Diagnostic("AirDrop archive limits were exceeded.", "c9308d059b1f"));
        var entries=new List<OutputEntry>{new(".",0,DirectoryMode|0x1ed,null)};
        entries.AddRange(parents.OrderBy(name=>name.Count(c=>c=='/')).ThenBy(name=>name,StringComparer.Ordinal)
            .Select(name=>new OutputEntry("./"+name,0,DirectoryMode|0x1ed,null)));
        entries.AddRange(files.OrderBy(file=>file.Name,StringComparer.Ordinal)
            .Select(file=>new OutputEntry("./"+file.Name,file.Bytes,Regular|0x1a4,file)));
        entries.Add(new("TRAILER!!!",0,0,null));return entries.ToArray();
    }
    internal static long Size(Source[] files,string[] directories)=>
        Entries(files,directories).Aggregate(0L,(sum,item)=>checked(sum+76+Utf8.GetByteCount(item.Name)+1+item.Bytes));
    private static string Octal(long value,int width)
    {
        if(value<0)throw new FormatException(I18n.Diagnostic("Invalid CPIO number field.", "56e5f2477c76"));
        string text=Convert.ToString(value,8);
        if(text.Length>width)throw new FormatException(I18n.Diagnostic("CPIO number field is too large.", "ff6101e92df5"));
        return text.PadLeft(width,'0');
    }
    private static byte[] Header(OutputEntry entry,int inode)
    {
        int nameLength=Utf8.GetByteCount(entry.Name)+1;
        string header="070707"+Octal(0,6)+Octal(inode,6)+Octal(entry.Mode,6)+Octal(0,6)+Octal(0,6)+
            Octal((entry.Mode&ModeMask)==DirectoryMode?2:1,6)+Octal(0,6)+Octal(0,11)+Octal(nameLength,6)+Octal(entry.Bytes,11);
        return [..Encoding.ASCII.GetBytes(header),..Utf8.GetBytes(entry.Name),0];
    }
    internal static async Task<Dictionary<string,string>> Write(Stream archive,Source[] files,string[] directories,Func<bool> allowed,Action<string,long> progress,
        CancellationToken token)
    {
        var entries=Entries(files,directories);
        var hashes=new Dictionary<string,string>(StringComparer.Ordinal);
        byte[] buffer=new byte[128*1024];int inode=1;
        foreach(var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if(!allowed())throw new OperationCanceledException(I18n.Diagnostic("AirDrop release has been terminated.", "e0fe0fccecc5"));
            await archive.WriteAsync(Header(entry,inode++),token).ConfigureAwait(false);
            if(entry.Source==null)continue;
            var source=entry.Source.Content;source.Position=0;
            using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long copied=0;progress(entry.Source.Name,0);
            while(copied<entry.Bytes)
            {
                token.ThrowIfCancellationRequested();
                if(!allowed())throw new OperationCanceledException(I18n.Diagnostic("AirDrop release has been terminated.", "e0fe0fccecc5"));
                int count=await source.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,entry.Bytes-copied)),token).ConfigureAwait(false);
                if(count==0)throw new EndOfStreamException(I18n.Diagnostic("An AirDrop file ended prematurely.", "eb73b679ad02"));
                await archive.WriteAsync(buffer.AsMemory(0,count),token).ConfigureAwait(false);
                digest.AppendData(buffer,0,count);
                copied+=count;progress(entry.Source.Name,copied);
            }
            hashes.Add(entry.Source.Name,Convert.ToHexStringLower(digest.GetHashAndReset()));
        }
        return hashes;
    }
    private static long Numeric(ReadOnlySpan<byte> field,int radix)
    {
        long result=0;
        foreach(byte c in field)
        {
            int value=c is >=(byte)'0' and <=(byte)'9'?c-'0':
                c is >=(byte)'a' and <=(byte)'f'?c-'a'+10:c is >=(byte)'A' and <=(byte)'F'?c-'A'+10:-1;
            if(value<0 || value>=radix || result>(long.MaxValue-value)/radix)throw new IOException(I18n.Diagnostic("Invalid CPIO number field.", "56e5f2477c76"));
            result=result*radix+value;
        }
        return result;
    }
    private static async Task Pad(Stream source,int count,CancellationToken token)
    {
        if(count==0)return;
        byte[] padding=new byte[count];
        await source.ReadExactlyAsync(padding,token).ConfigureAwait(false);
        if(padding.AsSpan().ContainsAnyExcept((byte)0))throw new IOException(I18n.Diagnostic("Invalid CPIO orientation.", "0318981f2a7f"));
    }
    private static async Task<Entry> ReadHeader(Stream source,CancellationToken token)
    {
        var magic=new byte[6];await source.ReadExactlyAsync(magic,token).ConfigureAwait(false);
        bool odc=magic.AsSpan().SequenceEqual("070707"u8),crc=magic.AsSpan().SequenceEqual("070702"u8);
        if(!odc && !crc && !magic.AsSpan().SequenceEqual("070701"u8))throw new IOException(I18n.Diagnostic("AirDrop CPIO format is not supported.", "39420a124c6c"));
        var fields=new byte[odc?70:104];
        await source.ReadExactlyAsync(fields,token).ConfigureAwait(false);
        long Field(int offset,int count)=>Numeric(fields.AsSpan(offset,count),odc?8:16);
        int mode=checked((int)Field(odc?12:8,odc?6:8));
        long links=Field(odc?30:32,odc?6:8);
        long bytes=Field(odc?59:48,odc?11:8);
        long nameLength=Field(odc?53:88,odc?6:8);
        uint? checksum=crc?checked((uint)Field(96,8)):null;
        if(nameLength is <1 or >4096 || bytes<0)throw new IOException(I18n.Diagnostic("Invalid AirDrop archive entry.", "a9cd7eb43106"));
        byte[] nameBytes=new byte[(int)nameLength];
        await source.ReadExactlyAsync(nameBytes,token).ConfigureAwait(false);
        if(nameBytes[^1]!=0 || nameBytes.AsSpan(0,nameBytes.Length-1).Contains((byte)0))
            throw new IOException(I18n.Diagnostic("Invalid CPIO archive name.", "c6e718d25993"));
        string name;
        try{name=Utf8.GetString(nameBytes,0,nameBytes.Length-1);}
        catch(DecoderFallbackException error){throw new IOException(I18n.Diagnostic("Invalid CPIO archive name.", "c6e718d25993"),error);}
        if(!odc)await Pad(source,(4-(110+nameBytes.Length)%4)%4,token).ConfigureAwait(false);
        return new(name,bytes,mode,links,checksum,!odc);
    }
    private static bool OfferedDirectory(string name,AirDropFileOffer[] offers)=>
        offers.Any(offer=>offer.Directory && (name.Equals(offer.Path,StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith(offer.Path+"/",StringComparison.OrdinalIgnoreCase)) ||
            offer.Path.StartsWith(name+"/",StringComparison.OrdinalIgnoreCase));
    private static AirDropFileOffer? OfferedFile(string name,AirDropFileOffer[] offers)=>
        offers.FirstOrDefault(offer=>!offer.Directory && offer.Path.Equals(name,StringComparison.OrdinalIgnoreCase))??
        offers.FirstOrDefault(offer=>offer.Directory && name.StartsWith(offer.Path+"/",StringComparison.OrdinalIgnoreCase));
    internal static async Task<Received> Read(Stream archive,AirDropFileOffer[] offers,string folder,long maximum,
        Func<bool> allowed,Action<string,long> progress,CancellationToken token)
    {
        var staged=new List<Staged>();var owned=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var directories=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var satisfied=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        byte[] buffer=new byte[128*1024];
        long total=0,sidecars=0;int count=0;bool complete=false;
        try
        {
            while(true)
            {
                token.ThrowIfCancellationRequested();
                if(!allowed())throw new OperationCanceledException(I18n.Diagnostic("AirDrop reception has ended.", "d91a404211be"));
                if(++count>AirDropProtocol.MaxFiles*3+8)throw new IOException(I18n.Diagnostic("Too many AirDrop archive entries.", "63bc2a3765d4"));
                var entry=await ReadHeader(archive,token).ConfigureAwait(false);
                if(entry.Name=="TRAILER!!!")
                {
                    if(entry.Bytes!=0)throw new IOException(I18n.Diagnostic("Invalid CPIO Degree.", "58e55a5a0f79"));
                    break;
                }
                int mode=entry.Mode&ModeMask;
                if(entry.Name is "." or "./")
                {
                    if(mode!=DirectoryMode || entry.Bytes!=0)throw new IOException(I18n.Diagnostic("Invalid AirDrop archive root.", "bdb37f734f71"));
                    continue;
                }
                string name=AirDropProtocol.SafePath(entry.Name);
                if(!seen.Add(name))throw new IOException(I18n.Diagnostic("Double AirDrop Archive entry.", "06bc47778125"));
                if(mode==DirectoryMode)
                {
                    if(entry.Bytes!=0 || !OfferedDirectory(name,offers))throw new IOException(I18n.Diagnostic("AirDrop contains an unconfirmed folder.", "d24e3b24ed35"));
                    directories.Add(name);
                    foreach(var offer in offers.Where(offer=>offer.Directory && offer.Path.Equals(name,StringComparison.OrdinalIgnoreCase)))
                        satisfied.Add(offer.Path);
                    continue;
                }
                if(mode!=Regular || entry.Links>1)throw new IOException(I18n.Diagnostic("AirDrop Archive contains a link or special file type.", "edf3ee366929"));
                string baseName=name.Split('/')[^1];
                bool metadata=baseName.StartsWith("._",StringComparison.Ordinal);
                string actual=metadata?name[..(name.Length-baseName.Length)]+baseName[2..]:name;
                var approved=OfferedFile(actual,offers);
                if(approved==null && !(metadata && OfferedDirectory(actual,offers)))
                    throw new IOException(I18n.Diagnostic("AirDrop archive contains an unconfirmed file.", "af04aba40bee"));
                if(entry.Bytes>AirDropProtocol.MaxFileBytes)
                    throw new IOException(I18n.Diagnostic("AirDrop file is too large.", "942e2036a251"));
                if(metadata)
                {
                    if(entry.Bytes>1024*1024 || (sidecars+=entry.Bytes)>4*1024*1024)
                        throw new IOException(I18n.Diagnostic("AirDrop metadata is too big.", "a351d525ad21"));
                }
                else
                {
                    if(staged.Count>=AirDropProtocol.MaxFiles || entry.Bytes>maximum-total ||
                        approved is {Directory:false,Bytes:{} promised} && promised!=entry.Bytes)
                        throw new IOException(I18n.Diagnostic("AirDrop file size does not match the release.", "4e01f72ecddd"));
                    if(approved is {Directory:false} && !name.Equals(approved.Path,StringComparison.Ordinal))
                        throw new IOException(I18n.Diagnostic("AirDrop filename was changed after confirmation.", "01cdca9b9b5d"));
                    satisfied.Add(approved!.Path);
                    foreach(var parent in DirectoryPaths(name))directories.Add(parent);
                }
                string? path=null;
                FileStream? output=null;
                using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                try
                {
                    if(!metadata)
                    {
                        if(LocalShareFiles.ValidateLocalOutputDirectory(folder)!=folder || !Directory.Exists(folder) ||
                            new DriveInfo(Path.GetPathRoot(folder)!).AvailableFreeSpace<entry.Bytes)
                            throw new IOException(I18n.Diagnostic("AirDrop receiving folder or free storage is no longer available.", "59fb8441531e"));
                        path=Path.Combine(folder,".mtdl-airdrop-"+Guid.NewGuid().ToString("N")+".part");
                        output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous);
                        owned.Add(path);
                    }
                    long copied=0;uint sum=0;
                    while(copied<entry.Bytes)
                    {
                        if(!allowed())throw new OperationCanceledException(I18n.Diagnostic("AirDrop reception has ended.", "d91a404211be"));
                        int length=(int)Math.Min(buffer.Length,entry.Bytes-copied);
                        await archive.ReadExactlyAsync(buffer.AsMemory(0,length),token).ConfigureAwait(false);
                        if(entry.Check!=null)for(int i=0;i<length;i++)sum=unchecked(sum+buffer[i]);
                        if(output!=null)
                        {
                            await output.WriteAsync(buffer.AsMemory(0,length),token).ConfigureAwait(false);
                            sha.AppendData(buffer,0,length);
                        }
                        copied+=length;
                        if(!metadata)progress(name,total+copied);
                    }
                    if(entry.Check!=null && sum!=entry.Check.Value)throw new IOException(I18n.Diagnostic("CPIO checksum is not correct.", "512836ccf394"));
                    if(entry.Aligned)await Pad(archive,(int)((4-entry.Bytes%4)%4),token).ConfigureAwait(false);
                    if(output!=null && path!=null)
                    {
                        await output.FlushAsync(token).ConfigureAwait(false);output.Flush(flushToDisk:true);
                        output.Dispose();output=null;
                        total+=entry.Bytes;
                        staged.Add(new(name,path,entry.Bytes,Convert.ToHexStringLower(sha.GetHashAndReset())));
                    }
                }
                finally{output?.Dispose();}
            }
            if(offers.Any(offer=>!satisfied.Contains(offer.Path)))
                throw new IOException(I18n.Diagnostic("The AirDrop archive does not contain all confirmed content.", "106ef9541d2b"));
            var fileNames=staged.Select(file=>file.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if(directories.Overlaps(fileNames))throw new IOException(I18n.Diagnostic("AirDrop file is also a directory.", "97a02c9899c7"));
            if(archive is AirDropDvZip.Reader dvzip)dvzip.CheckArchiveEnd();
            else
            {
                int padding=0;
                while(true)
                {
                    int read=await archive.ReadAsync(buffer.AsMemory(0,1024),token).ConfigureAwait(false);
                    if(read==0)break;
                    padding+=read;
                    if(padding>1024 || buffer.AsSpan(0,read).ContainsAnyExcept((byte)0))
                        throw new IOException(I18n.Diagnostic("Unexpected data after the AirDrop archive.", "1a8b349de171"));
                }
            }
            complete=true;
            return new(staged.ToArray(),directories.OrderBy(name=>name.Count(c=>c=='/')).ThenBy(name=>name,StringComparer.Ordinal).ToArray(),total);
        }
        finally
        {
            if(!complete)foreach(string path in owned)DeleteStage(path);
        }
    }
    private static IEnumerable<string> DirectoryPaths(string file)
    {
        for(int slash=file.IndexOf('/');slash>=0;slash=file.IndexOf('/',slash+1))yield return file[..slash];
    }
    internal static void DeleteStage(string path)
    {
        try{File.Delete(path);}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
    }
}
