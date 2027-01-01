using System.Globalization;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record OwnToneOutput(string Id,string Name,string Kind,bool Selected,int Volume,int OffsetMs,string? Format,
    string[] Formats,bool RequiresAuth,bool NeedsAuthKey,bool HasPassword);
public sealed record OwnToneTrack(string Uri,string Title,string Kind,string? Artist,string? Album,long DurationMs);
public sealed record OwnToneQueueItem(string Id,int Position,string Title,string? Artist,string? Album,long DurationMs);
public sealed record OwnTonePlayer(string State,string Repeat,bool Shuffle,bool Consume,int Volume,string? Item,long LengthMs,long ProgressMs);
public sealed record OwnToneView(string Name,string Revision,OwnTonePlayer Player,OwnToneOutput[] Outputs,
    OwnToneQueueItem[] Queue,long QueueVersion,int QueueCount,OwnToneTrack[] Library,int Offset,int? NextOffset,string? Query,string? MediaKind);
public sealed record OwnToneBrowseRequest(string Name,string? Route=null,string? Query=null,string? MediaKind=null,int Offset=0);
public sealed record OwnToneControlRequest(string Name,string Revision,string Action,string? Route=null,string[]? Items=null,
    int? Value=null,bool? Enabled=null,string? Choice=null,bool Confirm=false,string? PinFile=null);
public sealed record OwnToneControlReceipt(bool Applied,OwnToneView? View,string? Issue=null);

