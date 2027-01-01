using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal static class SftpShareWire
{
    internal const int Maximum=262144,BlockSize=131072;
    internal sealed class Reader(byte[] data)
    {
        private int offset;
        private ReadOnlySpan<byte> Take(int count)
        {
            if(count<0||count>data.Length-offset)throw new FormatException(I18n.Diagnostic("Incomplete SFTP message.", "05c30da662b9"));
            var value=data.AsSpan(offset,count);offset+=count;return value;
        }
        internal byte Byte()=>Take(1)[0];
        internal uint U32()=>BinaryPrimitives.ReadUInt32BigEndian(Take(4));
        internal long Offset()
        {
            ulong value=BinaryPrimitives.ReadUInt64BigEndian(Take(8));
            if(value>long.MaxValue)throw new FormatException(I18n.Diagnostic("Invalid SFTP file area.", "add452045dc4"));
            return (long)value;
        }
        internal byte[] Data(int maximum=Maximum)
        {
            uint count=U32();if(count>maximum)throw new FormatException(I18n.Diagnostic("SFTP field is too large.", "5c3c74e92367"));
            return Take((int)count).ToArray();
        }
        internal string Text(int maximum=4096)=>new UTF8Encoding(false,true).GetString(Data(maximum));
        internal void End(){if(offset!=data.Length)throw new FormatException(I18n.Diagnostic("Unexpected SFTP payload data.", "b358561395c1"));}
    }
    internal sealed class Writer
    {
        private readonly MemoryStream output=new();
        internal Writer Byte(byte value){output.WriteByte(value);return this;}
        internal Writer U32(uint value){Span<byte> bytes=stackalloc byte[4];BinaryPrimitives.WriteUInt32BigEndian(bytes,value);output.Write(bytes);return this;}
        internal Writer U64(ulong value){Span<byte> bytes=stackalloc byte[8];BinaryPrimitives.WriteUInt64BigEndian(bytes,value);output.Write(bytes);return this;}
        internal Writer Data(ReadOnlySpan<byte> value){U32((uint)value.Length);output.Write(value);return this;}
        internal Writer Text(string value)=>Data(Encoding.UTF8.GetBytes(value));
        internal byte[] Bytes()=>output.ToArray();
    }
    internal static async Task<byte[]?> Read(Stream stream,CancellationToken token)
    {
        byte[] size=new byte[4];int first=await stream.ReadAsync(size.AsMemory(0,1),token).ConfigureAwait(false);
        if(first==0)return null;
        await stream.ReadExactlyAsync(size.AsMemory(1,3),token).ConfigureAwait(false);
        uint count=BinaryPrimitives.ReadUInt32BigEndian(size);
        if(count is <1 or >Maximum)throw new FormatException(I18n.Diagnostic("Invalid SFTP packet length.", "17b902071bd9"));
        byte[] packet=new byte[(int)count];await stream.ReadExactlyAsync(packet,token).ConfigureAwait(false);return packet;
    }
    internal static async Task Write(Stream stream,Writer writer,CancellationToken token)
    {
        byte[] payload=writer.Bytes();
        if(payload.Length>Maximum)throw new IOException(I18n.Diagnostic("SFTP response is too big.", "718b10b66502"));
        byte[] packet=new byte[payload.Length+4];BinaryPrimitives.WriteUInt32BigEndian(packet,(uint)payload.Length);payload.CopyTo(packet,4);
        await stream.WriteAsync(packet,token).ConfigureAwait(false);
    }
    internal static string PathName(string input)
    {
        if(input.Length>4096||input.Contains('\\')||input.Any(char.IsControl))throw new FormatException("Invalid SFTP path.");
        var parts=new List<string>();
        foreach(string part in input.Split('/',StringSplitOptions.RemoveEmptyEntries))
        {
            if(part==".")continue;
            if(part==".."){if(parts.Count>0)parts.RemoveAt(parts.Count-1);continue;}
            parts.Add(LocalSendProtocol.FileName(part));
            if(parts.Count>16)throw new FormatException(I18n.Diagnostic("SFTP path is too deeply nested.", "6607c6bf7bfd"));
        }
        return parts.Count==0?"":LocalSendProtocol.RelativeName(string.Join('/',parts));
    }
}

