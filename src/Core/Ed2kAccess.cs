namespace MultiTunnelDL.Core;

// Existing profiles inherit their single protected path unless a role explicitly selects another.
// Disabling a source leaves the saved addresses intact and does not opt in to another route.
public sealed record Ed2kAccess(bool SearchServers=true,bool SearchKad=true,bool Download=true,
    bool ResolveServers=true,bool ResolveKad=true,bool Receive=true,bool? SearchHost=null,bool? ReceiveHost=null)
{
    internal static bool? ParseRoute(string value)=>value.ToLowerInvariant() switch
    {
        "inherit"=>null,"app"=>false,"host"=>true,_=>throw new FormatException(I18n.Diagnostic("VPN path · inherit, app or host.", "aa951272abed"))
    };
    internal static Ed2kAccess Read(Settings s)=>s.Ed2kAccess??new(false,false,false,false,false,false);
    internal static bool CanDownload(Settings s)=>s.Ed2kDownloads && Read(s).Download;
    internal static bool UsesKad(Settings s)=>Engine.NetworkPermits(s,"ed2k","sources") && Read(s).ResolveKad && !string.IsNullOrWhiteSpace(s.Ed2kKadNodes);
    internal static bool CanSearch(Settings s)=>s.Ed2kDownloads &&
        (Read(s).SearchServers && !string.IsNullOrWhiteSpace(s.Ed2kServers) ||
         Read(s).SearchKad && !string.IsNullOrWhiteSpace(s.Ed2kKadNodes));
    internal static bool SearchViaHost(Settings s)=>Read(s).SearchHost??s.Ed2kUseHostVpn;
    internal static bool ReceiveViaHost(Settings s)=>Read(s).ReceiveHost??s.Ed2kUseHostVpn;
    internal static bool CanReceive(Settings s)=>s.Ed2kDownloads && Read(s).Receive;
}

public sealed partial class Engine
{
    private readonly HashSet<CancellationTokenSource> ed2kSearchScopes=[];
    private void CancelEd2kSearches()
    {
        foreach(var operation in ed2kSearchScopes)_=operation.CancelAsync();
    }
    public object Ed2kRoles()
    {
        lock(gate)
        {
            var s=state.Settings;
            var rules=Ed2kAccess.Read(s);
            return new{enabled=s.Ed2kDownloads,search=Ed2kAccess.CanSearch(s),download=Ed2kAccess.CanDownload(s),
                receiveAllowed=Ed2kAccess.CanReceive(s),rules.SearchServers,rules.SearchKad,rules.ResolveServers,rules.ResolveKad,
                searchPath=PathName(Ed2kAccess.SearchViaHost(s)),downloadPath=PathName(s.Ed2kUseHostVpn),
                receivePath=PathName(Ed2kAccess.ReceiveViaHost(s)),requiresProtectedUdpForDownload=Ed2kAccess.UsesKad(s),
                listening=ed2kShareRun!=null,permissionIsNotProof=true};
        }
        static string PathName(bool host)=>host?"filtered-windows-vpn":"app-vpn";
    }
}
