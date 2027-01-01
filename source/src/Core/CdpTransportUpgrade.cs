using System.Globalization;
using System.Net;

namespace MultiTunnelDL.Core;

// MS-CDP 2.2.2.3.11–2.2.2.3.16: an upgrade is identified by a
// 16-byte value which must be echoed on the protected replacement channel.
internal static class CdpTransportUpgrade
{
    internal const byte Request=9,Response=10,Finalize=11,Finalized=12,TransportRequest=13,TransportConfirmed=14,Failure=15;
    internal const ushort Tcp=2;

    internal static void WriteMetadata(CdpWire.Writer writer)
    {
        writer.U16(1);writer.U16(Tcp);writer.U32(0);
    }
    internal static bool ReadMetadata(CdpWire.Reader reader)
    {
        int count=reader.U16();
        if(count>16)throw CdpWire.Invalid();
        bool tcp=false;var seen=new HashSet<ushort>();
        for(int i=0;i<count;i++)
        {
            ushort type=reader.U16();uint length=reader.U32();
            if(length>4096 || !seen.Add(type))throw CdpWire.Invalid();
            _=reader.Slice((int)length);
            if(type==Tcp)tcp=true;
        }
        return tcp;
    }
    internal static void WriteEndpoints(CdpWire.Writer writer,NearbyUpgradeEndpoint[] endpoints)
    {
        writer.U16((ushort)endpoints.Length);
        foreach(var endpoint in endpoints)
        {
            writer.Text(new IPAddress(endpoint.Route.Link.Address.GetAddressBytes()).ToString());
            writer.Text(endpoint.Port.ToString(CultureInfo.InvariantCulture));writer.U16(Tcp);
        }
        WriteMetadata(writer);
    }
    internal static NearbyUpgradeEndpoint[] ReadEndpoints(CdpWire.Reader reader,NearbyLanRoute route)
    {
        int count=reader.U16();
        if(count>16)throw CdpWire.Invalid();
        var offered=new List<(IPAddress Address,int Port)>();
        for(int i=0;i<count;i++)
        {
            string host=reader.Text(128),service=reader.Text(64);ushort type=reader.U16();
            if(type==Tcp && IPAddress.TryParse(host,out var address) &&
                int.TryParse(service,NumberStyles.None,CultureInfo.InvariantCulture,out int port) && port is >=1 and <=65535)
                offered.Add((address,port));
        }
        bool tcp=ReadMetadata(reader);reader.End();
        return tcp?route.Choices.SelectMany(choice=>offered.Where(value=>choice.Matches(value.Address))
            .Select(value=>new NearbyUpgradeEndpoint(choice,value.Port))).DistinctBy(value=>(value.Route.Link.View.Id,value.Route.Peer,value.Port)).ToArray():[];
    }
}
