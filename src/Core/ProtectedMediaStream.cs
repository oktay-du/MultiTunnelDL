using System.Net;
using System.Net.Http.Headers;

namespace MultiTunnelDL.Core;

// Read-only, range-addressable media on an already leased protected HTTP client.
// The strong entity tag and total length must remain unchanged for every block.
internal sealed class ProtectedMediaStream : Stream
{
    private const int BlockBytes=1024*1024;
    private readonly HttpClient client;
    private readonly Uri address;
    private readonly EntityTagHeaderValue tag;
    private readonly long length;
    private readonly CancellationTokenSource lifetime;
    private readonly CancellationToken cancellation;
    private readonly Action validate;
    private readonly object reading=new();
    private readonly TaskCompletionSource completion=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private byte[] block;
    private long blockStart,position;
    private int closed;
    internal Task Completion=>completion.Task;
    private ProtectedMediaStream(HttpClient client,Uri address,EntityTagHeaderValue tag,long length,byte[] initial,
        Action validate,CancellationToken token)
    {
        this.client=client;this.address=address;this.tag=tag;this.length=length;block=initial;
        this.validate=validate;
        lifetime=CancellationTokenSource.CreateLinkedTokenSource(token);
        cancellation=lifetime.Token;
    }

    internal static async Task<ProtectedMediaStream?> Open(HttpClient client,Uri address,Action validate,CancellationToken token,
        long? expectedLength=null,long maximumLength=long.MaxValue)
    {
        validate();
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        using var request=Request(address,0,BlockBytes-1,null);
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token).ConfigureAwait(false);
        if(response.StatusCode!=HttpStatusCode.PartialContent)return null;
        var range=response.Content.Headers.ContentRange;
        var tag=response.Headers.ETag;
        if(range?.Length is long declared&&(declared>maximumLength||expectedLength.HasValue&&expectedLength.Value!=declared))
            throw new IOException(I18n.Diagnostic("The confirmed media size has been changed or exceeds the limit.", "d7823ec036d8"));
        if(tag==null || tag.IsWeak || tag.Tag=="*" || range?.Length is not long length || length<=0 || range.Unit!="bytes" ||
            range.From!=0 || range.To!=Math.Min(length-1,BlockBytes-1) ||
            !MediaType(response.Content.Headers.ContentType?.MediaType))return null;
        int count=(int)Math.Min(length,BlockBytes);
        byte[] data=await ReadExact(response,count,timeout.Token).ConfigureAwait(false);
        validate();
        var actual=response.RequestMessage?.RequestUri??address;
        return new(client,actual,tag,length,data,validate,token);
    }

    private static bool MediaType(string? value)=>value?.ToLowerInvariant() is
        "video/mp4" or "audio/mp4" or "video/webm" or "audio/webm" or "video/x-matroska" or "video/quicktime" or
        "audio/mpeg" or "audio/aac" or "audio/ogg" or "audio/opus" or "audio/flac" or "audio/x-flac" or
        "audio/wav" or "audio/x-wav" or "audio/aiff" or "audio/x-aiff" or "audio/x-m4a" or "audio/x-ms-wma" or
        "video/mp2t" or "application/ogg" or "application/octet-stream";
    private static HttpRequestMessage Request(Uri address,long from,long to,EntityTagHeaderValue? expected)
    {
        var request=new HttpRequestMessage(HttpMethod.Get,address);
        request.Headers.Range=new(from,to);
        request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("identity"));
        if(expected!=null)request.Headers.IfRange=new(expected);
        return request;
    }
    private static async Task<byte[]> ReadExact(HttpResponseMessage response,int count,CancellationToken token)
    {
        if(response.Content.Headers.ContentEncoding.Any(x=>!x.Equals("identity",StringComparison.OrdinalIgnoreCase)) ||
            response.Content.Headers.ContentLength is long size && size!=count)
            throw new IOException(I18n.Diagnostic("The media server has supplied a different byte range.", "7b450ff522dd"));
        byte[] buffer=new byte[count];
        await using var input=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await input.ReadExactlyAsync(buffer,token).ConfigureAwait(false);
        byte[] extra=new byte[1];
        if(await input.ReadAsync(extra,token).ConfigureAwait(false)!=0)
            throw new IOException(I18n.Diagnostic("The media server has delivered more data than announced.", "9e79793af958"));
        return buffer;
    }
    private async Task<byte[]> Load(long start,CancellationToken token)
    {
        validate();
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        long end=start+Math.Min(length-start,BlockBytes)-1;
        using var request=Request(address,start,end,tag);
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token).ConfigureAwait(false);
        var range=response.Content.Headers.ContentRange;
        if(response.StatusCode!=HttpStatusCode.PartialContent || !tag.Equals(response.Headers.ETag) || range==null || range.Unit!="bytes" || range.Length!=length ||
            range.From!=start || range.To!=end || response.RequestMessage?.RequestUri!=address)
            throw new IOException(I18n.Diagnostic("The media version has changed. Please restart the playback.", "b26838aa01b0"));
        return await ReadExact(response,(int)(end-start+1),timeout.Token).ConfigureAwait(false);
    }
    public override bool CanRead=>Volatile.Read(ref closed)==0;
    public override bool CanSeek=>CanRead;
    public override bool CanWrite=>false;
    public override long Length=>length;
    public override long Position
    {
        get{lock(reading)return position;}
        set=>Seek(value,SeekOrigin.Begin);
    }
    public override long Seek(long offset,SeekOrigin origin)
    {
        lock(reading)
        {
            cancellation.ThrowIfCancellationRequested();
            long next=origin switch
            {
                SeekOrigin.Begin=>offset,
                SeekOrigin.Current=>checked(position+offset),
                SeekOrigin.End=>checked(length+offset),
                _=>throw new ArgumentOutOfRangeException(nameof(origin))
            };
            if(next<0 || next>length)throw new IOException(I18n.Diagnostic("Position outside the media version.", "2981daac23a5"));
            return position=next;
        }
    }
    public override int Read(byte[] buffer,int offset,int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if(offset<0 || count<0 || offset>buffer.Length-count)throw new ArgumentOutOfRangeException();
        lock(reading)
        {
            try
            {
                cancellation.ThrowIfCancellationRequested();
                if(count==0 || position==length)return 0;
                if(position<blockStart || position-blockStart>=block.Length)
                {
                    long next=position/BlockBytes*BlockBytes;
                    block=Load(next,cancellation).GetAwaiter().GetResult();
                    blockStart=next;
                }
                int index=(int)(position-blockStart);
                int copied=Math.Min(count,block.Length-index);
                block.AsSpan(index,copied).CopyTo(buffer.AsSpan(offset,copied));
                position+=copied;
                return copied;
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                if(!cancellation.IsCancellationRequested)completion.TrySetException(error);
                throw;
            }
        }
    }
    internal void Interrupt()
    {
        if(Interlocked.Exchange(ref closed,1)!=0)return;
        try{lifetime.Cancel();}
        finally{completion.TrySetResult();lifetime.Dispose();}
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing)Interrupt();
        base.Dispose(disposing);
    }
    public override void Flush(){}
    public override void SetLength(long value)=>throw new NotSupportedException();
    public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
}
