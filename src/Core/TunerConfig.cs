using System.Net;
using System.Net.Sockets;

namespace MultiTunnelDL.Core;

internal sealed record TunerTarget(Uri Address,IPEndPoint Endpoint,bool Udp,IPAddress? LocalInterface=null,IPAddress? Sender=null,
    string? AdapterId=null)
{
    internal bool Multicast=>Address.Scheme is "udp" or "rtp";
    internal bool Http=>Address.Scheme=="http";
    internal string Kind=>Multicast?"multicast":Http?"tuner-http":"rtsp";
    internal IPAddress Device=>Sender??Endpoint.Address;
    internal string Stamp=>TvLibrary.Hash(Address.AbsoluteUri+"\n"+Endpoint.Address+"\n"+Endpoint.Port+"\n"+Udp+
        "\n"+LocalInterface+"\n"+Sender+(Http?"\n"+AdapterId:""));
}

internal static class TunerConfig
{
    internal const string Route="local-tv-tuner";
    internal static bool IsKind(string? kind)=>kind is "rtsp" or "multicast" or "tuner-http";
    private static TvReceptionCapacity Capacity(IPAddress address)=>new("tuner:"+address,TvLibrary.TunerCapacity(address),"Home tuner");
    internal static bool RecordingInUse(IPAddress address)=>ReceptionCapacity.RecordingsFull(Capacity(address));
    internal static Task<ReceptionCapacity.Lease> Acquire(IPAddress address,bool recording,CancellationToken token)=>
        ReceptionCapacity.Acquire(Capacity(address),recording,token);

    internal static (Uri Address,IPEndPoint Endpoint) Parse(string? value)
    {
        if(string.IsNullOrWhiteSpace(value) || value.Length>2048 || value.Any(char.IsControl) ||
            value.Contains("%0d",StringComparison.OrdinalIgnoreCase) || value.Contains("%0a",StringComparison.OrdinalIgnoreCase) ||
            !Uri.TryCreate(value,UriKind.Absolute,out var uri) || uri.Scheme!="rtsp" || uri.UserInfo!="" || uri.Fragment!="" ||
            !IPAddress.TryParse(uri.IdnHost,out var ip) || ip.AddressFamily!=AddressFamily.InterNetwork)
            throw new FormatException(I18n.Diagnostic("Specify an RTSP address with the local IPv4 address of the tuner.", "e1a4cda12f83"));
        if(!PrivateAddress(ip))
            throw new FormatException(I18n.Diagnostic("Only one private IPv4 address on the home network is allowed.", "3f1ca88ba691"));
        int port=uri.Port<0?554:uri.Port;
        if(port is <1 or >65535)throw new FormatException(I18n.Diagnostic("Invalid RTSP port.", "c5c34d060bff"));
        return (uri,new(ip,port));
    }
    internal static bool PrivateAddress(IPAddress ip)
    {
        if(ip.AddressFamily!=AddressFamily.InterNetwork)return false;
        byte[] octets=ip.GetAddressBytes();
        return octets[0]==10 || octets[0]==172 && octets[1] is >=16 and <=31 || octets[0]==192 && octets[1]==168;
    }
    internal static TunerTarget ParseMulticast(string? value,string? localInterface,string? sender)
    {
        if(string.IsNullOrWhiteSpace(value) || value.Length>2048 || value.Any(char.IsControl) ||
            !Uri.TryCreate(value,UriKind.Absolute,out var uri) || uri.Scheme is not ("udp" or "rtp") ||
            uri.UserInfo!="" || uri.Query!="" || uri.Fragment!="" || uri.AbsolutePath is not ("" or "/") || uri.Port is <1 or >65535 ||
            !IPAddress.TryParse(uri.IdnHost,out var group) || group.AddressFamily!=AddressFamily.InterNetwork ||
            group.GetAddressBytes()[0]!=239 || !IPAddress.TryParse(localInterface,out var adapter) || !PrivateAddress(adapter) ||
            !IPAddress.TryParse(sender,out var host) || !PrivateAddress(host) || host.Equals(adapter))
            throw new FormatException(I18n.Diagnostic("Specify a local multicast group 239.x.x.x with port, private adapter IP and private transmitter IP.", "bae1f6ea53fc"));
        return new(uri,new(group,uri.Port),true,adapter,host);
    }

    internal static TunerTarget ParseHttp(string? value,string? localInterface,string? adapterId)
    {
        if(string.IsNullOrWhiteSpace(value)||value.Length>2048||value.Any(c=>char.IsControl(c)||c=='\\')||
            !Uri.TryCreate(value,UriKind.Absolute,out var uri)||uri.Scheme!="http"||uri.UserInfo!=""||uri.Fragment!=""||
            uri.Port is <1 or >65535||!IPAddress.TryParse(uri.IdnHost,out var peer)||!PrivateAddress(peer)||
            !IPAddress.TryParse(localInterface,out var adapter)||!PrivateAddress(adapter)||peer.Equals(adapter)||
            string.IsNullOrWhiteSpace(adapterId)||adapterId.Length>256||
            !System.Text.RegularExpressions.Regex.IsMatch(uri.AbsolutePath,@"^/(?:auto|tuner[0-9]{1,2})/v[0-9]{1,8}(?:\.[0-9]{1,6})?$",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            throw new FormatException(I18n.Diagnostic("Specify a local HDHomeRun HTTP transmitter address and the selected home network adapter.", "5cb58bfd5c5b"));
        if(uri.Query is not ("" or "?transcode=none" or "?transcode=heavy" or "?transcode=mobile" or
            "?transcode=internet480" or "?transcode=internet360" or "?transcode=internet240" or "?transcode=internet720"))
            throw new FormatException(I18n.Diagnostic("Unknown HDHomeRun Transcode mode.", "7fdad42cf402"));
        return new(uri,new(peer,uri.Port),false,adapter,AdapterId:adapterId);
    }
}
