using System.Diagnostics;
using System.Globalization;

namespace MultiTunnelDL.Core;

// Local audio only. The library keeps the approved file open until playback
// completes or the track is revoked, including across decoder startup.
internal sealed record MpdPlaybackSource(string Path,IDisposable Lease,CancellationToken Revoked);

internal static class MpdLibraryPlayback
{
    private const int Rate=48000;
    private const int FrameBytes=4;
    private const int ChunkBytes=Rate*FrameBytes/50;

    private static ProcessStartInfo Decoder(string executable,string path,long position)
    {
        var info=new ProcessStartInfo(executable)
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,
            RedirectStandardError=true,WorkingDirectory=Path.GetDirectoryName(executable)!
        };
        void Add(params string[] values){foreach(string value in values)info.ArgumentList.Add(value);}
        Add("-hide_banner","-nostdin","-loglevel","error","-protocol_whitelist","file,pipe",
            "-format_whitelist","mov,aac,mp3,flac,ogg,wav,asf,aiff,matroska,webm,ac3,eac3");
        if(position>0)Add("-ss",(position/1000d).ToString("0.000",CultureInfo.InvariantCulture));
        Add("-i",path,"-map","0:a:0","-vn","-sn","-dn","-ar",Rate.ToString(CultureInfo.InvariantCulture),
            "-ac","2","-c:a","pcm_s16le","-f","s16le","pipe:1");
        return info;
    }

    internal static async Task Play(string ffmpeg,MpdPlaybackSource source,long position,
        Func<(bool Paused,int Volume)> options,Action<long> progress,CancellationToken owner)
    {
        using var lease=source.Lease;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(owner,source.Revoked);
        var token=stop.Token;
        token.ThrowIfCancellationRequested();
        using var job=ManagedHelperProcess.CreateJob();
        using var decoder=ManagedHelperProcess.Start(Decoder(ffmpeg,source.Path,position),
            "The local audio file could not be opened.",job);
        var stderr=decoder.StandardError.BaseStream.CopyToAsync(Stream.Null,token);
        using var output=new SnapcastWaveOutput(new("pcm",Rate,2,16));
        long frames=0;
        bool started=false,eof=false;
        byte[] buffer=new byte[ChunkBytes];
        try
        {
            while(true)
            {
                token.ThrowIfCancellationRequested();
                var setting=options();
                long queued=output.QueuedFrames();
                progress(position+(frames-queued)*1000/Rate);
                if(setting.Paused)
                {
                    if(started){output.Pause();started=false;}
                    await Task.Delay(20,token).ConfigureAwait(false);
                    continue;
                }
                if(!started&&queued>0&&(eof||queued>=Rate/20))
                {output.Start();started=true;}
                if(eof&&queued==0)break;
                if(eof||queued>=Rate/10)
                {
                    await Task.Delay(10,token).ConfigureAwait(false);
                    continue;
                }
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                int length=await decoder.StandardOutput.BaseStream.ReadAtLeastAsync(buffer,buffer.Length,false,timeout.Token).ConfigureAwait(false);
                if(length==0){eof=true;continue;}
                if(length%FrameBytes!=0)throw new IOException(I18n.Diagnostic("The audio decoder provided an incomplete PCM frame.", "f6ee354cf281"));
                output.Queue(buffer.AsSpan(0,length).ToArray(),options().Volume,false);
                frames+=length/FrameBytes;
            }
            using var exit=CancellationTokenSource.CreateLinkedTokenSource(token);
            exit.CancelAfter(TimeSpan.FromSeconds(5));
            await decoder.WaitForExitAsync(exit.Token).ConfigureAwait(false);
            if(decoder.ExitCode!=0||frames==0)throw new IOException(I18n.Diagnostic("The audio file could not be decoded.", "c46f04fb0293"));
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            if(!decoder.HasExited)job.Dispose();
            await stderr.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}
