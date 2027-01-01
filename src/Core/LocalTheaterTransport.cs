using System.Net;
using System.Net.Sockets;

namespace MultiTunnelDL.Core;

public sealed record LocalTheaterBinding(string Adapter,string AdapterId);

internal static class LocalTheaterTransport
{
    internal static bool Address(string? value,out Uri uri)
    {
        uri=null!;
        if(value==null || value.Length>2048 || value.Any(c=>char.IsControl(c) || c=='\\') ||
            !Uri.TryCreate(value,UriKind.Absolute,out var parsed) || parsed.Scheme is not ("http" or "https") ||
            parsed.UserInfo!="" || parsed.Query!="" || parsed.Fragment!="" || parsed.Port is <1 or >65535 ||
            !IPAddress.TryParse(parsed.IdnHost,out var ip) || !TunerConfig.PrivateAddress(ip))return false;
        uri=parsed;return true;
    }

    internal static bool SupportedKind(string kind)=>kind is "kodi" or "home-assistant" or "jellyfin" or "emby" or "plex" or
        "sonarr" or "radarr" or "lidarr" or "readarr" or "prowlarr" or "owntone" or "subsonic";
    internal static bool CanBind(string kind)=>SupportedKind(kind)||kind is "airplay" or "raop" or "cast" or "dlna";
    internal static LocalLink? Link(Uri address,LocalTheaterBinding? binding)
    {
        if(binding==null)return null;
        var link=LocalLink.Select(binding.Adapter,binding.AdapterId);
        _=link.Peer(address.IdnHost);
        return link;
    }
    internal static bool BindingAvailable(Service service)
    {
        if(service.TheaterBinding==null)return true;
        try{return Link(new Uri(service.Url),service.TheaterBinding)?.Available()==true;}
        catch(Exception error)when(error is IOException or FormatException or System.Net.NetworkInformation.NetworkInformationException){return false;}
    }
    internal static async Task<NetworkStream> Connect(Uri address,LocalTheaterBinding? binding,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Manually selected home cinema service");
        if(!Address(address.AbsoluteUri,out var target))throw new FormatException(I18n.Diagnostic("Provide a private IPv4 address of the home theater service.", "483e156d341a"));
        var endpoint=new IPEndPoint(IPAddress.Parse(target.IdnHost),target.Port);
        var link=Link(target,binding);
        if(link!=null)return await link.Connect(endpoint.Address,endpoint.Port,token).ConfigureAwait(false);
        var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(endpoint,token).ConfigureAwait(false);
            return new NetworkStream(socket,ownsSocket:true);
        }
        catch{socket.Dispose();throw;}
    }

    internal static HttpClient Open(Uri address,LocalTheaterBinding? binding=null)
    {
        OfflineTestGuard.RequireLive("Manually selected home cinema service");
        if(!Address(address.AbsoluteUri,out var target))throw new FormatException(I18n.Diagnostic("Provide a private IPv4 address of the home theater service.", "483e156d341a"));
        var endpoint=new IPEndPoint(IPAddress.Parse(target.IdnHost),target.Port);
        _=Link(target,binding);
        return new HttpClient(new SocketsHttpHandler
        {
            UseProxy=false,AllowAutoRedirect=false,UseCookies=false,ConnectTimeout=TimeSpan.FromSeconds(5),
            ConnectCallback=async (context,token)=>
            {
                if(context.DnsEndPoint.Port!=endpoint.Port || !IPAddress.TryParse(context.DnsEndPoint.Host,out var host) ||
                    !host.Equals(endpoint.Address))throw new IOException("The service address has been changed.");
                return await Connect(target,binding,token).ConfigureAwait(false);
            }
        }){Timeout=TimeSpan.FromSeconds(25)};
    }
}