internal sealed class SftpShareProtocol
{
    private const byte Status=101,Handle=102,Data=103,Name=104,Attrs=105;
    private sealed record FileAttributes(long? Length=null,DateTimeOffset? Modified=null,uint? Permissions=null);
    private sealed class OpenFile:IDisposable
    {
        internal WebDavLocalEntry? Entry;
        internal PrivateShareStore.Upload? Upload;
        internal FileStream? Input;
        internal Queue<WebDavLocalEntry>? Children;
        internal bool CanRead,CanWrite,Append;
        internal long Sent;
        internal DateTimeOffset Started=DateTimeOffset.UtcNow;
        public void Dispose()=>Input?.Dispose();
    }
    private readonly PrivateShareStore files;
    private readonly SemaphoreSlim operations;
    private readonly ConcurrentDictionary<string,byte> openUploads;
    private readonly bool manual;
    private readonly Action<long> sent;
    private readonly Dictionary<string,OpenFile> handles=new(StringComparer.Ordinal);
    internal SftpShareProtocol(PrivateShareStore files,SemaphoreSlim operations,ConcurrentDictionary<string,byte> openUploads,
        bool manual,Action<long> sent)
    {this.files=files;this.operations=operations;this.openUploads=openUploads;this.manual=manual;this.sent=sent;}
    private static SftpShareWire.Writer Reply(byte type,uint id)=>new SftpShareWire.Writer().Byte(type).U32(id);
    private static SftpShareWire.Writer Result(uint id,uint code,string? message=null)=>Reply(Status,id).U32(code).Text(message??(code==0?"OK":"SFTP operation failed")).Text("");
    private WebDavLocalEntry? Entry(string path)=>files.Entry(path)??files.FindUpload(path)?.Entry;
    private WebDavLocalEntry Required(string path)=>Entry(path)??throw new FileNotFoundException(I18n.Diagnostic("SFTP resource is not available.", "50e828836197"));
    private static FileAttributes ReadAttrs(SftpShareWire.Reader input)
    {
        uint flags=input.U32();
        if((flags&~0x8000000fU)!=0)throw new FormatException(I18n.Diagnostic("Unsupported SFTP file attributes.", "639f51f874c2"));
        long? size=(flags&1)!=0?input.Offset():null;
        if((flags&2)!=0){_=input.U32();_=input.U32();}
        uint? mode=(flags&4)!=0?input.U32():null;DateTimeOffset? modified=null;
        if((flags&8)!=0){_=input.U32();modified=DateTimeOffset.FromUnixTimeSeconds(input.U32());}
        if((flags&0x80000000U)!=0)
        {
            uint count=input.U32();if(count>32)throw new FormatException(I18n.Diagnostic("Too many SFTP attributes.", "73ba47ad279d"));
            for(int i=0;i<count;i++){_=input.Data(1024);_=input.Data(8192);}
        }
        return new(size,modified,mode);
    }
    private static void WriteAttrs(SftpShareWire.Writer output,WebDavLocalEntry entry,bool writable=false)
    {
        uint mode=entry.Directory?0x4000U|493U:0x8000U|(writable?420U:292U);
        uint flags=4|8|(entry.Directory?0U:1U);output.U32(flags);
        if(!entry.Directory)output.U64((ulong)entry.Bytes);
        output.U32(mode);
        long seconds=entry.Modified<=0?0:new DateTimeOffset(entry.Modified,TimeSpan.Zero).ToUnixTimeSeconds();
        uint time=(uint)Math.Clamp(seconds,0,uint.MaxValue);output.U32(time).U32(time);
    }
    private static string Last(string path)=>path.Length==0?"/":path.Split('/')[^1];
    private static void WriteName(SftpShareWire.Writer output,WebDavLocalEntry entry,string name)
    {
        string mode=entry.Directory?"dr-xr-xr-x":"-r--r--r--";
        string time=entry.Modified<=0?"Jan 01 00:00":new DateTime(entry.Modified,DateTimeKind.Utc).ToString("MMM dd HH:mm",CultureInfo.InvariantCulture);
        output.Text(name).Text(mode+" 1 mtdl mtdl "+entry.Bytes.ToString(CultureInfo.InvariantCulture)+" "+time+" "+name);
        WriteAttrs(output,entry);
    }
    private OpenFile Get(SftpShareWire.Reader input)
    {
        string id=input.Text(64);return handles.TryGetValue(id,out var handle)?handle:throw new IOException(I18n.Diagnostic("Unknown SFTP file handle.", "a5b97f5b1973"));
    }
    private SftpShareWire.Writer AddHandle(uint id,OpenFile handle)
    {
        if(handles.Count>=64){handle.Dispose();throw new IOException(I18n.Diagnostic("Too many open SFTP files.", "8443a939e78a"));}
        string key=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));handles.Add(key,handle);return Reply(Handle,id).Text(key);
    }
    private void Acquire(PrivateShareStore.Upload upload)
    {if(!openUploads.TryAdd(upload.Id,0))throw new IOException(I18n.Diagnostic("The SFTP file is already open.", "9f36de2ef685"));}
    private void Release(PrivateShareStore.Upload upload)=>openUploads.TryRemove(upload.Id,out _);
    private void Change(PrivateShareStore.Upload upload,FileAttributes attributes)
    {
        if(attributes.Permissions is uint mode&&(mode&0xf000) is not (0 or 0x8000))
            throw new FormatException(I18n.Diagnostic("SFTP file type is not supported.", "edf14b290ec4"));
        if(attributes.Length.HasValue)upload.SetLength(attributes.Length.Value);
        if(attributes.Modified.HasValue)upload.Modified=attributes.Modified;
        // File mode in the virtual catalog never changes Windows ACLs.
    }
    private SftpShareWire.Writer Open(uint id,SftpShareWire.Reader input)
    {
        string name=SftpShareWire.PathName(input.Text());uint flags=input.U32();var attributes=ReadAttrs(input);input.End();
        bool reading=(flags&1)!=0,writing=(flags&2)!=0,append=(flags&4)!=0,create=(flags&8)!=0,truncate=(flags&16)!=0,exclusive=(flags&32)!=0;
        if((flags&~63U)!=0||!reading&&!writing||!writing&&(append||create||truncate||exclusive)||handles.Count>=64)
            return Result(id,8,"Unsupported open flags");
        var current=files.Entry(name);var staged=files.FindUpload(name);
        if(writing)
        {
            if(!files.Writable||current!=null)return Result(id,3,"Read-only resource");
            if(staged!=null&&exclusive&&create)return Result(id,4,"File exists");
            bool created=staged==null;
            if(created&&!create)return Result(id,2,"No such file");
            staged??=files.Create(name);
            try{Acquire(staged);}
            catch{if(created)staged.Dispose();throw;}
            try
            {
                if(truncate)staged.SetLength(0);
                if(created||truncate)Change(staged,attributes);
                return AddHandle(id,new(){Upload=staged,CanRead=reading,CanWrite=true,Append=append});
            }
            catch{Release(staged);if(created)staged.Dispose();throw;}
        }
        if(staged!=null)
        {
            Acquire(staged);
            try{return AddHandle(id,new(){Upload=staged,CanRead=true});}
            catch{Release(staged);throw;}
        }
        if(current==null)return Result(id,2,"No such file");
        if(current.Directory)return Result(id,4,"Resource is a directory");
        return AddHandle(id,new(){Entry=current,Input=files.Read(current),CanRead=true});
    }
    private async Task<SftpShareWire.Writer> Close(uint id,SftpShareWire.Reader input,CancellationToken token)
    {
        string key=input.Text(64);input.End();if(!handles.Remove(key,out var handle))return Result(id,4,"Invalid handle");
        using(handle)
        {
            if(handle.Entry!=null)files.Sent(handle.Entry,handle.Sent,handle.Started);
            if(handle.Upload is {} upload)
            {
                Release(upload);
                if(handle.CanWrite&&(!manual||files.PackageUploads&&StagedFolderPublisher.PackageRoot(upload.Name)!=null)&&!PrivateShareStore.Temporary(upload.Name))
                {
                    try{await files.Complete(upload,upload.Name,token).ConfigureAwait(false);}
                    finally{if(upload.Closed||upload.Published)upload.Dispose();}
                }
                else if(handle.CanWrite)await upload.Flush(token).ConfigureAwait(false);
            }
        }
        return Result(id,0);
    }
    private async Task<SftpShareWire.Writer> Read(uint id,SftpShareWire.Reader input,CancellationToken token)
    {
        var file=Get(input);long offset=input.Offset();uint requested=input.U32();input.End();
        if(!file.CanRead||requested>SftpShareWire.BlockSize)return Result(id,4,"Invalid read");
        if(requested==0)return Reply(Data,id).Data([]);
        byte[] bytes;
        if(file.Upload!=null)bytes=await file.Upload.Read(offset,(int)requested,token).ConfigureAwait(false);
        else
        {
            var source=file.Input??throw new IOException(I18n.Diagnostic("SFTP file handle is not readable.", "1e7f75c37809"));
            if(offset>=source.Length)return Result(id,1,"EOF");
            source.Position=offset;bytes=new byte[(int)Math.Min(requested,source.Length-offset)];
            await source.ReadExactlyAsync(bytes,token).ConfigureAwait(false);
        }
        if(bytes.Length==0)return Result(id,1,"EOF");
        file.Sent+=bytes.Length;sent(bytes.Length);return Reply(Data,id).Data(bytes);
    }
    private async Task<SftpShareWire.Writer> Write(uint id,SftpShareWire.Reader input,CancellationToken token)
    {
        var file=Get(input);long offset=input.Offset();byte[] bytes=input.Data(SftpShareWire.BlockSize);input.End();
        if(!file.CanWrite||file.Upload==null)return Result(id,3,"Read-only handle");
        await file.Upload.Write(file.Append?file.Upload.Length:offset,bytes,token).ConfigureAwait(false);return Result(id,0);
    }
    private SftpShareWire.Writer OpenDirectory(uint id,SftpShareWire.Reader input)
    {
        string name=SftpShareWire.PathName(input.Text());input.End();
        var directory=Required(name);
        if(!directory.Directory)return Result(id,4,"Not a directory");
        var children=files.Children(name).Concat(files.Outstanding().Where(value=>WebDavProtocol.Parent(value.Name).Equals(name,StringComparison.OrdinalIgnoreCase)).Select(value=>value.Entry));
        return AddHandle(id,new(){Entry=directory,Children=new(children.OrderBy(item=>item.Name,StringComparer.OrdinalIgnoreCase))});
    }
    private SftpShareWire.Writer ReadDirectory(uint id,SftpShareWire.Reader input)
    {
        var handle=Get(input);input.End();var children=handle.Children??throw new IOException(I18n.Diagnostic("SFTP directory handle is missing.", "13886b993841"));
        if(children.Count==0)return Result(id,1,"EOF");
        int count=Math.Min(48,children.Count);var reply=Reply(Name,id).U32((uint)count);
        for(int i=0;i<count;i++){var entry=children.Dequeue();WriteName(reply,entry,Last(entry.Name));}
        return reply;
    }
    private async Task<SftpShareWire.Writer> Command(byte type,uint id,SftpShareWire.Reader input,CancellationToken token)
    {
        switch(type)
        {
            case 3:return Open(id,input);
            case 4:return await Close(id,input,token).ConfigureAwait(false);
            case 5:return await Read(id,input,token).ConfigureAwait(false);
            case 6:return await Write(id,input,token).ConfigureAwait(false);
            case 7:case 17:
            {
                string path=SftpShareWire.PathName(input.Text());input.End();
                var reply=Reply(Attrs,id);WriteAttrs(reply,Required(path),files.FindUpload(path)!=null);return reply;
            }
            case 8:
            {
                var file=Get(input);input.End();
                var reply=Reply(Attrs,id);WriteAttrs(reply,file.Upload?.Entry??file.Entry??throw new IOException(I18n.Diagnostic("SFTP file handle is missing.", "50ebd8f78f01")),file.CanWrite);return reply;
            }
            case 9:
            {
                string path=SftpShareWire.PathName(input.Text());var attributes=ReadAttrs(input);input.End();
                var upload=files.FindUpload(path);
                if(upload==null||openUploads.ContainsKey(upload.Id))return Result(id,3,"Read-only resource");
                Change(upload,attributes);return Result(id,0);
            }
            case 10:
            {
                var file=Get(input);var attributes=ReadAttrs(input);input.End();
                if(file.Upload==null||!file.CanWrite)return Result(id,3,"Read-only handle");
                Change(file.Upload,attributes);return Result(id,0);
            }
            case 11:return OpenDirectory(id,input);
            case 12:return ReadDirectory(id,input);
            case 13:
            {
                string path=SftpShareWire.PathName(input.Text());input.End();var upload=files.FindUpload(path);
                if(files.PackageFileExists(path))
                {files.RemovePackageFile(path);return Result(id,0);}
                if(upload==null||openUploads.ContainsKey(upload.Id))return Result(id,3,"Only closed staged files are removable");
                upload.Dispose();return Result(id,0);
            }
            case 14:
            {
                string path=SftpShareWire.PathName(input.Text());_=ReadAttrs(input);input.End();files.CreateFolder(path);return Result(id,0);
            }
            case 15:
            {
                string path=SftpShareWire.PathName(input.Text());input.End();files.RemoveFolder(path);return Result(id,0);
            }
            case 16:
            {
                string path=SftpShareWire.PathName(input.Text());input.End();var entry=Entry(path);
                var reply=Reply(Name,id).U32(1).Text("/"+path).Text("/"+path);
                if(entry==null)reply.U32(0);else WriteAttrs(reply,entry);return reply;
            }
            case 18:
            {
                string source=SftpShareWire.PathName(input.Text()),target=SftpShareWire.PathName(input.Text());input.End();
                if(source.Equals(target,StringComparison.OrdinalIgnoreCase))return Result(id,0);
                if(files.PackageDirectory(source))
                {
                    if(Entry(target)!=null||handles.Values.Any(handle=>handle.Entry!=null&&WebDavLocks.AtOrBelow(source,handle.Entry.Name)))
                        return Result(id,4,"Folder is in use or destination exists");
                    var publication=await files.PublishPackage(source,target,token).ConfigureAwait(false);
                    return publication.Result.State is "received" or "saved-unindexed"?Result(id,0):Result(id,4,"Folder publication was not confirmed");
                }
                var upload=files.FindUpload(source);
                if(upload==null||openUploads.ContainsKey(upload.Id))return Result(id,3,"Only closed staged files are movable");
                if(PrivateShareStore.Temporary(target)||manual&&!(files.PackageUploads&&StagedFolderPublisher.PackageRoot(target)!=null))
                    files.RenameUpload(upload,target);
                else
                {
                    try{await files.Complete(upload,target,token).ConfigureAwait(false);}
                    finally{if(upload.Closed||upload.Published)upload.Dispose();}
                }
                return Result(id,0);
            }
            case 200:
            {
                string extension=input.Text(128);
                if(extension!="fsync@openssh.com")return Result(id,8,"Unsupported extension");
                var handle=Get(input);input.End();
                if(handle.Upload!=null)await handle.Upload.Flush(token).ConfigureAwait(false);
                return Result(id,0);
            }
            default:return Result(id,8,"Unsupported operation");
        }
    }
    internal async Task Run(Stream stream,CancellationToken token)
    {
        try
        {
            byte[] first=await SftpShareWire.Read(stream,token).ConfigureAwait(false)??throw new EndOfStreamException();
            var hello=new SftpShareWire.Reader(first);
            if(hello.Byte()!=1||hello.U32()<3)throw new FormatException(I18n.Diagnostic("SFTP version 3 is required.", "ba7cf670e8bb"));
            await SftpShareWire.Write(stream,new SftpShareWire.Writer().Byte(2).U32(3).Text("fsync@openssh.com").Text("1"),token).ConfigureAwait(false);
            while(!token.IsCancellationRequested)
            {
                var bytes=await SftpShareWire.Read(stream,token).ConfigureAwait(false);if(bytes==null)return;
                var input=new SftpShareWire.Reader(bytes);byte type=input.Byte();uint id=input.U32();
                SftpShareWire.Writer reply;
                await operations.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    files.Require();
                    try{reply=await Command(type,id,input,token).ConfigureAwait(false);}
                    catch(FileNotFoundException){reply=Result(id,2,"No such file");}
                    catch(UnauthorizedAccessException){reply=Result(id,3,"Permission denied");}
                    catch(Exception error)when(error is FormatException or DecoderFallbackException){reply=Result(id,5,"Bad message");}
                    catch(IOException){reply=Result(id,4,"File operation failed");}
                }
                finally{operations.Release();}
                await SftpShareWire.Write(stream,reply,token).ConfigureAwait(false);
            }
        }
        finally
        {
            foreach(var handle in handles.Values)
            {
                if(handle.Upload!=null)Release(handle.Upload);
                if(handle.Entry!=null)files.Sent(handle.Entry,handle.Sent,handle.Started);
                handle.Dispose();
            }
            handles.Clear();
        }
    }
}
