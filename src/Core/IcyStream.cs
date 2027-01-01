using System.Globalization;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record RadioTitleMarker(long AudioBytes,DateTimeOffset Observed,string Title);

internal static class IcyStream
{
    internal static long Bitrate(HttpResponseMessage response)
    {
        if(!response.Headers.TryGetValues("icy-br",out var values) &&
            !response.Content.Headers.TryGetValues("icy-br",out values))return 0;
        var entries=values.Take(2).ToArray();
        return entries.Length==1 && int.TryParse(entries[0],NumberStyles.None,CultureInfo.InvariantCulture,out int rate) &&
            rate is >=8 and <=10000?rate*1000L:0;
    }
    internal static int Interval(HttpResponseMessage response)
    {
        if(!response.Headers.TryGetValues("icy-metaint",out var values) &&
            !response.Content.Headers.TryGetValues("icy-metaint",out values))return 0;
        var text=values.ToArray();
        if(text.Length!=1 || !int.TryParse(text[0],NumberStyles.None,CultureInfo.InvariantCulture,out int interval) ||
            interval is <1 or >16*1024*1024)
            throw new IOException(I18n.Diagnostic("Invalid metadata distance in the radio stream.", "34bd989662d3"));
        return interval;
    }

    internal static async Task Copy(Stream input,int interval,
        Func<ReadOnlyMemory<byte>,ValueTask> write,Action<long,string>? titleChanged,CancellationToken token)
    {
        byte[] buffer=new byte[65536],metadata=new byte[255*16],length=new byte[1];
        int remaining=interval;
        long bytes=0;
        string? previous=null;
        void Publish(long position,string title)
        {
            if(title==previous)return;
            previous=title;
            titleChanged?.Invoke(position,title);
        }
        using var ogg=titleChanged==null?null:new OggRadioTitles(Publish);
        var flac=titleChanged==null?null:new FlacRadioTitles(Publish);
        while(true)
        {
            token.ThrowIfCancellationRequested();
            if(interval>0 && remaining==0)
            {
                await input.ReadExactlyAsync(length,token).ConfigureAwait(false);
                int size=length[0]*16;
                if(size>0)
                {
                    await input.ReadExactlyAsync(metadata.AsMemory(0,size),token).ConfigureAwait(false);
                    if(Title(metadata.AsSpan(0,size)) is {} title)Publish(bytes,title);
                }
                remaining=interval;
            }
            int count=await input.ReadAsync(buffer.AsMemory(0,interval==0?buffer.Length:Math.Min(remaining,buffer.Length)),token)
                .ConfigureAwait(false);
            if(count==0)return;
            await write(buffer.AsMemory(0,count)).ConfigureAwait(false);
            ogg?.Append(buffer.AsSpan(0,count));
            flac?.Append(buffer.AsSpan(0,count));
            bytes+=count;
            if(interval>0)remaining-=count;
        }
    }

    private static string? Title(ReadOnlySpan<byte> bytes)
    {
        string text;
        try{text=new UTF8Encoding(false,true).GetString(bytes);}
        catch(DecoderFallbackException){text=Encoding.Latin1.GetString(bytes);}
        const string prefix="StreamTitle='";
        int start=text.IndexOf(prefix,StringComparison.OrdinalIgnoreCase);
        if(start<0)return null;
        start+=prefix.Length;
        int end=text.IndexOf("';",start,StringComparison.Ordinal);
        if(end<0)return null;
        var value=text[start..end];
        if(value.Length==0)return "";
        var title=TvLibrary.Title(value,240);
        return title.Length==0?null:title;
    }
}