public sealed partial class Engine
{
    private sealed record OwnToneBrowseEntry(string Profile,Service Service,OwnToneBrowseRequest Request,OwnToneView View,DateTimeOffset Until);
    private readonly Dictionary<string,OwnToneBrowseEntry> ownToneBrowses=new(StringComparer.Ordinal);
    private static string OwnToneQuery(string? input)
    {
        string text=(input??"").Trim();
        if(text.Length>192 || text.Any(char.IsControl))throw new FormatException(I18n.Diagnostic("Check the search text.", "c1f0f7e89e3b"));
        return text;
    }
    private OwnToneView RememberOwnTone(Service service,OwnToneBrowseRequest request,string profile,OwnToneView view)
    {
        lock(gate)
        {
            TvLibrary.Require(profile);
            if(GetService(service.Name)!=service)throw new FormatException(I18n.Diagnostic("OwnTone service has been changed.", "4be8c3385bec"));
            var now=DateTimeOffset.UtcNow;
            foreach(string key in ownToneBrowses.Where(entry=>entry.Value.Until<=now).Select(entry=>entry.Key).ToArray())
                ownToneBrowses.Remove(key);
            if(ownToneBrowses.Count>=20)ownToneBrowses.Remove(ownToneBrowses.MinBy(entry=>entry.Value.Until).Key);
            view=view with{Revision=Guid.NewGuid().ToString("N")};
            ownToneBrowses[view.Revision]=new(profile,service,request,view,now.AddMinutes(5));
            return view;
        }
    }
    public async Task<OwnToneView> BrowseOwnTone(OwnToneBrowseRequest input,CancellationToken token)
    {
        TvLibrary.Require();
        var service=GetService(input.Name);
        if(service.Kind!="owntone")throw new FormatException(I18n.Diagnostic("Choose an OwnTone service.", "af0e134ce3a9"));
        string profile=Storage.Root;
        var query=OwnToneQuery(input.Query);
        if(input.Offset<0 || input.Offset>100000 || input.MediaKind is not (null or "music" or "podcast" or "audiobook" or "musicvideo" or "movie" or "tvshow"))
            throw new FormatException(I18n.Diagnostic("Check the library page or media type.", "fec29b85c1c2"));
        var request=input with{Query=query};
        var view=await WithCinema(service,input.Route,token,(client,ct)=>client.OwnToneRead(query,input.MediaKind,input.Offset,ct)).ConfigureAwait(false);
        return RememberOwnTone(service,request,profile,view);
    }
    public Task<OwnToneControlReceipt> ControlOwnTone(OwnToneControlRequest request,CancellationToken token)=>
        ControlOwnTone(request,null,token);
    internal async Task<OwnToneControlReceipt> ControlOwnTone(OwnToneControlRequest request,string? enteredPin,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture)throw new IOException(I18n.Diagnostic("OwnTone is off in offline mode.", "87c86c70af19"));
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the OwnTone device action.", "6f6a3a43ca1e"));
        RequireNetworkAction("https","offer");
        await theaterActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            OwnToneBrowseEntry entry;
            lock(gate)
            {
                if(!ownToneBrowses.TryGetValue(request.Revision,out var found) || found.Until<=DateTimeOffset.UtcNow ||
                    found.Service.Name!=request.Name || found.Request.Route!=request.Route || GetService(request.Name)!=found.Service)
                    throw new FormatException(I18n.Diagnostic("Reload OwnTone state.", "d876cbecc9ab"));
                TvLibrary.Require(found.Profile);entry=found;
            }
            string? pin=enteredPin;
            if(request.PinFile!=null)
            {
                if(pin!=null || request.Action!="output-pin")throw new FormatException(I18n.Diagnostic("Specify a local file with the device PIN.", "94129ab98e02"));
                using var file=LocalShareFiles.Open(request.PinFile);
                if(file.Length is <1 or >64)throw new FormatException(I18n.Diagnostic("Invalid device PIN.", "64c211b8e5e5"));
                using var reader=new StreamReader(file);
                pin=(await reader.ReadToEndAsync(token).ConfigureAwait(false)).Trim();
            }
            bool applied=false;
            try
            {
                var view=await WithCinema(entry.Service,request.Route,token,async (client,ct)=>
                {
                    var fresh=await client.OwnToneRead("",null,0,ct,includeLibrary:false).ConfigureAwait(false);
                    var operation=client.OwnToneReview(entry.View,fresh,request,pin);
                    lock(gate)
                    {
                        TvLibrary.Require(entry.Profile);
                        if(GetService(request.Name)!=entry.Service || !NetworkPermits(state.Settings,"https","offer"))
                            throw new IOException(I18n.Diagnostic("OwnTone release has been changed.", "1fb0bd0d0fd9"));
                        ownToneBrowses.Remove(request.Revision);
                    }
                    await client.OwnToneApply(operation,ct).ConfigureAwait(false);
                    applied=true;
                    return await client.OwnToneRead(entry.Request.Query??"",entry.Request.MediaKind,entry.Request.Offset,ct).ConfigureAwait(false);
                }).ConfigureAwait(false);
                return new(true,RememberOwnTone(entry.Service,entry.Request,entry.Profile,view));
            }
            catch(Exception failure) when(applied && failure is not OutOfMemoryException)
            {return new(true,null,"Action executed. reload OwnTone state.");}
        }
        finally {theaterActions.Release();}
    }

    private sealed partial class CinemaClient
    {
        internal sealed record OwnToneOperation(HttpMethod Method,string Path,object? Body=null);
        private static bool OwnToneFlag(JsonElement el,string label)=>Field(el,label).ValueKind==JsonValueKind.True;
        private static long OwnToneNumber(JsonElement el,string label,long minimum,long maximum,long fallback=0)
        {
            var value=Field(el,label);
            return value.ValueKind==JsonValueKind.Number && value.TryGetInt64(out long number) &&
                number>=minimum && number<=maximum?number:fallback;
        }
        private static string? OwnToneId(JsonElement el,string label)
        {
            string value=Text(el,label);
            return value.Length is >0 and <=20 && value.All(char.IsAsciiDigit) && ulong.TryParse(value,NumberStyles.None,
                CultureInfo.InvariantCulture,out _)?value:null;
        }
        private static bool OwnToneUri(string value)
        {
            var fields=value.Split(':');
            return fields.Length==3 && fields[0]=="library" && fields[1] is ("track" or "playlist" or "album" or "artist") &&
                fields[2].Length is >0 and <=20 && fields[2].All(char.IsAsciiDigit) && ulong.TryParse(fields[2],out _);
        }
        private static string? OwnToneText(JsonElement entry,string key)=>Text(entry,key) is {Length:>0} value?value:null;
        private static OwnToneTrack? ReadOwnToneTrack(JsonElement row,string type)
        {
            string uri=Text(row,"uri");
            if(!OwnToneUri(uri))return null;
            string title=Text(row,"title");
            if(title=="")title=Text(row,"name");
            if(title=="")title=Text(row,type=="album"?"album":"artist");
            if(title=="")return null;
            return new(uri,title,type,OwnToneText(row,"artist"),OwnToneText(row,"album"),
                OwnToneNumber(row,"length_ms",0,604800000));
        }
        internal async Task<OwnToneView> OwnToneRead(string query,string? kind,int offset,CancellationToken token,bool includeLibrary=true)
        {
            if(Kind!="owntone")throw new FormatException(I18n.Diagnostic("Choose OwnTone service.", "7f40b953378f"));
            var playerTask=Request("api/player",token);var outputsTask=Request("api/outputs",token);
            var queueTask=Request("api/queue?start=0&end=200",token);
            await Task.WhenAll(playerTask,outputsTask,queueTask).ConfigureAwait(false);
            var player=await playerTask.ConfigureAwait(false);
            var outputData=await outputsTask.ConfigureAwait(false);
            var queueData=await queueTask.ConfigureAwait(false);
            var playback=new OwnTonePlayer(Text(player,"state"),Text(player,"repeat"),OwnToneFlag(player,"shuffle"),OwnToneFlag(player,"consume"),
                (int)OwnToneNumber(player,"volume",0,100),OwnToneId(player,"item_id"),OwnToneNumber(player,"item_length_ms",0,604800000),
                OwnToneNumber(player,"item_progress_ms",0,604800000));
            var outputs=new List<OwnToneOutput>();
            foreach(var row in Rows(Field(outputData,"outputs")).Take(64))
            {
                if(OwnToneId(row,"id") is not string id || outputs.Any(output=>output.Id==id))continue;
                outputs.Add(new(id,Text(row,"name"),Text(row,"type"),OwnToneFlag(row,"selected"),(int)OwnToneNumber(row,"volume",0,100),
                    (int)OwnToneNumber(row,"offset_ms",-2000,2000),OwnToneText(row,"format"),
                    Rows(Field(row,"supported_formats")).Select(format=>TvLibrary.Title(format.ToString(),64)).Where(format=>format!="").Distinct().Take(32).ToArray(),
                    OwnToneFlag(row,"requires_auth"),OwnToneFlag(row,"needs_auth_key"),OwnToneFlag(row,"has_password")));
            }
            var queue=new List<OwnToneQueueItem>();
            foreach(var row in Rows(Field(queueData,"items")).Take(200))
            {
                if(OwnToneId(row,"id") is not string id || queue.Any(item=>item.Id==id))continue;
                queue.Add(new(id,(int)OwnToneNumber(row,"position",0,int.MaxValue),Text(row,"title"),OwnToneText(row,"artist"),
                    OwnToneText(row,"album"),OwnToneNumber(row,"length_ms",0,604800000)));
            }
            var library=new List<OwnToneTrack>();bool more=false;
            if(includeLibrary)
            {
                var groups=new[]{("tracks","track"),("artists","artist"),("albums","album"),("playlists","playlist")};
                if(query.Length>0 || kind!=null)
                {
                    string filter=kind==null?"":"&media_kind="+Uri.EscapeDataString(kind);
                    string criteria=query.Length==0?"&expression="+Uri.EscapeDataString("media_kind is "+kind):
                        "&query="+Uri.EscapeDataString(query)+filter;
                    string types=query.Length==0?"tracks,artists,albums":"tracks,artists,albums,playlists";
                    var result=await Request("api/search?type="+types+criteria+"&offset="+offset+"&limit=50",token).ConfigureAwait(false);
                    foreach(var (field,type) in groups)
                    {
                        var page=Field(result,field);
                        more|=OwnToneNumber(page,"total",0,int.MaxValue)>offset+50;
                        library.AddRange(Rows(Field(page,"items")).Take(50).Select(row=>ReadOwnToneTrack(row,type)).OfType<OwnToneTrack>());
                    }
                }
                else
                {
                    foreach(var (field,type) in groups.Where(group=>group.Item1!="tracks"))
                    {
                        var page=await Request("api/library/"+field+"?offset="+offset+"&limit=50",token).ConfigureAwait(false);
                        more|=OwnToneNumber(page,"total",0,int.MaxValue)>offset+50;
                        library.AddRange(Rows(Field(page,"items")).Take(50).Select(row=>ReadOwnToneTrack(row,type)).OfType<OwnToneTrack>());
                    }
                }
            }
            return new(service.Name,"",playback,outputs.ToArray(),queue.OrderBy(row=>row.Position).ToArray(),
                OwnToneNumber(queueData,"version",0,long.MaxValue,-1),(int)OwnToneNumber(queueData,"count",0,int.MaxValue,queue.Count),
                library.DistinctBy(item=>item.Uri).ToArray(),offset,more?offset+50:null,query,kind);
        }
        internal OwnToneOperation OwnToneReview(OwnToneView prior,OwnToneView current,OwnToneControlRequest request,string? pin)
        {
            var ids=request.Items??[];
            if(ids.Length>64 || ids.Any(string.IsNullOrWhiteSpace) || ids.Distinct(StringComparer.Ordinal).Count()!=ids.Length)
                throw new FormatException(I18n.Diagnostic("Check the selected entries.", "383b97fb53d9"));
            string action=request.Action??"";
            string Route(string path)=>"api/"+path;
            string Num(int value)=>value.ToString(CultureInfo.InvariantCulture);
            string Truth(bool value)=>value?"true":"false";
            void RequireQueue()
            {
                if(prior.QueueVersion<0 || current.QueueVersion!=prior.QueueVersion || current.QueueCount!=prior.QueueCount)
                    throw new FormatException(I18n.Diagnostic("The OwnTone queue has been changed.", "6ebb0c15a5fe"));
            }
            OwnToneOutput Output()
            {
                if(ids.Length!=1)throw new FormatException(I18n.Diagnostic("Select one speaker exactly.", "e6a98c67a1a2"));
                var before=prior.Outputs.FirstOrDefault(item=>item.Id==ids[0]);
                var now=current.Outputs.FirstOrDefault(item=>item.Id==ids[0]);
                if(before==null || now==null || before.Name!=now.Name || before.Kind!=now.Kind)
                    throw new FormatException(I18n.Diagnostic("The speaker list has been changed.", "d45cfe1e11f9"));
                return now;
            }
            if(action is "play" or "pause" or "stop" or "next" or "previous")
            {
                if(ids.Length!=0 || prior.Player.Item!=current.Player.Item)throw new FormatException(I18n.Diagnostic("The current title has been changed.", "509c0e44e650"));
                return new(HttpMethod.Put,Route("player/"+action));
            }
            if(action=="seek" && request.Value is >=0 and <=604800000 && prior.Player.Item!=null && prior.Player.Item==current.Player.Item &&
                request.Value<=current.Player.LengthMs)
                return new(HttpMethod.Put,Route("player/seek?position_ms="+Num(request.Value.Value)));
            if(action=="master-volume" && request.Value is >=0 and <=100)
                return new(HttpMethod.Put,Route("player/volume?volume="+Num(request.Value.Value)));
            if(action is "shuffle" or "consume" && request.Enabled is bool enabled)
                return new(HttpMethod.Put,Route("player/"+action+"?state="+Truth(enabled)));
            if(action=="repeat" && request.Choice is "off" or "all" or "single")
                return new(HttpMethod.Put,Route("player/repeat?state="+request.Choice));
            if(action is "queue-append" or "queue-play" or "queue-replace")
            {
                RequireQueue();
                if(ids.Length==0 || ids.Any(id=>!OwnToneUri(id) || !prior.Library.Any(track=>track.Uri==id)))
                    throw new FormatException(I18n.Diagnostic("Choose a title from the checked library.", "cde1e5b9f7cd"));
                string uri=string.Join(",",ids.Select(Uri.EscapeDataString));
                string options=action switch{"queue-replace"=>"&clear=true&playback=start","queue-play"=>"&playback=start&playback_from_position="+
                    Num(current.QueueCount),_=>""};
                return new(HttpMethod.Post,Route("queue/items/add?uris="+uri+options));
            }
            if(action=="queue-clear")
            {
                RequireQueue();return new(HttpMethod.Put,Route("queue/clear"));
            }
            if(action is "queue-remove" or "queue-move")
            {
                RequireQueue();
                if(ids.Length!=1 || !prior.Queue.Any(item=>item.Id==ids[0]) || !current.Queue.Any(item=>item.Id==ids[0]))
                    throw new FormatException(I18n.Diagnostic("Select an element from the checked queue.", "4d8e01d59865"));
                if(action=="queue-remove")return new(HttpMethod.Delete,Route("queue/items/"+Uri.EscapeDataString(ids[0])));
                if(request.Value is not int position || position<0 || position>=current.QueueCount)throw new FormatException(I18n.Diagnostic("Check the queue position.", "6b39adc4d000"));
                return new(HttpMethod.Put,Route("queue/items/"+Uri.EscapeDataString(ids[0])+"?new_position="+Num(position)));
            }
            if(action=="outputs-set")
            {
                if(!prior.Outputs.Select(output=>(output.Id,output.Selected)).OrderBy(output=>output.Id).SequenceEqual(
                    current.Outputs.Select(output=>(output.Id,output.Selected)).OrderBy(output=>output.Id)) ||
                    ids.Any(id=>!prior.Outputs.Any(output=>output.Id==id)))
                    throw new FormatException(I18n.Diagnostic("The output devices have been changed.", "db2832b4ec2d"));
                return new(HttpMethod.Put,Route("outputs/set"),new{outputs=ids});
            }
            if(action.StartsWith("output-",StringComparison.Ordinal))
            {
                var output=Output();
                string path=Route("outputs/"+Uri.EscapeDataString(output.Id));
                if(action=="output-volume" && request.Value is >=0 and <=100)return new(HttpMethod.Put,path,new{volume=request.Value.Value});
                if(action=="output-offset" && request.Value is >=-2000 and <=2000)return new(HttpMethod.Put,path,new{offset_ms=request.Value.Value});
                if(action=="output-format" && request.Choice!=null && output.Formats.Contains(request.Choice,StringComparer.Ordinal))
                    return new(HttpMethod.Put,path,new{format=request.Choice});
                if(action=="output-pin" && (output.RequiresAuth || output.NeedsAuthKey) && pin is {Length:>=4 and <=10} && pin.All(char.IsAsciiDigit))
                    return new(HttpMethod.Put,path,new{pin});
            }
            throw new FormatException(I18n.Diagnostic("Invalid OwnTone promotion or options.", "18bfd6608ea6"));
        }
        internal async Task OwnToneApply(OwnToneOperation operation,CancellationToken token)
        {
            _=await Request(operation.Path,token,operation.Body,method:operation.Method).ConfigureAwait(false);
        }
    }
}
