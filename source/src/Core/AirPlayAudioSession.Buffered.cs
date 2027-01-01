using System.Buffers.Binary;
using System.Net.Sockets;

namespace MultiTunnelDL.Core;

internal sealed partial class AirPlayAudioSession
{
    private async Task BufferedAnchor(uint timestamp,double rate,long nanoseconds,CancellationToken token)
    {
        if(ptp==null||nanoseconds<0)throw new IOException(I18n.Diagnostic("AirPlay PTP timer for buffered audio is missing.", "0c3097850bcb"));
        ulong seconds=(ulong)(nanoseconds/1000000000);
        ulong fraction=(ulong)(((UInt128)(nanoseconds%1000000000)<<64)/1000000000);
        byte[] body=AirPlayPlist.WriteBinary(new Dictionary<string,object>
        {
            ["rate"]=rate,["rtpTime"]=timestamp,["networkTimeTimelineID"]=ptp.Identity,
            ["networkTimeSecs"]=seconds,["networkTimeFrac"]=fraction
        },extended:true);
        await ControlRequest("SETRATEANCHORTIME",null,token,body).ConfigureAwait(false);
    }

    private async Task<long> BeginBufferedAnchor(uint timestamp,CancellationToken token)
    {
        if(ptp==null)throw new IOException(I18n.Diagnostic("AirPlay-PTP is not available.", "599a1511b506"));
                // Receivers may reject anchors until their PTP clock has converged.
        for(int attempt=0;attempt<10;attempt++)
        {
            long start=checked(ptp.Nanoseconds+1000000000L);
            try{await BufferedAnchor(timestamp,1,start,token).ConfigureAwait(false);}
            catch(AirPlayResponseException error)when((error.Status is 400 or 409 or 455)&&attempt<9)
            {await Task.Delay(500,token).ConfigureAwait(false);continue;}
            if(start-ptp.Nanoseconds>=750000000)return start;
        }
        throw new IOException(I18n.Diagnostic("The AirPlay receiver does not confirm the time anchor in time.", "9019270deb8d"));
    }

    private async Task FlushBuffered(ushort sequence,uint timestamp,CancellationToken token)
    {
        // The full wire sequence includes the buffered RTP payload type.
        uint cut=(103U<<16)|sequence;
        var body=AirPlayPlist.WriteBinary(new Dictionary<string,object>
        {
            ["flushUntilSeq"]=cut,["flushUntilTS"]=timestamp
        });
        await ControlRequest("FLUSHBUFFERED",null,token,body).ConfigureAwait(false);
    }

