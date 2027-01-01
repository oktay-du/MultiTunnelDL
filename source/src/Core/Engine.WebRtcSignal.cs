namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private readonly SemaphoreSlim webRtcSignalActions=new(1,1);
    private WebRtcPrivateSignal? webRtcSignal;
    private CancellationTokenSource? webRtcSignalConnect;
    private WebRtcSignalStatus webRtcSignalLast=new();
    private WebRtcSignalTarget SignalTarget(string id,bool media)
    {
        TvLibrary.Require();
        if(media)
        {
            var session=ActiveWebRtcMedia(id);
            if(session.View().State is not ("awaiting-offer" or "awaiting-answer"))
                throw new FormatException(I18n.Diagnostic("The WebRTC media session does not wait for a connection description.", "be52a773aea3"));
            return new(id,true,session.SignalLink,session.SignalPeer,session.SignalOffer,()=>session.Active,
                ()=>session.Description(new(id,true)),(request,token)=>session.Remote(request,token));
        }
        else
        {
            var session=ActiveWebRtc(id);
            if(session.View().State is not ("awaiting-offer" or "awaiting-answer"))
                throw new FormatException(I18n.Diagnostic("The WebRTC file session does not wait for a connection description.", "bb1fa6d5e0a8"));
            return new(id,false,session.SignalLink,session.SignalPeer,session.SignalOffer,()=>session.Active,
                ()=>session.Description(new(id,true)),(request,token)=>session.Remote(request,token));
        }
    }
    public WebRtcSignalStatus WebRtcSignalCurrent()
    {TvLibrary.Require();lock(gate)return webRtcSignal?.View()??webRtcSignalLast;}
    public WebRtcSignalCredentials WebRtcSignalAccess(WebRtcSignalAccess request)
    {
        TvLibrary.Require();WebRtcPrivateSignal? signal;lock(gate)signal=webRtcSignal;
        return signal?.Access(request)??throw new IOException(I18n.Diagnostic("WebRTC connection sharing is not active.", "91ee7f431556"));
    }
    public async Task<WebRtcSignalStatus> StartWebRtcSignal(WebRtcSignalRequest request,CancellationToken token)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("WebRTC signaling is turned off in offline mode.", "c5081d6af891"));
        if(!request.Confirm||request.Port is <0 or >65535||request.Minutes is <1 or >10)
            throw new FormatException(I18n.Diagnostic("Confirm private WebRTC signaling.", "985aa26b7562"));
        await webRtcSignalActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            WebRtcSignalTarget target=SignalTarget(request.Id,request.Media);WebRtcPrivateSignal? previous;
            if(!target.Offer)throw new FormatException(I18n.Diagnostic("The local WebRTC session must have created an offer.", "eaea1b3eb588"));
            _=target.Description();
            lock(gate)
            {
                if(webRtcSignal?.Active==true||webRtcSignalConnect!=null)throw new IOException(I18n.Diagnostic("WebRTC signaling is already active.", "3a05bd5ba29a"));
                previous=webRtcSignal;webRtcSignal=null;
            }
            if(previous!=null)await previous.DisposeAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            string profile=Storage.Root;
            if(request.Discovery)RequireNetworkAction("https","offer");
            bool Allowed()=>!LocalUsers.Locked&&Storage.Root==profile&&!lifetime.IsCancellationRequested&&
                (!request.Discovery||AllowsNetworkAction("https","offer"));
            var signal=new WebRtcPrivateSignal(target,request.Port,request.Minutes,Allowed,lifetime.Token,request.Discovery);
            try
            {
                lock(gate)
                {
                    TvLibrary.Require(profile);if(!Allowed()||!target.Active()||token.IsCancellationRequested)throw new OperationCanceledException(token);
                    webRtcSignal=signal;
                }
                return signal.View();
            }
            catch{await signal.DisposeAsync().ConfigureAwait(false);throw;}
        }
        finally{webRtcSignalActions.Release();}
    }
    public async Task<PrivateMediaDiscovered[]> DiscoverWebRtcSignal(WebRtcSignalDiscoverRequest request,CancellationToken token)
    {
        if(offlineFixture||!request.Confirm||request.Seconds is <3 or >15)
            throw new FormatException(I18n.Diagnostic("Confirm local search for a WebRTC connection share.", "217cacf358bb"));
        RequireNetworkAction("https","fetch");
        var target=SignalTarget(request.Id,request.Media);
        if(target.Offer)throw new FormatException(I18n.Diagnostic("Select a WebRTC response session.", "83e568e692bc"));
        string profile=Storage.Root;
        using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        bool Allowed()=>!LocalUsers.Locked&&Storage.Root==profile&&target.Active()&&
            AllowsNetworkAction("https","fetch")&&!cancellation.IsCancellationRequested;
        var devices=await PrivateMediaDiscovery.Discover(target.Link,"webrtc",request.Seconds,Allowed,cancellation.Token).ConfigureAwait(false);
        return devices.Where(item=>item.Mode==(request.Media?"media":"files")&&
            target.Link.IsPeer(System.Net.IPAddress.Parse(item.Peer),target.Peer)).ToArray();
    }
    public async Task<bool> ConnectWebRtcSignal(WebRtcSignalConnect request,CancellationToken token)
    {
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm private WebRTC signaling.", "985aa26b7562"));
        _=WebRtcSignalWire.Code(request.Code);_=LocalSendProtocol.Pin(request.Fingerprint);
        await webRtcSignalActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var target=SignalTarget(request.Id,request.Media);
            if(target.Offer)throw new FormatException(I18n.Diagnostic("The local WebRTC session must prepare a response.", "47db6e4f2099"));
            WebRtcPrivateSignal? previous;
            lock(gate)
            {
                if(webRtcSignal?.Active==true||webRtcSignalConnect!=null)throw new IOException(I18n.Diagnostic("WebRTC signaling is already active.", "3a05bd5ba29a"));
                previous=webRtcSignal;webRtcSignal=null;
            }
            if(previous!=null)await previous.DisposeAsync().ConfigureAwait(false);
            string profile=Storage.Root,id=Guid.NewGuid().ToString("N");
            using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
            lock(gate)
            {
                webRtcSignalConnect=cancellation;
                webRtcSignalLast=new(id,"connecting",target.Id,target.Media,target.Peer.ToString(),request.Port,LocalSendProtocol.Pin(request.Fingerprint));
            }
            bool Allowed()=>!LocalUsers.Locked&&Storage.Root==profile&&!lifetime.IsCancellationRequested;
            try
            {
                bool result=await WebRtcPrivateSignal.Connect(target,request,Allowed,cancellation.Token).ConfigureAwait(false);
                lock(gate)webRtcSignalLast=webRtcSignalLast with{State="completed"};return result;
            }
            catch(Exception error)when(error is not OutOfMemoryException)
            {
                lock(gate)webRtcSignalLast=webRtcSignalLast with{State="closed",Issue=error is OperationCanceledException?null:"WebRTC connection could not be passed."};
                throw;
            }
            finally{lock(gate)if(webRtcSignalConnect==cancellation)webRtcSignalConnect=null;}
        }
        finally{webRtcSignalActions.Release();}
    }
    public async Task<bool> StopWebRtcSignal(WebRtcSignalStop request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("End WebRTC connection release confirm.", "9da37315c33e"));
        CancellationTokenSource? connect;lock(gate)connect=webRtcSignalLast.Id==request.Id?webRtcSignalConnect:null;
        if(connect!=null){try{await connect.CancelAsync().ConfigureAwait(false);}catch(ObjectDisposedException){}return true;}
        await webRtcSignalActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            WebRtcPrivateSignal? signal;lock(gate){signal=webRtcSignal;if(signal?.Id!=request.Id)return false;webRtcSignal=null;}
            await signal!.DisposeAsync().ConfigureAwait(false);lock(gate)webRtcSignalLast=signal.View();return true;
        }
        finally{webRtcSignalActions.Release();}
    }
    private async Task FinishWebRtcSignal()
    {
        CancellationTokenSource? connect;lock(gate)connect=webRtcSignalConnect;
        if(connect!=null)try{await connect.CancelAsync().ConfigureAwait(false);}catch(ObjectDisposedException){}
        await webRtcSignalActions.WaitAsync().ConfigureAwait(false);
        try
        {
            WebRtcPrivateSignal? signal;lock(gate){signal=webRtcSignal;webRtcSignal=null;}
            if(signal!=null)await signal.DisposeAsync().ConfigureAwait(false);
        }
        finally{webRtcSignalActions.Release();}
    }
}
