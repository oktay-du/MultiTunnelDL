namespace MultiTunnelDL.Core;

internal sealed partial class FtpShareServer
{
    private sealed record PackageUpload(PrivateShareStore.Upload Upload,string? ExpectedTarget,DateTimeOffset Expires,string? DataMode);

    private async Task PackageOperation(Control control,string command,string argument,CancellationToken token)
    {
        if(packageStore==null){await Reply(control,502,"Folder package operations are disabled",token).ConfigureAwait(false);return;}
        string path=FtpShareProtocol.PathName(control.Folder,argument);
        try
        {
            switch(command)
            {
                case "MKD":
                    if(Entry(path)!=null)throw new IOException("Folder exists");
                    packageStore.CreateFolder(path);
                    await Reply(control,257,"\""+FtpShareProtocol.Display(path)+"\" created",token).ConfigureAwait(false);return;
                case "RMD":
                    packageStore.RemoveFolder(path);
                    await Reply(control,250,"Temporary empty folder removed",token).ConfigureAwait(false);return;
                case "DELE":
                    if(control.PackageFile?.Upload.Name==path)ClearPackageUpload(control);
                    else packageStore.RemovePackageFile(path);
                    await Reply(control,250,"Temporary package file removed",token).ConfigureAwait(false);return;
            }
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or FormatException)
        {await Reply(control,550,"Package resource is unavailable or protected",token).ConfigureAwait(false);}
    }

    private void ClearPackageUpload(Control control)
    {
        control.PackageRename=null;
        var pending=control.PackageFile;control.PackageFile=null;
        if(pending==null)return;
        pending.Upload.Dispose();
        Update(old=>old with{PendingPublications=Math.Max(0,old.PendingPublications-1)});
    }

    private async Task StorePackage(Control control,string name,long? declared,long offset,CancellationToken token)
    {
        string? stage=StagedFolderPublisher.PackageRoot(name),target=control.StageTarget;
        control.StageTarget=null;
        if(packageStore==null||stage==null||stage==name||!packageStore.PackageDirectory(stage)||offset!=0||!control.Binary||
            !control.HasData||control.PackageFile!=null||control.Staged!=null)
        {await Reply(control,550,"Package upload is not available here",token).ConfigureAwait(false);return;}
        bool temporary=TemporaryName(name.Split('/')[^1]);
        if(target!=null&&(!temporary||StagedFolderPublisher.PackageRoot(target)!=stage||
            WebDavProtocol.Parent(target)!=WebDavProtocol.Parent(name)||Entry(target)!=null))
        {await Reply(control,550,"The confirmed package file destination is required",token).ConfigureAwait(false);return;}
        if(!await uploads.WaitAsync(0,token).ConfigureAwait(false))
        {await Reply(control,450,"Another upload is pending",token).ConfigureAwait(false);return;}
        PrivateShareStore.Upload? upload=null;
        bool retained=false;
        long bytes=0;string? dataMode=control.Active!=null?"active":control.Passive!=null?"passive":null;
        try
        {
            upload=packageStore.Create(name);
            var receiving=upload;
            bool success=await Transfer(control,async(stream,ct)=>
            {
                byte[] buffer=new byte[65536];
                while(true)
                {
                    if(!Allowed())throw new OperationCanceledException(ct);
                    using var idle=CancellationTokenSource.CreateLinkedTokenSource(ct);idle.CancelAfter(TimeSpan.FromSeconds(30));
                    int count=await stream.ReadAsync(buffer,idle.Token).ConfigureAwait(false);
                    if(count==0)break;
                    if(count>(declared??maximum)-bytes)throw new IOException(I18n.Diagnostic("FTP packet file exceeds the reception limit.", "7d220264cc66"));
                    await receiving.Write(bytes,buffer.AsMemory(0,count),ct).ConfigureAwait(false);bytes+=count;
                }
                if(declared.HasValue&&bytes!=declared.Value)throw new EndOfStreamException(I18n.Diagnostic("FTP package file is incomplete.", "793ee37ccd95"));
                await receiving.Flush(ct).ConfigureAwait(false);
            },token,async ct=>
            {
                if(temporary)
                {
                    control.PackageFile=new(receiving,target,DateTimeOffset.UtcNow.AddMinutes(2),dataMode);retained=true;
                    Update(old=>old with{PendingPublications=old.PendingPublications+1});
                }
                else await packageStore.Complete(receiving,name,ct).ConfigureAwait(false);
            }).ConfigureAwait(false);
            if(!success&&retained){ClearPackageUpload(control);retained=false;}
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or FormatException)
        {
            if(!token.IsCancellationRequested)await Reply(control,550,"Package file could not be staged",token).ConfigureAwait(false);
        }
        finally
        {
            if(!retained)upload?.Dispose();
            uploads.Release();
        }
    }

    private async Task PublishPackageRename(Control control,string argument,CancellationToken token)
    {
        bool ready=control.RenameReady;control.RenameReady=false;
        string? folder=control.PackageRename;control.PackageRename=null;
        string target=FtpShareProtocol.PathName(control.Folder,argument);
        if(!ready||packageStore==null)
        {await Reply(control,550,"No approved package source",token).ConfigureAwait(false);return;}
        if(!await uploads.WaitAsync(0,token).ConfigureAwait(false))
        {await Reply(control,450,"Another upload is pending",token).ConfigureAwait(false);return;}
        try
        {
            if(folder!=null)
            {
                if(control.PackageFile!=null||Entry(target)!=null)
                {await Reply(control,550,"Folder destination exists or an upload is pending",token).ConfigureAwait(false);return;}
                var publication=await packageStore.PublishPackage(folder,target,token).ConfigureAwait(false);
                if(publication.Result.State is not ("received" or "saved-unindexed"))
                {Update(old=>old with{Issue=publication.Result.Issue});await Reply(control,550,"Folder publication was not confirmed",token).ConfigureAwait(false);return;}
                if(WebDavLocks.AtOrBelow(folder,control.Folder))control.Folder=target+control.Folder[folder.Length..];
                Update(old=>old with{Uploads=old.Uploads+publication.Result.Files.Length,Issue=publication.Result.Issue});
                await Reply(control,250,"Folder published",token).ConfigureAwait(false);return;
            }
            var pending=control.PackageFile;
            if(pending==null||pending.Expires<=DateTimeOffset.UtcNow||
                pending.ExpectedTarget!=null&&pending.ExpectedTarget!=target||TemporaryName(target.Split('/')[^1])||
                StagedFolderPublisher.PackageRoot(target)!=StagedFolderPublisher.PackageRoot(pending.Upload.Name)||
                WebDavProtocol.Parent(target)!=WebDavProtocol.Parent(pending.Upload.Name)||Entry(target)!=null)
            {await Reply(control,550,"The confirmed package file destination is required",token).ConfigureAwait(false);return;}
            try
            {
                await packageStore.Complete(pending.Upload,target,token).ConfigureAwait(false);
                ClearPackageUpload(control);
            }
            catch
            {
                if(pending.Upload.Closed||pending.Upload.Published)ClearPackageUpload(control);
                throw;
            }
            await Reply(control,250,"Package file staged",token).ConfigureAwait(false);
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or FormatException)
        {await Reply(control,550,"Package publication failed",token).ConfigureAwait(false);}
        finally{uploads.Release();}
    }
}
