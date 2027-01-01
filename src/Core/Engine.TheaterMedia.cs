namespace MultiTunnelDL.Core;

public sealed record TheaterPreparationView(string Service,string Revision,string Title,string Mode,string Profile,
    string Stage,long Bytes,long? EstimatedBytes,string? Encoder,DateTimeOffset Started);
public sealed record TheaterPreparationCancel(string Service,string Revision,bool Confirm);

public sealed partial class Engine
{
    private sealed record TheaterInspectionEntry(string Profile,string File,long Modified,long Bytes,string Sample,
        string Ffmpeg,TheaterMediaInspection Inspection,DateTimeOffset Until);
    private readonly Dictionary<string,TheaterInspectionEntry> theaterInspections=[];
    private sealed class TheaterPreparation(TheaterPreparationView view,CancellationTokenSource cancellation)
    {
        internal TheaterPreparationView View=view;
        internal readonly CancellationTokenSource Cancellation=cancellation;
        internal Task? Stopping;
    }
    private readonly Dictionary<string,TheaterPreparation> theaterPreparations=new(StringComparer.OrdinalIgnoreCase);

    public TheaterPreparationView[] TheaterPreparations()
    {
        TvLibrary.Require();
        lock(gate)return theaterPreparations.Values.Select(preparation=>preparation.View).ToArray();
    }
    public async Task<bool> CancelTheaterPreparation(TheaterPreparationCancel request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the media preparation first to stop.", "f93b86aa91bb"));
        Task cancellation;
        lock(gate)
        {
            TvLibrary.Require();
            if(!theaterPreparations.TryGetValue(request.Service,out var found) || found.View.Revision!=request.Revision)
                throw new FormatException(I18n.Diagnostic("The media preparation has already been changed.", "40ce93a428b1"));
            found.View=found.View with{Stage="cancelling"};
            cancellation=found.Stopping??=found.Cancellation.CancelAsync();
        }
        await cancellation.ConfigureAwait(false);
        return true;
    }

    private string TheaterMediaFile(string id)
    {
        if(string.IsNullOrWhiteSpace(id) || id.Length>192)throw new FormatException(I18n.Diagnostic("Choose a finished media job.", "22ea791a3ffc"));
        string path=id.StartsWith("file-",StringComparison.Ordinal)?TheaterCatalog.PlaybackFile(id):CompletedMediaJob(id).File;
        _=TheaterMediaFiles.Mime(path);
        return LocalShareFiles.ValidatePath(path);
    }
    public async Task<TheaterMediaInspection> InspectTheaterMedia(string id,CancellationToken token)
    {
        string file,root,ffmpeg;
        lock(gate)
        {
            TvLibrary.Require();
            root=Storage.Root;file=TheaterMediaFile(id);ffmpeg=state.Settings.HlsFfmpegPath;
        }
        using var input=LocalShareFiles.Open(file,true);
        long modified=File.GetLastWriteTimeUtc(input.Name).Ticks,bytes=input.Length;
        if(bytes<=0)throw new FormatException(I18n.Diagnostic("The media file is empty.", "d9ab83cbcb71"));
        string sample=LocalShareFiles.SampleSha256(input),mime=TheaterMediaFiles.Mime(file);
        MediaMuxer.TheaterProbe? probe=null;
        string? problem=null;
        try{probe=await MediaMuxer.InspectTheaterFile(ffmpeg,file,token).ConfigureAwait(false);}
        catch(Exception error) when(error is IOException or FormatException or UnauthorizedAccessException or
            System.Text.Json.JsonException or InvalidOperationException)
        {problem="The file could not be read with the existing media check.";}
        token.ThrowIfCancellationRequested();
        if(probe==null && problem==null)problem="FFprobe for the examination of actual media formats.";
        if(mime=="audio/ogg" && probe?.Streams.Any(stream=>stream.Kind=="video" && !stream.AttachedPicture)==true)mime="video/ogg";
        lock(gate)
        {
            TvLibrary.Require(root);
            if(TheaterMediaFile(id)!=file || File.GetLastWriteTimeUtc(file).Ticks!=modified ||
                input.Length!=bytes || LocalShareFiles.SampleSha256(input)!=sample || state.Settings.HlsFfmpegPath!=ffmpeg)
                throw new IOException(I18n.Diagnostic("File or media helpers were changed during the exam.", "551a8d418da7"));
            string revision=Guid.NewGuid().ToString("N");
            var result=new TheaterMediaInspection(id,Path.GetFileName(file),mime,bytes,revision,probe!=null,
                probe?.Container,probe?.Seconds,probe?.Streams??[],probe?.CanConvert==true,problem,probe?.Bitrate,probe?.Tags);
            var now=DateTimeOffset.UtcNow;
            foreach(string key in theaterInspections.Where(pair=>pair.Value.Until<=now).Select(pair=>pair.Key).ToArray())
                theaterInspections.Remove(key);
            if(theaterInspections.Count>=24)theaterInspections.Remove(theaterInspections.MinBy(pair=>pair.Value.Until).Key);
            theaterInspections[revision]=new(root,file,modified,bytes,sample,ffmpeg,result,now.AddMinutes(20));
            return result;
        }
    }
    private TheaterInspectionEntry? TheaterInspection(TheaterLocalMedia media,string? revision)
    {
        if(revision==null)return null;
        if(!theaterInspections.TryGetValue(revision,out var result) || result.Until<=DateTimeOffset.UtcNow ||
            result.Profile!=Storage.Root || result.Inspection.Id!=media.Id || result.File!=media.File ||
            result.Bytes!=media.Bytes || result.Modified!=media.Modified || result.Ffmpeg!=state.Settings.HlsFfmpegPath)
            throw new FormatException(I18n.Diagnostic("Re-check the media formats of the current file.", "13248fdd8258"));
        using var input=LocalShareFiles.Open(media.File,true);
        if(input.Length!=result.Bytes || LocalShareFiles.SampleSha256(input)!=result.Sample)
            throw new IOException(I18n.Diagnostic("The media file has been changed since the format check.", "4a2ddc44d360"));
        return result;
    }
}
