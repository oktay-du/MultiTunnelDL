using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record BroadcastScheduleRequest(string Source,string Station,string Route,DateTimeOffset Start,DateTimeOffset End,
    string? Title=null,string? Track=null,string? Revision=null,bool Confirm=false,DateTimeOffset? ProgrammeStart=null,
    bool CaptureSubtitles=false,string? SubtitleLanguage=null,string? AudioName=null,bool RequireAudioDescription=false,bool RequireHearingImpaired=false,
    bool ContinueAfterInterruption=false,TvEmbeddedRecordingSelection? StreamSelection=null);
public sealed record BroadcastScheduleReview(string Revision,string Source,string Station,string Name,DateTimeOffset Start,
    DateTimeOffset End,bool LocalTuner,bool CanSchedule,string[] Conflicts,TvProgramme? Programme=null,
    bool CaptureSubtitles=false,string? SubtitleLanguage=null,string? AudioName=null,bool RequireAudioDescription=false,bool RequireHearingImpaired=false,
    bool ContinueAfterInterruption=false,TvEmbeddedRecordingSelection? StreamSelection=null);
public sealed record BroadcastTaskView(string Id,string Title,string Status,DateTimeOffset Start,DateTimeOffset End,bool Radio,
    bool LocalTuner,DateTimeOffset? CapturedFrom,DateTimeOffset? CapturedUntil,long PacketGaps,int TitleMarkers,long Bytes,string Revision,
    bool PartialSaved=false,bool CanSavePartial=false,DateTimeOffset? RetentionUntil=null,string? Language=null,
    RecordingMediaVerification? Verification=null,bool RadioClip=false,bool ExpectedFeatures=false,
    bool? ExpectedFeaturesVerified=null,bool IncompleteProgramme=false,string? LiveSubtitleStatus=null,int? LiveSubtitleGaps=null,
    string? CaptureClock=null,string? AudioName=null,bool RequireAudioDescription=false,bool RequireHearingImpaired=false,
    string? ContinuationOf=null,int PartNumber=1,double? GapSeconds=null,string? GapEvidence=null,bool CanContinue=false,
    bool ContinueAfterInterruption=false,string? Interruption=null,TvEmbeddedRecordingSelection? StreamSelection=null);
public sealed record BroadcastPartialReview(string Id,string Name,long Bytes,bool SeparateTracks,string Revision);
public sealed record BroadcastPartialReceipt(string Id,string Name,long Bytes,bool Incomplete);

