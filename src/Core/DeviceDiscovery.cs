namespace MultiTunnelDL.Core;

public sealed record DeviceDiscoveryRequest(string Adapter,string[]? Protocols=null,int Seconds=8,string? AdapterId=null,
    bool AnnounceLocalSend=false,bool AllowAirDropLan=false,bool Confirm=false,bool Bluetooth=false,bool ActiveBluetooth=false,bool OtherBluetooth=false,
    bool BluetoothClassic=false,bool WifiDirect=false,bool WindowsCast=false,bool ActiveHuawei=false);
public sealed record DeviceDiscoveryProtocol(string Id,string Name,bool Available,string? Issue=null);
public sealed record DeviceDiscoveryProtocolResult(string Id,string State,int Count,string? Issue=null);
public sealed record DeviceDiscoveryGroup(string Adapter,string AdapterId,string Peer,PrivateMediaDiscovered[] Services);
public sealed record DeviceDiscoveryResult(DeviceDiscoveryGroup[] Groups,DeviceDiscoveryProtocolResult[] Protocols,
    BluetoothNearbyDevice[]? Bluetooth=null,WindowsNearbyDevice[]? Windows=null);

internal static class DeviceDiscovery
{
    private static readonly (string Id,string Name)[] Descriptions=
    [
        ("airplay","Apple AirPlay"),("raop","AirPlay-Audio (RAOP)"),("cast","Google Cast"),
        ("dlna-renderer","DLNA playback"),("dlna-server","DLNA-Medienbibliothek"),("roku","Roku"),("sonos","Sonos"),
        ("snapcast","Snapcast"),("daap","DAAP Music Library"),("dacp","DACP control"),("mpd","MPD"),("soundbridge","Roku SoundBridge (RCP)"),
        ("lms","Lyrion / Squeezebox"),
        ("smb","SMB / Windows"),("nfs","NFS"),("webdav","WebDAV"),("sftp","SFTP"),("ftp","FTP / FTPS"),
        ("syncthing","Syncthing"),("localsend","LocalSend"),("quick-share","Quick Share"),
        ("nearby-sharing","Windows Nearby Sharing"),("kde-connect","KDE Connect"),("airdrop","AirDrop"),
        ("huawei-share","Huawei Share / DSoftBus"),
        ("xiaomi-lyra","Xiaomi HyperConnect / Lyra"),
        ("webrtc","WebRTC-Verbindungsfreigabe")
    ];

    private static string? Unavailable(LocalLinkAdapter adapter,string kind,bool airDropLan)
    {
        bool ipv6=System.Net.IPAddress.Parse(adapter.Address).AddressFamily==System.Net.Sockets.AddressFamily.InterNetworkV6;
        if(kind=="airdrop"&&!adapter.NativeAwdl&&!airDropLan)return "AWDL or explicitly approved LAN mode is required.";
        if((PrivateMediaDiscovery.SupportsMdns(kind)||kind is "airdrop" or "quick-share" or "localsend" or
            "dlna-renderer" or "dlna-server" or "roku" or "sonos" or "huawei-share"||kind=="syncthing"&&ipv6)&&!adapter.Multicast)
            return "The adapter does not support multicast.";
        if(ipv6&&kind is ("dlna-renderer" or "dlna-server" or "roku" or "sonos" or "localsend" or "quick-share" or "nearby-sharing" or "huawei-share" or "xiaomi-lyra"))
            return "Select a local IPv4 address for this recognition.";
        if(kind=="nearby-sharing"&&adapter.PrefixLength>=31)return "The adapter does not have an IPv4 broadcast address.";
        if(kind=="lms"&&!LmsDiscovery.Supported(adapter))return "For LMS detection, select a local IPv4 broadcast adapter.";
        return null;
    }

    internal static DeviceDiscoveryProtocol[] Protocols(LocalLinkAdapter adapter,bool airDropLan)=>
        Descriptions.Select(item=>
        {
            string? issue=Unavailable(adapter,item.Id,airDropLan);
            return new DeviceDiscoveryProtocol(item.Id,item.Name,issue==null,issue);
        }).ToArray();

