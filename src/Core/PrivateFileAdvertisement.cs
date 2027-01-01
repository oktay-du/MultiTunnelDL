using System.Net;
using System.Text;

namespace MultiTunnelDL.Core;

internal static class PrivateFileAdvertisement
{
    internal static Task Start(LocalLink link,IPAddress peer,string protocol,string id,int port,
        IEnumerable<string> txt,Func<bool> allowed,Action<string> report,CancellationToken token)
    {
        string instance="MultiTunnelDL-"+id[..12];
        string service=protocol+"._tcp.local";
        return LocalServiceMdns.Advertise(link,service,instance+"."+service,"mtdl-"+id[..12]+".local",port,
            txt.Where(value=>Encoding.UTF8.GetByteCount(value)<=255&&!value.Any(char.IsControl)).ToArray(),
            peer,allowed,report,token);
    }
}
