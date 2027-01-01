namespace MultiTunnelDL.Core;

public sealed record WindowsDeviceDiscovery(string Kind,int Seconds=8,bool Confirm=false);
public sealed record WindowsCastRequest(string Device,string Kind="cast-video",string? Item=null,string? Path=null,
    bool WindowsRoute=false,string? Revision=null,bool Confirm=false);
public sealed record WindowsCastReview(string Revision,WindowsNearbyDevice Device,WindowsShareFile File,string Route);
public sealed record WindowsCastStatus(string State="idle",string? Id=null,string? Device=null,string? File=null,bool Paused=false,
    bool Seekable=false,long Position=0,long Duration=0,int Volume=100,string? Issue=null);
public sealed record WindowsCastControl(string Id,string Action,long Value=0,bool Confirm=false);
internal sealed record WindowsCastLaunch(string Profile,WindowsCastRequest Request);

public sealed record WindowsDirectRequest(string? Device=null,bool Listen=false,bool Pair=false,int Minutes=5,
    string? Revision=null,bool Confirm=false,int WaitSeconds=45,string Purpose="general",int? GroupOwnerIntent=null,
    string PairingMethod="auto",string PairingProcedure="auto");
public sealed record WindowsDirectReview(string Revision,WindowsNearbyDevice? Device,bool Listen,bool Pair,int Minutes,
    string Purpose="general",int GroupOwnerIntent=0,string PairingMethod="auto",string PairingProcedure="auto");
public sealed record WindowsDirectStatus(string State="idle",string? Id=null,string? Device=null,string? Name=null,uint Offer=0,
    uint PairPrompt=0,int PairKind=0,WindowsDirectEndpoint[]? Endpoints=null,string? Issue=null,string? RequestId=null,
    string Purpose="general",int GroupOwnerIntent=0,string PairingMethod="auto",string PairingProcedure="auto",
    int Publication=0,int PublicationError=0,int PairResult=-1,int Failure=0);
public sealed record WindowsDirectControl(string Id,string Action,uint Offer=0,string? Device=null,bool Accept=false,bool Pair=false,bool Confirm=false);
internal sealed record WindowsDirectLaunch(string Profile,WindowsDirectRequest Request,string? RequestId=null);

public sealed partial class Engine
{
    private sealed record ScannedWindowsDevice(WindowsNearbyDevice Device,long Expires,string Profile);
    private readonly Dictionary<(string Kind,string Id),ScannedWindowsDevice> windowsNearbyDevices=new();
    private readonly SemaphoreSlim windowsDiscovery=new(1,1);
    internal event Action<WindowsCastLaunch>? WindowsCastRequested;
    internal event Action<WindowsDirectLaunch>? WindowsDirectRequested;
    private WindowsCastStatus windowsCastStatus=new();
    private WindowsDirectStatus windowsDirectStatus=new();
    private readonly Queue<WindowsCastControl> windowsCastCommands=new();
    private readonly Queue<WindowsDirectControl> windowsDirectCommands=new();
    private string? windowsCastActive,windowsDirectActive;
    private string? windowsDirectPending;
    private long windowsDirectPendingUntil;

