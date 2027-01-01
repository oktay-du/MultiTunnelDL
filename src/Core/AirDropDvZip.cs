using System.Buffers.Binary;
using System.IO.Compression;

namespace MultiTunnelDL.Core;

// DVZip is a sequence of length-prefixed zlib or stored archive blocks. The
// receiver validates each complete block before returning any of its bytes.
internal static class AirDropDvZip
{
    private const int SendBlock=65536;
    private const int MaximumBlock=1024*1024;
    internal static long StoredLength(long uncompressed)
    {
        if(uncompressed<0)throw new ArgumentOutOfRangeException(nameof(uncompressed));
        return checked(uncompressed+((uncompressed+SendBlock-1)/SendBlock)*4);
    }
    private static uint Adler32(ReadOnlySpan<byte> bytes)
    {
        const uint mod=65521;
        uint a=1,b=0;
        foreach(byte value in bytes){a=(a+value)%mod;b=(b+a)%mod;}
        return (b<<16)|a;
    }
    internal sealed class Reader(Stream source,long maximum):Stream
    {
        private byte[] current=[];
        private int offset;
        private long decoded;
        private bool ended;
        public override bool CanRead=>true;
        public override bool CanWrite=>false;
        public override bool CanSeek=>false;
        public override long Length=>throw new NotSupportedException();
        public override long Position{get=>decoded-current.Length+offset;set=>throw new NotSupportedException();}
        public override int Read(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        public override Task<int> ReadAsync(byte[] buffer,int offset,int count,CancellationToken token)=>
            ReadAsync(buffer.AsMemory(offset,count),token).AsTask();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken token=default)
        {
            if(buffer.Length==0 || ended)return 0;
            if(offset==current.Length)
            {
                byte[] header=new byte[4];
                int first=await source.ReadAsync(header.AsMemory(0,1),token).ConfigureAwait(false);
                if(first==0){ended=true;return 0;}
                await source.ReadExactlyAsync(header.AsMemory(1),token).ConfigureAwait(false);
                uint frame=BinaryPrimitives.ReadUInt32BigEndian(header);
                int length=checked((int)(frame&0x7fffffffu));
                if(length==0)
                {
                    if(frame!=0)throw new IOException(I18n.Diagnostic("Invalid DVZip termination.", "d343e7539361"));
                    ended=true;return 0;
                }
                bool stored=(frame&0x80000000u)!=0;
                if(length>MaximumBlock+65536 || stored && length>MaximumBlock)
                    throw new IOException(I18n.Diagnostic("DVZip block too large.", "3d6f1758f978"));
                var data=new byte[length];
                await source.ReadExactlyAsync(data,token).ConfigureAwait(false);
                if(stored)current=data;
                else
                {
                    if(length<6 || (data[0]&15)!=8 || (data[0]>>4)>7 || ((data[0]<<8)|data[1])%31!=0 || (data[1]&32)!=0)
                        throw new IOException(I18n.Diagnostic("Invalid DVZip-zlib head.", "c070cddb3076"));
                    using var input=new MemoryStream(data,writable:false);
                    using var inflate=new ZLibStream(input,CompressionMode.Decompress);
                    using var output=new MemoryStream();
                    byte[] expanded=new byte[65536];
                    while(true)
                    {
                        int read=await inflate.ReadAsync(expanded,token).ConfigureAwait(false);
                        if(read==0)break;
                        if(output.Length+read>MaximumBlock || output.Length+read>maximum-decoded)
                            throw new IOException(I18n.Diagnostic("DVZip block exceeds the unpacking limit.", "a4bd350f3b2a"));
                        output.Write(expanded,0,read);
                    }
                    current=output.ToArray();
                    if(current.Length==0 || Adler32(current)!=BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(length-4)))
                        throw new IOException(I18n.Diagnostic("DVZip block verification failed.", "55e2c6c7284a"));
                }
                if(current.LongLength>maximum-decoded)throw new IOException(I18n.Diagnostic("The DVZip archive is too large.", "d266a2df0013"));
                decoded+=current.LongLength;offset=0;
            }
            int copied=Math.Min(buffer.Length,current.Length-offset);
            current.AsMemory(offset,copied).CopyTo(buffer);offset+=copied;return copied;
        }
        // Apple may await our HTTP reply before sending the last zero chunk.
        // The archive trailer is authoritative, but any already decoded remainder
        // must be normal zero padding in the verified DVZip block.
        internal void CheckArchiveEnd()
        {
            if(current.Length-offset>1024 || current.AsSpan(offset).ContainsAnyExcept((byte)0))
                throw new IOException(I18n.Diagnostic("Unexpected data after the AirDrop archive.", "1a8b349de171"));
        }
        public override void Flush(){}
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
    }
    internal sealed class Writer(Stream destination,bool storedOnly):Stream
    {
        private readonly byte[] raw=new byte[SendBlock];
        private int length;
        private long written;
        private bool complete;
        public override bool CanRead=>false;
        public override bool CanWrite=>!complete;
        public override bool CanSeek=>false;
        public override long Position{get=>written+length;set=>throw new NotSupportedException();}
        public override long Length=>throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        public override Task WriteAsync(byte[] buffer,int offset,int count,CancellationToken token)=>
            WriteAsync(buffer.AsMemory(offset,count),token).AsTask();
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,CancellationToken token=default)
        {
            if(complete)throw new InvalidOperationException(I18n.Diagnostic("DVZip archive is completed.", "e89ca3ab7b2a"));
            while(buffer.Length>0)
            {
                token.ThrowIfCancellationRequested();
                int count=Math.Min(buffer.Length,raw.Length-length);
                buffer[..count].CopyTo(raw.AsMemory(length));length+=count;buffer=buffer[count..];
                if(length==raw.Length)await Block(token).ConfigureAwait(false);
            }
        }
        private async Task Block(CancellationToken token)
        {
            if(length==0)return;
            byte[]? compressed=null;
            if(!storedOnly)
            {
                using var output=new MemoryStream();
                using(var zlib=new ZLibStream(output,CompressionLevel.Fastest,leaveOpen:true))
                    zlib.Write(raw,0,length);
                if(output.Length<length)compressed=output.ToArray();
            }
            bool stored=compressed==null;
            var frame=new byte[4+(compressed?.Length??length)];
            BinaryPrimitives.WriteUInt32BigEndian(frame,(uint)(frame.Length-4)|(stored?0x80000000u:0));
            if(stored)raw.AsSpan(0,length).CopyTo(frame.AsSpan(4));
            else compressed!.CopyTo(frame,4);
            await destination.WriteAsync(frame,token).ConfigureAwait(false);
            written+=length;length=0;
        }
        internal async Task Finish(CancellationToken token)
        {
            if(complete)return;
            await Block(token).ConfigureAwait(false);complete=true;
        }
        public override void Flush(){}
        public override int Read(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
    }
}
