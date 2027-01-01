namespace MultiTunnelDL.Core;

public sealed record SyncthingPartialRequest(string Directory,string Folder,string? DeviceId=null,bool Continuous=false,
    string? Revision=null,bool Confirm=false);
public sealed record SyncthingPartialEntry(string Name,long Bytes,long Modified);
public sealed record SyncthingPartialReview(string Revision,string Directory,string Folder,SyncthingPartialEntry[] Files,long Bytes);
public sealed record SyncthingPartialClearResult(int Deleted,long Bytes,string? Issue=null);

public sealed partial class Engine
{
    public SyncthingPartialReview PreviewSyncthingPartial(SyncthingPartialRequest request)
    {
        TvLibrary.Require();
        var own=OwnSyncthingDevice()??throw new FormatException(I18n.Diagnostic("Set up your own syncthing device ID first.", "2107c2c4c295"));
        string directory=LocalShareFiles.ValidateLocalOutputDirectory(request.Directory);
        if(!System.IO.Directory.Exists(directory))throw new FormatException(I18n.Diagnostic("Select an existing local syncthing folder.", "98c4dfcafc3c"));
        string folder=SyncthingBep.Folder(request.Folder);
        string? peer=request.Continuous?null:SyncthingDeviceId.Format(SyncthingDeviceId.Parse(request.DeviceId??""));
        string scope=SyncthingPartialFile.Scope(own.DeviceId,folder,directory,peer);
        var files=new List<SyncthingPartialEntry>();
        foreach(string path in System.IO.Directory.EnumerateFiles(directory,SyncthingPartialFile.Prefix(scope)+"*.part",SearchOption.TopDirectoryOnly))
        {
            string name=Path.GetFileName(path);
            if(!SyncthingPartialFile.CacheName(scope,name))continue;
            LocalShareFiles.ValidatePath(path);
            var info=new FileInfo(path);
            files.Add(new(name,info.Length,info.LastWriteTimeUtc.Ticks));
            if(files.Count>4096)throw new IOException(I18n.Diagnostic("Too many syncthing clips for a single preview.", "5abe2b28da67"));
        }
        var ordered=files.OrderBy(file=>file.Name,StringComparer.Ordinal).ToArray();
        string revision=BroadcastRevision(new{Profile=Storage.Root,Scope=scope,Files=ordered});
        return new(revision,directory,folder,ordered,ordered.Sum(file=>file.Bytes));
    }
    public async Task<SyncthingPartialClearResult> ClearSyncthingPartial(SyncthingPartialRequest request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm syncthing clips to delete.", "7088b121fc6f"));
        await syncthingActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            string profile=Storage.Root;
            var review=PreviewSyncthingPartial(request);
            if(request.Revision!=review.Revision)throw new FormatException(I18n.Diagnostic("Re-check syncthing clips.", "a7c26c38352a"));
            lock(gate)
                if(syncthingSessions.Values.Any(session=>session.Active&&Overlaps(session.ReceiveRoot,review.Directory)))
                    throw new IOException(I18n.Diagnostic("First, end the syncthing sessions for this folder.", "d7fac22285b5"));
            int deleted=0;long bytes=0;
            foreach(var file in review.Files)
            {
                token.ThrowIfCancellationRequested();TvLibrary.Require(profile);
                string path=Path.Combine(review.Directory,file.Name);
                try
                {
                    var info=new FileInfo(LocalShareFiles.ValidatePath(path));
                    if(info.Length!=file.Bytes||info.LastWriteTimeUtc.Ticks!=file.Modified)
                        return new(deleted,bytes,"An intermediate file has been changed since the preview.");
                    File.Delete(path);deleted++;bytes+=file.Bytes;
                }
                catch(Exception error)when(error is IOException or UnauthorizedAccessException)
                {return new(deleted,bytes,"An intermediate file could not be deleted.");}
            }
            return new(deleted,bytes);
        }
        finally{syncthingActions.Release();}
    }
}
