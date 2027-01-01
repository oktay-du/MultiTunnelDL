using System.Net;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    public const string AresDhtRole="Ares DHT";

    private static async Task<byte[]> AresExchange(DiscoverySeed seed,Transport route,byte[] query,CancellationToken ct)
    {
        if(!route.SupportsTrackerUdp)throw new IOException(I18n.Diagnostic("Ares-DHT requires a protected UDP route.", "fa93d409d734"));
        var ep=IPEndPoint.Parse(seed.Target);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        using var udp=await route.OpenTrackerDatagrams(ep.Address.ToString(),ep.Port,timeout.Token);
        return await udp.Exchange(query,null,timeout.Token);
    }

    public Task<AresDhtBootstrap> QueryAresDht(string id,CancellationToken token) =>
        WithDiscoveryTarget<AresDhtBootstrap>(AresDhtRole,id,async (seed,route,choice,ct)=>
        {
            var wire=await AresExchange(seed,route,AresDht.BootstrapRequest(),ct);
            return new(choice.Name,AresDht.Bootstrap(wire));
        },token);

    public Task<AresDhtSources> QueryAresDhtSources(string id,string sha1,CancellationToken token)
    {
        var request=AresDht.SourceRequest(sha1);
        if(!GetAresSettings().Enabled)throw new IOException(I18n.Diagnostic("Ares file search is turned off.", "16b41003c126"));
        return WithDiscoveryTarget<AresDhtSources>(AresDhtRole,id,async (seed,route,choice,ct)=>
        {
            if(!GetAresSettings().Enabled)throw new IOException(I18n.Diagnostic("Ares file search is turned off.", "16b41003c126"));
            var wire=await AresExchange(seed,route,request,ct);
            return AresDht.Sources(wire,sha1,choice.Name);
        },token);
    }

    public string AddAresDhtContact(string contact)
    {
        if(!LocalSourceLibrary.CanApply(AresDhtRole,contact))
            throw new FormatException(I18n.Diagnostic("A valid public Ares UDP contact is required.", "e4824b163eb3"));
        lock(gate)
        {
            var old=DiscoverySeeds(AresDhtRole);
            if(old.Any(x=>x.Target==contact))return "Contact already in the list.";
            return SaveDiscoverySeeds(AresDhtRole,[..old.Select(x=>x.Target),contact]);
        }
    }

    public static string WithAresDhtSource(string link,AresDhtSources answer,string target)
    {
        var file=AresDownload.Describe(link,requirePeer:false);
        if(!string.Equals(file.Sha1,answer.Sha1,StringComparison.OrdinalIgnoreCase) ||
            !answer.Candidates.Contains(target,StringComparer.Ordinal) ||
            !IPEndPoint.TryParse(target,out var ep) || ep.ToString()!=target || !Gnutella.PublicPeer(ep.Address,ep.Port))
            throw new FormatException(I18n.Diagnostic("The source does not belong to the selected file.", "dcc7157241d5"));
        if(file.Peers.Contains(ep))throw new FormatException("This source is already part of the link.");
        if(file.Peers.Length>=8)throw new FormatException(I18n.Diagnostic("The link already contains eight TCP sources.", "8bd0b006e9e0"));
        return AresLink.EncodeFile(file.Name,file.Size,Convert.FromHexString(file.Sha1),[..file.Peers,ep]);
    }
}