public sealed partial class Engine
{
    private static string BroadcastRevision<T>(T value)=>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value,Storage.Json)));

    public static BroadcastScheduleReview PreviewBroadcastSchedule(BroadcastScheduleRequest request)
    {
        TvLibrary.Require();
        return ReviewBroadcastSchedule(Storage.Read(),request);
    }

    private static BroadcastScheduleReview ReviewBroadcastSchedule(State state,BroadcastScheduleRequest request)
    {
        TvLibrary.Require();
        if(string.IsNullOrWhiteSpace(request.Source) || string.IsNullOrWhiteSpace(request.Station) ||
            string.IsNullOrWhiteSpace(request.Route) || request.Route==DirectRoute ||
            request.End<=DateTimeOffset.UtcNow || request.End<=request.Start || request.End-request.Start>TimeSpan.FromDays(1) ||
            request.Start>DateTimeOffset.UtcNow.AddDays(60))
            throw new FormatException(I18n.Diagnostic("Check transmitter, recording time and connection.", "5e466dcba69c"));
        string? track=TvLibrary.RecordingTrack(request.Route,request.Track,request.StreamSelection!=null);
        string? audioName=Hls.AudioName(request.AudioName);
        string subtitleLanguage=TvLibrary.Code(request.SubtitleLanguage);
        if(!string.IsNullOrWhiteSpace(request.SubtitleLanguage) && subtitleLanguage=="")
            throw new FormatException(I18n.Diagnostic("Select a valid subtitle language.", "aee11eb5d6b8"));
        bool captureSubtitles=request.CaptureSubtitles || subtitleLanguage!="";
        var station=TvLibrary.Station(request.Source,request.Station);
        var streamSelection=TvLibrary.RecordingStreams(request.StreamSelection,audioName,station.Radio);
        bool requireDescription=request.RequireAudioDescription||streamSelection?.DescriptionPids is {Length:>0};
        TvProgramme? programme=null;
        if(request.ProgrammeStart is {} start)
        {
            var matches=TvLibrary.Programme(request.Source,request.Station).Where(p=>p.Start==start).Take(2).ToArray();
            if(matches.Length!=1 || request.Start>matches[0].Start || request.End<matches[0].End)
                throw new FormatException(I18n.Diagnostic("The receiving window shall contain the selected consignment in its entirety.", "9dc755ad60ee"));
            programme=matches[0];
            if(programme is {ConflictCount:>0,ConflictResolved:false})
                throw new FormatException(I18n.Diagnostic("First, select one of the conflicting EPG program variants.", "91f13c43e29b"));
        }
        bool local=request.Route==TunerConfig.Route;
        if(local && audioName!=null)throw new FormatException(I18n.Diagnostic("The named HLS audio track belongs to an Internet station.", "8ab5f7f0eed0"));
        TunerTarget? tuner=null;
        Uri address;
        if(local){tuner=TvLibrary.TunerEndpoint(request.Source,request.Station);address=tuner.Address;}
        else if(!TvLibrary.PublicMedia(station.Url,out address))
            throw new FormatException(I18n.Diagnostic("A suitable receiving connection is required for this transmitter.", "5873f2e43526"));
        var conflicts=state.Jobs.Where(j=>j.Recording is {} rec &&
            (rec.Station==station.Id && rec.Start==request.Start && rec.Track==track && rec.AudioName==audioName &&
             rec.StreamSelection?.Identity==streamSelection?.Identity ||
             j.Status is not ("Error" or "Finished") &&
             RecordingManager.Conflicts(rec,station.Id,track,request.Start,request.End,audioName,streamSelection)))
            .Select(j=>j.Id).Concat(RecordingManager.CapacityConflicts(state,request.Source,tuner?.Device.ToString(),request.Start,request.End))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var cached=TvLibrary.CachedBroadcast(Storage.Root,request.Source);
        string revision=BroadcastRevision(new
        {
            Profile=Storage.Root,request.Source,request.Station,request.Route,Start=request.Start.UtcTicks,End=request.End.UtcTicks,
            Title=TvLibrary.Title(request.Title,90),Track=track,Address=address.AbsoluteUri,Tuner=tuner?.Stamp,
            SourceUpdated=cached?.Updated,Conflicts=conflicts,Programme=programme,CaptureSubtitles=captureSubtitles,
            SubtitleLanguage=subtitleLanguage,AudioName=audioName,RequireAudioDescription=requireDescription,request.RequireHearingImpaired,
            request.ContinueAfterInterruption,StreamSelection=streamSelection
        });
        return new(revision,request.Source,station.Id,station.Name,request.Start,request.End,local,conflicts.Length==0,conflicts,programme,
            captureSubtitles,subtitleLanguage==""?null:subtitleLanguage,audioName,requireDescription,request.RequireHearingImpaired,
            request.ContinueAfterInterruption,streamSelection);
    }

    public object ScheduleReviewedBroadcast(BroadcastScheduleRequest request)
    {
        lock(gate)
        {
            var review=ReviewBroadcastSchedule(state,request);
            if(!request.Confirm || request.Revision!=review.Revision)
                throw new FormatException(I18n.Diagnostic("Re-examine and explicitly confirm recording preview.", "4522b633b4b8"));
            if(!review.CanSchedule)throw new FormatException(I18n.Diagnostic("The receptacle overlaps with an existing application.", "46695d8f6d6b"));
            return ScheduleRecording(request.Source,request.Station,request.Route,request.Start,request.End,
                request.Title??review.Programme?.Title,null,TvLibrary.RecordingTrack(request.Route,request.Track,review.StreamSelection!=null),review.Programme,
                review.CaptureSubtitles,review.SubtitleLanguage,review.AudioName,review.RequireAudioDescription,review.RequireHearingImpaired,
                review.ContinueAfterInterruption,review.StreamSelection);
        }
    }

    private static BroadcastTaskView BroadcastTask(DownloadItem job)
    {
        var rec=job.Recording??throw new FormatException(I18n.Diagnostic("The job is not a recording.", "25e5c741b946"));
        string revision=BroadcastRevision(new{Profile=Storage.Root,job.Id,job.Status,rec.Source,rec.Station,rec.Start,rec.End,rec.Route,rec.StreamSelection});
        return new(job.Id,rec.Label,job.Status,rec.Start,rec.End,rec.Radio,rec.Route==TunerConfig.Route,
            job.BroadcastCaptureStarted,job.BroadcastCaptureEnded,job.BroadcastPacketGaps,job.RadioTitles?.Length??0,job.Bytes,revision,
            job.BroadcastPartialSaved,job.Status is "Paused" or "Error" && HasRecordingPartial(job,job.File),
            rec.RetentionDays>0?job.CompletedAt?.AddDays(Math.Clamp(rec.RetentionDays,1,3650)):null,rec.Language,job.BroadcastVerification,rec.RadioClip,
            rec.Track!=null || rec.StreamSelection!=null || rec.ExpectSubtitles || !string.IsNullOrWhiteSpace(rec.ExpectedSubtitleLanguage) ||
            rec.ExpectAudioDescription || rec.ExpectHearingImpaired,
            ExpectedRecordingFeatures(job),
            rec.ProgrammeStart is {} start && job.BroadcastCaptureStarted is {} first && first>start.AddSeconds(5) ||
            rec.ProgrammeEnd is {} end && job.BroadcastCaptureEnded is {} last && last<end.AddSeconds(-5),
            job.HlsMedia?.LiveSubtitleStatus??job.DashMedia?.LiveSubtitleStatus,
            job.HlsMedia?.LiveSubtitleGaps??job.DashMedia?.LiveSubtitleGaps,
            job.BroadcastCaptureClock??job.HlsMedia?.CaptureClock??job.DashMedia?.CaptureClock,rec.AudioName,
            rec.ExpectAudioDescription,rec.ExpectHearingImpaired,rec.ContinuationOf,rec.PartNumber,
            rec.PreviousCapturedUntil is {} previous && job.BroadcastCaptureStarted is {} resumed?
                Math.Max(0,(resumed-previous).TotalSeconds):null,
            rec.PreviousCapturedUntil!=null && job.BroadcastCaptureStarted!=null?
                rec.PreviousCaptureClock=="programme-date-time" && job.BroadcastCaptureClock=="programme-date-time"?
                    "programme-date-time":"elapsed":null,
            CanContinueRecording(job,DateTimeOffset.UtcNow),rec.ContinueAfterInterruption,job.BroadcastInterruption,rec.StreamSelection);
    }
    public BroadcastTaskView[] BroadcastTasks()
    {
        lock(gate)return state.Jobs.Where(j=>j.Recording!=null).Select(BroadcastTask).OrderByDescending(j=>j.Start).ToArray();
    }
    public static BroadcastTaskView[] SavedBroadcastTasks()
    {
        TvLibrary.Require();
        return Storage.Read().Jobs.Where(j=>j.Recording!=null).Select(BroadcastTask).OrderByDescending(j=>j.Start).ToArray();
    }
    public static RadioTitleMarker[] SavedBroadcastTitles(string id)
    {
        TvLibrary.Require();
        var task=Storage.Read().Jobs.FirstOrDefault(j=>j.Id==id && j.Recording is {Radio:true})??
            throw new FormatException(I18n.Diagnostic("Radio recording not found.", "c1458807a220"));
        return task.RadioTitles??[];
    }
    public RadioTitleMarker[] BroadcastTitles(string id)
    {
        lock(gate)return state.Jobs.FirstOrDefault(j=>j.Id==id && j.Recording is {Radio:true})?.RadioTitles?.ToArray()??[];
    }
    public object StopReviewedBroadcast(string id,string revision)
    {
        lock(gate)
        {
            var job=state.Jobs.FirstOrDefault(j=>j.Id==id && j.Recording!=null)??throw new FormatException(I18n.Diagnostic("Recording not found.", "edbdcec98d86"));
            if(BroadcastTask(job).Revision!=revision || job.Status is not ("Waiting" or "Downloading"))
                throw new FormatException(I18n.Diagnostic("Recording has changed. Please check the status again.", "636465e17f06"));
            return JobAction(id,"pause");
        }
    }

    public BroadcastPartialReview ReviewBroadcastPartial(string id)
    {
        lock(gate)return ReviewPartial(state.Jobs.FirstOrDefault(j=>j.Id==id)??throw new FormatException(I18n.Diagnostic("Recording not found.", "edbdcec98d86")));
    }
    public static BroadcastPartialReview SavedBroadcastPartial(string id)
    {
        TvLibrary.Require();
        return ReviewPartial(Storage.Read().Jobs.FirstOrDefault(j=>j.Id==id)??throw new FormatException(I18n.Diagnostic("Recording not found.", "edbdcec98d86")));
    }
    private static BroadcastPartialReview ReviewPartial(DownloadItem job)
    {
        TvLibrary.Require();
        if(job.Recording is not {} rec || job.Status is not ("Paused" or "Error") || !HasRecordingPartial(job,job.File))
            throw new FormatException(I18n.Diagnostic("There is no completed partial recording for securing.", "3bf827a3aad4"));
        string path=job.File;
        bool folder=Directory.Exists(path);
        string name=SanitizeFileName(rec.Label[..Math.Min(120,rec.Label.Length)]+" (Teilaufnahme)")+(folder?"":PartialExtension(path,rec.Radio));
        long bytes=RecordingPartialBytes(path);
        long Stamp(string file)=>File.Exists(file)?File.GetLastWriteTimeUtc(file).Ticks:0;
        string revision=BroadcastRevision(new{Profile=Storage.Root,job.Id,job.Status,Path=path,Name=name,Bytes=bytes,
            Video=folder?Stamp(System.IO.Path.Combine(path,"video.track")):Stamp(path),
            Audio=folder?Stamp(System.IO.Path.Combine(path,"audio.track")):0});
        return new(job.Id,name,bytes,folder,revision);
    }
    private static string PartialExtension(string path,bool radio)
    {
        using var input=LocalShareFiles.Open(path,true);
        byte[] head=new byte[1024];
        int size=input.ReadAtLeast(head,head.Length,throwOnEndOfStream:false);
        if(size>=4 && head.AsSpan(0,4).SequenceEqual("OggS"u8))return ".ogg";
        if(size>=4 && head.AsSpan(0,4).SequenceEqual("fLaC"u8))return ".flac";
        if(size>=12 && (head.AsSpan(0,4).SequenceEqual("RIFF"u8) || head.AsSpan(0,4).SequenceEqual("RF64"u8)) &&
            head.AsSpan(8,4).SequenceEqual("WAVE"u8))return ".wav";
        if(size>=4 && head.AsSpan(0,4).SequenceEqual(new byte[]{0x1a,0x45,0xdf,0xa3}))return ".mkv";
        if(size>=8 && (head.AsSpan(4,4).SequenceEqual("ftyp"u8) || head.AsSpan(4,4).SequenceEqual("styp"u8) ||
            head.AsSpan(4,4).SequenceEqual("moof"u8)))return radio?".m4a":".mp4";
        if(TransportStreamSignal.HasPacketLayout(head.AsSpan(0,size))||
            size>=189&&head[0]==0x47&&head[188]==0x47)return ".ts";
        if(size>=3 && head.AsSpan(0,3).SequenceEqual("ID3"u8))return ".mp3";
        if(size>=2 && head[0]==0xff && (head[1]&0xf6)==0xf0)return ".aac";
        if(size>=2 && head[0]==0xff && (head[1]&0xe0)==0xe0)return ".mp3";
        return ".partial";
    }
    public BroadcastPartialReceipt SaveBroadcastPartial(string id,string revision)
    {
        lock(gate)
        {
            var job=state.Jobs.FirstOrDefault(j=>j.Id==id)??throw new FormatException(I18n.Diagnostic("Recording not found.", "edbdcec98d86"));
            if(running.ContainsKey(id))throw new FormatException(I18n.Diagnostic("Stop the recording first.", "1873f427c93f"));
            var review=ReviewPartial(job);
            if(review.Revision!=revision)throw new FormatException(I18n.Diagnostic("The partial recording has changed. Preview open again.", "1c44461c4365"));
            string staging=job.File;
            string folder=LocalShareFiles.ValidateLocalOutputDirectory(System.IO.Path.GetDirectoryName(staging)!);
            string destination=FinishDownload(staging,folder,review.Name,"rename");
            var old=(job.File,job.Bytes,job.Error,job.BroadcastPartialSaved);
            job.File=destination;job.Bytes=review.Bytes;job.BroadcastPartialSaved=true;
            job.Error="Partial recording under own name.";
            try{Storage.Save(state);}
            catch
            {
                (job.File,job.Bytes,job.Error,job.BroadcastPartialSaved)=old;
                if(review.SeparateTracks)Directory.Move(destination,staging);else File.Move(destination,staging);
                throw;
            }
            return new(id,System.IO.Path.GetFileName(destination),review.Bytes,true);
        }
    }
}
