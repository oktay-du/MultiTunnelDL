namespace MultiTunnelDL.Core;

public sealed record XiaomiLyraLoginRequest(string Route,string Region="de",int[]? DeviceTypes=null,string Locale="de-DE",
    string? Revision=null,bool Confirm=false);
public sealed record XiaomiLyraLoginReview(string Revision,string Route,string RouteName,string Region,int[] DeviceTypes,string Locale);
public sealed record XiaomiLyraLoginStatus(string? Id=null,string State="idle",string? Route=null,string? Region=null,
    bool QrAvailable=false,DateTimeOffset? Expires=null,int? Registering=null,XiaomiLyraIdentityView[]? Registered=null,string? Issue=null);

public sealed partial class Engine
{
    private sealed class XiaomiLoginOperation(string id,CancellationTokenSource stop)
    {
        internal readonly string Id=id;
        internal readonly CancellationTokenSource Stop=stop;
        internal Task? Work;
        internal byte[]? QrImage;
    }
    private XiaomiLoginOperation? xiaomiLogin;
    private XiaomiLyraLoginStatus xiaomiLoginStatus=new();

    private XiaomiLyraLoginReview ReviewXiaomiLogin(XiaomiLyraLoginRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","fetch"))throw new IOException(I18n.Diagnostic("Xiaomi account registration is locked in the network functions.", "36c62b2af051"));
        var profile=DownloadCandidates().OfType<Profile>().FirstOrDefault(item=>item.Id==request.Route&&item.Type!="tor");
        if(profile==null||request.Route==DirectRoute||!XiaomiLyraLogin.Regions.Contains(request.Region))
            throw new FormatException(I18n.Diagnostic("Select a protected tunnel and a Xiaomi service region.", "04f5c11784a3"));
        int[] types=(request.DeviceTypes??[4,21]).Distinct().Order().ToArray();
        if(types.Length is <1 or >2||types.Any(type=>type is not (4 or 21))||request.Locale.Length is <2 or >16||
            request.Locale.Any(character=>!char.IsAsciiLetterOrDigit(character)&&character is not ('-' or '_')))
            throw new FormatException(I18n.Diagnostic("Check Xiaomi device types and login language.", "5cb528f2dfc0"));
        string revision=BroadcastRevision(new{Profile=Storage.Root,Route=profile.Id,Transport=TransportKey(profile,CoreFor(profile)),
            request.Region,Types=types,request.Locale});
        return new(revision,profile.Id,profile.Name,request.Region,types,request.Locale);
    }
    public XiaomiLyraLoginReview PreviewXiaomiLyraLogin(XiaomiLyraLoginRequest request)
    {lock(gate)return ReviewXiaomiLogin(request);}
    public XiaomiLyraLoginStatus XiaomiLyraLoginCurrent()
    {TvLibrary.Require();lock(gate)return xiaomiLoginStatus;}
    public XiaomiLyraLoginStatus StartXiaomiLyraLogin(XiaomiLyraLoginRequest request)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("Xiaomi account login is turned off in offline mode.", "b6f4be2982af"));
        lock(gate)
        {
            var review=ReviewXiaomiLogin(request);
            if(!request.Confirm||request.Revision!=review.Revision)
                throw new FormatException(I18n.Diagnostic("Expressly confirm Xiaomi registration via the selected tunnel.", "785caaed9a87"));
            if(XiaomiSessionBusy)throw new IOException(I18n.Diagnostic("A Xiaomi account session is already active.", "671a9fb6f025"));
            var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            stop.CancelAfter(TimeSpan.FromMinutes(12));
            var operation=new XiaomiLoginOperation(Guid.NewGuid().ToString("N"),stop);
            xiaomiLogin=operation;
            xiaomiLoginStatus=new(operation.Id,"connecting",review.RouteName,review.Region,Registered:[]);
            string root=Storage.Root;
            operation.Work=Task.Run(()=>RunXiaomiLogin(operation,request,review,root));
            return xiaomiLoginStatus;
        }
    }
    internal byte[]? XiaomiLyraLoginQr(string id)
    {
        TvLibrary.Require();
        lock(gate)
        {
            if(xiaomiLogin?.Id!=id||xiaomiLoginStatus.State!="awaiting-qr"||xiaomiLoginStatus.Expires<=DateTimeOffset.UtcNow)return null;
            return xiaomiLogin.QrImage?.ToArray();
        }
    }
    public bool StopXiaomiLyraLogin(LocalSendStop request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Xiaomi cancel account registration confirm.", "adbc023da7fe"));
        XiaomiLoginOperation? operation;
        lock(gate)operation=xiaomiLogin?.Id==request.Id?xiaomiLogin:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    private async Task RunXiaomiLogin(XiaomiLoginOperation operation,XiaomiLyraLoginRequest request,XiaomiLyraLoginReview review,string profile)
    {
        var token=operation.Stop.Token;
        var registered=new List<XiaomiLyraIdentityView>();
        string stateName="failed";
        string? issue=null;
        bool Allowed()
        {
            if(token.IsCancellationRequested||LocalUsers.Locked||Storage.Root!=profile)return false;
            lock(gate)
            {
                try{return xiaomiLogin==operation&&ReviewXiaomiLogin(request).Revision==review.Revision;}
                catch(Exception error)when(error is IOException or FormatException or UnauthorizedAccessException or InvalidOperationException){return false;}
            }
        }
        void Change(Func<XiaomiLyraLoginStatus,XiaomiLyraLoginStatus> change)
        {lock(gate)if(xiaomiLogin==operation)xiaomiLoginStatus=change(xiaomiLoginStatus);}
        using var guard=CancellationTokenSource.CreateLinkedTokenSource(token);
        var watcher=Task.Run(async()=>
        {
            try
            {
                while(!guard.IsCancellationRequested&&Allowed())await Task.Delay(1000,guard.Token).ConfigureAwait(false);
                if(!guard.IsCancellationRequested)await operation.Stop.CancelAsync().ConfigureAwait(false);
            }
            catch(OperationCanceledException){}
        },CancellationToken.None);
        try
        {
            if(!Allowed())throw new IOException(I18n.Diagnostic("Xiaomi application has been revoked.", "327f2c015f47"));
            await ThroughService<bool>(new Uri("https://account.xiaomi.com/"),(_,_,_)=>throw new IOException(),token,
                review.Route,TimeSpan.FromMinutes(12),jobRoute:true,protectedOperation:async(transport,ct)=>
                {
                    var provider=new XiaomiLyraLogin(transport.Client,review.Region,Allowed);
                    await provider.Register(review.DeviceTypes,profile,review.Locale,(image,expires)=>
                    {
                        lock(gate)
                        {
                            if(xiaomiLogin!=operation||!Allowed())throw new IOException(I18n.Diagnostic("Xiaomi application has been revoked.", "327f2c015f47"));
                            operation.QrImage=image;
                            xiaomiLoginStatus=xiaomiLoginStatus with{State="awaiting-qr",QrAvailable=true,Expires=expires};
                        }
                    },type=>
                    {
                        lock(gate)
                        {
                            operation.QrImage=null;
                            if(xiaomiLogin==operation)xiaomiLoginStatus=xiaomiLoginStatus with{State="registering",QrAvailable=false,Registering=type};
                        }
                    },identity=>
                    {
                        registered.Add(identity);
                        Change(current=>current with{Registered=registered.ToArray()});
                    },ct).ConfigureAwait(false);
                    return true;
                }).ConfigureAwait(false);
            stateName="registered";
        }
        catch(OperationCanceledException)
        {stateName=token.IsCancellationRequested?"cancelled":"failed";issue="Xiaomi registration terminated or time limit reached.";}
        catch(Exception error)when(error is not OutOfMemoryException)
        {issue=TvLibrary.Title(error.Message,200);}
        finally
        {
            await guard.CancelAsync().ConfigureAwait(false);
            await watcher.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            lock(gate)
            {
                operation.QrImage=null;
                if(xiaomiLogin==operation)
                {
                    xiaomiLogin=null;
                    xiaomiLoginStatus=xiaomiLoginStatus with{State=stateName=="registered"||registered.Count==0?stateName:"partial",
                        QrAvailable=false,Registering=null,Issue=issue,Registered=registered.ToArray()};
                }
            }
            operation.Stop.Dispose();
        }
    }
    private async Task FinishXiaomiLogin()
    {
        Task? pending;
        lock(gate)pending=xiaomiLogin?.Work;
        if(pending!=null)await pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
