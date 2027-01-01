using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MultiTunnelDL.Core;

internal static class LmsDiscovery
{
    private const int Port=3483;
    private static readonly byte[] Request=[(byte)'e',.. "NAME"u8.ToArray(),0,.. "JSON"u8.ToArray(),0,
        .. "VERS"u8.ToArray(),0,.. "UUID"u8.ToArray(),0];
    internal static bool Supported(LocalLinkAdapter adapter)=>IPAddress.TryParse(adapter.Address,out var ip)&&
        ip.AddressFamily==AddressFamily.InterNetwork&&adapter.PrefixLength is >0 and <31;
    private static PrivateMediaDiscovered? Decode(LocalLink link,IPAddress sender,ReadOnlySpan<byte> data)
    {
        if(data.Length is <6 or >1450||data[0]!='E')return null;
        var tags=new Dictionary<string,string>(StringComparer.Ordinal);
        int offset=1;
        while(offset<data.Length)
        {
            if(data.Length-offset<5)return null;
            string key=Encoding.ASCII.GetString(data.Slice(offset,4));int length=data[offset+4];offset+=5;
            if(length>data.Length-offset||!tags.TryAdd(key,new UTF8Encoding(false,true).GetString(data.Slice(offset,length))))return null;
            offset+=length;
        }
        if(!int.TryParse(tags.GetValueOrDefault("JSON"),NumberStyles.None,CultureInfo.InvariantCulture,out int port)||port is <1 or >65535)return null;
        string name=TvLibrary.Title(tags.GetValueOrDefault("NAME"),120);
        if(name.Length==0)name="Lyrion Music Server";
        // The source address is authoritative; a broadcast never approves a redirected address.
        return new("lms",name,link.Peer(sender.ToString()).ToString(),port,link.View.Address,link.View.Id,"LMS UDP/TLV",
            DeviceId:TvLibrary.Title(tags.GetValueOrDefault("UUID"),80),Mode:TvLibrary.Title(tags.GetValueOrDefault("VERS"),40));
    }
    internal static async Task<PrivateMediaDiscovered[]> Discover(LocalLink link,int seconds,Func<bool> allowed,CancellationToken owner)
    {
        OfflineTestGuard.RequireLive("Lyrion music server recognition");
        if(!Supported(link.View)||seconds is <3 or >15||!allowed())throw new FormatException(I18n.Diagnostic("Select local IPv4 broadcast for LMS.", "754ecca03259"));
        link.RequireAvailable();
        uint address=BinaryPrimitives.ReadUInt32BigEndian(link.Address.GetAddressBytes());
        byte[] broadcast=new byte[4];BinaryPrimitives.WriteUInt32BigEndian(broadcast,address|(uint.MaxValue>>link.View.PrefixLength));
        var target=new IPEndPoint(new IPAddress(broadcast),Port);
        using var socket=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);
        socket.EnableBroadcast=true;socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.PacketInformation,true);
        socket.Bind(new IPEndPoint(link.Address,0));
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(owner);stop.CancelAfter(TimeSpan.FromSeconds(seconds));
        var ct=stop.Token;var found=new Dictionary<(string Peer,int Port),PrivateMediaDiscovered>();
        async Task Announce()
        {
            for(int i=0;i<3&&!ct.IsCancellationRequested&&allowed()&&link.Available();i++)
            {await socket.SendToAsync(Request.AsMemory(),SocketFlags.None,target,ct).ConfigureAwait(false);await Task.Delay(1000,ct).ConfigureAwait(false);}
        }
        var sends=Announce();byte[] buffer=new byte[1500];
        try
        {
            while(allowed()&&link.Available()&&found.Count<128)
            {
                var message=await socket.ReceiveMessageFromAsync(buffer.AsMemory(),SocketFlags.None,new IPEndPoint(IPAddress.Any,0),ct).ConfigureAwait(false);
                if(message.PacketInformation.Interface!=link.Index||(message.SocketFlags&SocketFlags.Truncated)!=0||
                    message.RemoteEndPoint is not IPEndPoint remote||remote.Port!=Port||!link.IsPeer(remote.Address))continue;
                try
                {
                    var item=Decode(link,remote.Address,buffer.AsSpan(0,message.ReceivedBytes));
                    if(item!=null)found[(item.Peer,item.Port)]=item;
                }
                catch(Exception error)when(error is DecoderFallbackException or FormatException){}
            }
        }
        catch(OperationCanceledException)when(!owner.IsCancellationRequested){}
        finally{await stop.CancelAsync().ConfigureAwait(false);await sends.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);}
        owner.ThrowIfCancellationRequested();
        if(!allowed()||!link.Available())throw new IOException(I18n.Diagnostic("LMS device detection has been revoked.", "bb6c6696ca4e"));
        return found.Values.OrderBy(item=>item.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
}
