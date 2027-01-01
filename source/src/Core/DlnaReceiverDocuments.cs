using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

internal static class DlnaReceiverDocuments
{
    internal const string DeviceType="urn:schemas-upnp-org:device:MediaRenderer:1";
    internal const string TransportType="urn:schemas-upnp-org:service:AVTransport:1";
    internal const string RenderingType="urn:schemas-upnp-org:service:RenderingControl:1";
    internal const string ConnectionType="urn:schemas-upnp-org:service:ConnectionManager:1";
    internal static readonly string[] DeviceServices=[TransportType,RenderingType,ConnectionType];
    private static readonly XNamespace Device="urn:schemas-upnp-org:device-1-0",Service="urn:schemas-upnp-org:service-1-0",
        Soap="http://schemas.xmlsoap.org/soap/envelope/",Events="urn:schemas-upnp-org:event-1-0";
    private sealed record Variable(string Name,string Type,string[]? Values=null,bool Evented=false,int? Minimum=null,int? Maximum=null);
    private sealed record Argument(string Name,string State,bool Input);
    private sealed record ActionDefinition(string Name,Argument[] Arguments);
    private static Argument In(string name,string state)=>new(name,state,true);
    private static Argument Out(string name,string state)=>new(name,state,false);
    private static readonly Argument Instance=In("InstanceID","A_ARG_TYPE_InstanceID"),Channel=In("Channel","A_ARG_TYPE_Channel");
    private static ActionDefinition Av(string name,params Argument[] arguments)=>new(name,[Instance,..arguments]);
    private static ActionDefinition Rc(string name,params Argument[] arguments)=>new(name,[Instance,Channel,..arguments]);
    private static readonly ActionDefinition[] TransportActions=
    [
        Av("SetAVTransportURI",In("CurrentURI","AVTransportURI"),In("CurrentURIMetaData","AVTransportURIMetaData")),
        Av("SetNextAVTransportURI",In("NextURI","NextAVTransportURI"),In("NextURIMetaData","NextAVTransportURIMetaData")),
        Av("GetMediaInfo",Out("NrTracks","NumberOfTracks"),Out("MediaDuration","CurrentMediaDuration"),Out("CurrentURI","AVTransportURI"),
            Out("CurrentURIMetaData","AVTransportURIMetaData"),Out("NextURI","NextAVTransportURI"),Out("NextURIMetaData","NextAVTransportURIMetaData"),
            Out("PlayMedium","PlaybackStorageMedium"),Out("RecordMedium","RecordStorageMedium"),Out("WriteStatus","RecordMediumWriteStatus")),
        Av("GetTransportInfo",Out("CurrentTransportState","TransportState"),Out("CurrentTransportStatus","TransportStatus"),Out("CurrentSpeed","TransportPlaySpeed")),
        Av("GetPositionInfo",Out("Track","CurrentTrack"),Out("TrackDuration","CurrentTrackDuration"),Out("TrackMetaData","CurrentTrackMetaData"),
            Out("TrackURI","CurrentTrackURI"),Out("RelTime","RelativeTimePosition"),Out("AbsTime","AbsoluteTimePosition"),
            Out("RelCount","RelativeCounterPosition"),Out("AbsCount","AbsoluteCounterPosition")),
        Av("GetDeviceCapabilities",Out("PlayMedia","PossiblePlaybackStorageMedia"),Out("RecMedia","PossibleRecordStorageMedia"),
            Out("RecQualityModes","PossibleRecordQualityModes")),
        Av("GetTransportSettings",Out("PlayMode","CurrentPlayMode"),Out("RecQualityMode","CurrentRecordQualityMode")),
        Av("GetCurrentTransportActions",Out("Actions","CurrentTransportActions")),
        Av("Play",In("Speed","TransportPlaySpeed")),Av("Pause"),Av("Stop"),
        Av("Seek",In("Unit","A_ARG_TYPE_SeekMode"),In("Target","A_ARG_TYPE_SeekTarget")),
        Av("Next"),Av("Previous"),Av("SetPlayMode",In("NewPlayMode","CurrentPlayMode"))
    ];
    private static readonly ActionDefinition[] RenderingActions=
    [
        Rc("GetVolume",Out("CurrentVolume","Volume")),Rc("SetVolume",In("DesiredVolume","Volume")),
        Rc("GetMute",Out("CurrentMute","Mute")),Rc("SetMute",In("DesiredMute","Mute")),
        Rc("GetVolumeDB",Out("CurrentVolume","VolumeDB")),Rc("SetVolumeDB",In("DesiredVolume","VolumeDB")),
        Rc("GetVolumeDBRange",Out("MinValue","VolumeDB"),Out("MaxValue","VolumeDB"))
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
    private static ActionDefinition[] Actions(string service)=>service switch
    {TransportType=>TransportActions,RenderingType=>RenderingActions,ConnectionType=>ConnectionActions,_=>throw new FormatException(I18n.Diagnostic("Unknown DLNA service.", "00783666dbc9"))};
    private static Variable State(string name)=>name switch
    {
        "A_ARG_TYPE_InstanceID" or "CurrentTrack" or "NumberOfTracks"=>new(name,"ui4"),
        "A_ARG_TYPE_ConnectionID" or "A_ARG_TYPE_RcsID" or "A_ARG_TYPE_AVTransportID" or "RelativeCounterPosition" or "AbsoluteCounterPosition"=>new(name,"i4"),
        "Volume"=>new(name,"ui2",Minimum:0,Maximum:100),
        "VolumeDB"=>new(name,"i2",Minimum:-32768,Maximum:0),
        "Mute"=>new(name,"boolean"),"A_ARG_TYPE_Channel"=>new(name,"string",["Master"]),
        "TransportState"=>new(name,"string",["STOPPED","PLAYING","TRANSITIONING","PAUSED_PLAYBACK","NO_MEDIA_PRESENT"]),
        "TransportStatus"=>new(name,"string",["OK","ERROR_OCCURRED"]),
        "TransportPlaySpeed"=>new(name,"string",["1"]),
        "CurrentPlayMode"=>new(name,"string",["NORMAL"]),
        "A_ARG_TYPE_SeekMode"=>new(name,"string",["REL_TIME","ABS_TIME","TRACK_NR"]),
        "AVTransportURI" or "NextAVTransportURI" or "CurrentTrackURI"=>new(name,"uri"),
        "A_ARG_TYPE_Direction"=>new(name,"string",["Input","Output"]),
        "A_ARG_TYPE_ConnectionStatus"=>new(name,"string",["OK","ContentFormatMismatch","InsufficientBandwidth","UnreliableChannel","Unknown"]),
        "LastChange" or "SourceProtocolInfo" or "SinkProtocolInfo" or "CurrentConnectionIDs"=>new(name,"string",Evented:true),
        _=>new(name,"string")
    };
    private static string Short(string service)=>service switch{TransportType=>"transport",RenderingType=>"rendering",ConnectionType=>"connection",_=>""};
    internal static string? FromShort(string name)=>name switch{"transport"=>TransportType,"rendering"=>RenderingType,"connection"=>ConnectionType,_=>null};
    private static XElement ServiceElement(string type,string root)
    {
        string shortName=Short(type);string id=type.Split(':')[^2];
        return new(Device+"service",new XElement(Device+"serviceType",type),new XElement(Device+"serviceId","urn:upnp-org:serviceId:"+id),
            new XElement(Device+"SCPDURL",root+shortName+".xml"),new XElement(Device+"controlURL",root+shortName+"/control"),
            new XElement(Device+"eventSubURL",root+shortName+"/event"));
    }
    internal static string Description(string uuid,string name,string root)
    {
        XNamespace dlna="urn:schemas-dlna-org:device-1-0";
        return new XElement(Device+"root",new XAttribute(XNamespace.Xmlns+"dlna",dlna.NamespaceName),
            new XElement(Device+"specVersion",new XElement(Device+"major",1),new XElement(Device+"minor",0)),
            new XElement(Device+"device",new XElement(Device+"deviceType",DeviceType),new XElement(Device+"friendlyName",name),
                new XElement(Device+"manufacturer","MultiTunnelDL"),new XElement(Device+"modelName","MultiTunnelDL media receivers"),
                new XElement(Device+"modelNumber","1"),new XElement(Device+"UDN",uuid),new XElement(dlna+"X_DLNADOC","DMR-1.50"),
                new XElement(Device+"serviceList",DeviceServices.Select(type=>ServiceElement(type,root)))))
            .ToString(SaveOptions.DisableFormatting);
    }
    internal static string Scpd(string type)
    {
        var actions=Actions(type);var names=actions.SelectMany(action=>action.Arguments).Select(argument=>argument.State)
            .Concat(type==ConnectionType?[]:["LastChange"]).Distinct(StringComparer.Ordinal);
        XElement VariableElement(Variable variable)=>new(Service+"stateVariable",new XAttribute("sendEvents",variable.Evented?"yes":"no"),
            new XElement(Service+"name",variable.Name),new XElement(Service+"dataType",variable.Type),
            variable.Values is {Length:>0} values?new XElement(Service+"allowedValueList",values.Select(value=>new XElement(Service+"allowedValue",value))):null,
            variable.Minimum.HasValue?new XElement(Service+"allowedValueRange",new XElement(Service+"minimum",variable.Minimum),
                new XElement(Service+"maximum",variable.Maximum),new XElement(Service+"step",1)):null);
        return new XElement(Service+"scpd",new XElement(Service+"specVersion",new XElement(Service+"major",1),new XElement(Service+"minor",0)),
            new XElement(Service+"actionList",actions.Select(action=>new XElement(Service+"action",new XElement(Service+"name",action.Name),
                action.Arguments.Length==0?null:new XElement(Service+"argumentList",action.Arguments.Select(arg=>
                    new XElement(Service+"argument",new XElement(Service+"name",arg.Name),new XElement(Service+"direction",arg.Input?"in":"out"),
                        new XElement(Service+"relatedStateVariable",arg.State))))))),
            new XElement(Service+"serviceStateTable",names.Select(name=>VariableElement(State(name))))).ToString(SaveOptions.DisableFormatting);
    }
    internal sealed record Call(string Service,string Action,Dictionary<string,string> Arguments);
    internal sealed class FaultException(int code,string message):IOException(message)
    {internal int Code{get;}=code;}
    internal static Call Parse(string type,string? header,byte[] body)
    {
        string prefix=type+"#";string action=header?.Trim().Trim('"')??"";
        if(!action.StartsWith(prefix,StringComparison.Ordinal))throw new FaultException(401,"Invalid Action");
        action=action[prefix.Length..];var definition=Actions(type).FirstOrDefault(item=>item.Name==action);
        if(definition==null)throw new FaultException(401,"Invalid Action");
        var args=new Dictionary<string,string>(StringComparer.Ordinal);
        try
        {
            using var buffer=new MemoryStream(body,false);
            using var reader=XmlReader.Create(buffer,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=65536});
            var root=XDocument.Load(reader).Root;
            var elements=root?.Element(Soap+"Body")?.Elements().ToArray();
            if(root?.Name!=Soap+"Envelope" || elements is not [var node] || node.Name!=XName.Get(action,type))
                throw new FaultException(402,"Invalid Args");
            foreach(var element in node.Elements())
                if(element.HasElements || !args.TryAdd(element.Name.LocalName,element.Value))throw new FaultException(402,"Invalid Args");
            string[] expected=definition.Arguments.Where(arg=>arg.Input).Select(arg=>arg.Name).ToArray();
            if(expected.Length!=args.Count || expected.Any(name=>!args.ContainsKey(name)))throw new FaultException(402,"Invalid Args");
        }
        catch(XmlException){throw new FaultException(402,"Invalid Args");}
        if(args.TryGetValue("InstanceID",out var instance) && instance!="0")throw new FaultException(718,"Invalid InstanceID");
        if(args.TryGetValue("Channel",out var channel) && channel!="Master")throw new FaultException(402,"Invalid Args");
        return new(type,action,args);
    }
    internal static string Reply(Call call,params (string Name,string Value)[] fields)=>
        new XElement(Soap+"Envelope",new XAttribute(XNamespace.Xmlns+"s",Soap.NamespaceName),
            new XAttribute(Soap+"encodingStyle","http://schemas.xmlsoap.org/soap/encoding/"),
            new XElement(Soap+"Body",new XElement(XName.Get(call.Action+"Response",call.Service),
                fields.Select(field=>new XElement(field.Name,field.Value))))).ToString(SaveOptions.DisableFormatting);
    internal static string SinkProtocols=>string.Join(",",new[]{"video/mp4","video/mpeg","video/x-matroska","video/webm","video/avi",
        "audio/mpeg","audio/flac","audio/wav","audio/mp4","audio/aac","audio/ogg","image/jpeg","image/png",
        "application/vnd.apple.mpegurl","application/dash+xml"}.Select(DlnaLibraryDocuments.ProtocolInfo));
    internal static string Event(string type,Dictionary<string,string> fields)
    {
        XElement Property(string name,string value)=>new(Events+"property",new XElement(name,value));
        XElement[] properties;
        if(type==ConnectionType)properties=[Property("SourceProtocolInfo",""),Property("SinkProtocolInfo",SinkProtocols),Property("CurrentConnectionIDs","0")];
        else
        {
            XNamespace metadata=type==RenderingType?"urn:schemas-upnp-org:metadata-1-0/RCS/":"urn:schemas-upnp-org:metadata-1-0/AVT/";
            var last=new XElement(metadata+"Event",new XElement(metadata+"InstanceID",new XAttribute("val","0"),
                fields.Select(field=>new XElement(metadata+field.Key,new XAttribute("val",field.Value),
                    type==RenderingType?new XAttribute("channel","Master"):null))));
            properties=[Property("LastChange",last.ToString(SaveOptions.DisableFormatting))];
        }
        return new XElement(Events+"propertyset",new XAttribute(XNamespace.Xmlns+"e",Events.NamespaceName),properties)
            .ToString(SaveOptions.DisableFormatting);
    }
    internal static string Time(long milliseconds)
    {
        var duration=TimeSpan.FromMilliseconds(Math.Clamp(milliseconds,0,999L*3600000+3599999));
        return FormattableString.Invariant($"{(long)duration.TotalHours:00}:{duration.Minutes:00}:{duration.Seconds:00}");
    }
    internal static long ParseTime(string text)
    {
        var parts=text.Split(':');
        if(parts.Length!=3 || !int.TryParse(parts[0],NumberStyles.None,CultureInfo.InvariantCulture,out int hours) ||
            !int.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out int minutes) ||
            !double.TryParse(parts[2],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out double seconds) ||
            hours is <0 or >999 || minutes is <0 or >59 || seconds is <0 or >=60 || !double.IsFinite(seconds))
            throw new FaultException(711,"Illegal seek target");
        return (long)((hours*3600d+minutes*60d+seconds)*1000);
    }
}
