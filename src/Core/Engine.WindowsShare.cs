namespace MultiTunnelDL.Core;

public sealed record WindowsShareRequest(string[]? Items=null,string[]? Paths=null,string? Text=null,
    string? Revision=null,bool Confirm=false);
public sealed record WindowsShareFile(string Id,string Name,long Bytes);
public sealed record WindowsShareReview(string Revision,WindowsShareFile[] Files,int TextLength,long Bytes);
public sealed record WindowsShareReceipt(bool Submitted);
internal sealed record WindowsShareLaunch(string Profile,WindowsShareRequest Request);

public sealed partial class Engine
{
    private sealed record WindowsShareSelection(string Id,string Path,long Bytes,long Modified,string Sample);
    internal event Action<WindowsShareLaunch>? WindowsShareRequested;

    private static (WindowsShareReview Review,WindowsShareSelection[] Files) ReviewWindowsShare(State state,WindowsShareRequest request)
    {
        TvLibrary.Require();
        var ids=request.Items??[];
        var paths=request.Paths??[];
        string text=request.Text??"";
        if(ids.Length+paths.Length>32 || (ids.Length+paths.Length==0 && string.IsNullOrWhiteSpace(text)) ||
            text.Length>8192 || text.Contains('\0') ||
            ids.Any(id=>string.IsNullOrWhiteSpace(id) || id.Length>192) ||
            ids.Distinct(StringComparer.Ordinal).Count()!=ids.Length ||
            paths.Any(path=>string.IsNullOrWhiteSpace(path)))
            throw new FormatException(I18n.Diagnostic("Select up to 32 files or a text with a maximum of 8192 characters.", "cb7ddd7fe771"));
        var catalog=TheaterCatalog.Snapshot();
        var candidates=new List<(string Id,string Path)>();
        foreach(string id in ids)
        {
            var item=state.Jobs.FirstOrDefault(job=>job.Id==id && job.Status=="Finished")??
                (catalog.Files.TryGetValue(id,out var local)?TheaterCatalog.Link(local):null);
            if(item==null || item.Status!="Finished" || string.IsNullOrWhiteSpace(item.File))
                throw new FormatException(I18n.Diagnostic("At least one selected file is not stored.", "842550bcf7f7"));
            candidates.Add((id,item.File));
        }
        foreach(string path in paths)
        {
            string full=LocalShareFiles.ValidatePath(path);
            candidates.Add(("path-"+TvLibrary.Hash(full.ToUpperInvariant()),full));
        }
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files=new List<WindowsShareSelection>();
        foreach(var candidate in candidates)
        {
            using var input=LocalShareFiles.Open(candidate.Path,true);
            if(input.Name.Length>2048 || !seen.Add(input.Name))
                throw new FormatException(I18n.Diagnostic("The file selection contains duplicate or too long paths.", "69e93e9bc724"));
            files.Add(new(candidate.Id,input.Name,input.Length,File.GetLastWriteTimeUtc(input.Name).Ticks,
                LocalShareFiles.SampleSha256(input)));
        }
        if(files.Sum(file=>file.Path.Length+1)>65536)throw new FormatException("The file selection is too long.");
        string revision=BroadcastRevision(new{Profile=Storage.Root,Files=files,Text=text});
        return (new(revision,files.Select(file=>new WindowsShareFile(file.Id,Path.GetFileName(file.Path),file.Bytes)).ToArray(),
            text.Length,files.Sum(file=>file.Bytes)),files.ToArray());
    }
    public static WindowsShareReview SavedWindowsShareReview(WindowsShareRequest request)=>
        ReviewWindowsShare(Storage.Read(),request).Review;
    public WindowsShareReview PreviewWindowsShare(WindowsShareRequest request)
    {
        lock(gate)return ReviewWindowsShare(state,request).Review;
    }
    public WindowsShareReceipt SubmitWindowsShare(WindowsShareRequest request)
    {
        Action<WindowsShareLaunch> handler;
        WindowsShareLaunch launch;
        lock(gate)
        {
            var review=ReviewWindowsShare(state,request).Review;
            if(!request.Confirm || request.Revision!=review.Revision)
                throw new FormatException(I18n.Diagnostic("Re-check and confirm the Windows share.", "b9ba18ff4b0c"));
            handler=WindowsShareRequested??throw new FormatException(I18n.Diagnostic("Open the desktop app to share.", "2abac18b90d5"));
            launch=new(Storage.Root,request);
        }
        handler(launch);
        return new(true);
    }
    internal FileStream[] OpenWindowsShare(WindowsShareLaunch launch)
    {
        lock(gate)
        {
            TvLibrary.Require(launch.Profile);
            var reviewed=ReviewWindowsShare(state,launch.Request);
            if(!launch.Request.Confirm || launch.Request.Revision!=reviewed.Review.Revision)
                throw new FormatException(I18n.Diagnostic("The release dates have been changed.", "07872fc2cfae"));
            var opened=new List<FileStream>();
            try
            {
                foreach(var file in reviewed.Files)
                {
                    var stream=LocalShareFiles.Open(file.Path,true);
                    opened.Add(stream);
                    if(stream.Length!=file.Bytes || File.GetLastWriteTimeUtc(stream.Name).Ticks!=file.Modified ||
                        LocalShareFiles.SampleSha256(stream)!=file.Sample)
                        throw new IOException(I18n.Diagnostic("A selected file has been modified.", "01ea21cf2190"));
                }
                return opened.ToArray();
            }
            catch
            {
                foreach(var stream in opened)stream.Dispose();
                throw;
            }
        }
    }
}
