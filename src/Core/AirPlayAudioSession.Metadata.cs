using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed partial class AirPlayAudioSession
{
    private sealed record TrackMetadata(byte[] Dmap,EmbeddedArtwork? Artwork,string Title,string Artist,string Album);
    private readonly TrackMetadata? nowPlaying;
    private Task? metadataWorker;
    private int metadataPublished,progressRejected;

    private static TrackMetadata TrackInformation(TheaterMediaInspection inspection,string file,CancellationToken token)
    {
        string Tag(string name)=>TvLibrary.Title(inspection.Tags?.FirstOrDefault(item=>
            item.Key.Equals(name,StringComparison.OrdinalIgnoreCase)).Value,180);
        string title=Tag("title");if(title.Length==0)title=TvLibrary.Title(Path.GetFileNameWithoutExtension(inspection.Name),180);
        static byte[] Field(string code,byte[] value)
        {
            byte[] data=new byte[8+value.Length];Encoding.ASCII.GetBytes(code,data.AsSpan(0,4));
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4),(uint)value.Length);value.CopyTo(data,8);return data;
        }
        using var fields=new MemoryStream();
        foreach(var (code,text) in new[]{("minm",title),("asar",Tag("artist")),("asal",Tag("album"))})
            if(text.Length>0)fields.Write(Field(code,Encoding.UTF8.GetBytes(text)));
        EmbeddedArtwork? artwork=null;
        try
        {
            var image=MediaEmbeddedArtwork.Read(file,token);
            if(image is {Bytes.Length:>0 and <=512*1024,Mime:"image/jpeg" or "image/png"})artwork=image;
        }
        catch(Exception error) when(error is IOException or FormatException or UnauthorizedAccessException){}
        return new(Field("mlit",fields.ToArray()),artwork,title,Tag("artist"),Tag("album"));
    }
    private void ScheduleRemoteMetadata(ushort sequence,uint timestamp,CancellationToken token)
    {
        if(nowPlaying==null||metadataWorker is {IsCompleted:false}||!Permitted())return;
        metadataWorker=PublishRemoteMetadata(sequence,timestamp,token);
    }
    private async Task PublishRemoteMetadata(ushort sequence,uint timestamp,CancellationToken token)
    {
        if(nowPlaying==null)return;
        try
        {
            if(Interlocked.Exchange(ref metadataPublished,1)==0)
            {
                try
                {
                    await ControlRequest("SET_PARAMETER",null,token,nowPlaying.Dmap,start:(sequence,timestamp),
                        contentType:"application/x-dmap-tagged").ConfigureAwait(false);
                }
                catch(AirPlayResponseException){}
                if(nowPlaying.Artwork is {} artwork&&Permitted())
                {
                    try{await ControlRequest("SET_PARAMETER",null,token,artwork.Bytes,start:(sequence,timestamp),contentType:artwork.Mime).ConfigureAwait(false);}
                    catch(AirPlayResponseException){}
                }
            }
            if(progressRejected!=0||duration is not double seconds||!double.IsFinite(seconds)||seconds<=0||
                seconds*SampleRate>uint.MaxValue||!Permitted())return;
            long position=Interlocked.Read(ref positionFrames);
            uint current=format.Buffered?timestamp:unchecked(timestamp-(uint)latencyFrames);
            uint start=unchecked(current-(uint)Math.Max(0,position));
            uint end=unchecked(start+(uint)Math.Round(seconds*SampleRate));
            byte[] body=Encoding.ASCII.GetBytes(FormattableString.Invariant($"progress: {start}/{current}/{end}\r\n"));
            try{await ControlRequest("SET_PARAMETER",null,token,body,contentType:"text/parameters").ConfigureAwait(false);}
            catch(AirPlayResponseException){Volatile.Write(ref progressRejected,1);}
        }
        catch(Exception error) when(error is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            // A metadata-only command must not delay the RTP producer.
            Volatile.Write(ref progressRejected,1);
        }
    }
}