using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed partial class SlimProtoPlayer
{
    private const int AudioRate=48000,FrameBytes=4,BlockBytes=AudioRate*FrameBytes/50;
    private static ProcessStartInfo Decoder(string path,SlimProtoWire.Codec codec)
    {
        var info=new ProcessStartInfo(path){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
            RedirectStandardError=true,WorkingDirectory=Path.GetDirectoryName(path)!};
        void Add(params string[] args){foreach(string arg in args)info.ArgumentList.Add(arg);}
        Add("-hide_banner","-nostdin","-loglevel","error","-protocol_whitelist","pipe",
            "-format_whitelist","mp3,flac,ogg,aac,mov,asf,wav,aiff,u8,s16le,s16be,s24le,s24be,s32le,s32be");
        Add(SlimProtoWire.DecoderFormat(codec));
        Add("-i","pipe:0","-map","0:a:0","-vn","-sn","-dn","-ar","48000","-ac","2","-c:a","pcm_s16le","-f","s16le","pipe:1");
        return info;
    }
    private static byte[] ResponseHeader(HttpResponseMessage response)
    {
        var text=new StringBuilder("HTTP/1.1 "+(int)response.StatusCode+" "+TvLibrary.Title(response.ReasonPhrase,60)+"\r\n");
        foreach(string key in new[]{"Content-Type","Content-Length","Content-Range","Accept-Ranges","Icy-MetaInt","Icy-Name","Icy-Genre","Icy-Br"})
        {
            if(!response.Headers.TryGetValues(key,out var values)&&!response.Content.Headers.TryGetValues(key,out values))continue;
            foreach(string value in values)
                if(value.Length<=1024&&!value.Any(char.IsControl))text.Append(key).Append(": ").Append(value).Append("\r\n");
        }
        text.Append("\r\n");return Encoding.UTF8.GetBytes(text.ToString());
    }
    private static int MetadataInterval(HttpResponseMessage response)
    {
        if(!response.Headers.TryGetValues("icy-metaint",out var values)&&!response.Content.Headers.TryGetValues("icy-metaint",out values))return 0;
        string[] raw=values.ToArray();
        if(raw.Length!=1||!int.TryParse(raw[0],out int interval)||interval is <1 or >16777216)
            throw new IOException(I18n.Diagnostic("Invalid SlimProto-ICY metadata interval.", "3fac9986465a"));
        return interval;
    }
    private static string? RadioTitle(ReadOnlySpan<byte> data)
    {
        string text=Encoding.Latin1.GetString(data).TrimEnd('\0');
        const string tag="StreamTitle='";
        int start=text.IndexOf(tag,StringComparison.OrdinalIgnoreCase);
        if(start<0)return null;
        start+=tag.Length;int end=text.IndexOf("';",start,StringComparison.Ordinal);
        return end>start?TvLibrary.Title(text[start..end],180):null;
    }
    private async Task PumpAudio(Track item,Stream input,Stream decoder,int metaInterval,long? expected,CancellationToken token)
    {
        byte[] buffer=new byte[65536];long received=0;int remaining=metaInterval;
        try
        {
            while(true)
            {
                Require(token);
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(30));
                if(metaInterval>0&&remaining==0)
                {
                    byte[] size=new byte[1];
                    int count=await input.ReadAsync(size,timeout.Token).ConfigureAwait(false);
                    if(count==0)break;
                    int length=size[0]*16;
                    if(length>0)
                    {
                        byte[] metadata=new byte[length];await input.ReadExactlyAsync(metadata,timeout.Token).ConfigureAwait(false);
                        string? title=RadioTitle(metadata);
                        if(title!=null)item.Title=title;
                        await Send("META",metadata,token).ConfigureAwait(false);
                    }
                    remaining=metaInterval;continue;
                }
                int maximum=metaInterval==0?buffer.Length:Math.Min(buffer.Length,remaining);
                int read=await input.ReadAsync(buffer.AsMemory(0,maximum),timeout.Token).ConfigureAwait(false);
                if(read==0)break;
                if(metaInterval>0)remaining-=read;
                received=checked(received+read);
                if(metaInterval==0&&expected.HasValue&&received>expected.Value)throw new IOException(I18n.Diagnostic("LMS delivers more audio data than announced.", "0b2186d5448b"));
                await decoder.WriteAsync(buffer.AsMemory(0,read),token).ConfigureAwait(false);
                Interlocked.Exchange(ref item.Received,received);
            }
            if(metaInterval==0&&expected.HasValue&&received!=expected.Value)throw new IOException(I18n.Diagnostic("LMS audio stream is incomplete.", "acd2a5444f4c"));
            await decoder.FlushAsync(token).ConfigureAwait(false);
        }
        finally{await decoder.DisposeAsync().ConfigureAwait(false);}
        await Send("DSCO",[0],token).ConfigureAwait(false);
    }
    private void ApplyGain(byte[] data,SlimProtoWire.Source source,int l,int r)
    {
        long replay=source.ReplayGain==0?65536:Math.Min(262144U,source.ReplayGain);
        long leftGain=l*replay/65536,rightGain=r*replay/65536;
        for(int offset=0;offset<data.Length;offset+=4)
        {
            int left=BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(offset)),right=BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(offset+2));
            if(source.LeftOnly)right=left;
            if(source.RightOnly)left=right;
            if(source.Invert){left=-left;right=-right;}
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset),(short)Math.Clamp(left*leftGain/65536,short.MinValue,short.MaxValue));
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset+2),(short)Math.Clamp(right*rightGain/65536,short.MinValue,short.MaxValue));
        }
    }
    private async Task DecodeAndBuffer(Track item,SlimProtoWire.Codec codec,Stream input,int metadata,long? expected,CancellationToken token)
    {
        using var pipeline=CancellationTokenSource.CreateLinkedTokenSource(token);
        var ct=pipeline.Token;
        using var job=ManagedHelperProcess.CreateJob();
        using var decoder=ManagedHelperProcess.Start(Decoder(ffmpeg,codec),"LMS diode encoder could not be started.",job);
        Task stderr=decoder.StandardError.BaseStream.CopyToAsync(Stream.Null,ct);
        Task pump=PumpAudio(item,input,decoder.StandardInput.BaseStream,metadata,expected,ct);
        long frames=0;
        var bytes=new byte[BlockBytes];
        try
        {
            while(true)
            {
                Require(ct);
                if(pump.IsFaulted||pump.IsCanceled)await pump.ConfigureAwait(false);
                int length=await decoder.StandardOutput.BaseStream.ReadAtLeastAsync(bytes.AsMemory(),bytes.Length,false,ct).ConfigureAwait(false);
                if(length==0)break;
                if(length%FrameBytes!=0)throw new IOException(I18n.Diagnostic("The LMS decoder provided an incomplete PCM frame.", "b3de708710bb"));
                if(pump.IsFaulted||pump.IsCanceled)await pump.ConfigureAwait(false);
                await item.Audio.Writer.WriteAsync(bytes.AsSpan(0,length).ToArray(),ct).ConfigureAwait(false);
                frames+=length/FrameBytes;
            }
            await pump.ConfigureAwait(false);
            using var exit=CancellationTokenSource.CreateLinkedTokenSource(ct);exit.CancelAfter(TimeSpan.FromSeconds(5));
            await decoder.WaitForExitAsync(exit.Token).ConfigureAwait(false);
            if(decoder.ExitCode!=0||frames==0)throw new IOException(I18n.Diagnostic("LMS audio could not be decoded.", "1a75ef42c0ed"));
            item.Decoded=true;item.Audio.Writer.TryComplete();
            // Decoder readiness is independent of the audio already queued at the output.
            if((item.Source.AutoStart&1)==0)await item.BufferReady.Task.WaitAsync(ct).ConfigureAwait(false);
            item.ReadyForNext=true;
            await TrackStatus("STMd",item,token).ConfigureAwait(false);
        }
        finally
        {
            await pipeline.CancelAsync().ConfigureAwait(false);
            if(!decoder.HasExited)job.Dispose();
            await pump.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await stderr.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task Render(CancellationToken token)
    {
        if(playlist.Count==0)return;
        var options=OutputSettings();
        output??=new SnapcastWaveOutput(new("pcm",AudioRate,2,16),request.AudioDevice,request.AudioDeviceName);
        long queued=output.QueuedFrames();
        if(options.Pause&&outputRunning){output.Pause();outputRunning=false;}

        // The output handle stays open for the session. At most eight decoded tracks and
        // a small per-track PCM buffer may be waiting, with one continuous sample timeline.
        foreach(var item in playlist)
        {
            if(item.EndFrame>=0)continue;
            if(!item.Ready&&(item.Audio.Reader.Count*20>=item.Source.BufferMs||item.Decoded))
            {
                item.Ready=true;
                if(item.Failure==null&&(item.Source.AutoStart&1)==0)
                    await TrackStatus("STMl",item,token).ConfigureAwait(false);
                item.BufferReady.TrySetResult();
            }
            if(item.Failure!=null)
            {
                while(item.Audio.Reader.TryRead(out _)){}
                item.EndFrame=submittedFrames;
                continue;
            }
            if(!item.Ready||!item.StartRequested||options.Pause)break;
            while(queued<AudioRate/5&&item.Audio.Reader.TryRead(out var packet))
            {
                int frames=packet.Length/FrameBytes;int discard=(int)Math.Min(frames,item.SkipFrames);
                item.SkipFrames-=discard;item.Skipped+=discard;
                if(discard>0){frames-=discard;packet=packet[(discard*FrameBytes)..];}
                if(frames==0)continue;
                if(item.FirstFrame<0)item.FirstFrame=submittedFrames;
                ApplyGain(packet,item.Source,options.Left,options.Right);
                output.Queue(packet,100,false);submittedFrames+=frames;item.Frames+=frames;queued+=frames;
            }
            if(item.Decoded&&item.Audio.Reader.Count==0)item.EndFrame=submittedFrames;
            else break;
        }
        if(!options.Pause&&!outputRunning&&queued>0){output.Start();outputRunning=true;}
        queued=output.QueuedFrames();
        long played=submittedFrames-queued;

        while(playlist.Count>0)
        {
            var current=playlist[0];
            if(current.FirstFrame>=0&&played>=current.FirstFrame&&!current.Started&&!options.Pause&&outputRunning)
            {
                current.Started=true;playedSinceStop=true;
                Set(value=>value with{State="playing",Codec=current.Codec,Title=current.Title,Issue=null,PositionMs=0,
                    ReceivedBytes=Interlocked.Read(ref current.Received)});
                await TrackStatus("STMs",current,token).ConfigureAwait(false);
            }
            if(current.EndFrame<0||played<current.EndFrame||current.Work?.IsCompleted!=true)break;
            playlist.RemoveAt(0);
            await current.Work.ConfigureAwait(false);current.Stop.Dispose();
            if(playlist.Count==0)
            {
                track=null;
                Set(value=>value with{State=current.Failure==null?"ready":"stream-unavailable",Issue=current.Failure,
                    PositionMs=(current.Frames+current.Skipped)/48,BufferedMs=0,PreparedTracks=0});
                if(playedSinceStop)await TrackStatus("STMu",current,token).ConfigureAwait(false);
                underrun=playedSinceStop=false;
                return;
            }
            var next=playlist[0];
            if(current.Started&&queued>0&&next.FirstFrame==current.EndFrame)transitions++;
            else if(current.Started&&next.Failure==null)Set(value=>value with{Underruns=value.Underruns+1});
            underrun=false;
        }

        if(playlist.Count==0)return;
        var audible=playlist[0];
        long position=audible.FirstFrame<0?audible.Skipped:Math.Clamp(played-audible.FirstFrame,0,audible.Frames)+audible.Skipped;
        int bufferedMs=(int)Math.Min(int.MaxValue,queued/48+playlist.Sum(item=>(long)item.Audio.Reader.Count*20));
        if(audible.Started&&!options.Pause&&queued==0&&!audible.Decoded&&!underrun)
        {
            underrun=true;Set(value=>value with{Underruns=value.Underruns+1});
            await TrackStatus("STMo",audible,token).ConfigureAwait(false);
        }
        if(queued>0)underrun=false;
        string state=options.Pause?"paused":audible.Started&&queued>0?"playing":audible.Ready&&!audible.StartRequested?"buffered":"buffering";
        Set(value=>value with{State=state,Codec=audible.Codec??audible.Source.Codec.Format.ToString(),Title=audible.Title,
            PositionMs=position/48,BufferedMs=bufferedMs,ReceivedBytes=Interlocked.Read(ref audible.Received),
            PreparedTracks=Math.Max(0,playlist.Count-1),ContinuousTransitions=transitions});
    }

    private async Task ReceiveTrack(Track item)
    {
        CancellationToken token=item.Stop.Token;
        bool connected=false;
        try
        {
            Require(token);
            var source=item.Source;
            using var client=PrivateMediaControl.LmsHttp(service,link,peer,Allowed);
            using var request=new HttpRequestMessage(HttpMethod.Get,source.Path);
            request.Headers.TryAddWithoutValidation("Accept-Encoding","identity");
            if(source.Authorization!=null)request.Headers.Authorization=source.Authorization;
            if(source.Offset.HasValue)request.Headers.Range=new RangeHeaderValue(source.Offset.Value,null);
            using var opening=CancellationTokenSource.CreateLinkedTokenSource(token);opening.CancelAfter(TimeSpan.FromSeconds(15));
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,opening.Token).ConfigureAwait(false);
            connected=true;await TrackStatus("STMe",item,token).ConfigureAwait(false);
            await Send("RESP",ResponseHeader(response),token).ConfigureAwait(false);
            await TrackStatus("STMh",item,token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if(source.Offset.HasValue&&(response.StatusCode!=HttpStatusCode.PartialContent||response.Content.Headers.ContentRange?.From!=source.Offset.Value)||
                !source.Offset.HasValue&&response.StatusCode!=HttpStatusCode.OK||
                response.Content.Headers.ContentEncoding.Any(value=>!value.Equals("identity",StringComparison.OrdinalIgnoreCase))||
                response.Content.Headers.ContentType?.MediaType is "text/html" or "application/json")
                throw new IOException(I18n.Diagnostic("LMS has delivered a different stream instead of the selected audio version.", "ee77171a5890"));
            int metadata=MetadataInterval(response);
            var codec=source.Codec;
            if(source.AutoStart>=2&&metadata==0)
                metadata=await item.Continue.Task.WaitAsync(TimeSpan.FromSeconds(15),token).ConfigureAwait(false);
            else if(source.AutoStart>=2)
                _=await item.Continue.Task.WaitAsync(TimeSpan.FromSeconds(15),token).ConfigureAwait(false);
            if(codec.Format=='?')codec=await item.Format.Task.WaitAsync(TimeSpan.FromSeconds(15),token).ConfigureAwait(false);
            item.Codec=codec.Format.ToString();
            await using var input=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await DecodeAndBuffer(item,codec,input,metadata,response.Content.Headers.ContentLength,token).ConfigureAwait(false);
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            item.Failure=TvLibrary.Title(error.Message,200);
            if(Allowed()&&!token.IsCancellationRequested)
            {
                try
                {
                    await Send("DSCO",[(byte)(connected?2:3)],token).ConfigureAwait(false);
                    await TrackStatus("STMn",item,token,error:1).ConfigureAwait(false);
                }
                catch(Exception sendError)when(sendError is IOException or OperationCanceledException or ObjectDisposedException){}
            }
        }
        finally{item.Decoded=true;item.Audio.Writer.TryComplete();}
    }
}
