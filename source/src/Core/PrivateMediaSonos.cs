using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

internal static partial class PrivateMediaControl
{
    private sealed record SonosMember(string Id,string Name,string Group,string Coordinator,string? Address,bool Hidden);
    private sealed record SonosGroup(string Id,string Coordinator,SonosMember[] Members);
    private sealed record SonosContent(string Id,string Name,string Kind,string? Resource,string Metadata,string? Artist,string? Album,long? Duration);
    private sealed record SonosPage(SonosContent[] Items,int Offset,int Total,string UpdateId,string Container);
    private const string SonosTransport="AVTransport",SonosRendering="RenderingControl",SonosGroupRendering="GroupRenderingControl",
        SonosTopology="ZoneGroupTopology",SonosContentDirectory="ContentDirectory";
    private static string SonosPath(string service)=>service switch
    {
        SonosTopology=>"/ZoneGroupTopology/Control",
        SonosContentDirectory=>"/MediaServer/ContentDirectory/Control",
        SonosTransport or SonosRendering or SonosGroupRendering=>"/MediaRenderer/"+service+"/Control",
        _=>throw new FormatException(I18n.Diagnostic("Unknown Sonos service.", "87a8ba3b91ad"))
    };
    private static string SonosUuid(string? value)
    {
        string id=value??"";
        if(id.StartsWith("uuid:",StringComparison.OrdinalIgnoreCase))id=id[5..];
        if(!id.StartsWith("RINCON_",StringComparison.OrdinalIgnoreCase)||id.Length is <12 or >80||
            !id.All(character=>char.IsAsciiLetterOrDigit(character)||character=='_'))
            throw new IOException(I18n.Diagnostic("The Sonos device identifier is invalid.", "ff17ebc88f00"));
        return id.ToUpperInvariant();
    }
    private static async Task<XElement> SonosCall(HttpClient client,string service,string action,Func<bool> allowed,CancellationToken token,
        params (string Key,string Value)[] arguments)
    {
        if(!allowed())throw new IOException(I18n.Diagnostic("Sonos device release has been revoked.", "cdeb3d6cd121"));
        XNamespace type="urn:schemas-upnp-org:service:"+service+":1";
        var result=await DlnaRenderer.ServiceCall(client,new Uri(client.BaseAddress!,SonosPath(service)),type,action,token,
            service is SonosTransport or SonosRendering or SonosGroupRendering,arguments).ConfigureAwait(false);
        if(!allowed())throw new IOException(I18n.Diagnostic("Sonos device release has been revoked.", "cdeb3d6cd121"));
        return result;
    }
    private static async Task<XElement?> SonosOptional(HttpClient client,string service,string action,Func<bool> allowed,CancellationToken token,
        params (string Key,string Value)[] arguments)
    {
        try{return await SonosCall(client,service,action,allowed,token,arguments).ConfigureAwait(false);}
        catch(Exception error)when(!token.IsCancellationRequested&&allowed()&&error is IOException or HttpRequestException or OperationCanceledException)
        {return null;}
    }
    private static string SonosAttribute(XElement node,string name,int limit=256)=>Text(node.Attribute(name)?.Value,limit);
    private static SonosGroup[] SonosGroups(string xml,LocalLink link)
    {
        var document=Xml(Encoding.UTF8.GetBytes(xml));
        var result=new List<SonosGroup>();var known=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var group in document.DescendantsAndSelf().Where(node=>node.Name.LocalName=="ZoneGroup"))
        {
            string id=SonosAttribute(group,"ID",160),coordinator=SonosUuid(group.Attribute("Coordinator")?.Value);
            if(id.Length==0||result.Count>=64||result.Any(item=>item.Id==id))throw new IOException(I18n.Diagnostic("Invalid Sonos group list.", "dd89b6f6804c"));
            var members=new List<SonosMember>();
            foreach(var member in group.Elements().Where(node=>node.Name.LocalName=="ZoneGroupMember"))
            {
                string uuid=SonosUuid(member.Attribute("UUID")?.Value);string? address=null;
                string name=Display(member.Attribute("ZoneName")?.Value,120);
                if(!known.Add(uuid)||known.Count>128)throw new IOException(I18n.Diagnostic("Unclear Sonos device list.", "8efc2be4e9b3"));
                if(Uri.TryCreate(member.Attribute("Location")?.Value,UriKind.Absolute,out var location)&&
                    location.Scheme=="http"&&location.UserInfo.Length==0&&IPAddress.TryParse(location.IdnHost,out var ip)&&link.IsPeer(ip))
                    address=ip.ToString();
                members.Add(new(uuid,name.Length==0?uuid:name,id,coordinator,address,member.Attribute("Invisible")?.Value=="1"));
            }
            if(members.All(member=>member.Id!=coordinator))throw new IOException(I18n.Diagnostic("Sonos group coordinator is missing.", "996946ef4f4b"));
            result.Add(new(id,coordinator,members.ToArray()));
        }
        return result.ToArray();
    }
    private static (string Container,int Offset) SonosBrowsePath(string? path)
    {
        if(string.IsNullOrEmpty(path)||path=="status")return ("",0);
        string[] fields=path.Split(':',2,StringSplitOptions.None);
        if(fields[0] is "queue" or "favorites" or "playlists" or "music")
        {
            int offset=fields.Length==2?SonosOffset(fields[1]):0;
            return (fields[0] switch{"queue"=>"Q:0","favorites"=>"FV:2","playlists"=>"SQ:",_=>"A:"},offset);
        }
        if(!path.StartsWith("object:",StringComparison.Ordinal))throw new FormatException("Select Sonos Library Path.");
        string[] parts=path.Split(':',3);
        if(parts.Length!=3||parts[2].Length>1200)throw new FormatException(I18n.Diagnostic("Invalid Sonos Library Path.", "fcc0ec8dece7"));
        string container=Encoding.UTF8.GetString(Convert.FromBase64String(parts[2]));
        if(container.Length is <1 or >512||container.Any(char.IsControl))throw new FormatException(I18n.Diagnostic("Invalid Sonos object identifier.", "f2714131883b"));
        return (container,SonosOffset(parts[1]));
    }
    private static int SonosOffset(string value)=>int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int offset)&&offset>=0&&offset<=100000?
        offset:throw new FormatException(I18n.Diagnostic("Invalid Sonos List Page.", "7b3f6f96c4c9"));
    private static string SonosObjectPath(string container,int offset=0)=>"object:"+offset.ToString(CultureInfo.InvariantCulture)+":"+
        Convert.ToBase64String(Encoding.UTF8.GetBytes(container));
    private static long? SonosTime(string? value)
    {
        if(!TimeSpan.TryParse(value,CultureInfo.InvariantCulture,out var time)||time<TimeSpan.Zero||time.TotalHours>10000)return null;
        return (long)time.TotalMilliseconds;
    }
    private static string SonosDigest(string value)=>Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..32];
    private static async Task<SonosPage> SonosBrowseContent(HttpClient client,string container,int offset,Func<bool> allowed,CancellationToken token)
    {
        var result=await SonosCall(client,SonosContentDirectory,"Browse",allowed,token,("ObjectID",container),("BrowseFlag","BrowseDirectChildren"),
            ("Filter","*"),("StartingIndex",offset.ToString(CultureInfo.InvariantCulture)),("RequestedCount","100"),("SortCriteria","")).ConfigureAwait(false);
        string encoded=Element(result,"Result")??"";
        int count=Int(Element(result,"NumberReturned"))??throw new IOException(I18n.Diagnostic("Sonos does not report a number of results.", "828036b39867"));
        int total=Int(Element(result,"TotalMatches"))??throw new IOException(I18n.Diagnostic("Sonos does not report a total number.", "3bfa4329314a"));
        string update=Text(Element(result,"UpdateID"),64);
        if(count is <0 or >100||total<0||total>100000||count>0&&offset+count>total)
            throw new IOException(I18n.Diagnostic("Invalid Sonos catalogue page.", "34d360422e76"));
        if(count==0)return new([],offset,total,update,container);
        var didl=Xml(Encoding.UTF8.GetBytes(encoded));
        if(didl.Name.LocalName!="DIDL-Lite")throw new IOException(I18n.Diagnostic("Sonos does not report a DIDL-Lite media list.", "c63bfb0b1623"));
        var rows=new List<SonosContent>();
        foreach(var item in didl.Elements())
        {
            if(item.Name.LocalName is not ("item" or "container"))continue;
            string objectId=Text(item.Attribute("id")?.Value,512);
            if(objectId.Length==0)throw new IOException(I18n.Diagnostic("Sonos media element without ID.", "17453e59bab5"));
            string title=Display(Element(item,"title"),256);
            var resource=item.Elements().FirstOrDefault(child=>child.Name.LocalName=="res");
            string? uri=resource?.Value;
            if(uri!=null&&(uri.Length>4096||uri.Any(char.IsControl)))uri=null;
            string metadata=new XElement(didl.Name,didl.Attributes(),new XElement(item)).ToString(SaveOptions.DisableFormatting);
            if(metadata.Length>16384)metadata="";
            rows.Add(new(objectId,title.Length==0?objectId:title,item.Name.LocalName,uri,metadata,
                Display(Element(item,"creator")??Element(item,"artist"),180),Display(Element(item,"album"),180),SonosTime(resource?.Attribute("duration")?.Value)));
        }
        if(rows.Count!=count||rows.Select(row=>row.Id).Distinct().Count()!=rows.Count)throw new IOException(I18n.Diagnostic("Ambiguous Sonos catalogue page.", "602f13a9718a"));
        return new(rows.ToArray(),offset,total,update,container);
    }
    private static PrivateMediaRow SonosContentRow(SonosContent item,SonosPage page,int index)
    {
        string id=SonosDigest(item.Id+"\n"+item.Resource+"\n"+item.Metadata);
        string type=item.Kind=="container"?"sonos-folder":page.Container=="Q:0"?"sonos-queue":"sonos-track";
        return new(type,id,item.Name,type=="sonos-queue"?(page.Offset+index+1).ToString(CultureInfo.InvariantCulture):null,
            type=="sonos-folder"?SonosObjectPath(item.Id):page.UpdateId,DurationMs:item.Duration,Artist:item.Artist,Album:item.Album);
    }
    internal static async Task<PrivateMediaView> SonosRead(PrivateMediaProfile profile,LocalLink link,IPAddress peer,PrivateMediaBrowseRequest request,
        Func<bool> allowed,CancellationToken token)
    {
        if(!string.IsNullOrWhiteSpace(request.Query))throw new FormatException(I18n.Diagnostic("Search Sonos Library through their folders.", "e2048c6628cf"));
        var selection=SonosBrowsePath(request.Path);
        using var client=Http(profile,link,peer,allowed);
        var description=HttpRead(client,"/xml/device_description.xml",token);
        var topology=SonosCall(client,SonosTopology,"GetZoneGroupState",allowed,token);
        await Task.WhenAll(description,topology).ConfigureAwait(false);
        var root=Xml(await description.ConfigureAwait(false));var device=root.Elements().FirstOrDefault(item=>item.Name.LocalName=="device")
            ??throw new IOException(I18n.Diagnostic("Sonos device description is missing.", "e5f2f8d0159e"));
        if(!(Element(device,"deviceType")??"").Contains(":ZonePlayer:",StringComparison.OrdinalIgnoreCase))
            throw new IOException(I18n.Diagnostic("The selected counterpart is not a Sonos ZonePlayer.", "242f3faf5604"));
        string id=SonosUuid(Element(device,"UDN"));
        var groups=SonosGroups(Element(await topology.ConfigureAwait(false),"ZoneGroupState")??"",link);
        var self=groups.SelectMany(group=>group.Members).SingleOrDefault(member=>member.Id==id&&member.Address==peer.ToString())
            ??throw new IOException(I18n.Diagnostic("The selected Sonos speaker is not unique in the group list.", "2ffbc4fc8374"));
        var groupOfSelf=groups.Single(group=>group.Id==self.Group);
        bool coordinator=self.Id==self.Coordinator;
        var volume=SonosOptional(client,SonosRendering,"GetVolume",allowed,token,("Channel","Master"));
        var mute=SonosOptional(client,SonosRendering,"GetMute",allowed,token,("Channel","Master"));
        var groupVolume=SonosOptional(client,SonosGroupRendering,"GetGroupVolume",allowed,token);
        var groupMute=SonosOptional(client,SonosGroupRendering,"GetGroupMute",allowed,token);
        Task<XElement?> state=coordinator?SonosOptional(client,SonosTransport,"GetTransportInfo",allowed,token):Task.FromResult<XElement?>(null);
        Task<XElement?> position=coordinator?SonosOptional(client,SonosTransport,"GetPositionInfo",allowed,token):Task.FromResult<XElement?>(null);
        Task<XElement?> settings=coordinator?SonosOptional(client,SonosTransport,"GetTransportSettings",allowed,token):Task.FromResult<XElement?>(null);
        Task<XElement?> crossfade=coordinator?SonosOptional(client,SonosTransport,"GetCrossfadeMode",allowed,token):Task.FromResult<XElement?>(null);
        Task<SonosPage?> content=selection.Container.Length==0?Task.FromResult<SonosPage?>(null):
            BrowseSelected();
        async Task<SonosPage?> BrowseSelected()=>await SonosBrowseContent(client,selection.Container,selection.Offset,allowed,token).ConfigureAwait(false);
        await Task.WhenAll(volume,mute,groupVolume,groupMute,state,position,settings,crossfade,content).ConfigureAwait(false);
        string? Field(Task<XElement?> result,string field)=>result.Result is {} element?Element(element,field):null;
        int? level=Int(Field(volume,"CurrentVolume")),groupLevel=Int(Field(groupVolume,"CurrentVolume"));
        bool? BoolField(Task<XElement?> result,string field)=>Field(result,field) switch{"1" or "true"=>true,"0" or "false"=>false,_=>null};
        string playback=Display(Field(state,"CurrentTransportState"),80);
        string? current=Field(position,"Track");
        var rows=new List<PrivateMediaRow>{
            new("sonos-self",id,self.Name,self.Group,self.Coordinator,level,BoolField(mute,"CurrentMute"),coordinator?"coordinator":"member"),
            new("sonos-settings","playmode",Display(Field(settings,"PlayMode"),80),Field(crossfade,"CrossfadeMode"),self.Coordinator,
                State:coordinator?"coordinator":"member")
        };
        foreach(var group in groups)
        {
            var leader=group.Members.Single(member=>member.Id==group.Coordinator);
            bool own=group.Id==groupOfSelf.Id;
            string name=string.Join(" + ",group.Members.Where(member=>!member.Hidden).Select(member=>member.Name));
            rows.Add(new("sonos-group",group.Id,name.Length==0?leader.Name:name,group.Members.Length+" Loudspeakers",leader.Id,
                own?groupLevel:null,own?BoolField(groupMute,"CurrentMute"):null,own?"current":"available"));
            foreach(var member in group.Members.Where(item=>item.Id!=id&&!item.Hidden))
                rows.Add(new("sonos-member",member.Id,member.Name,member.Address,group.Id,State:member.Id==group.Coordinator?"coordinator":"member"));
        }
        rows.AddRange([new("sonos-nav","nav-queue","Queue",Parent:"queue"),new("sonos-nav","nav-favorites","Favorites",Parent:"favorites"),
            new("sonos-nav","nav-playlists","Playback lists",Parent:"playlists"),new("sonos-nav","nav-music","Music Library",Parent:"music")]);
        string? currentRow=null;
        if(content.Result is {} page)
        {
            rows.Add(new("sonos-page","sonos-page",$"{page.Items.Length} von {page.Total} Entries",page.Container,page.UpdateId));
            for(int index=0;index<page.Items.Length;index++)
            {
                var row=SonosContentRow(page.Items[index],page,index);rows.Add(row);
                if(row.Type=="sonos-queue"&&row.Detail==current)currentRow=row.Id;
            }
            if(page.Offset>0)rows.Add(new("sonos-nav","previous-page","Previous page",Parent:SonosObjectPath(page.Container,Math.Max(0,page.Offset-100))));
            if(page.Offset+page.Items.Length<page.Total&&page.Items.Length>0)
                rows.Add(new("sonos-nav","next-page","Next page",Parent:SonosObjectPath(page.Container,page.Offset+page.Items.Length)));
        }
        return new(profile.Id,"sonos","",coordinator?playback:"group-member",rows.ToArray(),request.Path,Version:Display(Element(device,"modelName")),
            Current:currentRow,Volume:level,PositionMs:SonosTime(Field(position,"RelTime")));
    }
    private static bool SonosResourceAllowed(string? uri)
    {
        if(uri==null||uri.Length>4096||uri.Any(char.IsControl))return false;
        int colon=uri.IndexOf(':');if(colon<=0)return false;
        // Only existing entries of the reviewed Sonos catalog reach the player.
        return uri[..colon] is "http" or "https" or "x-file-cifs" or "x-rincon-cpcontainer" or "x-rincon-playlist" or
            "x-sonosapi-stream" or "x-sonosapi-radio" or "x-sonos-spotify" or "x-sonosapi-hls" or "x-sonosapi-hls-static" or "x-sonos-http";
    }
    internal static async Task SonosApply(PrivateMediaProfile profile,LocalLink link,IPAddress peer,PrivateMediaView review,PrivateMediaView fresh,
        PrivateMediaAction request,Func<bool> allowed,CancellationToken token)
    {
        var previous=review.Rows.Single(row=>row.Type=="sonos-self");
        var self=Target(review,fresh,"sonos-self",previous.Id);
        if(self.Detail!=previous.Detail||self.State!=previous.State)throw new IOException(I18n.Diagnostic("The Sonos group assignment has been changed.", "38dc2088fa86"));
        bool coordinator=self.State=="coordinator";
        using var client=Http(profile,link,peer,allowed);
        Task<XElement> Transport(string action,params (string Key,string Value)[] arguments)
        {
            if(!coordinator)throw new FormatException(I18n.Diagnostic("Select the saved profile of the group coordinator.", "8c58eeab589b"));
            return SonosCall(client,SonosTransport,action,allowed,token,arguments);
        }
        static string Number(int value)=>value.ToString(CultureInfo.InvariantCulture);
        string GroupMembership(PrivateMediaView view,string group)=>string.Join("|",view.Rows.Where(row=>row.Type=="sonos-member"&&row.Parent==group)
            .Select(row=>row.Id).Order(StringComparer.Ordinal));
        void ConfirmGroup(string group)
        {
            _=Target(review,fresh,"sonos-group",group);
            if(GroupMembership(review,group)!=GroupMembership(fresh,group))throw new IOException(I18n.Diagnostic("The Sonos group members were changed.", "cb5f37520f26"));
        }
        switch(request.Action)
        {
            case "volume":
                _=await SonosCall(client,SonosRendering,"SetVolume",allowed,token,("Channel","Master"),("DesiredVolume",Number(Range(request.Value,0,100)))).ConfigureAwait(false);
                return;
            case "mute":
                _=await SonosCall(client,SonosRendering,"SetMute",allowed,token,("Channel","Master"),("DesiredMute",Toggle(request.Enabled)?"1":"0")).ConfigureAwait(false);
                return;
            case "group-volume":case "group-mute":
                ConfirmGroup(self.Detail!);
                if(request.Target!=null&&request.Target!=self.Detail&&request.Target!=self.Id)throw new FormatException(I18n.Diagnostic("Choose your own Sonos group.", "79a1e61e8f9a"));
                if(request.Action=="group-volume")_=await SonosCall(client,SonosGroupRendering,"SetGroupVolume",allowed,token,
                    ("DesiredVolume",Number(Range(request.Value,0,100)))).ConfigureAwait(false);
                else _=await SonosCall(client,SonosGroupRendering,"SetGroupMute",allowed,token,("DesiredMute",Toggle(request.Enabled)?"1":"0")).ConfigureAwait(false);
                return;
            case "join-group":
                string destination=request.Target??throw new FormatException(I18n.Diagnostic("Select another Sonos group.", "da2b94279d3e"));
                ConfirmGroup(destination);ConfirmGroup(self.Detail!);
                var group=Target(review,fresh,"sonos-group",destination);
                if(destination==self.Detail)throw new FormatException(I18n.Diagnostic("The speaker is already part of the group.", "d920147d4757"));
                _=await SonosCall(client,SonosTransport,"SetAVTransportURI",allowed,token,("CurrentURI","x-rincon:"+SonosUuid(group.Parent)),
                    ("CurrentURIMetaData","")).ConfigureAwait(false);
                return;
            case "leave-group":
                ConfirmGroup(self.Detail!);
                _=await SonosCall(client,SonosTransport,"BecomeCoordinatorOfStandaloneGroup",allowed,token).ConfigureAwait(false);return;
        }
        ConfirmGroup(self.Detail!);
        switch(request.Action)
        {
            case "play":case "resume":_=await Transport("Play",("Speed","1")).ConfigureAwait(false);return;
            case "pause":_=await Transport("Pause").ConfigureAwait(false);return;
            case "stop":_=await Transport("Stop").ConfigureAwait(false);return;
            case "next":_=await Transport("Next").ConfigureAwait(false);return;
            case "previous":_=await Transport("Previous").ConfigureAwait(false);return;
            case "seek":
                int seconds=Range(request.Value,0,86400);
                _=await Transport("Seek",("Unit","REL_TIME"),("Target",FormattableString.Invariant($"{seconds/3600:00}:{seconds/60%60:00}:{seconds%60:00}"))).ConfigureAwait(false);return;
            case "play-mode":
                string mode=Text(request.Choice,32).ToUpperInvariant();
                if(mode is not ("NORMAL" or "REPEAT_ALL" or "REPEAT_ONE" or "SHUFFLE" or "SHUFFLE_NOREPEAT" or "SHUFFLE_REPEAT_ONE"))
                    throw new FormatException(I18n.Diagnostic("Invalid Sonos playback mode.", "02e0e7141576"));
                _=await Transport("SetPlayMode",("NewPlayMode",mode)).ConfigureAwait(false);return;
            case "crossfade":_=await Transport("SetCrossfadeMode",("CrossfadeMode",Toggle(request.Enabled)?"1":"0")).ConfigureAwait(false);return;
            case "clear-queue":
                if(SonosBrowsePath(review.Path).Container!="Q:0")throw new FormatException(I18n.Diagnostic("Load the Sonos queue before emptying.", "a8e61451887d"));
                _=Target(review,fresh,"sonos-page","sonos-page");
                if(!review.Rows.Where(row=>row.Type=="sonos-queue").SequenceEqual(fresh.Rows.Where(row=>row.Type=="sonos-queue")))
                    throw new IOException(I18n.Diagnostic("The Sonos queue has been changed.", "eaef73affed3"));
                _=await Transport("RemoveAllTracksFromQueue").ConfigureAwait(false);return;
            case "play-index":case "remove":case "add":case "play-item":
                var selection=SonosBrowsePath(review.Path);
                if(selection.Container.Length==0)throw new FormatException(I18n.Diagnostic("Reload the Sonos Library.", "aead3c316ec6"));
                var page=await SonosBrowseContent(client,selection.Container,selection.Offset,allowed,token).ConfigureAwait(false);
                var selected=page.Items.Select((item,index)=>(Item:item,Row:SonosContentRow(item,page,index),Index:page.Offset+index+1))
                    .SingleOrDefault(item=>item.Row.Id==request.Target);
                if(selected.Item==null||selected.Row!=Target(review,fresh,selected.Row.Type,request.Target))
                    throw new IOException(I18n.Diagnostic("The selected Sonos media element has been changed.", "90d66e61d01b"));
                if(request.Action=="play-index"||request.Action=="remove")
                {
                    if(selected.Row.Type!="sonos-queue")throw new FormatException(I18n.Diagnostic("Select a title from the Sonos queue.", "c62003f8d4f1"));
                    if(request.Action=="remove")
                        _=await Transport("RemoveTrackFromQueue",("ObjectID",selected.Item.Id),("UpdateID",page.UpdateId)).ConfigureAwait(false);
                    else
                    {
                        _=await Transport("SetAVTransportURI",("CurrentURI","x-rincon-queue:"+self.Id+"#0"),("CurrentURIMetaData","")).ConfigureAwait(false);
                        _=await Transport("Seek",("Unit","TRACK_NR"),("Target",Number(selected.Index))).ConfigureAwait(false);
                        _=await Transport("Play",("Speed","1")).ConfigureAwait(false);
                    }
                    return;
                }
                if(!SonosResourceAllowed(selected.Item.Resource)||selected.Item.Metadata.Length==0)
                    throw new FormatException(I18n.Diagnostic("The selected Sonos media element does not contain a usable playback address.", "707da441da56"));
                if(request.Action=="add")
                    _=await Transport("AddURIToQueue",("EnqueuedURI",selected.Item.Resource!),("EnqueuedURIMetaData",selected.Item.Metadata),
                        ("DesiredFirstTrackNumberEnqueued","0"),("EnqueueAsNext","0")).ConfigureAwait(false);
                else
                {
                    _=await Transport("SetAVTransportURI",("CurrentURI",selected.Item.Resource!),("CurrentURIMetaData",selected.Item.Metadata)).ConfigureAwait(false);
                    _=await Transport("Play",("Speed","1")).ConfigureAwait(false);
                }
                return;
            default:throw new FormatException(I18n.Diagnostic("Unknown Sonos tax action.", "3abdc7e9f976"));
        }
    }
}
