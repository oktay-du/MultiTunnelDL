namespace MultiTunnelDL.Core;

internal sealed record TvGuideChoice(string Guide,string Channel,DateTimeOffset Start,string Candidate);
internal sealed record TvGuideConflict(string Channel,DateTimeOffset Start,string DefaultCandidate,
    TvProgramme[] Choices,int TotalChoices,string Revision);
public sealed record TvGuideConflictRequest(string Source,string Station,DateTimeOffset Start,string? Candidate=null,
    string? Revision=null,bool Confirm=false);
public sealed record TvGuideConflictCandidate(string Id,TvProgramme Programme,bool Default,bool Selected);
public sealed record TvGuideConflictReview(string Source,string Station,string Guide,string Channel,DateTimeOffset Start,
    TvGuideConflictCandidate[] Candidates,int TotalChoices,string? CurrentCandidate,string Revision,string ConflictRevision,int Correction=0);

public static partial class TvLibrary
{
    private const int StoredGuideConflictLimit=4096;
    private const int StoredGuideAlternatives=8;

    // Stable across provider changes to descriptions or credits. A different
    // programme or explicitly different end is a new decision.
    private static string GuideCandidateKey(TvProgramme programme)
    {
        string[] identifiers=ProgrammeKeys(programme).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        string identity=identifiers.Length>0?string.Join("\n",identifiers):
            Words(programme.Title)+"\n"+Words(programme.Episode??"")+"\n"+Words(programme.Subtitle??"")+"\n"+programme.Year;
        return Hash("candidate\n"+identity+"\n"+programme.Start.UtcTicks+"\n"+programme.End.UtcTicks);
    }
    private static string GuideChoiceKey(string guide,string channel,DateTimeOffset start)=>
        Hash("guide-choice\n"+guide+"\n"+channel+"\n"+start.UtcTicks);
    private static int GuideCompleteness(TvProgramme item)=>
        (item.EndEstimated?0:16)+(string.IsNullOrWhiteSpace(item.Description)?0:4)+
        (string.IsNullOrWhiteSpace(item.Episode)?0:4)+(string.IsNullOrWhiteSpace(item.Year)?0:2)+
        (string.IsNullOrWhiteSpace(item.Language)?0:2)+(string.IsNullOrWhiteSpace(item.ProgrammeIdentifiers)?0:4)+
        (string.IsNullOrWhiteSpace(item.Category)?0:1)+(string.IsNullOrWhiteSpace(item.Credits)?0:1);

