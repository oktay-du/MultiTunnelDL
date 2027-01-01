using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record TvEventReference(string Source,string Station,DateTimeOffset Start);
public sealed record TvEventMember(TvEventReference Reference,string StationName,string Title,DateTimeOffset End,string Fingerprint);
public sealed record TvEventGroup(string Id,string Name,TvEventMember[] Members,string Revision);
public sealed record TvEventGroupChange(string Name,TvEventReference[] Members,string? Id=null,string? Revision=null,bool Confirm=false);
public sealed record TvEventGroupRemoval(string Id,string Revision,bool Confirm);
public sealed record TvEventReception(Airing Airing,string Language,string Country,string? Track,int Height,long BitsPerSecond,
    bool SelectedLanguage,bool ExplicitGroup,string Reason);
public sealed record TvEventReview(Airing Selected,TvEventReception[] Alternatives,bool StrictLanguage,bool Limited);

public static partial class TvLibrary
{
    internal static string EventFingerprint(Airing airing)=>Hash(JsonSerializer.Serialize(new
    {
        airing.Station.SourceId,airing.Station.Id,Start=airing.Show.Start.UtcTicks,End=airing.Show.End.UtcTicks,
        airing.Show.Title,airing.Show.Subtitle,airing.Show.Episode,airing.Show.Year
    },Storage.Json));
    private static string EventGroupRevision(TvEventGroup group)=>Hash(JsonSerializer.Serialize(new
    {
        Profile=Storage.Root,Group=group with{Revision=""}
    },Storage.Json));
    private static string? RestrictedProgramme(TvProgramme programme)=>ContentCategories.Restriction(null,null,
        ContentCategories.Subjects(programme.Title+" "+programme.Category));
    private static TvEventReference Reference(Airing item)=>new(item.Station.SourceId,item.Station.Id,item.Show.Start);
    internal static Dictionary<string,string> EventGroupsMap()
    {
        lock(Gate)return EventGroupsMap(Read());
    }
    private static Dictionary<string,string> EventGroupsMap(TvConfig config)
    {
        var result=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var group in config.EventGroups.Values)
        foreach(var member in group.Members)result.TryAdd(member.Fingerprint,group.Id);
        return result;
    }
    internal static bool LinkedEvent(Airing first,Airing second,IReadOnlyDictionary<string,string>? groups)
    {
        if(groups==null || groups.Count==0)return false;
        return groups.TryGetValue(EventFingerprint(first),out var id) &&
            groups.TryGetValue(EventFingerprint(second),out var other) && id==other;
    }
    public static TvEventGroup[] SavedEventGroups()
    {
        lock(Gate)return Read().EventGroups.Values.Select(group=>group with{Revision=EventGroupRevision(group)})
            .OrderBy(group=>group.Members.Min(member=>member.Reference.Start)).ThenBy(group=>group.Name).ToArray();
    }
    private static Airing ResolveEvent(TvEventReference reference,TvStation[] stations)
    {
        var station=stations.FirstOrDefault(s=>s.SourceId==reference.Source && s.Id==reference.Station)??
            throw new FormatException(I18n.Diagnostic("The selected transmitter source is not available.", "c2a10746764a"));
        var candidates=Programme(reference.Source,reference.Station).Where(p=>p.Start==reference.Start).Take(2).ToArray();
        if(candidates.Length!=1)throw new FormatException(I18n.Diagnostic("The selected shipment is no longer clearly present in the program guide.", "51c74f646d49"));
        return new(station,candidates[0]);
    }
    private static TvEventGroup ReviewEventGroup(TvConfig config,TvEventGroupChange change)
    {
        string name=Title(change.Name,180);
        if(name=="" || name!=change.Name || change.Members is not {Length:>=2 and <=32} ||
            change.Members.Any(member=>member==null) || change.Members.Distinct().Count()!=change.Members.Length)
            throw new FormatException(I18n.Diagnostic("Indicate two to 32 different shipments and a common title.", "b84c5c61592e"));
        TvEventGroup? previous=null;
        if(change.Id!=null && !config.EventGroups.TryGetValue(change.Id,out previous))
            throw new FormatException(I18n.Diagnostic("The group of shipments has already been removed.", "b13e0a3a7b6e"));
        var stations=Stations();
        var airings=change.Members.Select(reference=>ResolveEvent(reference,stations)).ToArray();
        if(airings.Select(item=>item.Station.Id).Distinct(StringComparer.Ordinal).Count()!=airings.Length ||
            airings.Max(item=>item.Show.Start)>=airings.Min(item=>item.Show.End) ||
            airings.Max(item=>item.Show.Start)-airings.Min(item=>item.Show.Start)>TimeSpan.FromMinutes(90) ||
            airings.Any(item=>item.Station.Radio!=airings[0].Station.Radio ||
                RestrictedProgramme(item.Show)!=RestrictedProgramme(airings[0].Show)))
            throw new FormatException(I18n.Diagnostic("Select different channels with a common time window and the same type of media for a broadcast group.", "6b111e34461f"));
        var members=airings.Select(item=>new TvEventMember(Reference(item),item.Station.Name,item.Show.Caption,item.Show.End,
            EventFingerprint(item))).OrderBy(member=>member.Fingerprint,StringComparer.Ordinal).ToArray();
        if(config.EventGroups.Values.Where(group=>group.Id!=change.Id).SelectMany(group=>group.Members)
            .Any(known=>members.Any(member=>known.Fingerprint==member.Fingerprint)))
            throw new FormatException(I18n.Diagnostic("At least one program already belongs to another group.", "3b11feb5ee7a"));
        var draft=new TvEventGroup(previous?.Id??"",name,members,"");
        return draft with{Revision=Hash(JsonSerializer.Serialize(new{Profile=Storage.Root,Previous=previous,Draft=draft},Storage.Json))};
    }
    public static TvEventGroup PreviewEventGroup(TvEventGroupChange change)
    {
        lock(Gate)return ReviewEventGroup(Read(),change);
    }
    public static TvEventGroup SaveEventGroup(TvEventGroupChange change)
    {
        lock(Gate)
        {
            var config=Read();
            var review=ReviewEventGroup(config,change);
            if(!change.Confirm || review.Revision!=change.Revision)
                throw new FormatException(I18n.Diagnostic("Re-check and confirm the group of consignments.", "b5d8d8bb47a2"));
            if(change.Id==null && config.EventGroups.Count>=512)
                throw new FormatException(I18n.Diagnostic("It can store 512 consignment groups.", "5965fea2c030"));
            var saved=review with{Id=change.Id??Guid.NewGuid().ToString("N"),Revision=""};
            saved=saved with{Revision=EventGroupRevision(saved)};
            config.EventGroups[saved.Id]=saved;Save(config);return saved;
        }
    }
    public static object RemoveEventGroup(TvEventGroupRemoval request)
    {
        lock(Gate)
        {
            var config=Read();
            if(!request.Confirm || !config.EventGroups.TryGetValue(request.Id,out var group) ||
                EventGroupRevision(group)!=request.Revision)throw new FormatException(I18n.Diagnostic("Re-select the group of consignments and confirm removal.", "6a6c89bcf8de"));
            config.EventGroups.Remove(request.Id);Save(config);
            return new{request.Id,Removed=true};
        }
    }
    internal static IEnumerable<Airing> OverlappingEvents(Airing anchor,TvStation[] stations,
        IReadOnlyDictionary<string,TvProgramme[]> schedules)
    {
        foreach(var station in stations)
        {
            if(station.Radio!=anchor.Station.Radio || station.Id==anchor.Station.Id ||
                !schedules.TryGetValue(station.Id,out var programmes))continue;
            foreach(var show in programmes)
            {
                if(show.Start>=anchor.Show.End)break;
                if(show.End>anchor.Show.Start && Math.Abs((show.Start-anchor.Show.Start).TotalMinutes)<=90 &&
                    RestrictedProgramme(show)==RestrictedProgramme(anchor.Show))yield return new(station,show);
            }
        }
    }
    public static TvEventReview EventAlternatives(TvEventReference request,CancellationToken token)
    {
        TvStation[] stations=Stations();
        var selected=ResolveEvent(request,stations);
        var schedules=Schedule(stations,token);
        TvConfig config;
        lock(Gate)config=Read();
        var groups=EventGroupsMap(config);
        var policy=config.Policy??TvPolicy.Default;
        bool strict=Fiction(selected.Show);
        var matches=new List<Airing>{selected};
        foreach(var candidate in OverlappingEvents(selected,stations,schedules))
        {
            token.ThrowIfCancellationRequested();
            if(SameEvent(selected,candidate,groups))matches.Add(candidate);
            if(matches.Count>=501)break;
        }
        var versions=Rank(matches.Take(500).SelectMany(airing=>Versions(airing.Station,airing.Show,null)),policy,false);
        return new(selected,versions.Select(version=>
        {
            var airing=new Airing(version.Station,version.Show!);
            bool linked=LinkedEvent(selected,airing,groups);
            bool same=Reference(airing)==request;
            bool preferred=policy.Languages.Contains(version.Language);
            return new TvEventReception(airing,version.Language,version.Country,version.Track,version.Height,version.Rate,
                !strict || preferred,linked,same?"Selected consignment":linked?"Manually linked consignment":"Conforming programme information");
        }).ToArray(),strict,matches.Count>500);
    }
}
