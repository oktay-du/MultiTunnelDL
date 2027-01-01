using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace MultiTunnelDL.Core;

// The legacy SCP protocol is carried over an authenticated SSH exec channel.
// Only its file-transfer grammar is interpreted. No shell is launched.
internal sealed class ScpShareProtocol
{
    private sealed record Command(bool Receive,bool Recursive,bool Preserve,bool Directory,string Path);
    private readonly PrivateShareStore files;
    private readonly SemaphoreSlim operations;
    private readonly ConcurrentDictionary<string,byte> openUploads;
    private readonly bool manual;
    private readonly Action<long> sent;
    private readonly Stream stream;
    internal ScpShareProtocol(PrivateShareStore files,SemaphoreSlim operations,ConcurrentDictionary<string,byte> openUploads,
        bool manual,Action<long> sent,Stream stream)
    {this.files=files;this.operations=operations;this.openUploads=openUploads;this.manual=manual;this.sent=sent;this.stream=stream;}
    private static string[] Arguments(string command)
    {
        var values=new List<string>();var current=new StringBuilder();char quote='\0';bool started=false;
        for(int i=0;i<command.Length;i++)
        {
            char c=command[i];
            if(char.IsControl(c))throw new FormatException(I18n.Diagnostic("Invalid SCP call.", "79e72c1d0148"));
            if(c=='\\'&&quote!='\'')
            {
                if(++i>=command.Length)throw new FormatException(I18n.Diagnostic("Incomplete SCP call.", "9d7b57f1f593"));
                current.Append(command[i]);started=true;continue;
            }
            if(quote!='\0')
            {
                if(c==quote)quote='\0';else current.Append(c);
                started=true;continue;
            }
            if(c is '\'' or '"'){quote=c;started=true;continue;}
            if(char.IsWhiteSpace(c))
            {
                if(started){values.Add(current.ToString());current.Clear();started=false;}
                continue;
            }
            if(c is ';' or '|' or '&' or '<' or '>' or '`' or '$' or '*' or '?')throw new FormatException(I18n.Diagnostic("Unsupported character in the SCP call.", "146b38b098d5"));
            current.Append(c);started=true;
        }
        if(quote!='\0')throw new FormatException(I18n.Diagnostic("Incomplete SCP quotation mark.", "1b88574340d1"));
        if(started)values.Add(current.ToString());
        return values.ToArray();
    }
    private static Command Parse(string raw)
    {
        string[] args=Arguments(raw);if(args.Length<3||args[0]!="scp")throw new FormatException(I18n.Diagnostic("SCP file operation is expected.", "4ff50156e6d7"));
        bool receive=false,send=false,recursive=false,preserve=false,directory=false,end=false;string? path=null;
        foreach(string argument in args.Skip(1))
        {
            if(!end&&argument=="--"){end=true;continue;}
            if(!end&&argument.StartsWith('-')&&argument.Length>1)
            {
                foreach(char option in argument[1..])switch(option)
                {
                    case 't':receive=true;break;
                    case 'f':send=true;break;
                    case 'r':recursive=true;break;
                    case 'p':preserve=true;break;
                    case 'd':directory=true;break;
                    case 'v':break;
                    default:throw new FormatException(I18n.Diagnostic("Unsupported SCP option.", "f264d34f8e3f"));
                }
                continue;
            }
            if(path!=null)throw new FormatException(I18n.Diagnostic("SCP supports a selected source or target.", "0bd6b090e0ea"));
            path=SftpShareWire.PathName(argument);end=true;
        }
        if(receive==send||path==null)throw new FormatException(I18n.Diagnostic("Invalid SCP file operation.", "32c5728d7c3b"));
        return new(receive,recursive,preserve,directory,path);
    }
    private readonly byte[] one=new byte[1];
    private async Task<int> Byte(CancellationToken token)
    {return await stream.ReadAsync(one.AsMemory(),token).ConfigureAwait(false)==0?-1:one[0];}
    private async Task<string> Line(CancellationToken token)
    {
        var bytes=new List<byte>();
        while(bytes.Count<4096)
        {
            int value=await Byte(token).ConfigureAwait(false);
            if(value<0)throw new EndOfStreamException(I18n.Diagnostic("SCP control line is missing.", "e6ae6e95f509"));
            if(value==10)return new UTF8Encoding(false,true).GetString(bytes.ToArray());
            if(value<32||value==127)throw new FormatException(I18n.Diagnostic("Invalid SCP control line.", "3ec251b65ef8"));
            bytes.Add((byte)value);
        }
        throw new FormatException(I18n.Diagnostic("SCP control line is too large.", "79bf9ad91e44"));
    }
    private async Task Acknowledge(CancellationToken token)
    {
        int value=await Byte(token).ConfigureAwait(false);
        if(value==0)return;
        if(value is 1 or 2)_=await Line(token).ConfigureAwait(false);
        throw new IOException(I18n.Diagnostic("The SCP counterpart has ended the transfer.", "2e3fe157a198"));
    }
    private Task Ack(CancellationToken token)=>stream.WriteAsync(new byte[]{0},token).AsTask();
    private async Task Control(string value,CancellationToken token)
    {
        if(value.Contains('\n')||value.Contains('\r'))throw new FormatException("Invalid SCP filename.");
        await stream.WriteAsync(Encoding.UTF8.GetBytes(value+"\n"),token).ConfigureAwait(false);
        await Acknowledge(token).ConfigureAwait(false);
    }
    private static string Last(string path)=>path.Length==0?"":path.Split('/')[^1];
    private async Task SendEntry(WebDavLocalEntry entry,bool recursive,bool preserve,CancellationToken token)
    {
        files.Require();
        if(entry.Name.Length==0)
        {
            if(!recursive)throw new IOException(I18n.Diagnostic("SCP folder selection requires the recursive mode.", "d2691152032e"));
            foreach(var child in files.Children(""))await SendEntry(child,true,preserve,token).ConfigureAwait(false);
            return;
        }
        if(entry.Directory&&!recursive)throw new IOException(I18n.Diagnostic("SCP folder selection requires the recursive mode.", "d2691152032e"));
        string name=Last(entry.Name);
        if(preserve&&entry.Modified>0)
        {
            long time=new DateTimeOffset(entry.Modified,TimeSpan.Zero).ToUnixTimeSeconds();
            if(time>=0)await Control("T"+time.ToString(CultureInfo.InvariantCulture)+" 0 "+time.ToString(CultureInfo.InvariantCulture)+" 0",token).ConfigureAwait(false);
        }
        if(entry.Directory)
        {
            await Control("D0755 0 "+name,token).ConfigureAwait(false);
            foreach(var child in files.Children(entry.Name))await SendEntry(child,true,preserve,token).ConfigureAwait(false);
            await Control("E",token).ConfigureAwait(false);return;
        }
        using var input=files.Read(entry);
        await Control("C0644 "+entry.Bytes.ToString(CultureInfo.InvariantCulture)+" "+name,token).ConfigureAwait(false);
        long total=0;var started=DateTimeOffset.UtcNow;
        try
        {
            byte[] buffer=new byte[65536];
            while(total<entry.Bytes)
            {
                files.Require();
                int count=await input.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,entry.Bytes-total)),token).ConfigureAwait(false);
                if(count==0)throw new EndOfStreamException(I18n.Diagnostic("SCP source file has been changed.", "44bff5f2a601"));
                await stream.WriteAsync(buffer.AsMemory(0,count),token).ConfigureAwait(false);total+=count;sent(count);
            }
            await Ack(token).ConfigureAwait(false);await Acknowledge(token).ConfigureAwait(false);
        }
        finally{files.Sent(entry,total,started);}
    }
    private static (long Bytes,string Name) FileLine(string line)
    {
        var parts=line.Split(' ',3);
        if(parts.Length!=3||parts[0].Length!=4||!parts[0].All(c=>c is >= '0' and <= '7')||
            !long.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out long bytes)||bytes<0)
            throw new FormatException(I18n.Diagnostic("Invalid SCP file information.", "650d02231362"));
        return (bytes,LocalSendProtocol.FileName(parts[2]));
    }
    private static DateTimeOffset TimeLine(string line)
    {
        var parts=line.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(parts.Length!=4||!long.TryParse(parts[0],NumberStyles.None,CultureInfo.InvariantCulture,out long time)||
            !int.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out int micro)||micro is <0 or >999999||
            !long.TryParse(parts[2],NumberStyles.None,CultureInfo.InvariantCulture,out _)||
            !int.TryParse(parts[3],NumberStyles.None,CultureInfo.InvariantCulture,out int accessMicro)||accessMicro is <0 or >999999)
            throw new FormatException(I18n.Diagnostic("Invalid SCP file timestamp.", "0ac4ef4d4f25"));
        return DateTimeOffset.FromUnixTimeSeconds(time).AddTicks(micro*10L);
    }
    private async Task ReceiveEntry(string name,long length,DateTimeOffset? modified,CancellationToken token)
    {
        if(length>files.Maximum)throw new IOException(I18n.Diagnostic("SCP reception limit was exceeded.", "9eac19be5ea8"));
        PrivateShareStore.Upload upload;
        await operations.WaitAsync(token).ConfigureAwait(false);
        try
        {
            upload=files.Create(name);
            if(!openUploads.TryAdd(upload.Id,0)){upload.Dispose();throw new IOException(I18n.Diagnostic("SCP file is already open.", "dd494da45b41"));}
        }
        finally{operations.Release();}
        bool success=false;
        try
        {
            upload.Modified=modified;
            await Ack(token).ConfigureAwait(false);var buffer=new byte[65536];long offset=0;
            while(offset<length)
            {
                files.Require();int count=await stream.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,length-offset)),token).ConfigureAwait(false);
                if(count==0)throw new EndOfStreamException(I18n.Diagnostic("SCP reception is incomplete.", "612832f387a7"));
                await upload.Write(offset,buffer.AsMemory(0,count),token).ConfigureAwait(false);offset+=count;
            }
            await Acknowledge(token).ConfigureAwait(false);
            await operations.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if(PrivateShareStore.Temporary(name)||manual&&!(files.PackageUploads&&StagedFolderPublisher.PackageRoot(name)!=null))
                    await upload.Flush(token).ConfigureAwait(false);
                else await files.Complete(upload,name,token).ConfigureAwait(false);
                success=true;
            }
            finally{operations.Release();}
            await Ack(token).ConfigureAwait(false);
        }
        finally
        {
            // Keep interrupted staging isolated only while it can still be
            // resumed through the SFTP channel of this confirmed share.
            openUploads.TryRemove(upload.Id,out _);
            if(upload.Closed||upload.Published||!success&&(!manual||upload.Length==0))upload.Dispose();
        }
    }
    private async Task Receive(Command command,CancellationToken token)
    {
        if(!files.Writable||!(command.Path.Equals("incoming",StringComparison.OrdinalIgnoreCase)||command.Path.StartsWith("incoming/",StringComparison.OrdinalIgnoreCase)))
            throw new IOException(I18n.Diagnostic("SCP write access is limited to the receiving folder.", "8b2e11aaf76b"));
        bool targetDirectory=files.Entry(command.Path) is {Directory:true};
        if(command.Directory&&!targetDirectory)throw new IOException(I18n.Diagnostic("SCP target folder is missing.", "44dc5c200b81"));
        var directories=new Stack<string>();DateTimeOffset? modified=null;bool received=false;
        await Ack(token).ConfigureAwait(false);
        while(true)
        {
            files.Require();int code=await Byte(token).ConfigureAwait(false);
            if(code<0){if(directories.Count!=0)throw new EndOfStreamException(I18n.Diagnostic("SCP folder is incomplete.", "43b67aed9616"));return;}
            string payload=await Line(token).ConfigureAwait(false);
            if(code is 1 or 2)throw new IOException(I18n.Diagnostic("SCP counterpart reports an error.", "1a6f7aba1763"));
            if(code=='T'){modified=TimeLine(payload);await Ack(token).ConfigureAwait(false);continue;}
            if(code=='E')
            {
                if(payload.Length!=0||directories.Count==0)throw new FormatException(I18n.Diagnostic("Invalid SCP folder end.", "65795657475f"));
                directories.Pop();await Ack(token).ConfigureAwait(false);continue;
            }
            if(code is not ('C' or 'D'))throw new FormatException(I18n.Diagnostic("Unsupported SCP control message.", "a9c3e2cb38b7"));
            var item=FileLine(payload);
            string path=directories.Count>0?directories.Peek()+"/"+item.Name:
                targetDirectory?command.Path+"/"+item.Name:command.Path;
            if(directories.Count==0&&!targetDirectory&&received)throw new FormatException(I18n.Diagnostic("Multiple files for a single SCP target.", "b2c37abfe747"));
            if(code=='D')
            {
                if(!command.Recursive||item.Bytes!=0||directories.Count>=16)throw new FormatException(I18n.Diagnostic("Invalid SCP folder transmission.", "205d15323b23"));
                await operations.WaitAsync(token).ConfigureAwait(false);
                try{if(files.Entry(path)==null)files.CreateFolder(path);else if(files.Entry(path)?.Directory!=true)throw new IOException(I18n.Diagnostic("SCP target is not a collection.", "a6d2e67ba4a4"));}
                finally{operations.Release();}
                directories.Push(path);modified=null;received=true;await Ack(token).ConfigureAwait(false);
            }
            else
            {
                await ReceiveEntry(path,item.Bytes,modified,token).ConfigureAwait(false);
                modified=null;received=true;
            }
        }
    }
    internal async Task<bool> Run(string raw,CancellationToken token)
    {
        try
        {
            var command=Parse(raw);
            if(command.Receive)await Receive(command,token).ConfigureAwait(false);
            else
            {
                await Acknowledge(token).ConfigureAwait(false);
                var entry=files.Entry(command.Path)??throw new FileNotFoundException(I18n.Diagnostic("SCP source was not released.", "340755f7f54b"));
                await SendEntry(entry,command.Recursive,command.Preserve,token).ConfigureAwait(false);
            }
            return true;
        }
        catch(OperationCanceledException){throw;}
        catch(Exception error)when(error is IOException or FormatException or ArgumentException or UnauthorizedAccessException)
        {
            byte[] response=[1,..Encoding.ASCII.GetBytes("MultiTunnelDL: file operation rejected\n")];
            try{await stream.WriteAsync(response,token).ConfigureAwait(false);}catch(IOException){}
            return false;
        }
    }
}
