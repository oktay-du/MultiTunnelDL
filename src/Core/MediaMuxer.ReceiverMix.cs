using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;

namespace MultiTunnelDL.Core;

internal static partial class MediaMuxer
{
    private static ProcessStartInfo MixProcess(string executable,string main,string description,int relativeDelay,AudioMetadata? metadata,
        string output,bool streaming,TvDescriptionMixSettings mix)
    {
        string path=LocalExecutable(executable);
        if(path.Length==0)throw new FormatException(I18n.Diagnostic("For audio description with separate main tone, select FFmpeg first.", "df7ce70f6c32"));
        var info=new ProcessStartInfo(path)
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=streaming,
            WorkingDirectory=Path.GetDirectoryName(path)!
        };
        void Add(params string[] arguments){foreach(string argument in arguments)info.ArgumentList.Add(argument);}
        Add("-hide_banner","-nostdin","-loglevel","error","-xerror","-n");
        foreach(string input in new[]{main,description})
        {
            Add("-protocol_whitelist","file,pipe","-format_whitelist","mov","-probesize","262144","-analyzeduration","1000000");
            if(streaming)Add("-thread_queue_size","256");
            Add("-i",input);
        }
        Add("-filter_complex",TvDescriptionMix.Graph("0:a:0","1:a:0","mixed",mix,relativeDelay),"-map","[mixed]","-c:a","aac","-b:a","192k","-ar","48000","-ac","2");
        AddAudioMetadata(info,metadata,true);
        if(streaming)Add("-movflags","+empty_moov+default_base_moof+frag_keyframe","-frag_duration","250000","-f","mp4","pipe:1");
        else Add("-movflags","+faststart","-f","mp4",output);
        return info;
    }

    internal static async Task MixDescription(string executable,string main,string description,string output,int relativeDelay,
        AudioMetadata? metadata,CancellationToken token,TvDescriptionMixSettings? mix=null)
    {
        var drive=new DriveInfo(Path.GetPathRoot(Path.GetFullPath(output))!);
        if(drive.AvailableFreeSpace<new FileInfo(main).Length+new FileInfo(description).Length)
            throw new IOException(I18n.Diagnostic("Too little memory for audio description.", "886007b08cd6"));
        _=await ReadMp4Signature(main,false,token).ConfigureAwait(false);
        _=await ReadMp4Signature(description,false,token).ConfigureAwait(false);
        var info=MixProcess(executable,main,description,relativeDelay,metadata,output,false,mix??TvDescriptionMix.Snapshot());
        await RunFfmpeg(info,output,token,"The audio description could not be mixed").ConfigureAwait(false);
        _=await ReadMp4Signature(output,false,token).ConfigureAwait(false);
    }

    // The helper receives two private local pipes and publishes encoded
    // audio on stdout. No source URL, socket or network access is supplied.
    internal static async Task StreamDescription(string executable,BroadcastPipe main,BroadcastPipe description,Stream output,
        int relativeDelay,AudioMetadata? metadata,CancellationToken token,TvDescriptionMixSettings? mix=null)
    {
        string id="mtdl-audiomix-"+Guid.NewGuid().ToString("N");
        OfflineTestGuard.RequireLive();
        using var mainPipe=new NamedPipeServerStream(id+"-main",PipeDirection.Out,1,PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        OfflineTestGuard.RequireLive();
        using var descriptionPipe=new NamedPipeServerStream(id+"-description",PipeDirection.Out,1,PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        string prefix=@"\\.\pipe\";
        var info=MixProcess(executable,prefix+id+"-main",prefix+id+"-description",relativeDelay,metadata,"",true,mix??TvDescriptionMix.Snapshot());
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        using var process=new Process{StartInfo=info};
        OfflineTestGuard.RequireLive();
        try{process.Start();}
        catch(System.ComponentModel.Win32Exception error){throw new IOException(I18n.Diagnostic("The local audio mixer could not be started.", "51091169eb22"),error);}
        var ct=stop.Token;
        using var abort=ct.Register(()=>{main.Interrupt();description.Interrupt();});
        var stderr=process.StandardError.BaseStream.CopyToAsync(Stream.Null,ct);
        async Task Pump(NamedPipeServerStream pipe,BroadcastPipe source)
        {
            try
            {
                using(var connect=CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    connect.CancelAfter(TimeSpan.FromSeconds(15));
                    await pipe.WaitForConnectionAsync(connect.Token).ConfigureAwait(false);
                }
                await source.CopyToAsync(pipe,65536,ct).ConfigureAwait(false);
                await pipe.FlushAsync(ct).ConfigureAwait(false);
            }
            catch{await stop.CancelAsync().ConfigureAwait(false);throw;}
            finally{pipe.Dispose();}
        }
        long published=0;
        async Task ReadOutput()
        {
            try
            {
                byte[] buffer=new byte[65536];
                while(true)
                {
                    int count=await process.StandardOutput.BaseStream.ReadAsync(buffer,ct).ConfigureAwait(false);
                    if(count==0)break;
                    await output.WriteAsync(buffer.AsMemory(0,count),ct).ConfigureAwait(false);
                    published+=count;
                }
            }
            catch{await stop.CancelAsync().ConfigureAwait(false);throw;}
        }
        Task a=Task.Run(()=>Pump(mainPipe,main),CancellationToken.None);
        Task b=Task.Run(()=>Pump(descriptionPipe,description),CancellationToken.None);
        Task read=ReadOutput();
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            if(process.ExitCode!=0){await stop.CancelAsync().ConfigureAwait(false);throw new IOException($"{I18n.Diagnostic("Audio mixer has been terminated (code)", "c455b0019f2f")} {process.ExitCode}).");}
            await Task.WhenAll(a,b,read,stderr).WaitAsync(TimeSpan.FromSeconds(15),ct).ConfigureAwait(false);
            if(published==0)throw new IOException(I18n.Diagnostic("The audio mixer did not output any soundtrack.", "463f98a92bc3"));
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            if(!process.HasExited)
            {
                try{process.Kill();}
                catch(Exception error) when(error is InvalidOperationException or System.ComponentModel.Win32Exception){}
                using var finish=new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await process.WaitForExitAsync(finish.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
            mainPipe.Dispose();descriptionPipe.Dispose();
            await Task.WhenAll(a,b,read,stderr).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}