    private sealed record ProbeResult(string[] Kinds,PrivateMediaDiscovered[] Found,string? Issue=null);
    internal static async Task<DeviceDiscoveryResult> Discover(LocalLink link,DeviceDiscoveryRequest request,
        Func<bool> allowed,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Common local device recognition");
        if(!request.Confirm||request.Seconds is <3 or >90||request.Protocols is {Length:>32})
            throw new FormatException(I18n.Diagnostic("Confirm logs and search duration for local device recognition.", "b38ad747cdbf"));
        var inventory=Protocols(link.View,request.AllowAirDropLan);
        var selected=request.Protocols==null?inventory.Where(item=>item.Available).Select(item=>item.Id).ToArray():
            request.Protocols.Select(value=>value?.Trim().ToLowerInvariant()??"").Distinct(StringComparer.Ordinal).ToArray();
        if(selected.Length==0||selected.Any(kind=>!inventory.Any(item=>item.Id==kind)))
            throw new FormatException(I18n.Diagnostic("Select at least one known device protocol.", "b36448253116"));
        link.RequireAvailable();
        string[] enabled=inventory.Where(item=>item.Available&&selected.Contains(item.Id)).Select(item=>item.Id).ToArray();
        int shortDuration=Math.Min(request.Seconds,15);
        var pending=new List<Task<ProbeResult>>();
        async Task<ProbeResult> Probe(string[] kinds,Func<Task<PrivateMediaDiscovered[]>> operation)
        {
            try
            {
                if(!allowed())throw new IOException(I18n.Diagnostic("The device search has been revoked.", "41842bea2d8c"));
                return new(kinds,await operation().ConfigureAwait(false));
            }
            catch(Exception error)when(error is IOException or System.Net.Sockets.SocketException or FormatException or
                UnauthorizedAccessException or System.Security.Authentication.AuthenticationException or OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                return new(kinds,[],TvLibrary.Title(error.Message,200));
            }
        }
        void Add(string kind,Func<Task<PrivateMediaDiscovered[]>> operation)
        {
            if(enabled.Contains(kind))pending.Add(Probe([kind],operation));
        }
        PrivateMediaDiscovered Result(string kind,string name,string peer,int port,string service,string? id=null,string? mode=null,bool tls=false)=>
            new(kind,name,link.Peer(peer).ToString(),port,link.View.Address,link.View.Id,service,DeviceId:id,Mode:mode,RequiresTls:tls);

        string[] mdns=enabled.Where(PrivateMediaDiscovery.SupportsMdns).ToArray();
        if(mdns.Length>0)pending.Add(Probe(mdns,()=>PrivateMediaDiscovery.DiscoverMdns(link,mdns,shortDuration,allowed,token)));
        string[] ssdp=enabled.Where(kind=>kind is "dlna-renderer" or "dlna-server" or "roku" or "sonos").ToArray();
        if(ssdp.Length>0)pending.Add(Probe(ssdp,()=>PrivateMediaDiscovery.DiscoverSsdp(link,ssdp,shortDuration,allowed,token)));
        Add("smb",()=>PrivateFileDiscovery.WindowsShares(link,shortDuration,allowed,token));
        Add("lms",()=>LmsDiscovery.Discover(link,shortDuration,allowed,token));
        Add("syncthing",()=>PrivateFileDiscovery.Syncthing(link,request.Seconds,allowed,token));
        Add("kde-connect",()=>KdeConnectDiscovery.Listen(link,request.Seconds,allowed,token));
        Add("huawei-share",()=>HuaweiDiscovery.Listen(link,request.Seconds,allowed,token,request.ActiveHuawei));
        Add("localsend",async()=>(await LocalSendDiscovery.Find(new(link.View.Address,Seconds:shortDuration,
            Announce:request.AnnounceLocalSend,Confirm:true,AdapterId:link.View.Id),allowed,token).ConfigureAwait(false))
            .Select(item=>Result("localsend",item.Name,item.Address,item.Port,item.Method,item.Fingerprint,tls:true)).ToArray());
        Add("quick-share",async()=>(await QuickShareMdns.Discover(link.Address,shortDuration,allowed,token,link.View.Id).ConfigureAwait(false))
            .Select(item=>Result("quick-share",item.Name,item.Address,item.Port,"Nearby mDNS",item.EndpointId,item.DeviceType.ToString(),true)).ToArray());
        Add("nearby-sharing",async()=>(await CdpDiscovery.Discover(link,null,shortDuration,allowed,token).ConfigureAwait(false))
            .Select(item=>Result("nearby-sharing",item.Name,item.Address,item.Port,"CDP presence",mode:item.DeviceType)).ToArray());
        Add("airdrop",async()=>(await AirDropMdns.Discover(link,shortDuration,allowed,token).ConfigureAwait(false))
            .Select(item=>Result("airdrop",TvLibrary.Title(item.Name??item.Instance,100),item.Address,item.Port,
                "AirDrop DNS-SD",item.Instance,item.Flags?.ToString(),true)).ToArray());

        var outcomes=await Task.WhenAll(pending).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if(!allowed()||!link.Available())throw new IOException(I18n.Diagnostic("Local device access has been terminated.", "0a93d68676d5"));
        var found=outcomes.SelectMany(item=>item.Found)
            .GroupBy(item=>(item.Kind,item.Peer,item.Port,item.Path,item.DeviceId))
            .Select(group=>group.First()).Take(1024).ToArray();
        var groups=found.GroupBy(item=>(item.Adapter,item.AdapterId,item.Peer))
            .Select(group=>new DeviceDiscoveryGroup(group.Key.Adapter,group.Key.AdapterId,group.Key.Peer,
                group.OrderBy(item=>item.Kind,StringComparer.Ordinal).ThenBy(item=>item.Port).ToArray()))
            .OrderBy(group=>group.Peer,StringComparer.Ordinal).ToArray();
        var status=inventory.Where(item=>selected.Contains(item.Id)).Select(item=>
        {
            if(!item.Available)return new DeviceDiscoveryProtocolResult(item.Id,"unavailable",0,item.Issue);
            var answers=outcomes.Where(answer=>answer.Kinds.Contains(item.Id)).ToArray();
            int count=found.Count(service=>service.Kind==item.Id);
            string? issue=string.Join(" · ",answers.Where(answer=>answer.Issue!=null).Select(answer=>answer.Issue));
            bool complete=answers.Any(answer=>answer.Issue==null);
            return new DeviceDiscoveryProtocolResult(item.Id,count>0?"found":complete?"none":"failed",count,
                string.IsNullOrWhiteSpace(issue)?null:issue);
        }).ToArray();
        return new(groups,status);
    }
}