    public async Task<WindowsNearbyDevice[]> DiscoverWindowsDevices(WindowsDeviceDiscovery request,CancellationToken token)
    {
        TvLibrary.Require();RequireNetworkAction("https","fetch");
        if(offlineFixture || !request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm Windows Device Detection.", "ad4350a4a0ee"));
        _=WindowsDevices.Mode(request.Kind);
        if(request.Seconds is <1 or >20)throw new FormatException(I18n.Diagnostic("Select device search between 1 and 20 seconds.", "c3f91c628c37"));
        string profile=Storage.Root;
        using var operation=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        await windowsDiscovery.WaitAsync(operation.Token).ConfigureAwait(false);
        var guard=Watch();
        async Task Watch()
        {
            while(!operation.IsCancellationRequested)
            {
                await Task.Delay(500,operation.Token).ConfigureAwait(false);
                if(LocalUsers.Locked || Storage.Root!=profile || !AllowsNetworkAction("https","fetch"))
                {await operation.CancelAsync().ConfigureAwait(false);return;}
            }
        }
        try
        {
            var devices=await Task.Run(()=>WindowsDevices.Discover(request.Kind,request.Seconds,operation.Token),operation.Token).ConfigureAwait(false);
            lock(gate)
            {
                TvLibrary.Require(profile);RequireNetworkAction("https","fetch");operation.Token.ThrowIfCancellationRequested();
                foreach(var key in windowsNearbyDevices.Where(item=>item.Value.Profile!=profile || item.Value.Expires<=Environment.TickCount64 ||
                    item.Key.Kind==request.Kind).Select(item=>item.Key).ToArray())windowsNearbyDevices.Remove(key);
                long expiry=Environment.TickCount64+180000;
                foreach(var device in devices)windowsNearbyDevices[(device.Kind,device.Id)]=new(device,expiry,profile);
            }
            return devices;
        }
        finally
        {
            await operation.CancelAsync().ConfigureAwait(false);
            await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            windowsDiscovery.Release();
        }
    }
    private WindowsNearbyDevice ReviewedWindowsDevice(string kind,string? id)
    {
        if(string.IsNullOrWhiteSpace(id) || id.Length>2048 || !windowsNearbyDevices.TryGetValue((kind,id),out var entry) ||
            entry.Expires<Environment.TickCount64 || entry.Profile!=Storage.Root)
            throw new FormatException(I18n.Diagnostic("Re-search and select the Windows device.", "4efcf6d5411b"));
        if(!entry.Device.Present && !entry.Device.Paired && !entry.Device.Connected)
            throw new IOException(I18n.Diagnostic("The selected Windows device is not reachable.", "4c568510560e"));
        return entry.Device;
    }
    private (WindowsCastReview View,WindowsShareSelection Selection) ReviewWindowsCast(WindowsCastRequest request)
    {
        TvLibrary.Require();RequireNetworkAction("https","offer");
        if(request.Kind is not ("cast-video" or "cast-audio") || (request.Item==null)==(request.Path==null))
            throw new FormatException(I18n.Diagnostic("Select a Windows playback device and local media file.", "3f5283cb9730"));
        var device=ReviewedWindowsDevice(request.Kind,request.Device);
        var files=ReviewWindowsShare(state,new(request.Item==null?null:[request.Item],request.Path==null?null:[request.Path]));
        var file=files.Files.Single();
        string extension=System.IO.Path.GetExtension(file.Path).ToLowerInvariant();
        string[] audio=[".mp3",".wav",".flac",".m4a",".aac",".wma",".ogg",".opus"];
        string[] video=[".mp4",".m4v",".mkv",".avi",".wmv",".mov",".webm",".ts",".mpeg",".mpg"];
        if(!audio.Contains(extension) && (request.Kind!="cast-video" || !video.Contains(extension)))
            throw new FormatException(I18n.Diagnostic("Select a supported local audio or video file.", "04f7cba4e0bd"));
        string revision=BroadcastRevision(new{Profile=Storage.Root,Device=device,File=file,request.WindowsRoute});
        return (new(revision,device,files.Review.Files[0],"Windows · Local Playback Device"),file);
    }
    public WindowsCastReview PreviewWindowsCast(WindowsCastRequest request)
    {lock(gate)return ReviewWindowsCast(request).View;}
    public bool SubmitWindowsCast(WindowsCastRequest request)
    {
        Action<WindowsCastLaunch> handler;WindowsCastLaunch launch;
        lock(gate)
        {
            var review=ReviewWindowsCast(request).View;
            if(offlineFixture || !request.Confirm || !request.WindowsRoute || request.Revision!=review.Revision)
                throw new FormatException(I18n.Diagnostic("Confirm the Windows device transfer with the connection displayed.", "7b491afad9cc"));
            if(windowsCastActive!=null)throw new IOException(I18n.Diagnostic("A Windows media transmission is already running.", "c873784fff4d"));
            handler=WindowsCastRequested??throw new IOException(I18n.Diagnostic("For Windows Media Transfer, open the desktop app.", "6e5b44ef8d37"));
            launch=new(Storage.Root,request);
        }
        handler(launch);return true;
    }
    internal (string Id,FileStream File,WindowsCastReview Review) OpenReviewedWindowsCast(WindowsCastLaunch launch)
    {
        lock(gate)
        {
            TvLibrary.Require(launch.Profile);
            var reviewed=ReviewWindowsCast(launch.Request);
            if(offlineFixture || !launch.Request.Confirm || !launch.Request.WindowsRoute ||
                launch.Request.Revision!=reviewed.View.Revision || windowsCastActive!=null)
                throw new FormatException(I18n.Diagnostic("The media release has been changed or is already underway.", "89652d2b583a"));
            var file=LocalShareFiles.Open(reviewed.Selection.Path,true);
            try
            {
                if(file.Length!=reviewed.Selection.Bytes || System.IO.File.GetLastWriteTimeUtc(file.Name).Ticks!=reviewed.Selection.Modified ||
                    LocalShareFiles.SampleSha256(file)!=reviewed.Selection.Sample)throw new IOException(I18n.Diagnostic("The local media file has been changed.", "8b0fd26d9129"));
                string id=Guid.NewGuid().ToString("N");
                windowsCastCommands.Clear();windowsCastActive=id;
                windowsCastStatus=new("connecting",id,reviewed.View.Device.Name,reviewed.View.File.Name);
                return (id,file,reviewed.View);
            }
            catch{file.Dispose();throw;}
        }
    }
    public WindowsCastStatus WindowsCastCurrent()
    {TvLibrary.Require();lock(gate)return windowsCastStatus;}
    internal bool WindowsDeviceAllowed(string profile,bool offer)=>
        !lifetime.IsCancellationRequested && !LocalUsers.Locked && Storage.Root==profile && AllowsNetworkAction("https",offer?"offer":"fetch");
    internal void SetWindowsCastState(string id,WindowsCastState? value,string? issue=null,bool finish=false)
    {
        lock(gate)
        {
            if(windowsCastActive!=id)return;
            if(value!=null)
                windowsCastStatus=windowsCastStatus with
                {
                    State=value.Failure<0 || value.Error!=0?"failed":value.Ended?"finished":value.State switch
                    {0=>"disconnected",1=>"connected",2=>"rendering",3=>"disconnecting",_=>"connecting"},
                    Paused=value.Paused,Seekable=value.Seekable,Position=value.Position,Duration=value.Duration,Volume=value.Volume,
                    Issue=issue
                };
            else if(finish)windowsCastStatus=windowsCastStatus with{State=issue==null?"stopped":"failed",Issue=issue};
            if(finish){windowsCastActive=null;windowsCastCommands.Clear();}
        }
    }
    public bool ControlWindowsCast(WindowsCastControl request)
    {
        TvLibrary.Require();
        if(!request.Confirm || request.Action is not ("play" or "pause" or "seek" or "volume" or "stop") ||
            request.Action=="volume" && request.Value is <0 or >100 ||
            request.Action=="seek" && request.Value is <0 or >604800000)
            throw new FormatException(I18n.Diagnostic("Examine and confirm the media action.", "6bdcefe2a39f"));
        lock(gate)
        {
            if(windowsCastActive!=request.Id || windowsCastCommands.Count>=16)return false;
            if(request.Action!="stop")RequireNetworkAction("https","offer");
            windowsCastCommands.Enqueue(request);return true;
        }
    }
    internal WindowsCastControl[] TakeWindowsCastCommands(string id)
    {
        lock(gate)
        {
            if(windowsCastActive!=id)return [];
            var result=windowsCastCommands.ToArray();windowsCastCommands.Clear();return result;
        }
    }

    private WindowsDirectReview ReviewWindowsDirect(WindowsDirectRequest request)
    {
        TvLibrary.Require();RequireNetworkAction("https","fetch");
        if(request.Minutes is <1 or >120 || request.Listen && request.Device!=null || !request.Listen && request.Device==null)
            throw new FormatException(I18n.Diagnostic("Select just a Wi-Fi Direct device or limited reception visibility.", "7a17f9cfe131"));
        if(request.Purpose is not ("general" or "miracast-sink" or "miracast-source")||
            request.GroupOwnerIntent is <0 or >14||request.PairingMethod is not ("auto" or "push-button" or "provide-pin" or "display-pin")||
            request.PairingProcedure is not ("auto" or "negotiation" or "invitation"))
            throw new FormatException(I18n.Diagnostic("Check Wi-Fi Direct connection type, group roles and coupling method.", "5e346d57efbf"));
        int intent=request.GroupOwnerIntent??(request.Purpose!="general"?7:request.Listen?14:0);
        var device=request.Listen?null:ReviewedWindowsDevice("wifi-direct",request.Device);
        if(device is {Paired:false} && !request.Pair)throw new FormatException(I18n.Diagnostic("The Wi-Fi Direct device requires a confirmed Windows pairing.", "6b64ca5a9cc9"));
        if(request.Purpose!="general"&&device?.Display is {} display&&(!display.Available||
            request.Purpose=="miracast-sink"&&display.Role is not ("Source" or "Source and recipient")||
            request.Purpose=="miracast-source"&&display.Role is not ("Recipient" or "Secondary recipient" or "Source and recipient")))
            throw new FormatException(I18n.Diagnostic("The selected Wi-Fi display counterpart does not currently offer the desired role.", "a1e516a886cb"));
        string revision=BroadcastRevision(new{Profile=Storage.Root,Device=device,request.Listen,request.Pair,request.Minutes,
            request.Purpose,Intent=intent,request.PairingMethod,request.PairingProcedure});
        return new(revision,device,request.Listen,request.Pair,request.Minutes,request.Purpose,intent,request.PairingMethod,request.PairingProcedure);
    }
    public WindowsDirectReview PreviewWindowsDirect(WindowsDirectRequest request)
    {lock(gate)return ReviewWindowsDirect(request);}
    private void ExpireDirectPending()
    {
        if(windowsDirectPending==null||Environment.TickCount64<windowsDirectPendingUntil)return;
        windowsDirectPending=null;
        windowsDirectStatus=windowsDirectStatus with{State="failed",Issue="The Wi-Fi Direct window could not be opened in time.",Endpoints=[]};
    }
    private string QueueWindowsDirect(WindowsDirectRequest request)
    {
        Action<WindowsDirectLaunch> handler;WindowsDirectLaunch launch;
        lock(gate)
        {
            ExpireDirectPending();
            var review=ReviewWindowsDirect(request);
            if(offlineFixture || !request.Confirm || request.Revision!=review.Revision || windowsDirectActive!=null || windowsDirectPending!=null)
                throw new FormatException(I18n.Diagnostic("Check and confirm Wi-Fi Direct connection.", "04b4eb08a094"));
            handler=WindowsDirectRequested??throw new IOException(I18n.Diagnostic("For Wi-Fi Direct open the desktop app.", "6d09ead3d653"));
            string id=Guid.NewGuid().ToString("N");
            windowsDirectPending=id;windowsDirectPendingUntil=Environment.TickCount64+20000;
            windowsDirectStatus=new("opening-window",id,review.Device?.Id,review.Device?.Name,Endpoints:[],RequestId:id,
                Purpose:review.Purpose,GroupOwnerIntent:review.GroupOwnerIntent,PairingMethod:review.PairingMethod,PairingProcedure:review.PairingProcedure);
            launch=new(Storage.Root,request,id);
        }
        try{handler(launch);}
        catch{FailWindowsDirectLaunch(launch,"Wi-Fi Direct window could not be opened.");throw;}
        return launch.RequestId!;
    }
    public bool SubmitWindowsDirect(WindowsDirectRequest request)
    {_=QueueWindowsDirect(request);return true;}
    public async Task<WindowsDirectStatus> ConnectWindowsDirect(WindowsDirectRequest request,CancellationToken token)
    {
        if(request.Listen||request.WaitSeconds is <1 or >120)
            throw new FormatException(I18n.Diagnostic("Choose a specific Wi-Fi Direct device and a waiting time of 1 to 120 seconds.", "34c10fee6e30"));
        string profile=Storage.Root;
        token.ThrowIfCancellationRequested();
        string id=QueueWindowsDirect(request);
        long until=Environment.TickCount64+request.WaitSeconds*1000L;
        try
        {
            while(true)
            {
                token.ThrowIfCancellationRequested();TvLibrary.Require(profile);
                WindowsDirectStatus status;
                lock(gate)
                {
                    ExpireDirectPending();
                    if(windowsDirectStatus.RequestId!=id)throw new IOException(I18n.Diagnostic("The requested Wi-Fi Direct session has been changed.", "6bedcaa2d20e"));
                    status=windowsDirectStatus;
                }
                if(status.State is "connected" or "failed" or "stopped" or "disconnected"||Environment.TickCount64>=until)return status;
                await Task.Delay(250,token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException)
        {
            lock(gate)
            {
                if(windowsDirectPending==id)
                {windowsDirectPending=null;windowsDirectStatus=windowsDirectStatus with{State="stopped",Endpoints=[]};}
                else if(windowsDirectStatus.RequestId==id&&windowsDirectActive is {} active)
                {windowsDirectCommands.Clear();windowsDirectCommands.Enqueue(new(active,"stop",Confirm:true));}
            }
            throw;
        }
    }
    internal void FailWindowsDirectLaunch(WindowsDirectLaunch launch,string issue)
    {
        lock(gate)
        {
            if(launch.RequestId==null||windowsDirectPending!=launch.RequestId)return;
            windowsDirectPending=null;
            windowsDirectStatus=windowsDirectStatus with{State="failed",Issue=issue,Endpoints=[]};
        }
    }
    internal (string Id,WindowsDirectReview Review) OpenReviewedWindowsDirect(WindowsDirectLaunch launch)
    {
        lock(gate)
        {
            TvLibrary.Require(launch.Profile);
            ExpireDirectPending();
            var review=ReviewWindowsDirect(launch.Request);
            if(offlineFixture || !launch.Request.Confirm || launch.Request.Revision!=review.Revision || windowsDirectActive!=null ||
                launch.RequestId==null&&windowsDirectPending!=null||launch.RequestId!=null&&windowsDirectPending!=launch.RequestId)
                throw new FormatException(I18n.Diagnostic("Wi-Fi Direct selection has been changed or a session is already running.", "6c366196492f"));
            windowsDirectPending=null;
            string id=Guid.NewGuid().ToString("N");windowsDirectActive=id;windowsDirectCommands.Clear();
            windowsDirectStatus=new(review.Listen?"listening":"connecting",id,review.Device?.Id,review.Device?.Name,Endpoints:[],RequestId:launch.RequestId,
                Purpose:review.Purpose,GroupOwnerIntent:review.GroupOwnerIntent,PairingMethod:review.PairingMethod,PairingProcedure:review.PairingProcedure);
            return (id,review);
        }
    }
    public WindowsDirectStatus WindowsDirectCurrent()
    {TvLibrary.Require();lock(gate){ExpireDirectPending();return windowsDirectStatus;}}
    internal void SetWindowsDirectState(string id,WindowsDirectState? current,string? issue=null,bool finish=false)
    {
        lock(gate)
        {
            if(windowsDirectActive!=id)return;
            if(current!=null)
                windowsDirectStatus=windowsDirectStatus with
                {
                    State=current.Phase switch{1=>"listening",2=>"pairing",3=>"awaiting-pair-confirmation",4=>"connecting",
                        5=>current.Endpoints.Length==0?"awaiting-address":"connected",6=>"disconnected",7=>"failed",_=>"connecting"},
                    Device=current.DeviceId.Length==0?windowsDirectStatus.Device:current.DeviceId,
                    Name=current.Name.Length==0?windowsDirectStatus.Name:current.Name,
                    Offer=current.Offer,PairPrompt=current.Prompt,PairKind=current.PairKind,Endpoints=current.Endpoints,Issue=issue,
                    Publication=current.Publication,PublicationError=current.PublicationError,PairResult=current.PairResult,Failure=current.Failure
                };
            else if(finish)windowsDirectStatus=windowsDirectStatus with{State=issue==null?"stopped":"failed",Offer=0,
                PairPrompt=0,PairKind=0,Endpoints=[],Issue=issue};
            if(finish){windowsDirectActive=null;windowsDirectCommands.Clear();}
        }
    }
    public bool ControlWindowsDirect(WindowsDirectControl request)
    {
        TvLibrary.Require();
        if(!request.Confirm || request.Action is not ("stop" or "offer"))
            throw new FormatException(I18n.Diagnostic("Confirm Wi-Fi Direct action. Compare or enter pairing codes in the desktop window.", "647df9fad06e"));
        lock(gate)
        {
            ExpireDirectPending();
            if(request.Action=="stop"&&windowsDirectPending==request.Id)
            {
                windowsDirectPending=null;windowsDirectStatus=windowsDirectStatus with{State="stopped",Endpoints=[]};return true;
            }
            if(windowsDirectActive!=request.Id || windowsDirectCommands.Count>=8)return false;
            if(request.Action=="offer")
            {
                RequireNetworkAction("https","fetch");
                if(request.Offer==0 || windowsDirectStatus.Offer!=request.Offer || windowsDirectStatus.Device!=request.Device)
                    throw new FormatException(I18n.Diagnostic("Re-examine the current Wi-Fi Direct offer.", "39f9d05e2dd1"));
            }
            windowsDirectCommands.Enqueue(request);return true;
        }
    }
    internal WindowsDirectControl[] TakeWindowsDirectCommands(string id)
    {
        lock(gate)
        {
            if(windowsDirectActive!=id)return [];
            var result=windowsDirectCommands.ToArray();windowsDirectCommands.Clear();return result;
        }
    }
}