    private async Task<(byte[]? Frame,int Samples,int SourceBytes)> BufferedFrame(byte[] pcm,CancellationToken token)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(4));
        byte[]? payload=null;int length=0,samples=0;
        if(format.Aac)
        {
            payload=await (aacReader??=format.AacReader(decoder!.StandardOutput.BaseStream))(deadline.Token).ConfigureAwait(false);
            if(payload!=null){length=payload.Length;samples=FramesPerPacket;}
        }
        else
        {
            Array.Clear(pcm);
            length=await decoder!.StandardOutput.BaseStream.ReadAtLeastAsync(pcm.AsMemory(),pcm.Length,false,deadline.Token).ConfigureAwait(false);
            if(length%format.FrameBytes!=0)throw new IOException(I18n.Diagnostic("The decoded audio track ends in an incomplete PCM frame.", "7c311e42930a"));
            if(length>0){payload=pcm;samples=length/format.FrameBytes;}
        }
        if(payload==null)
        {
            await decoder!.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            if(decoder.ExitCode!=0)throw new IOException(I18n.Diagnostic("The buffered AirPlay audio track could not be decoded.", "65947930e85b"));
        }
        return (payload,samples,length);
    }

    private async Task TransmitBuffered(ushort sequence,uint timestamp,CancellationToken token)
    {
        if(ptp==null||bufferedLeadFrames<=0)throw new IOException(I18n.Diagnostic("Buffered AirPlay requires a confirmed timer and audio buffer.", "5af056df60b8"));
        using var output=new NetworkStream(audio,false);
        var pcm=new byte[PacketBytes];ulong nonce=0;
        long anchor=0,origin=0,sent=0,realSent=0,lastMetadata=-SampleRate*5L;
        uint anchorRtp=timestamp;
        uint ssrc=(uint)System.Numerics.BitOperations.TrailingZeroCount((ulong)format.Mask)<<24;
        bool paused=false,eof=false,marker=true;
        AirPlayGroupAnchor? nextAnchor=initialGroup;
        using var writeStop=CancellationTokenSource.CreateLinkedTokenSource(token);
        Task? pending=null;long generation=0,pendingGeneration=0;int pendingSamples=0,pendingBytes=0;
        try
        {
        while(Permitted())
        {
            token.ThrowIfCancellationRequested();
            if(pending is {IsCompleted:true})
            {
                await pending.ConfigureAwait(false);pending=null;
                if(pendingGeneration==generation){sent+=FramesPerPacket;realSent+=pendingSamples;Interlocked.Add(ref bytes,pendingBytes);}
                if(nonce==1&&!firstPacket.Task.IsCompleted){SignalMediaRemote();firstPacket.TrySetResult();}
            }
            long rendered=anchor==0?0:Math.Clamp((long)((ptp.Nanoseconds-anchor)*SampleRate/1000000000d),0,realSent);
            if(!paused)Interlocked.Exchange(ref positionFrames,origin+rendered);
            if(commands.Reader.TryRead(out var command))
            {
                if(command.Name=="toggle")command=command with{Name=paused?"resume":"pause"};
                if(command.Caller.IsCancellationRequested){command.Completion.TrySetCanceled(command.Caller);continue;}
                try
                {
                    if(command.Name=="volume"){volumeWorker=SetVolume(command,token,volumeWorker);continue;}
                    if(command.Name=="pause"&&paused||command.Name=="resume"&&!paused)
                    {command.Completion.TrySetResult(true);continue;}
                    long target=command.Name=="seek"?checked((long)Math.Round(command.Position!.Value*SampleRate)):Interlocked.Read(ref positionFrames);
                    if(paused&&command.Name=="seek"&&command.GroupAnchor==null)
                    {
                        origin=target;Interlocked.Exchange(ref positionFrames,target);SignalMediaRemote();command.Completion.TrySetResult(true);continue;
                    }
                    if(!paused&&anchor!=0)
                    {
                        await BufferedAnchor(unchecked(anchorRtp+(uint)rendered),0,ptp.Nanoseconds,token).ConfigureAwait(false);
                        await FlushBuffered(sequence,timestamp,token).ConfigureAwait(false);
                        // The first new packet is strictly after the announced flush cut.
                        sequence=unchecked((ushort)(sequence+1));timestamp=unchecked(timestamp+(uint)FramesPerPacket);
                    }
                    generation++;
                    if(nextAnchor!=null&&nextAnchor!=command.GroupAnchor)nextAnchor.Fail(new IOException(I18n.Diagnostic("Groupstart was replaced by a new playback action.", "8e5cbbb5bf07")));
                    nextAnchor=command.GroupAnchor;
                    await CloseDecoder().ConfigureAwait(false);
                    paused=command.Name=="pause";origin=target;sent=realSent=0;anchor=0;eof=false;marker=true;lastMetadata=-SampleRate*5L;
                    Interlocked.Exchange(ref positionFrames,target);
                    if(!paused)RestartDecoder(target/(double)SampleRate);
                    Volatile.Write(ref status,paused?"paused":"starting");SignalMediaRemote();
                    command.Completion.TrySetResult(true);continue;
                }
                catch(Exception error){command.Completion.TrySetException(error);throw;}
            }
            if(paused||pending!=null)
            {
                // A slow receiver may hold a partly written frame for a while.
                // Keep accepting control commands, and never interleave another frame.
                if(pending!=null){await Task.WhenAny(pending,Task.Delay(15,token)).ConfigureAwait(false);}
                else if(!await commands.Reader.WaitToReadAsync(token).ConfigureAwait(false))break;
                continue;
            }
            if(anchor!=0)
            {
                if(rendered>0&&Status!="playing"){Volatile.Write(ref status,"playing");SignalMediaRemote();}
                if(rendered-lastMetadata>=SampleRate*5L)
                {
                    ScheduleRemoteMetadata(sequence,unchecked(anchorRtp+(uint)rendered),token);lastMetadata=rendered;
                }
                if(eof&&rendered>=realSent)break;
                if(eof||sent-rendered>=bufferedLeadFrames)
                {
                    await Task.Delay(8,token).ConfigureAwait(false);continue;
                }
            }
            var block=await BufferedFrame(pcm,token).ConfigureAwait(false);
            if(block.Frame==null)
            {
                if(anchor==0)throw new IOException(I18n.Diagnostic("The selected soundtrack does not contain any playable audio data.", "c7ede5811ae3"));
                eof=true;continue;
            }
            if(anchor==0)
            {
                anchorRtp=timestamp;
                if(nextAnchor!=null)
                {
                    var rendezvous=nextAnchor;nextAnchor=null;
                    anchor=await rendezvous.Anchor(ptp,(time,ct)=>BufferedAnchor(anchorRtp,1,time,ct),token).ConfigureAwait(false);
                }
                else anchor=await BeginBufferedAnchor(anchorRtp,token).ConfigureAwait(false);
            }
            if(!Permitted())break;
            byte[] data=Encode(block.Frame,sequence,timestamp,ssrc,nonce++,marker);
            if(data.Length+2>ushort.MaxValue)throw new IOException(I18n.Diagnostic("AirPlay audio package is too big.", "d6e1ed5bd069"));
            byte[] frame=new byte[data.Length+2];
            BinaryPrimitives.WriteUInt16BigEndian(frame,(ushort)frame.Length);data.CopyTo(frame,2);
            pendingGeneration=generation;pendingSamples=block.Samples;pendingBytes=block.SourceBytes;
            pending=output.WriteAsync(frame.AsMemory(),writeStop.Token).AsTask();
            sequence=unchecked((ushort)(sequence+1));timestamp=unchecked(timestamp+(uint)FramesPerPacket);
            marker=false;
        }
        }
        finally
        {
            nextAnchor?.Fail(new IOException(I18n.Diagnostic("AirPlay group launch was terminated before the time anchor.", "ff823bb7dc83")));
            await writeStop.CancelAsync().ConfigureAwait(false);
            if(pending!=null)await pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}