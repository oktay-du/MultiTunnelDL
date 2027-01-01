using System.Globalization;
using System.Text;

namespace MultiTunnelDL.Core;

// AirDrop uses HTTP/1.1 inside its scoped TLS session. Ask and Upload
// deliberately share one connection, including buffered bytes between requests.
internal sealed class AirDropHttp(Stream stream,Func<bool> allowed)
{
    internal sealed record Head(string Start,Dictionary<string,string> Fields,long? Length,bool Chunked)
    {
        internal string? Header(string name)=>Fields.GetValueOrDefault(name);
        internal int Code
        {
            get
            {
                string[] words=Start.Split(' ',3);
                if(words.Length<2 || words[0]!="HTTP/1.1" || words[1].Length!=3 ||
                    !int.TryParse(words[1],NumberStyles.None,CultureInfo.InvariantCulture,out int code) || code is <100 or >599)
                    throw new IOException(I18n.Diagnostic("Invalid AirDrop HTTP response.", "b71a578366e1"));
                return code;
            }
        }
        internal string Route
        {
            get
            {
                string[] words=Start.Split(' ');
                if(words.Length!=3 || words[0]!="POST" || words[2]!="HTTP/1.1" ||
                    words[1] is not ("/Discover" or "/Ask" or "/Upload"))
                    throw new FormatException(I18n.Diagnostic("Unknown AirDrop request.", "f1a0ab9ea4ea"));
                return words[1];
            }
        }
    }
    private readonly byte[] readBuffer=new byte[16384];
    private int cursor,filled;
    internal void Check()
    {
        if(!allowed())throw new OperationCanceledException(I18n.Diagnostic("The AirDrop release has been terminated.", "6f8042cfe580"));
    }
    private async ValueTask<int> Fill(CancellationToken token)
    {
        Check();
        if(cursor<filled)return filled-cursor;
        cursor=0;
        filled=await stream.ReadAsync(readBuffer,token).ConfigureAwait(false);
        return filled;
    }
    private async ValueTask<string> Line(int limit,CancellationToken token)
    {
        using var bytes=new MemoryStream();
        while(await Fill(token).ConfigureAwait(false)>0)
        {
            int newline=Array.IndexOf(readBuffer,(byte)'\n',cursor,filled-cursor);
            int count=(newline<0?filled:newline+1)-cursor;
            if(bytes.Length+count>limit)throw new IOException(I18n.Diagnostic("AirDrop HTTP line too long.", "a83ab6d5254d"));
            bytes.Write(readBuffer,cursor,count);cursor+=count;
            if(newline<0)continue;
            var line=bytes.ToArray();
            if(line.Length<2 || line[^2]!='\r')throw new IOException(I18n.Diagnostic("Invalid AirDrop HTTP line end.", "a6c911931ae0"));
            return Encoding.Latin1.GetString(line,0,line.Length-2);
        }
        throw new EndOfStreamException(I18n.Diagnostic("AirDrop HTTP connection closed.", "4e148fe74439"));
    }
    internal async Task<Head> ReadHead(CancellationToken token)
    {
        string start=await Line(2048,token).ConfigureAwait(false);
        if(start.Length==0 || start.Any(char.IsControl))throw new IOException(I18n.Diagnostic("Invalid AirDrop HTTP head.", "6a3e1e43d10e"));
        int total=start.Length+2;
        var headers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        while(true)
        {
            string line=await Line(4096,token).ConfigureAwait(false);
            total+=line.Length+2;
            if(total>16384)throw new IOException(I18n.Diagnostic("AirDrop HTTP head too big.", "da469247ed78"));
            if(line.Length==0)break;
            int separator=line.IndexOf(':');
            if(separator<=0 || headers.Count>=64)throw new IOException(I18n.Diagnostic("Invalid AirDrop HTTP header.", "5bf92de44f4e"));
            string name=line[..separator],value=line[(separator+1)..].Trim(' ','\t');
            if(!name.All(c=>char.IsAsciiLetterOrDigit(c) || c=='-') ||
                value.Any(c=>char.IsControl(c) && c!='\t') || !headers.TryAdd(name,value))
                throw new IOException(I18n.Diagnostic("Invalid or duplicate AirDrop HTTP header.", "befd70ca6b52"));
        }
        long? length=null;
        if(headers.TryGetValue("Content-Length",out var raw))
        {
            if(!long.TryParse(raw,NumberStyles.None,CultureInfo.InvariantCulture,out long parsed) || parsed<0)
                throw new IOException(I18n.Diagnostic("Invalid AirDrop content length.", "d7f9a6494ae7"));
            length=parsed;
        }
        bool chunked=headers.TryGetValue("Transfer-Encoding",out var encoding);
        if(chunked && (length!=null || !encoding!.Equals("chunked",StringComparison.OrdinalIgnoreCase)) ||
            headers.ContainsKey("Content-Encoding") && !headers["Content-Encoding"].Equals("identity",StringComparison.OrdinalIgnoreCase))
            throw new IOException(I18n.Diagnostic("Unsupported AirDrop HTTP data frame.", "ca9640fc2b70"));
        return new(start,headers,length,chunked);
    }
    internal async Task<Head> ReadResponse(CancellationToken token)
    {
        for(int count=0;count<4;count++)
        {
            var head=await ReadHead(token).ConfigureAwait(false);
            if(head.Code>=200)return head;
            if(head.Code!=100 || head.Chunked || head.Length>0)throw new IOException(I18n.Diagnostic("Unexpected AirDrop interim response.", "1f93d68476db"));
        }
        throw new IOException(I18n.Diagnostic("Too many AirDrop intermediate responses.", "523aa5119b24"));
    }
    private async ValueTask<int> Raw(Memory<byte> destination,CancellationToken token)
    {
        if(destination.Length==0)return 0;
        int available=await Fill(token).ConfigureAwait(false);
        int count=Math.Min(available,destination.Length);
        if(count==0)return 0;
        readBuffer.AsMemory(cursor,count).CopyTo(destination);cursor+=count;
        return count;
    }
    internal Body ReadBody(Head head,long maximum)
    {
        if(maximum<0 || head.Length>maximum)throw new IOException(I18n.Diagnostic("AirDrop content exceeds the reception limit.", "f909ff56b5a9"));
        return new(this,head.Length??0,head.Chunked,maximum);
    }
    internal async Task<byte[]> ReadSmall(Head head,int maximum,CancellationToken token)
    {
        using var source=ReadBody(head,maximum);
        using var result=new MemoryStream();
        await source.CopyToAsync(result,16384,token).ConfigureAwait(false);
        return result.ToArray();
    }
    internal async Task WriteHead(string start,IEnumerable<KeyValuePair<string,string>> headers,CancellationToken token)
    {
        Check();
        if(start.Any(char.IsControl))throw new FormatException(I18n.Diagnostic("Invalid AirDrop HTTP line.", "641373fc8353"));
        var value=new StringBuilder(start).Append("\r\n");
        foreach(var header in headers)
        {
            if(header.Key.Length==0 || !header.Key.All(c=>char.IsAsciiLetterOrDigit(c) || c=='-') ||
                header.Value.Any(c=>c>127 || char.IsControl(c)))throw new FormatException(I18n.Diagnostic("Invalid AirDrop HTTP header.", "5bf92de44f4e"));
            value.Append(header.Key).Append(": ").Append(header.Value).Append("\r\n");
        }
        value.Append("\r\n");
        if(value.Length>16384)throw new FormatException(I18n.Diagnostic("AirDrop HTTP head too big.", "da469247ed78"));
        await stream.WriteAsync(Encoding.ASCII.GetBytes(value.ToString()),token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }
    internal Task Request(string route,string contentType,long? length,string? transfer,long? bytes,CancellationToken token)
    {
        var headers=new Dictionary<string,string>
        {
            ["User-Agent"]="AirDrop/1.0",
            ["Connection"]="keep-alive",
            ["Content-Type"]=contentType
        };
        if(length!=null)headers["Content-Length"]=length.Value.ToString(CultureInfo.InvariantCulture);
        else headers["Transfer-Encoding"]="chunked";
        if(transfer!=null)headers["TransferID"]=transfer;
        if(bytes!=null)headers["TotalBytes"]=bytes.Value.ToString(CultureInfo.InvariantCulture);
        return WriteHead("POST "+route+" HTTP/1.1",headers,token);
    }
    internal async Task Post(string route,byte[] data,CancellationToken token,bool chunked=false)
    {
        await Request(route,"application/octet-stream",chunked?null:data.Length,null,null,token).ConfigureAwait(false);
        using var output=new Outgoing(this,chunked,chunked?null:data.Length);
        await output.WriteAsync(data,token).ConfigureAwait(false);
        await output.Finish(token).ConfigureAwait(false);
    }
    internal async Task Reply(int code,byte[]? data,CancellationToken token,bool keep=false)
    {
        data??=[];
        string reason=code switch{100=>"Continue",200=>"OK",400=>"Bad Request",401=>"Unauthorized",403=>"Forbidden",
            404=>"Not Found",409=>"Conflict",413=>"Payload Too Large",415=>"Unsupported Media Type",_=>"Internal Server Error"};
        var headers=new Dictionary<string,string>();
        if(code!=100)
        {
            headers["Content-Type"]="application/octet-stream";
            headers["Content-Length"]=data.Length.ToString(CultureInfo.InvariantCulture);
            headers["Connection"]=keep?"keep-alive":"close";
        }
        await WriteHead("HTTP/1.1 "+code.ToString(CultureInfo.InvariantCulture)+" "+reason,headers,token).ConfigureAwait(false);
        if(data.Length>0)await Write(data,token).ConfigureAwait(false);
    }
    private async Task Write(ReadOnlyMemory<byte> data,CancellationToken token)
    {
        Check();
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await stream.WriteAsync(data,timeout.Token).ConfigureAwait(false);
        await stream.FlushAsync(timeout.Token).ConfigureAwait(false);
    }
    internal sealed class Body(AirDropHttp owner,long remaining,bool chunked,long maximum):Stream
    {
        private long consumed;
        private bool done,needsEnding;
        public override bool CanRead=>true;
        public override bool CanWrite=>false;
        public override bool CanSeek=>false;
        public override long Length=>throw new NotSupportedException();
        public override long Position{get=>consumed;set=>throw new NotSupportedException();}
        public override int Read(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        public override Task<int> ReadAsync(byte[] buffer,int offset,int count,CancellationToken token)=>
            ReadAsync(buffer.AsMemory(offset,count),token).AsTask();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken token=default)
        {
            if(done || buffer.Length==0)return 0;
            using var idle=CancellationTokenSource.CreateLinkedTokenSource(token);
            idle.CancelAfter(TimeSpan.FromSeconds(25));var ct=idle.Token;
            if(chunked && remaining==0)
            {
                if(needsEnding)
                {
                    if(await owner.Line(2,ct).ConfigureAwait(false)!="")throw new IOException(I18n.Diagnostic("Invalid AirDrop-Chunk ending.", "3f03507e1088"));
                    needsEnding=false;
                }
                string line=await owner.Line(256,ct).ConfigureAwait(false);
                string size=line.Split(';',2)[0];
                if(size.Length is <1 or >16 || !long.TryParse(size,NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out remaining) ||
                    remaining<0 || remaining>maximum-consumed)throw new IOException(I18n.Diagnostic("Invalid AirDrop-Chunk size.", "cc9bfaf6c633"));
                if(remaining==0)
                {
                    int total=0;
                    while(true)
                    {
                        string trailer=await owner.Line(1024,ct).ConfigureAwait(false);
                        total+=trailer.Length+2;
                        if(total>4096 || trailer.Any(c=>char.IsControl(c) && c!='\t'))throw new IOException(I18n.Diagnostic("Invalid AirDrop Trailer.", "02b75e2ba488"));
                        if(trailer.Length==0)break;
                    }
                    done=true;return 0;
                }
                needsEnding=true;
            }
            if(remaining==0){done=true;return 0;}
            int count=await owner.Raw(buffer[..(int)Math.Min(buffer.Length,remaining)],ct).ConfigureAwait(false);
            if(count<=0)throw new EndOfStreamException(I18n.Diagnostic("AirDrop content terminated prematurely.", "ea9eaee5bf27"));
            consumed+=count;remaining-=count;
            return count;
        }
        public override void Flush(){}
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
    }
    internal sealed class Outgoing(AirDropHttp owner,bool chunked,long? length=null):Stream
    {
        private long count;
        private bool complete;
        public override bool CanRead=>false;
        public override bool CanWrite=>!complete;
        public override bool CanSeek=>false;
        public override long Length=>throw new NotSupportedException();
        public override long Position{get=>count;set=>throw new NotSupportedException();}
        public override void Write(byte[] buffer,int offset,int length)=>throw new NotSupportedException();
        public override Task WriteAsync(byte[] buffer,int offset,int length,CancellationToken token)=>
            WriteAsync(buffer.AsMemory(offset,length),token).AsTask();
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,CancellationToken token=default)
        {
            if(complete)throw new InvalidOperationException(I18n.Diagnostic("AirDrop content is complete.", "d6f4fc306048"));
            if(buffer.Length==0)return;
            if(length!=null && buffer.Length>length.Value-count)throw new IOException(I18n.Diagnostic("AirDrop content length is not right.", "285dd8edabfd"));
            if(chunked)await owner.Write(Encoding.ASCII.GetBytes(buffer.Length.ToString("x",CultureInfo.InvariantCulture)+"\r\n"),token).ConfigureAwait(false);
            await owner.Write(buffer,token).ConfigureAwait(false);
            if(chunked)await owner.Write("\r\n"u8.ToArray(),token).ConfigureAwait(false);
            count+=buffer.Length;
        }
        internal async Task Finish(CancellationToken token)
        {
            if(complete)return;
            if(length!=null && count!=length)throw new IOException(I18n.Diagnostic("AirDrop content length is not right.", "285dd8edabfd"));
            if(chunked)await owner.Write("0\r\n\r\n"u8.ToArray(),token).ConfigureAwait(false);
            complete=true;
        }
        public override void Flush(){}
        public override int Read(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
    }
}
