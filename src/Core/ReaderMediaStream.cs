namespace MultiTunnelDL.Core;

// A read-only, seekable view over one validated local media record. The
// player cannot seek into other book records or resolve a new network URL.
internal sealed class ReaderMediaStream:Stream
{
    private readonly FileStream input;
    private readonly long start,length;
    private readonly string profile;
    private readonly CancellationToken token;
    private readonly object gate=new();
    private long position;
    private int closed;
    internal ReaderMediaStream(FileStream file,long offset,long size,string profile,CancellationToken token)
    {
        if(offset<0||size<=0||offset>file.Length-size)throw new FormatException(I18n.Diagnostic("Invalid embedded media area.", "3a7459dc7b71"));
        input=file;start=offset;length=size;this.profile=profile;this.token=token;
    }
    private void Ensure()
    {
        if(Volatile.Read(ref closed)!=0)throw new ObjectDisposedException(nameof(ReaderMediaStream));
        token.ThrowIfCancellationRequested();TvLibrary.Require(profile);
    }
    public override bool CanRead=>Volatile.Read(ref closed)==0;
    public override bool CanSeek=>CanRead;
    public override bool CanWrite=>false;
    public override long Length=>length;
    public override long Position
    {
        get{lock(gate){Ensure();return position;}}
        set=>Seek(value,SeekOrigin.Begin);
    }
    public override int Read(byte[] buffer,int offset,int count)=>Read(buffer.AsSpan(offset,count));
    public override int Read(Span<byte> buffer)
    {
        lock(gate)
        {
            Ensure();int count=(int)Math.Min(buffer.Length,length-position);
            if(count==0)return 0;
            input.Position=start+position;int read=input.Read(buffer[..count]);
            if(read==0)throw new EndOfStreamException(I18n.Diagnostic("The book medium is incomplete.", "4adea912924c"));
            position+=read;return read;
        }
    }
    public override long Seek(long offset,SeekOrigin origin)
    {
        lock(gate)
        {
            Ensure();
            long value=origin switch
            {
                SeekOrigin.Begin=>offset,SeekOrigin.Current=>checked(position+offset),
                SeekOrigin.End=>checked(length+offset),_=>throw new ArgumentOutOfRangeException(nameof(origin))
            };
            if(value<0||value>length)throw new IOException(I18n.Diagnostic("Media position outside the book record.", "766294b04e58"));
            position=value;return value;
        }
    }
    public override void Flush(){}
    public override void SetLength(long value)=>throw new NotSupportedException();
    public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
    internal void Interrupt()
    {
        if(Interlocked.Exchange(ref closed,1)==0)input.Dispose();
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing)Interrupt();base.Dispose(disposing);
    }
}
