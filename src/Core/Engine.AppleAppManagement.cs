namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    public Task<AppleUsbArchiveList> AppleUsbArchives(AppleUsbRequest request,CancellationToken token)=>
        WithAppleUsb(request,(session,ct)=>session.AppArchives(ct),token);

    private async Task<AppleUsbAppActionReview> AppleAppReview(AppleUsbSession session,AppleUsbAppActionRequest request,string root,CancellationToken token)
    {
        if(request.Action is not ("archive" or "uninstall" or "restore" or "delete-archive")||
            request.ArchiveType is not ("all" or "application" or "documents")||request.Action=="restore"&&request.ArchiveType=="application"||
            request.Identifier.Length is <1 or >256||!request.Identifier.All(ch=>char.IsAsciiLetterOrDigit(ch)||ch is '.' or '-')||
            request.Identifier.StartsWith('.')||request.Identifier.EndsWith('.')||request.Identifier.Contains("..",StringComparison.Ordinal))
            throw new FormatException(I18n.Diagnostic("Select an Apple app or app archive and a valid action.", "74cbb38820c8"));
        var installed=(await session.Apps(token).ConfigureAwait(false)).Applications.SingleOrDefault(app=>app.Identifier==request.Identifier);
        AppleUsbAppArchive? archive=null;
        if(request.Action!="uninstall")
            archive=(await session.AppArchives(token).ConfigureAwait(false)).Archives.SingleOrDefault(item=>item.Identifier==request.Identifier);
        if(request.Action is "archive" or "uninstall")
        {
            if(installed==null||installed.Type.Length!=0&&installed.Type!="User")
                throw new IOException(I18n.Diagnostic("The selected user app is not available on this device.", "9c807c6ba3d5"));
            if(request.Action=="archive"&&archive!=null)
                throw new IOException(I18n.Diagnostic("There is already an archive for this app, and the existing archive can be backed up or explicitly removed first.", "f49285e4a61b"));
        }
        else
        {
            if(archive==null)throw new IOException(I18n.Diagnostic("The selected Apple app archive is not available.", "386cf4c81076"));
            if(request.Action=="restore"&&installed!=null&&!request.ReplaceExisting)
                throw new FormatException(I18n.Diagnostic("Confirm the recovery via an existing app or its documents.", "9c2331e5932b"));
            if(request.Action=="restore"&&request.ArchiveType=="documents"&&installed==null)
                throw new FormatException(I18n.Diagnostic("For document recovery, the app in question must be installed.", "561f00af7cc7"));
        }
        TvLibrary.Require(root);
        string revision=BroadcastRevision(new{Root=root,request.Serial,request.PairRecordPath,request.Action,request.Identifier,
            request.ArchiveType,request.ReplaceExisting,Installed=installed,Archive=archive});
        return new(revision,request.Serial,request.Action,request.Identifier,installed,archive,request.ArchiveType,request.ReplaceExisting);
    }
    public Task<AppleUsbAppActionReview> PreviewAppleAppAction(AppleUsbAppActionRequest request,CancellationToken token)
    {
        string root=Storage.Root;
        return WithAppleUsb(new(request.Serial,request.PairRecordPath,request.Confirm),
            (session,ct)=>AppleAppReview(session,request,root,ct),token);
    }
    public AppleUsbTransferStatus StartAppleAppAction(AppleUsbAppActionRequest request)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm||string.IsNullOrWhiteSpace(request.Revision))
            throw new FormatException(I18n.Diagnostic("Check and confirm the specific Apple app action.", "355253a6b383"));
        _=AppleUsbMux.DeviceSerial(request.Serial);
        string root=Storage.Root;
        lock(gate)
        {
            var operation=NewAppleTransfer(request.Serial,request.Identifier,null);
            appleUsbStatus=appleUsbStatus with{AppIdentifier=request.Identifier};
            operation.Work=Task.Run(()=>RunAppleAppAction(operation,request,root));
            return appleUsbStatus;
        }
    }
    private async Task RunAppleAppAction(PrivateMediaOperation operation,AppleUsbAppActionRequest request,string root)
    {
        var token=operation.Stop.Token;bool entered=false,sent=false;
        string result="failed";string? issue=null;string label=request.Identifier;string? archivePath=null;
        bool Allowed()=>AppleUsbAllowed(root);
        try
        {
            await appleUsbActions.WaitAsync(token).ConfigureAwait(false);entered=true;
            await using var session=await AppleUsbSession.Open(new(request.Serial,request.PairRecordPath,true),Allowed,token).ConfigureAwait(false);
            AppleUsbProgress(operation,value=>value with{State="checking"});
            var current=await AppleAppReview(session,request,root,token).ConfigureAwait(false);
            if(current.Revision!=request.Revision)throw new IOException(I18n.Diagnostic("The selected app or its archive has been changed.", "92d5f4007665"));
            label=current.Installed?.Name??current.Archive?.Name??request.Identifier;
            if(!Allowed())throw new IOException(I18n.Diagnostic("Apple device access has been revoked.", "33b92326f14a"));
            string stateName=request.Action switch{"archive"=>"archiving","restore"=>"restoring","uninstall"=>"uninstalling",_=>"deleting-archive"};
            AppleUsbProgress(operation,value=>value with{State=stateName,Name=label,Percent=null});
            var outcome=await session.AppAction(request.Action,request.Identifier,request.ArchiveType,()=>sent=true,(state,percent)=>
                AppleUsbProgress(operation,value=>value with{State=stateName,Percent=percent,Detail=state}),token).ConfigureAwait(false);
            if(!outcome.Applied){result="failed";issue=outcome.Error;return;}
            AppleUsbProgress(operation,value=>value with{State="verifying"});
            // The service acknowledgement and the resulting inventory are
            // independent. A lost connection after the command is not a retry.
            bool verified=false;
            for(int attempt=0;attempt<4&&!verified;attempt++)
            {
                token.ThrowIfCancellationRequested();
                if(request.Action is "uninstall" or "restore" or "archive")
                {
                    var apps=await session.Apps(token).ConfigureAwait(false);
                    bool exists=apps.Applications.Any(item=>item.Identifier==request.Identifier);
                    verified=request.Action=="uninstall"?!exists:exists;
                }
                if(request.Action is "archive" or "delete-archive")
                {
                    var archives=await session.AppArchives(token).ConfigureAwait(false);
                    var archive=archives.Archives.SingleOrDefault(item=>item.Identifier==request.Identifier);
                    archivePath=archive?.File?.Path;
                    verified=request.Action=="archive"?verified&&archive!=null:archive==null;
                }
                if(!verified&&attempt<3)await Task.Delay(800,token).ConfigureAwait(false);
            }
            result=verified?"completed":"unknown";
            issue=verified?null:"The device response was successful, the new app/archive status is not yet confirmed.";
            if(verified)AppleUsbProgress(operation,value=>value with{Percent=100,RemotePath=archivePath});
        }
        catch(OperationCanceledException){result=sent?"unknown":"stopped";issue=sent?
            "The action was handed over to the Apple device, and it's up to date.":"The app action was terminated before sending.";}
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            result=sent?"unknown":"failed";issue=TvLibrary.Title(error.Message,240);
        }
        finally
        {
            SaveAppleAfcReceipt(root,new(operation.Id,request.Serial,request.Identifier,"app-"+request.Action,label,result,0,DateTimeOffset.UtcNow,
                Destination:archivePath,Issue:issue));
            if(entered)appleUsbActions.Release();FinishAppleTransfer(operation,result,issue);
        }
    }
}
