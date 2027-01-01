using System.Net;
using System.Net.Sockets;

namespace MultiTunnelDL.Core;

public sealed record DiscoveredTheaterEndpoint(string Name,string Kind,string Url,LocalTheaterBinding Binding,
    DlnaCapabilitySource? DlnaInfo=null);
public sealed record DiscoveredTheaterRequest(PrivateMediaDiscovered Device,bool Confirm=false);
public sealed record BoundCastCertificateRequest(string Address,LocalTheaterBinding? Binding=null,bool Confirm=false);

public sealed partial class Engine
{
    public Task<CastCertificateReview> ReviewBoundCastCertificate(BoundCastCertificateRequest request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the single cast device.", "705e869bb16c"));
        return ReviewCastCertificate(request.Address,token,request.Binding);
    }
    // Discovery results only suggest endpoints. Saving and any device
    // authentication remain distinct, explicit service-management actions.
    public async Task<DiscoveredTheaterEndpoint[]> ReviewDiscoveredTheater(DiscoveredTheaterRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the selected home theater device.", "41b6f3dc98b5"));
        var device=request.Device??throw new FormatException(I18n.Diagnostic("Select a device announcement.", "d521c08b83dc"));
        var link=LocalLink.Select(device.Adapter,device.AdapterId);
        var peer=link.Peer(device.Peer);
        if(peer.AddressFamily!=AddressFamily.InterNetwork&&device.Kind!="airplay"||device.Port is <1 or >65535)
            throw new FormatException(I18n.Diagnostic("Select a suitable private address for home theater control.", "05f65a09321f"));
        var binding=new LocalTheaterBinding(link.View.Address,link.View.Id);
        string name=TvLibrary.Title(device.Name,80);
        if(name.Length==0)name=device.Kind;
        switch(device.Kind)
        {
            case "airplay":
            case "raop":
                return [new(name,device.Kind,AirPlayRenderer.Address(new UriBuilder("http",new IPAddress(peer.GetAddressBytes()).ToString(),device.Port).Uri.AbsoluteUri).AbsoluteUri,binding)];
            case "cast":
                return [new(name,"cast",CastRenderer.Address(new UriBuilder("https",peer.ToString(),device.Port).Uri.AbsoluteUri).AbsoluteUri,binding)];
            case "dlna-renderer":
                if(device.RequiresTls||device.Path is not {Length:>0 and <=512}||!device.Path.StartsWith('/')||
                    device.Path.Contains('?')||device.Path.Contains('#')||device.Path.Any(char.IsControl))
                    throw new FormatException(I18n.Diagnostic("Select a supported HTTP DLNA device description.", "537dd4048d03"));
                var description=new UriBuilder("http",peer.ToString(),device.Port,device.Path).Uri;
                return await WithDlna(ct=>DlnaRenderer.DescribeRenderers(description,binding,ct),token).ConfigureAwait(false);
            default:throw new FormatException(I18n.Diagnostic("Select an AirPlay, RAOP, Cast or DLNA playback device.", "7bea8b9fd4ef"));
        }
    }
}
