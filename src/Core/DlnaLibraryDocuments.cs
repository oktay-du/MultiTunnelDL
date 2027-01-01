using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

internal sealed record DlnaLibraryResource(string Mime,string Address,string Protocol);
internal sealed record DlnaLibraryEntry(string Id,string Name,string Mime,long Bytes,string Address,DlnaLibraryResource[]? Alternatives=null,
    DlnaLibraryMetadata? Metadata=null,string? Artwork=null);

internal static class DlnaLibraryDocuments
{
    internal const string DeviceType="urn:schemas-upnp-org:device:MediaServer:1";
    internal const string DirectoryType="urn:schemas-upnp-org:service:ContentDirectory:1";
    internal const string ConnectionType="urn:schemas-upnp-org:service:ConnectionManager:1";
    private static readonly XNamespace Device="urn:schemas-upnp-org:device-1-0",Service="urn:schemas-upnp-org:service-1-0",
        Soap="http://schemas.xmlsoap.org/soap/envelope/",Control="urn:schemas-upnp-org:control-1-0",
        Didl="urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/",Dc="http://purl.org/dc/elements/1.1/",
        Upnp="urn:schemas-upnp-org:metadata-1-0/upnp/";
    private sealed record Argument(string Name,string Direction,string State);
    private sealed record ActionDefinition(string Name,Argument[] Arguments);
    private static Argument In(string name,string state)=>new(name,"in",state);
    private static Argument Out(string name,string state)=>new(name,"out",state);
    private static readonly ActionDefinition[] DirectoryActions=
    [
        new("Browse",[In("ObjectID","A_ARG_TYPE_ObjectID"),In("BrowseFlag","A_ARG_TYPE_BrowseFlag"),
            In("Filter","A_ARG_TYPE_Filter"),In("StartingIndex","A_ARG_TYPE_Index"),In("RequestedCount","A_ARG_TYPE_Count"),
            In("SortCriteria","A_ARG_TYPE_SortCriteria"),Out("Result","A_ARG_TYPE_Result"),
            Out("NumberReturned","A_ARG_TYPE_Count"),Out("TotalMatches","A_ARG_TYPE_Count"),Out("UpdateID","A_ARG_TYPE_UpdateID")]),
        new("Search",[In("ContainerID","A_ARG_TYPE_ObjectID"),In("SearchCriteria","A_ARG_TYPE_SearchCriteria"),
            In("Filter","A_ARG_TYPE_Filter"),In("StartingIndex","A_ARG_TYPE_Index"),In("RequestedCount","A_ARG_TYPE_Count"),
            In("SortCriteria","A_ARG_TYPE_SortCriteria"),Out("Result","A_ARG_TYPE_Result"),
            Out("NumberReturned","A_ARG_TYPE_Count"),Out("TotalMatches","A_ARG_TYPE_Count"),Out("UpdateID","A_ARG_TYPE_UpdateID")]),
        new("GetSearchCapabilities",[Out("SearchCaps","SearchCapabilities")]),
        new("GetSortCapabilities",[Out("SortCaps","SortCapabilities")]),
        new("GetSystemUpdateID",[Out("Id","SystemUpdateID")])
    ];
    private static readonly ActionDefinition[] ConnectionActions=
    [
        new("GetProtocolInfo",[Out("Source","SourceProtocolInfo"),Out("Sink","SinkProtocolInfo")]),
        new("GetCurrentConnectionIDs",[Out("ConnectionIDs","CurrentConnectionIDs")]),
        new("GetCurrentConnectionInfo",[In("ConnectionID","A_ARG_TYPE_ConnectionID"),Out("RcsID","A_ARG_TYPE_RcsID"),
            Out("AVTransportID","A_ARG_TYPE_AVTransportID"),Out("ProtocolInfo","A_ARG_TYPE_ProtocolInfo"),
            Out("PeerConnectionManager","A_ARG_TYPE_ConnectionManager"),Out("PeerConnectionID","A_ARG_TYPE_ConnectionID"),
            Out("Direction","A_ARG_TYPE_Direction"),Out("Status","A_ARG_TYPE_ConnectionStatus")])
    ];
    private static XElement ServiceNode(string type,string id,string root,string suffix)=>
        new(Device+"service",new XElement(Device+"serviceType",type),new XElement(Device+"serviceId","urn:upnp-org:serviceId:"+id),
            new XElement(Device+"SCPDURL",root+suffix+".xml"),new XElement(Device+"controlURL",root+suffix+"/control"),
            new XElement(Device+"eventSubURL",root+suffix+"/event"));
    internal static string Description(string uuid,string name,string root)=>
        new XElement(Device+"root",new XElement(Device+"specVersion",new XElement(Device+"major",1),new XElement(Device+"minor",0)),
            new XElement(Device+"device",new XElement(Device+"deviceType",DeviceType),new XElement(Device+"friendlyName",name),
                new XElement(Device+"manufacturer","MultiTunnelDL"),new XElement(Device+"modelName","MultiTunnelDL Medienbibliothek"),
                new XElement(Device+"modelNumber","1"),new XElement(Device+"UDN",uuid),
                new XElement(Device+"serviceList",ServiceNode(DirectoryType,"ContentDirectory",root,"directory"),
                    ServiceNode(ConnectionType,"ConnectionManager",root,"connection")))).ToString(SaveOptions.DisableFormatting);