    private static TvProgramme MergeGuideCandidates(IEnumerable<TvProgramme> entries)
    {
        var ordered=entries.OrderByDescending(GuideCompleteness).ThenBy(item=>item.Title,StringComparer.Ordinal)
            .ThenByDescending(item=>item.Description?.Length??0).ToArray();
        var first=ordered[0];
        if(ordered.Length==1)return first;
        string? Languages(Func<TvProgramme,string?> get)
        {
            var values=ordered.SelectMany(item=>(get(item)??"").Split([',',';','/','|','+'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries))
                .Select(Code).Where(code=>code!="").Distinct(StringComparer.Ordinal).Take(16).ToArray();
            return values.Length==0?null:Title(string.Join(", ",values),180);
        }
        string[] titles=ordered.SelectMany(ProgrammeTitles).Where(title=>!title.Equals(first.Title,StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToArray();
        return first with{Language=Languages(item=>item.Language)??first.Language,
            SubtitleLanguage=Languages(item=>item.SubtitleLanguage)??first.SubtitleLanguage,
            AlternateTitles=titles.Length==0?first.AlternateTitles:string.Join('\n',titles),
            Subtitles=ordered.Any(item=>item.Subtitles),AudioDescribed=ordered.Any(item=>item.AudioDescribed),
            HearingImpaired=ordered.Any(item=>item.HearingImpaired),
            EndEstimated=ordered.All(item=>item.EndEstimated)};
    }

    private static (TvProgramme[] Programmes,TvGuideConflict[] Conflicts) CompleteGuide(List<TvProgramme> result,CancellationToken token)
    {
        var completed=new List<TvProgramme>(result.Count);
        var conflicts=new List<TvGuideConflict>();
        foreach(var channel in result.GroupBy(item=>item.ChannelId,StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            var groups=channel.GroupBy(item=>item.Start).OrderBy(group=>group.Key).ToArray();
            for(int index=0;index<groups.Length;index++)
            {
                token.ThrowIfCancellationRequested();
                var group=groups[index];
                DateTimeOffset? next=index+1<groups.Length?groups[index+1].Key:null;
                var variants=group.Where(item=>!item.EndEstimated||next.HasValue&&next.Value-item.Start<=TimeSpan.FromDays(3))
                    .Select(item=>item.EndEstimated?item with{End=next!.Value}:item)
                    .Distinct().GroupBy(GuideCandidateKey,StringComparer.Ordinal).Select(MergeGuideCandidates)
                    .OrderByDescending(GuideCompleteness).ThenBy(GuideCandidateKey,StringComparer.Ordinal).ToArray();
                if(variants.Length==0)continue;
                var selected=variants[0];
                if(variants.Length>1)
                {
                    if(conflicts.Count<StoredGuideConflictLimit)
                    {
                        var choices=variants.Take(StoredGuideAlternatives).ToArray();
                        conflicts.Add(new(channel.Key,group.Key,GuideCandidateKey(selected),choices,variants.Length,
                            RuleRevision(new{Channel=channel.Key,Start=group.Key,Choices=choices,Total=variants.Length})));
                    }
                    selected=selected with{ConflictCount=variants.Length-1};
                }
                completed.Add(selected);
            }
        }
        return (completed.OrderBy(item=>item.Start).ToArray(),conflicts.ToArray());
    }

    private static TvProgramme[] ResolvedProgrammes(TvConfig config,TvSnapshot snapshot)
    {
        if(config.GuideChoices.Count==0||snapshot.GuideConflicts is not {Length:>0} conflicts)return snapshot.Programmes;
        var overrides=new Dictionary<(string Channel,long Start),TvProgramme>();
        foreach(var conflict in conflicts)
        {
            string key=GuideChoiceKey(snapshot.SourceId,conflict.Channel,conflict.Start);
            if(!config.GuideChoices.TryGetValue(key,out var choice))continue;
            var selected=conflict.Choices?.FirstOrDefault(item=>GuideCandidateKey(item)==choice.Candidate);
            if(selected!=null)
                overrides[(conflict.Channel,conflict.Start.UtcTicks)]=selected with{ConflictCount=conflict.TotalChoices-1,ConflictResolved=true};
        }
        if(overrides.Count==0)return snapshot.Programmes;
        return snapshot.Programmes.Select(item=>overrides.GetValueOrDefault((item.ChannelId,item.Start.UtcTicks))??item).ToArray();
    }

    private static TvGuideConflictReview ReviewGuideConflict(TvConfig config,TvGuideConflictRequest request)
    {
        var line=Station(request.Source,request.Station);
        var visible=new GuideReadContext(config,Storage.Root).ForStation(request.Source,request.Station,line.GuideKey)
            .Where(row=>row.Start==request.Start&&row.ConflictCount>0).Take(2).ToArray();
        if(visible.Length!=1||visible[0].GuideSource==null)
            throw new FormatException(I18n.Diagnostic("For this visible date, no clear program variants are available.", "e76149381e5a"));
        var listing=visible[0];
        string channel=listing.ChannelId,guide=listing.GuideSource!;
        int correction=listing.GuideCorrection;
        DateTimeOffset raw;
        try{raw=request.Start.AddMinutes(-correction);}
        catch(ArgumentOutOfRangeException){throw new FormatException(I18n.Diagnostic("Invalid time of shipment.", "58cd58283207"));}
        var snapshot=Snapshot(guide);
        var conflict=snapshot?.GuideConflicts?.SingleOrDefault(item=>item.Channel==channel&&item.Start==raw)
            ??throw new IOException(I18n.Diagnostic("No stored alternatives are available for this date.", "6aa34b74368d"));
        string key=GuideChoiceKey(guide,channel,raw);
        var chosen=config.GuideChoices.GetValueOrDefault(key)?.Candidate;
        var candidates=conflict.Choices.Select(item=>
        {
            string candidate=GuideCandidateKey(item);
            return new TvGuideConflictCandidate(candidate,item with{Start=item.Start.AddMinutes(correction),End=item.End.AddMinutes(correction),
                    GuideSource=guide,GuideFallback=listing.GuideFallback,GuideCorrection=correction},
                candidate==conflict.DefaultCandidate,candidate==chosen);
        }).ToArray();
        if(chosen!=null&&!candidates.Any(item=>item.Id==chosen))chosen=null;
        if(request.Candidate!=null&&!candidates.Any(item=>item.Id==request.Candidate))
            throw new FormatException(I18n.Diagnostic("Select a displayed program variant.", "1641ba45f44e"));
        string revision=RuleRevision(new{Profile=Storage.Root,request.Source,request.Station,Guide=guide,Channel=channel,
            Start=raw,Correction=correction,conflict.Revision,Current=chosen,request.Candidate});
        return new(request.Source,request.Station,guide,channel,request.Start,candidates,conflict.TotalChoices,chosen,revision,conflict.Revision,correction);
    }
    public static TvGuideConflictReview PreviewGuideConflict(TvGuideConflictRequest request)
    {lock(Gate)return ReviewGuideConflict(Read(),request);}
    public static TvGuideConflictReview SaveGuideConflict(TvGuideConflictRequest request)
    {
        lock(Gate)
        {
            var config=Read();var review=ReviewGuideConflict(config,request);
            if(!request.Confirm||review.Revision!=request.Revision)throw new FormatException(I18n.Diagnostic("Select and confirm the program variant again.", "d69602e86858"));
            var raw=request.Start.AddMinutes(-review.Correction);
            string key=GuideChoiceKey(review.Guide,review.Channel,raw);
            if(request.Candidate==null)config.GuideChoices.Remove(key);
            else
            {
                foreach(var expired in config.GuideChoices.Where(item=>item.Value.Start<DateTimeOffset.UtcNow.AddDays(-60)).Select(item=>item.Key).ToArray())
                    config.GuideChoices.Remove(expired);
                if(!config.GuideChoices.ContainsKey(key)&&config.GuideChoices.Count>=8192)
                    throw new IOException(I18n.Diagnostic("Too many stored program variants.", "d78ab94800b1"));
                config.GuideChoices[key]=new(review.Guide,review.Channel,raw,request.Candidate);
            }
            var line=Station(request.Source,request.Station);
            bool visible=new GuideReadContext(config,Storage.Root).ForStation(request.Source,request.Station,line.GuideKey)
                .Any(row=>row.Start==request.Start&&row.GuideSource==review.Guide&&row.ChannelId==review.Channel&&row.ConflictCount>0);
            if(request.Candidate!=null&&!visible)
                throw new FormatException(I18n.Diagnostic("This replacement broadcast would overlap with a priority programme guide.", "612dbe7fc2e5"));
            Save(config);
            return visible?ReviewGuideConflict(config,request):review with{CurrentCandidate=null,Revision="",
                Candidates=review.Candidates.Select(candidate=>candidate with{Selected=false}).ToArray()};
        }
    }
}