public sealed partial class Engine
{
    public static DeviceDiscoveryProtocol[] DeviceDiscoveryProtocols(string adapter,string? adapterId=null,bool allowAirDropLan=false)
    {
        TvLibrary.Require();
        return DeviceDiscovery.Protocols(LocalLink.Select(adapter,adapterId).View,allowAirDropLan);
    }
    public async Task<DeviceDiscoveryResult> DiscoverDeviceServices(DeviceDiscoveryRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the common local device recognition.", "015ba64ece46"));
        RequireNetworkAction("https","fetch");
        if(request.AnnounceLocalSend||request.ActiveHuawei)RequireNetworkAction("https","offer");
        if(request.Seconds is <3 or >90||request.ActiveBluetooth&&!request.Bluetooth||request.OtherBluetooth&&!request.Bluetooth)
            throw new FormatException(I18n.Diagnostic("Check search time and selected radio methods.", "d8dc016f398c"));
        bool radio=request.Bluetooth||request.BluetoothClassic||request.WifiDirect||request.WindowsCast;
        bool lan=request.Protocols is {Length:>0}||request.Protocols==null&&(!string.IsNullOrWhiteSpace(request.Adapter)||!radio);
        if(!lan&&!radio)throw new FormatException(I18n.Diagnostic("Select at least one device protocol.", "106ad1d636cb"));
        LocalLink? link=lan?LocalLink.Select(request.Adapter,request.AdapterId):null;
        string profile=Storage.Root;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        bool Allowed()=>!stop.IsCancellationRequested&&!LocalUsers.Locked&&Storage.Root==profile&&
            AllowsNetworkAction("https","fetch")&&(!(request.AnnounceLocalSend||request.ActiveHuawei)||AllowsNetworkAction("https","offer"));
        async Task<DeviceDiscoveryResult> Lan()
        {
            if(link==null)return new([],[]);
            try{return await DeviceDiscovery.Discover(link,request,Allowed,stop.Token).ConfigureAwait(false);}
            catch(Exception error)when(error is IOException or System.Net.Sockets.SocketException or System.Runtime.InteropServices.COMException)
            {
                return new([],[new("lan","error",0,TvLibrary.Title(error.Message,200))]);
            }
        }
        async Task<(BluetoothNearbyDevice[] Devices,DeviceDiscoveryProtocolResult[] Result)> Bluetooth()
        {
            if(!request.Bluetooth)return ([],[]);
            try
            {
                var found=await DiscoverBluetooth(new(Math.Min(30,request.Seconds),request.ActiveBluetooth,request.OtherBluetooth,-95,true),stop.Token).ConfigureAwait(false);
                return (found,[new("bluetooth-nearby",found.Length==0?"none":"found",found.Length)]);
            }
            catch(Exception error)when(error is IOException or System.Runtime.InteropServices.COMException or NotSupportedException or UnauthorizedAccessException or InvalidOperationException)
            {return ([],[new("bluetooth-nearby","error",0,TvLibrary.Title(error.Message,200))]);}
        }
        async Task<(WindowsNearbyDevice[] Devices,DeviceDiscoveryProtocolResult[] Result)> Windows()
        {
            var kinds=new List<string>();
            if(request.WifiDirect)kinds.Add("wifi-direct");
            if(request.WindowsCast){kinds.Add("cast-video");kinds.Add("cast-audio");}
            if(request.BluetoothClassic)kinds.Add("bluetooth");
            var found=new List<WindowsNearbyDevice>();var reports=new List<DeviceDiscoveryProtocolResult>();
            int seconds=Math.Clamp(request.Seconds/Math.Max(1,kinds.Count),1,20);
            foreach(string kind in kinds)
            {
                if(!Allowed())throw new OperationCanceledException(stop.Token);
                try
                {
                    var devices=await DiscoverWindowsDevices(new(kind,seconds,true),stop.Token).ConfigureAwait(false);
                    found.AddRange(devices);
                    reports.Add(new(kind,devices.Length==0?"none":"found",devices.Length));
                }
                catch(Exception error)when(error is IOException or System.Runtime.InteropServices.COMException or NotSupportedException or UnauthorizedAccessException or InvalidOperationException)
                {reports.Add(new(kind,"error",0,TvLibrary.Title(error.Message,200)));}
            }
            return (found.DistinctBy(device=>(device.Kind,device.Id)).ToArray(),reports.ToArray());
        }
        var local=Lan();var nearby=Bluetooth();var platform=Windows();
        await Task.WhenAll((Task)local,nearby,platform).ConfigureAwait(false);
        if(!Allowed())throw new OperationCanceledException(stop.Token);
        TvLibrary.Require(profile);
        var lanResult=await local.ConfigureAwait(false);var ble=await nearby.ConfigureAwait(false);var win=await platform.ConfigureAwait(false);
        return new(lanResult.Groups,[..lanResult.Protocols,..ble.Result,..win.Result],ble.Devices,win.Devices);
    }
}