    internal static string Scpd(bool directory)
    {
        var definitions=directory?DirectoryActions:ConnectionActions;
        var variables=definitions.SelectMany(action=>action.Arguments).Select(argument=>argument.State).Distinct(StringComparer.Ordinal);
        XElement Variable(string name)
        {
            string type=name switch
            {
                "SystemUpdateID" or "A_ARG_TYPE_UpdateID" or "A_ARG_TYPE_Count" or "A_ARG_TYPE_Index"=>"ui4",
                "A_ARG_TYPE_ConnectionID" or "A_ARG_TYPE_RcsID" or "A_ARG_TYPE_AVTransportID"=>"i4",_=>"string"
            };
            string[] allowed=name switch
            {
                "A_ARG_TYPE_BrowseFlag"=>["BrowseMetadata","BrowseDirectChildren"],
                "A_ARG_TYPE_Direction"=>["Input","Output"],
                "A_ARG_TYPE_ConnectionStatus"=>["OK","ContentFormatMismatch","InsufficientBandwidth","UnreliableChannel","Unknown"],_=>[]
            };
            bool evented=name is "SystemUpdateID" or "SourceProtocolInfo" or "SinkProtocolInfo" or "CurrentConnectionIDs";
            return new(Service+"stateVariable",new XAttribute("sendEvents",evented?"yes":"no"),new XElement(Service+"name",name),
                new XElement(Service+"dataType",type),allowed.Length==0?null:new XElement(Service+"allowedValueList",
                    allowed.Select(value=>new XElement(Service+"allowedValue",value))));
        }
        return new XElement(Service+"scpd",new XElement(Service+"specVersion",new XElement(Service+"major",1),new XElement(Service+"minor",0)),
            new XElement(Service+"actionList",definitions.Select(definition=>new XElement(Service+"action",new XElement(Service+"name",definition.Name),
                new XElement(Service+"argumentList",definition.Arguments.Select(arg=>new XElement(Service+"argument",new XElement(Service+"name",arg.Name),
                    new XElement(Service+"direction",arg.Direction),new XElement(Service+"relatedStateVariable",arg.State))))))),
            new XElement(Service+"serviceStateTable",variables.Select(Variable))).ToString(SaveOptions.DisableFormatting);
    }
    internal static string ProtocolInfo(string mime)=>"http-get:*:"+mime+":*";
    internal static string SourceProtocols(DlnaLibraryEntry[] entries)=>string.Join(",",entries.SelectMany(entry=>
        new[]{ProtocolInfo(entry.Mime)}.Concat((entry.Alternatives??[]).Select(resource=>resource.Protocol))).Distinct(StringComparer.Ordinal));
    internal static string EventDocument(bool directory,DlnaLibraryEntry[] entries,uint updateId=1)
    {
        XNamespace events="urn:schemas-upnp-org:event-1-0";
        XElement Property(string name,string value)=>new(events+"property",new XElement(name,value));
        XElement[] properties=directory?[Property("SystemUpdateID",updateId.ToString(CultureInfo.InvariantCulture))]:
            [Property("SourceProtocolInfo",SourceProtocols(entries)),Property("SinkProtocolInfo",""),Property("CurrentConnectionIDs","0")];
        return new XElement(events+"propertyset",new XAttribute(XNamespace.Xmlns+"e",events.NamespaceName),properties)
            .ToString(SaveOptions.DisableFormatting);
    }
    internal static string Class(string mime)=>mime.StartsWith("audio/",StringComparison.Ordinal)?"object.item.audioItem.musicTrack":
        mime.StartsWith("image/",StringComparison.Ordinal)?"object.item.imageItem.photo":"object.item.videoItem";
    private static string Group(string mime)=>mime.StartsWith("audio/",StringComparison.Ordinal)?"audio":
        mime.StartsWith("image/",StringComparison.Ordinal)?"images":"video";
    private static string GroupTitle(string group)=>group switch{"audio"=>"Music and audiobooks","images"=>"Images","video"=>"Videos",_=>""};
    private static XElement Item(DlnaLibraryEntry entry,bool grouped,string filter)
    {
        var fields=filter.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        bool Include(string field)=>fields.Contains("*")||fields.Contains(field);
        var item=new XElement(Didl+"item",new XAttribute("id",entry.Id),new XAttribute("parentID",grouped?Group(entry.Mime):"0"),
            new XAttribute("restricted","1"),new XElement(Dc+"title",entry.Name),new XElement(Upnp+"class",Class(entry.Mime)));
        void Add(string field,XName name,string? value)
        {
            if(!string.IsNullOrWhiteSpace(value)&&Include(field))item.Add(new XElement(name,value));
        }
        var metadata=entry.Metadata;
        Add("dc:creator",Dc+"creator",metadata?.Artist);
        Add("upnp:artist",Upnp+"artist",metadata?.Artist);Add("upnp:album",Upnp+"album",metadata?.Album);
        Add("upnp:genre",Upnp+"genre",metadata?.Genre);Add("dc:date",Dc+"date",metadata?.Date);
        Add("dc:description",Dc+"description",metadata?.Description);Add("upnp:director",Upnp+"director",metadata?.Director);
        if(metadata?.Cast is {} cast&&Include("upnp:actor"))
            foreach(string actor in cast.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).Take(20))
                item.Add(new XElement(Upnp+"actor",actor));
        if(entry.Artwork!=null&&(Include("upnp:albumArtURI")||Include("upnp:albumArtURI@*")))
            item.Add(new XElement(Upnp+"albumArtURI",entry.Artwork));
        var original=new XElement(Didl+"res",new XAttribute("protocolInfo",ProtocolInfo(entry.Mime)),new XAttribute("size",entry.Bytes),entry.Address);
        if(metadata?.DurationMs is int milliseconds&&milliseconds>0&&(Include("res")||Include("res@duration")||Include("res@*")))
        {
            var duration=TimeSpan.FromMilliseconds(milliseconds);
            original.SetAttributeValue("duration",FormattableString.Invariant($"{(int)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}.{duration.Milliseconds:000}"));
        }
        item.Add(original);
        foreach(var alternative in entry.Alternatives??[])
            item.Add(new XElement(Didl+"res",new XAttribute("protocolInfo",alternative.Protocol),alternative.Address));
        return item;
    }
    private static XElement Container(int count,string name,string id="0",string parent="-1")=>new(Didl+"container",new XAttribute("id",id),new XAttribute("parentID",parent),
        new XAttribute("restricted","1"),new XAttribute("searchable","1"),new XAttribute("childCount",count),
        new XElement(Dc+"title",name),new XElement(Upnp+"class","object.container.storageFolder"));
    private static string Envelope(XElement payload)=>new XElement(Soap+"Envelope",new XAttribute(XNamespace.Xmlns+"s",Soap.NamespaceName),
        new XAttribute(Soap+"encodingStyle","http://schemas.xmlsoap.org/soap/encoding/"),new XElement(Soap+"Body",payload))
        .ToString(SaveOptions.DisableFormatting);
    internal static string Fault(int code,string message)=>Envelope(new XElement(Soap+"Fault",new XElement("faultcode","s:Client"),
        new XElement("faultstring","UPnPError"),new XElement("detail",new XElement(Control+"UPnPError",
            new XElement(Control+"errorCode",code),new XElement(Control+"errorDescription",message)))));
    internal static (int Status,string Response) Action(bool directory,string actionHeader,byte[] body,DlnaLibraryEntry[] entries,string name,bool grouped=false,uint updateId=1)
    {
        string type=directory?DirectoryType:ConnectionType;
        string prefix=type+"#";
        string header=actionHeader.Trim().Trim('"');
        if(!header.StartsWith(prefix,StringComparison.Ordinal))return (500,Fault(401,"Invalid Action"));
        string action=header[prefix.Length..];
        var definition=(directory?DirectoryActions:ConnectionActions).FirstOrDefault(item=>item.Name==action);
        if(definition==null)return (500,Fault(401,"Invalid Action"));
        var args=new Dictionary<string,string>(StringComparer.Ordinal);
        try
        {
            using var memory=new MemoryStream(body,false);
            using var reader=XmlReader.Create(memory,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=65536});
            var xml=XDocument.Load(reader);
            var nodes=xml.Root?.Element(Soap+"Body")?.Elements().ToArray();
            XNamespace ns=type;
            if(nodes is not [var input] || input.Name!=ns+action)return (500,Fault(402,"Invalid Args"));
            foreach(var element in input.Elements())
                if(element.HasElements || !args.TryAdd(element.Name.LocalName,element.Value))return (500,Fault(402,"Invalid Args"));
            var expected=definition.Arguments.Where(arg=>arg.Direction=="in").Select(arg=>arg.Name).ToArray();
            if(expected.Length!=args.Count || expected.Any(argument=>!args.ContainsKey(argument)))return (500,Fault(402,"Invalid Args"));
        }
        catch(XmlException){return (500,Fault(402,"Invalid Args"));}
        XElement Response(params XElement[] fields)=>new(XName.Get(action+"Response",type),fields);
        if(directory)
        {
            if(action=="GetSystemUpdateID")return (200,Envelope(Response(new XElement("Id",updateId))));
            if(action=="GetSearchCapabilities")return (200,Envelope(Response(new XElement("SearchCaps",DlnaContentSearch.Capabilities))));
            if(action=="GetSortCapabilities")return (200,Envelope(Response(new XElement("SortCaps","dc:title,upnp:class,res@size,upnp:artist,upnp:album,upnp:genre,dc:date"))));
            bool search=action=="Search";
            string filter=args.GetValueOrDefault("Filter")??"*";
            if(filter.Length>4096)return (500,Fault(402,"Invalid Args"));
            if(!uint.TryParse(args["StartingIndex"],NumberStyles.None,CultureInfo.InvariantCulture,out uint start) ||
                !uint.TryParse(args["RequestedCount"],NumberStyles.None,CultureInfo.InvariantCulture,out uint count) ||
                !search&&args["BrowseFlag"] is not ("BrowseMetadata" or "BrowseDirectChildren"))return (500,Fault(402,"Invalid Args"));
            string id=args[search?"ContainerID":"ObjectID"];
            var selected=entries.FirstOrDefault(entry=>entry.Id==id);
            var groups=entries.GroupBy(entry=>Group(entry.Mime)).OrderBy(group=>group.Key).ToArray();
            var folder=grouped?groups.FirstOrDefault(group=>group.Key==id):null;
            if(id!="0"&&selected==null&&folder==null)return (500,Fault(search?710:701,search?"No Such Container":"No Such Object"));
            XElement[] results;int total;
            if(!search&&args["BrowseFlag"]=="BrowseMetadata")
            {results=[id=="0"?Container(grouped?groups.Length:entries.Length,name):folder!=null?
                Container(folder.Count(),GroupTitle(folder.Key),folder.Key,"0"):Item(selected!,grouped,filter)];total=1;}
            else
            {
                if(id!="0"&&folder==null)return (500,Fault(710,"No Such Container"));
                IEnumerable<DlnaLibraryEntry> candidates=folder!=null?folder:entries;
                if(search)
                {
                    try{candidates=candidates.Where(DlnaContentSearch.Parse(args["SearchCriteria"]));}
                    catch(FormatException){return (500,Fault(708,"Unsupported or Invalid Search Criteria"));}
                }
                var rows=!search&&grouped&&id=="0"?
                    groups.Select(group=>new BrowseRow(GroupTitle(group.Key),"object.container.storageFolder",0,
                        Container(group.Count(),GroupTitle(group.Key),group.Key,"0"))):
                    candidates.Select(entry=>new BrowseRow(entry.Name,Class(entry.Mime),entry.Bytes,Item(entry,grouped,filter),entry.Metadata));
                try{rows=Order(rows,args["SortCriteria"]);}
                catch(FormatException){return (500,Fault(709,"Unsupported Sort Criteria"));}
                var materialized=rows.ToArray();total=materialized.Length;
                results=materialized.Skip((int)Math.Min(start,(uint)total)).Take(count==0?total:(int)Math.Min(count,(uint)total))
                    .Select(row=>row.Xml).ToArray();
            }
            string didl=new XElement(Didl+"DIDL-Lite",new XAttribute(XNamespace.Xmlns+"dc",Dc.NamespaceName),
                new XAttribute(XNamespace.Xmlns+"upnp",Upnp.NamespaceName),results).ToString(SaveOptions.DisableFormatting);
            return (200,Envelope(Response(new XElement("Result",didl),new XElement("NumberReturned",results.Length),
                new XElement("TotalMatches",total),new XElement("UpdateID",updateId))));
        }
        if(action=="GetProtocolInfo")return (200,Envelope(Response(new XElement("Source",SourceProtocols(entries)),new XElement("Sink",""))));
        if(action=="GetCurrentConnectionIDs")return (200,Envelope(Response(new XElement("ConnectionIDs","0"))));
        if(args["ConnectionID"]!="0")return (500,Fault(706,"Invalid Connection Reference"));
        return (200,Envelope(Response(new XElement("RcsID",-1),new XElement("AVTransportID",-1),new XElement("ProtocolInfo",""),
            new XElement("PeerConnectionManager",""),new XElement("PeerConnectionID",-1),new XElement("Direction","Output"),new XElement("Status","OK"))));
    }
    private sealed record BrowseRow(string Title,string Class,long Bytes,XElement Xml,DlnaLibraryMetadata? Metadata=null);
    private static IEnumerable<BrowseRow> Order(IEnumerable<BrowseRow> rows,string criteria)
    {
        if(string.IsNullOrEmpty(criteria))return rows;
        string[] fields=criteria.Split(',');
        if(fields.Length>3)throw new FormatException();
        IOrderedEnumerable<BrowseRow>? ordered=null;
        foreach(string raw in fields)
        {
            if(raw.Length<2||raw[0] is not ('+' or '-'))throw new FormatException();
            int direction=raw[0]=='+'?1:-1;
            Comparison<BrowseRow> compare=raw[1..] switch
            {
                "dc:title"=>(a,b)=>StringComparer.OrdinalIgnoreCase.Compare(a.Title,b.Title)*direction,
                "upnp:class"=>(a,b)=>StringComparer.OrdinalIgnoreCase.Compare(a.Class,b.Class)*direction,
                "res@size"=>(a,b)=>a.Bytes.CompareTo(b.Bytes)*direction,
                "upnp:artist"=>(a,b)=>StringComparer.OrdinalIgnoreCase.Compare(a.Metadata?.Artist,b.Metadata?.Artist)*direction,
                "upnp:album"=>(a,b)=>StringComparer.OrdinalIgnoreCase.Compare(a.Metadata?.Album,b.Metadata?.Album)*direction,
                "upnp:genre"=>(a,b)=>StringComparer.OrdinalIgnoreCase.Compare(a.Metadata?.Genre,b.Metadata?.Genre)*direction,
                "dc:date"=>(a,b)=>StringComparer.Ordinal.Compare(a.Metadata?.Date,b.Metadata?.Date)*direction,_=>throw new FormatException()
            };
            var comparer=Comparer<BrowseRow>.Create(compare);
            ordered=ordered==null?rows.OrderBy(row=>row,comparer):ordered.ThenBy(row=>row,comparer);
        }
        return ordered!=null?ordered:rows;
    }
}
