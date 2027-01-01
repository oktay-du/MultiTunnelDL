namespace MultiTunnelDL.Core;

internal sealed record SavedRadioClip(string Id,string Name,long Bytes);

public sealed partial class Engine
{
    internal async Task<SavedRadioClip> SaveRadioClip(string source,string station,string route,BroadcastSink sink,CancellationToken token)
    {
        TvLibrary.Require();
        string profile=Storage.Root;
        var clip=await Task.Run(sink.RadioBuffer.Snapshot,token).ConfigureAwait(false);
        return await SaveRadioClip(profile,source,station,route,clip,token).ConfigureAwait(false);
    }
    internal async Task<SavedRadioClip> SaveRadioClip(string profile,string source,string station,string route,RadioClip clip,CancellationToken token)
    {
        TvLibrary.Require(profile);
        var line=TvLibrary.Station(source,station);
        if(!line.Radio || string.IsNullOrWhiteSpace(route) || route==DirectRoute ||
            !TvLibrary.PublicMedia(line.Url,out var address))
            throw new FormatException(I18n.Diagnostic("Select a running radio station with protected route.", "6834e1935af6"));
        string folder,ffmpeg;
        lock(gate){folder=state.Settings.Folder;ffmpeg=state.Settings.HlsFfmpegPath;}
        folder=LocalShareFiles.ValidateLocalOutputDirectory(folder);
        if(!Directory.Exists(folder))throw new IOException(I18n.Diagnostic("The download folder is not available.", "0cf7fc058482"));
        if(new DriveInfo(Path.GetPathRoot(folder)!).AvailableFreeSpace<clip.Bytes.LongLength)
            throw new IOException(I18n.Diagnostic("The download drive lacks memory for the radio section.", "9b8fa527ae9f"));
        string id=Guid.NewGuid().ToString("N")[..12];
        string staging=Path.Combine(folder,$".dna-{id}.part");
        string label=SanitizeFileName(TvLibrary.Title(line.Name,60)+" - "+
            (clip.Title==""?"Radio":TvLibrary.Title(clip.Title,90))+" - Section "+clip.From.ToLocalTime().ToString("yyyy-MM-dd HH-mm-ss"));
        string? saved=null;
        bool ownsStaging=false;
        try
        {
            TvLibrary.Require(profile);
            await using(var output=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))
            {
                ownsStaging=true;
                await output.WriteAsync(clip.Bytes,token).ConfigureAwait(false);
            }
            var end=clip.Until<=clip.From?clip.From.AddMilliseconds(1):clip.Until;
            var recording=new BroadcastRecording(source,station,label,route,clip.From,end,true,Language:line.Language,RadioClip:true);
            var verification=await MediaMuxer.VerifyRecording(staging,clip.Extension,ffmpeg,recording,null,null,token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            lock(gate)
            {
                TvLibrary.Require(profile);
                token.ThrowIfCancellationRequested();
                saved=FinishDownload(staging,folder,label+verification.Format,"rename");
                ownsStaging=false;
                var job=new DownloadItem(id,address.AbsoluteUri,address.IdnHost)
                {
                    Kind="hls",Recording=recording,RequiredRoute=route,ContentCategory=ContentCategories.Music,
                    SearchSource="Radio-Puffer",Bytes=clip.Bytes.LongLength,Total=clip.Bytes.LongLength,Status="Finished",File=saved,
                    OwnedOutput=true,CompletedAt=DateTimeOffset.UtcNow,BroadcastCaptureStarted=clip.From,
                    BroadcastCaptureEnded=end,RadioTitles=clip.Titles,BroadcastVerification=verification
                };
                var priorEvents=state.TaskEvents.ToArray();
                long sequence=state.TaskEventSequence;
                state.Jobs.Add(job);
                TaskEvent(job,"created");TaskEvent(job,"finished");
                try{Storage.Save(state);}
                catch(Exception error)
                {
                    state.Jobs.Remove(job);
                    state.TaskEvents.Clear();state.TaskEvents.AddRange(priorEvents);state.TaskEventSequence=sequence;
                    throw new IOException(I18n.Diagnostic("The radio clipping was called “", "c8ddaa535968")+Path.GetFileName(saved)+"“ Saved. The download history could not be updated.",error);
                }
                return new(id,Path.GetFileName(saved),job.Bytes);
            }
        }
        finally
        {
            if(ownsStaging)File.Delete(staging);
        }
    }
}
