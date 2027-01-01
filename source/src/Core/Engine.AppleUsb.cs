namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private readonly SemaphoreSlim appleUsbActions=new(1,1);
    private PrivateMediaOperation? appleUsbTransfer;
    private AppleUsbTransferStatus appleUsbStatus=new();
    private bool AppleUsbAllowed(string root)=>!LocalUsers.Locked&&Storage.Root==root&&!lifetime.IsCancellationRequested;
    public async Task<AppleUsbStatus> AppleUsbList(AppleUsbListRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Retrieve the Apple devices connected via USB confirm.", "2f03f7420d87"));
        string root=Storage.Root;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        stop.CancelAfter(TimeSpan.FromSeconds(12));
        await appleUsbActions.WaitAsync(stop.Token).ConfigureAwait(false);
        try
        {
            if(!AppleUsbAllowed(root))throw new IOException(I18n.Diagnostic("Apple device access has been revoked.", "33b92326f14a"));
            var devices=await AppleUsbMux.List(stop.Token).ConfigureAwait(false);
            TvLibrary.Require(root);
            return new("Apple Mobile Device Service",devices.Length==0?"none":"connected",devices);
        }
        finally{appleUsbActions.Release();}
    }
    public Task<AppleUsbDeviceInfo> AppleUsbInfo(AppleUsbRequest request,CancellationToken token)
        =>WithAppleUsb(request,(session,ct)=>session.Info(ct),token);
    public Task<AppleUsbApps> AppleUsbApplications(AppleUsbRequest request,CancellationToken token)
        =>WithAppleUsb(request,(session,ct)=>session.Apps(ct),token);
    public Task<AppleAfcPage> AppleUsbFiles(AppleAfcBrowseRequest request,CancellationToken token)
        =>WithAppleUsb(new(request.Serial,request.PairRecordPath,request.Confirm),async(session,ct)=>
        {
            await using var afc=await session.OpenAfc(request.AppIdentifier,ct).ConfigureAwait(false);
            var page=await afc.Browse(request.Serial,request.Path,request.Start,request.Count,ct).ConfigureAwait(false);
            return page with{AppIdentifier=request.AppIdentifier};
        },token);
    private async Task<T> WithAppleUsb<T>(AppleUsbRequest request,Func<AppleUsbSession,CancellationToken,Task<T>> action,CancellationToken token,
        TimeSpan? timeout=null)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the selected paired Apple USB device.", "7e080abf4b8c"));
        string root=Storage.Root;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        stop.CancelAfter(timeout??TimeSpan.FromSeconds(75));
        await appleUsbActions.WaitAsync(stop.Token).ConfigureAwait(false);
        try
        {
            await using var session=await AppleUsbSession.Open(request,()=>AppleUsbAllowed(root),stop.Token).ConfigureAwait(false);
            var result=await action(session,stop.Token).ConfigureAwait(false);
            TvLibrary.Require(root);
            return result;
        }
        finally{appleUsbActions.Release();}
    }
    private async Task FinishAppleUsb()
    {
        Task? work;lock(gate)work=appleUsbTransfer?.Work;
        if(work!=null)await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await appleUsbActions.WaitAsync().ConfigureAwait(false);
        appleUsbActions.Release();
    }
    public AppleUsbTransferStatus AppleUsbCurrent(){TvLibrary.Require();lock(gate)return appleUsbStatus;}
    private void AppleUsbProgress(PrivateMediaOperation operation,Func<AppleUsbTransferStatus,AppleUsbTransferStatus> update)
    {lock(gate)if(appleUsbTransfer==operation)appleUsbStatus=update(appleUsbStatus);}
    private PrivateMediaOperation NewAppleTransfer(string serial,string name,long? total)
    {
        if(appleUsbTransfer!=null||appleMirrorStop!=null)throw new IOException(I18n.Diagnostic("An Apple USB session is already underway.", "0a33588f1737"));
        var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);stop.CancelAfter(TimeSpan.FromHours(4));
        var operation=new PrivateMediaOperation(Guid.NewGuid().ToString("N"),stop);
        appleUsbTransfer=operation;appleUsbStatus=new(operation.Id,"connecting",serial,name,Total:total);
        return operation;
    }
    private void FinishAppleTransfer(PrivateMediaOperation operation,string stateName,string? detail)
    {
        lock(gate)if(appleUsbTransfer==operation)
        {
            appleUsbStatus=appleUsbStatus with{State=stateName,Detail=detail};appleUsbTransfer=null;
        }
        operation.Stop.Dispose();
    }
    public AppleUsbTransferStatus StartAppleUsbDownload(AppleAfcDownloadRequest request)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm||request.MaximumBytes is <1 or >1099511627776L||request.Entry is not {Kind:"file",Bytes:>=0})
            throw new FormatException(I18n.Diagnostic("A selected Apple USB file and confirm its maximum size.", "cfd00a7d81e8"));
        _=AppleUsbMux.DeviceSerial(request.Serial);_=AppleAfc.PathName(request.Entry.Path);
        string directory=LocalShareFiles.ValidateLocalOutputDirectory(request.Directory),name=LocalSendProtocol.FileName(request.Entry.Name);
        long size=request.Entry.Bytes!.Value;
        if(size>request.MaximumBytes||!Directory.Exists(directory)||new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<size)
            throw new IOException(I18n.Diagnostic("Size limit, receiving folder or free memory is insufficient.", "bdf8b0cdbb22"));
        string root=Storage.Root;
        lock(gate)
        {
            var operation=NewAppleTransfer(request.Serial,name,size);
            appleUsbStatus=appleUsbStatus with{AppIdentifier=request.AppIdentifier};
            operation.Work=Task.Run(()=>RunAppleUsbDownload(operation,request,root,directory,name));
            return appleUsbStatus;
        }
    }
    private async Task RunAppleUsbDownload(PrivateMediaOperation operation,AppleAfcDownloadRequest request,string root,string directory,string name)
    {
        string staging=Path.Combine(directory,".mtdl-apple-"+operation.Id+".part");
        var token=operation.Stop.Token;bool entered=false;
        bool Allowed()=>AppleUsbAllowed(root);
        string resultState="failed";string? detail=null,hash=null,destination=null;long receivedBytes=0;
        try
        {
            await appleUsbActions.WaitAsync(token).ConfigureAwait(false);entered=true;
            await using var session=await AppleUsbSession.Open(new(request.Serial,request.PairRecordPath,true),Allowed,token).ConfigureAwait(false);
            await using var afc=await session.OpenAfc(request.AppIdentifier,token).ConfigureAwait(false);
            if(!Allowed()||LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory)throw new IOException(I18n.Diagnostic("Apple file retrieval has been revoked.", "d8a5974b1060"));
            var received=await afc.Download(request.Entry,staging,request.MaximumBytes,bytes=>
                {receivedBytes=bytes;AppleUsbProgress(operation,value=>value with{State="downloading",Bytes=bytes});},token).ConfigureAwait(false);
            hash=received.Hash;
            var saved=PublishPrivateReceivedFile(root,directory,staging,new(operation.Id,name,received.Bytes,LocalSendProtocol.FileType(name),null),
                received.Hash,null,"apple-usb","Apple USB",token,requiresNetwork:false);
            resultState=saved.State=="received"?"completed":"saved-unindexed";
            destination=Path.Combine(directory,saved.Name.Replace('/',Path.DirectorySeparatorChar));
            AppleUsbProgress(operation,value=>value with{Name=saved.Name,Bytes=received.Bytes,Total=received.Bytes,Percent=100,Sha256=hash});
        }
        catch(OperationCanceledException){resultState="cancelled";detail="Apple file retrieval ended.";}
        catch(Exception error)when(error is not OutOfMemoryException){detail=TvLibrary.Title(error.Message,240);}
        finally
        {
            try{if(File.Exists(staging))File.Delete(staging);}catch(IOException){}catch(UnauthorizedAccessException){}
            SaveAppleAfcReceipt(root,new(operation.Id,request.Serial,request.AppIdentifier,"download",name,resultState,receivedBytes,
                DateTimeOffset.UtcNow,hash,destination,Issue:detail));
            if(entered)appleUsbActions.Release();FinishAppleTransfer(operation,resultState,detail);
        }
    }
    public AppleUsbTransferStatus StartAppleIpaInstall(AppleIpaInstallRequest request)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm||request.Sha256 is not {Length:64}||!request.Sha256.All(char.IsAsciiHexDigit))
            throw new FormatException(I18n.Diagnostic("Confirm the tested IPA package and the selected Apple device for installation.", "986e33e9ce32"));
        _=AppleUsbMux.DeviceSerial(request.Serial);
        string path=LocalShareFiles.ValidatePath(request.Path);
        if(!Path.GetExtension(path).Equals(".ipa",StringComparison.OrdinalIgnoreCase))throw new FormatException("Select a local IPA file.");
        string root=Storage.Root;
        lock(gate)
        {
            var operation=NewAppleTransfer(request.Serial,Path.GetFileName(path),new FileInfo(path).Length);
            operation.Work=Task.Run(()=>RunAppleIpaInstall(operation,request with{Path=path},root));
            return appleUsbStatus;
        }
    }
    private async Task RunAppleIpaInstall(PrivateMediaOperation operation,AppleIpaInstallRequest request,string root)
    {
        var token=operation.Stop.Token;bool entered=false,created=false,sent=false,terminal=false;
        bool Allowed()=>AppleUsbAllowed(root);
        string remote="/PublicStaging/mtdl-"+operation.Id+".ipa",result="failed";string? detail=null;
        try
        {
            await appleUsbActions.WaitAsync(token).ConfigureAwait(false);entered=true;
            if(!Allowed())throw new IOException(I18n.Diagnostic("The Apple device installation has been revoked.", "cb1ebd49f896"));
            AppleUsbProgress(operation,value=>value with{State="checking"});
            var package=await IpaPackage.Inspect(request.Path,token).ConfigureAwait(false);
            if(!package.Sha256.Equals(request.Sha256,StringComparison.OrdinalIgnoreCase))
                throw new IOException(I18n.Diagnostic("The IPA package has been changed since the audit.", "8555f8f9d133"));
            var main=package.Bundles.Where(x=>x.ArchivePath.Count(c=>c=='/')==2).ToArray();
            if(main.Length!=1||main[0].Identifier.Length==0)throw new IOException(I18n.Diagnostic("Select an IPA with exactly one main bundle and unique bundle ID.", "c5ef786c6f8e"));
            string identifier=main[0].Identifier;
            using var file=LocalShareFiles.Open(request.Path);
            if(file.Length!=package.Bytes||!Convert.ToHexStringLower(await System.Security.Cryptography.SHA256.HashDataAsync(file,token).ConfigureAwait(false))
                .Equals(package.Sha256,StringComparison.OrdinalIgnoreCase))throw new IOException("The IPA package has been modified.");
            file.Position=0;
            await using var session=await AppleUsbSession.Open(new(request.Serial,request.PairRecordPath,true),Allowed,token).ConfigureAwait(false);
            var existing=await session.Apps(token).ConfigureAwait(false);
            bool upgrade=existing.Applications.Any(x=>x.Identifier.Equals(identifier,StringComparison.OrdinalIgnoreCase));
            if(upgrade&&!request.AllowUpgrade)throw new IOException(I18n.Diagnostic("The app is already installed on the device. Confirm an update separately.", "b9817ad320f2"));
            await using var afc=new AppleAfc(await session.StartService("com.apple.afc",token).ConfigureAwait(false),Allowed);
            try
            {
                AppleUsbProgress(operation,value=>value with{State="uploading",Bytes=0,RemotePath=remote});
                await afc.UploadIpa(remote,file,package.Sha256,()=>created=true,bytes=>
                    AppleUsbProgress(operation,value=>value with{Bytes=bytes}),token).ConfigureAwait(false);
                AppleUsbProgress(operation,value=>value with{State="verifying",Bytes=0});
                await afc.VerifyIpa(remote,file.Length,package.Sha256,bytes=>AppleUsbProgress(operation,value=>value with{Bytes=bytes}),token).ConfigureAwait(false);
                // Recheck the target before issuing a device-side installation.
                var fresh=await session.Apps(token).ConfigureAwait(false);
                if(fresh.Applications.Any(x=>x.Identifier.Equals(identifier,StringComparison.OrdinalIgnoreCase))!=upgrade)
                    throw new IOException(I18n.Diagnostic("The installed app list has changed.", "f632e1f7e19d"));
                AppleUsbProgress(operation,value=>value with{State="installing",Percent=null});
                var outcome=await session.Install(remote,upgrade,()=>sent=true,(status,percent)=>
                    AppleUsbProgress(operation,value=>value with{State="installing",Percent=percent,Detail=status}),token).ConfigureAwait(false);
                terminal=true;
                if(outcome.Installed)
                {
                    result="completed";AppleUsbProgress(operation,value=>value with{Percent=100});
                }
                else detail=outcome.Error;
            }
            finally
            {
                if(created&&(!sent||terminal)&&Allowed())
                {
                    try
                    {
                        using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(8));
                        await afc.RemoveStagedIpa(remote,cleanup.Token).ConfigureAwait(false);
                        AppleUsbProgress(operation,value=>value with{RemotePath=null});
                    }
                    catch(Exception error)when(error is not OutOfMemoryException)
                    {detail=(detail==null?"":detail+" · ")+"Temporary Apple staging file remained.";}
                }
            }
        }
        catch(OperationCanceledException){result=sent&&!terminal?"unknown":"cancelled";detail="Apple device installation has been interrupted.";}
        catch(Exception error)when(error is not OutOfMemoryException)
        {result=sent&&!terminal?"unknown":"failed";detail=TvLibrary.Title(error.Message,240);}
        finally
        {
            if(entered)appleUsbActions.Release();FinishAppleTransfer(operation,result,detail);
        }
    }
    public bool StopAppleUsbTransfer(PrivateMediaDownloadStop request)
    {
        TvLibrary.Require();if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Apple USB transmission cancel.", "b6ae833a6639"));
        PrivateMediaOperation? operation;lock(gate)operation=appleUsbTransfer?.Id==request.Id?appleUsbTransfer:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
}
