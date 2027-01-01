using System.Net;
using System.Net.Sockets;

namespace MultiTunnelDL.Core;

public sealed record NearbyRecoveryPath(string Adapter,string Peer,int Port,string? AdapterId=null);
public sealed record NearbyRecoveryPathView(string Adapter,string AdapterId,string Peer,int Port,string Transport);

internal sealed record NearbyRecoveryRoute(LocalLink Link,IPAddress Peer,int Port)
{
    internal string Transport=>Link.View.WirelessDirect && !Link.View.NativeAwdl?"Wi-Fi Direct":"WLAN";
    internal NearbyRecoveryPathView View=>new(Link.View.Address,Link.View.Id,Peer.ToString(),Port,Transport);
    internal static NearbyRecoveryRoute[] Review(NearbyRecoveryPath[]? paths,NearbyRecoveryRoute? primary,bool resume,
        bool allowIpv6,bool listener)
    {
        paths??=[];
        if(paths.Length>3 || paths.Length>0 && !resume)
            throw new FormatException(I18n.Diagnostic("Select up to three more transport routes along with file continuation.", "80153176f472"));
        var result=paths.Select(path=>
        {
            var link=LocalLink.Select(path.Adapter,path.AdapterId);
            if(!allowIpv6 && link.IsIpv6 || path.Port is <1 or >65535)
                throw new FormatException(I18n.Diagnostic("Check the IP version and fixed port of the replacement path.", "aefa7f974700"));
            return new NearbyRecoveryRoute(link,link.Peer(path.Peer),path.Port);
        }).ToArray();
        var all=primary==null?result:new[]{primary!}.Concat(result).ToArray();
        if(all.GroupBy(item=>(item.Link.View.Address,item.Link.View.Id,item.Peer.ToString(),item.Port)).Any(group=>group.Count()>1) ||
            listener && all.Where(item=>item.Port!=0).GroupBy(item=>(item.Link.View.Address,item.Link.View.Id,item.Port)).Any(group=>group.Count()>1))
            throw new FormatException(I18n.Diagnostic("Use a replacement route or reception port per local address only once.", "14cb05ebd69b"));
        return result;
    }
    internal static bool Available(NearbyRecoveryRoute? primary,NearbyRecoveryRoute[] alternatives,bool bluetooth)=>
        bluetooth || primary?.Link.Available()==true || alternatives.Any(route=>route.Link.Available());
    // Null is the explicitly selected Bluetooth endpoint. After an upgraded
    // Wi-Fi transport fails the first retry starts with that original endpoint.
    internal static NearbyRecoveryRoute? Select(NearbyRecoveryRoute? primary,NearbyRecoveryRoute[] alternatives,int attempt,bool preferOriginal)
    {
        if(attempt==0 && primary?.Link.Available()!=false)return primary;
        NearbyRecoveryRoute?[] routes=[primary,..alternatives];
        int start=primary==null && preferOriginal?(attempt-1)%routes.Length:attempt%routes.Length;
        for(int offset=0;offset<routes.Length;offset++)
        {
            var route=routes[(start+offset)%routes.Length];
            if(route==null || route.Link.Available())return route;
        }
        throw new IOException(I18n.Diagnostic("None of the confirmed reconnection adapters are available.", "98c6bd8e6860"));
    }
}

internal sealed record NearbyAcceptedTransfer(Stream Stream,NearbyRecoveryRoute? Route)
{
    internal bool Bluetooth=>Route==null;
    internal string Transport=>Route?.Transport??"Bluetooth";
}

// A listener group contains only the exact reviewed IP/port/peer pairs and
// optional original Bluetooth endpoint. All listeners remain owned by one
// short-lived receiving session and are closed together.
internal sealed class NearbyRecoveryListener:IAsyncDisposable
{
    private sealed record Entry(IPrivatePeerListener Listener,NearbyRecoveryRoute? Route);
    private readonly Entry[] entries;
    private int closed;
    private NearbyRecoveryListener(Entry[] entries)=>this.entries=entries;
    internal int Port=>entries[0].Listener.Port;
    internal bool Available=>Volatile.Read(ref closed)==0 && entries.Any(entry=>entry.Listener.Available);
    internal NearbyRecoveryPathView[] Routes=>entries.Where(entry=>entry.Route!=null).Select(entry=>entry.Route!.View).ToArray();
    internal static async Task<NearbyRecoveryListener> Open(NearbyRecoveryRoute? primary,ulong? radio,
        RfcommProtocol protocol,NearbyRecoveryRoute[] alternatives,CancellationToken token,bool authenticated=false)
    {
        var opened=new List<Entry>();
        try
        {
            if(radio is ulong address)
                opened.Add(new(await WindowsRfcomm.Listen(address,protocol,authenticated,token).ConfigureAwait(false),null));
            else Add(primary??throw new FormatException(I18n.Diagnostic("Receiving adapter is missing.", "abfc49fdb3c2")));
            foreach(var route in alternatives){token.ThrowIfCancellationRequested();Add(route);}
            return new(opened.ToArray());
        }
        catch
        {
            foreach(var entry in opened)await entry.Listener.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        void Add(NearbyRecoveryRoute route)
        {
            var listener=new PrivateTcpPeerListener(route.Link,route.Peer,route.Port);
            opened.Add(new(listener,route with{Port=listener.Port}));
        }
    }
    internal async Task<NearbyAcceptedTransfer> Accept(CancellationToken token,bool? bluetoothOnly=null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref closed)!=0,this);
        return await AcceptFrom(entries.Where(entry=>!bluetoothOnly.HasValue||(entry.Route==null)==bluetoothOnly.Value),token).ConfigureAwait(false);
    }
    internal Task<NearbyAcceptedTransfer> AcceptConnections(IPrivatePeerListener? reconnectRadio,bool allowTcp,CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref closed)!=0,this);
        IEnumerable<Entry> choices=allowTcp?entries.Where(entry=>entry.Route!=null):[];
        if(reconnectRadio!=null)choices=choices.Prepend(new(reconnectRadio,null));
        return AcceptFrom(choices,token);
    }
    private static async Task<NearbyAcceptedTransfer> AcceptFrom(IEnumerable<Entry> choices,CancellationToken token)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        var tasks=choices.Where(entry=>entry.Listener.Available)
            .Select(entry=>(entry.Route,Task:entry.Listener.Accept(stop.Token))).ToList();
        Task<Stream>? winner=null;
        try
        {
            while(tasks.Count>0)
            {
                var task=await Task.WhenAny(tasks.Select(item=>item.Task)).ConfigureAwait(false);
                var entry=tasks.First(item=>item.Task==task);
                try
                {
                    var stream=await task.ConfigureAwait(false);
                    winner=task;return new(stream,entry.Route);
                }
                catch(Exception error)when(!token.IsCancellationRequested && error is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
                {tasks.Remove(entry);}
            }
            token.ThrowIfCancellationRequested();
            throw new IOException(I18n.Diagnostic("No confirmed private reception route is accessible.", "c4883f5e0985"));
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            foreach(var pending in tasks.Where(entry=>entry.Task!=winner))
                try{(await pending.Task.ConfigureAwait(false)).Dispose();}
                catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException){}
        }
    }
    public async ValueTask DisposeAsync()
    {
        if(Interlocked.Exchange(ref closed,1)!=0)return;
        foreach(var entry in entries)await entry.Listener.DisposeAsync().ConfigureAwait(false);
    }
}
