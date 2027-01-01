namespace MultiTunnelDL.Core;

public sealed record TvGuideCompareSide(string Guide,string Key,int Correction);
public sealed record TvGuideCompareRequest(string Source,string Station,TvGuideCompareSide Left,TvGuideCompareSide Right,
    DateTimeOffset? Start=null,int Hours=24,int MaximumShiftMinutes=180);
public sealed record TvGuideCompareInfo(string Guide,string Name,string Key,int Correction,bool Enabled,DateTimeOffset? Updated,
    int Programmes,string? CacheIssue=null);
public sealed record TvGuideCompareRow(TvProgramme? Left,TvProgramme? Right,string State,string Reason,
    long? StartDeltaSeconds=null,long? EndDeltaSeconds=null,long OverlapSeconds=0,TvProgramme[]? Alternatives=null,
    string[]? MetadataDifferences=null);
public sealed record TvGuideCorrectionSuggestion(int Correction,int ShiftMinutes,int Supporting,int Compared);
public sealed record TvGuideCompareResult(TvGuideCompareInfo Left,TvGuideCompareInfo Right,DateTimeOffset Start,DateTimeOffset End,
    TvGuideCompareRow[] Rows,bool Truncated,TvGuideCorrectionSuggestion? SuggestedCorrection);

public static partial class TvLibrary
{
    private const int GuideCompareLimit=512;
    private sealed record ComparedGuide(TvGuideCompareInfo Info,TvProgramme[] Entries,bool Truncated);
    private sealed record GuideIdentityFeatures(string[] Keys,string[] Titles,string Episode,string Subtitle,string? Year,string Match)
    {
        internal static GuideIdentityFeatures From(TvProgramme programme)=>new(ProgrammeKeys(programme).ToArray(),
            ProgrammeTitles(programme).Select(Words).Where(title=>title!="").Distinct(StringComparer.Ordinal).ToArray(),
            Words(programme.Episode??""),Words(programme.Subtitle??""),programme.Year,Sport(programme)?MatchTitle(programme):"");
    }
    private sealed record GuidePair(int Left,int Right,int Strength,long StartDelta,long EndDelta,long Overlap,string Reason)
    {
        internal (int Strength,long Start,long End,long Overlap) Score=>
            (-Strength,Math.Abs(StartDelta),Math.Abs(EndDelta),-Overlap);
    }

    public static TvGuideCompareResult CompareGuides(TvGuideCompareRequest request,CancellationToken token)
    {
        if(request.Left==null||request.Right==null||request.Hours is <1 or >48||request.MaximumShiftMinutes is <0 or >840)
            throw new FormatException(I18n.Diagnostic("Select two program guides and a time window from one to 48 hours.", "26bed64d49cc"));
        DateTimeOffset start=(request.Start??DateTimeOffset.UtcNow).ToUniversalTime();
        DateTimeOffset end,fromRight,toRight;
        try
        {
            end=start.AddHours(request.Hours);fromRight=start.AddMinutes(-request.MaximumShiftMinutes);
            toRight=end.AddMinutes(request.MaximumShiftMinutes);
        }
        catch(ArgumentOutOfRangeException){throw new FormatException(I18n.Diagnostic("The comparison time window is invalid.", "8d7f1f87a5f2"));}
        string root;ComparedGuide left,right;
        lock(Gate)
        {
            root=Storage.Root;var config=Read();
            var options=GuideOptions(request.Source,request.Station);
            var snapshots=new Dictionary<string,TvSnapshot?>(StringComparer.Ordinal);
            ComparedGuide Load(TvGuideCompareSide side,DateTimeOffset from,DateTimeOffset to)
            {
                if(side.Key==null||Title(side.Key,128)!=side.Key||side.Correction is < -840 or >840)
                    throw new FormatException(I18n.Diagnostic("Select a valid EPG identifier and time correction.", "93bdc37ad009"));
                var option=options.FirstOrDefault(item=>item.Id==side.Guide)??
                    throw new FormatException(I18n.Diagnostic("The chosen program guide does not belong to this selection.", "a75c76003816"));
                if(!snapshots.TryGetValue(option.Id,out var snapshot))
                    snapshots[option.Id]=snapshot=CatalogSnapshot(config,option.Id,root);
                var entries=Shift(side.Key==""||snapshot==null?[]:ResolvedProgrammes(config,snapshot).Where(item=>item.ChannelId==side.Key),side.Correction)
                    .Where(item=>item.Start<to&&item.End>from).OrderBy(item=>item.Start).ThenBy(item=>item.End)
                    .Take(GuideCompareLimit+1).ToArray();
                bool truncated=entries.Length>GuideCompareLimit;
                if(truncated)entries=entries[..GuideCompareLimit];
                return new(new(option.Id,option.Name,side.Key,side.Correction,option.Enabled,snapshot?.Updated,
                    entries.Length,side.Key==""?"No transmitter recognition assigned.":CacheIssue(config,option.Id)),entries,truncated);
            }
            token.ThrowIfCancellationRequested();
            left=Load(request.Left,start,end);
            right=Load(request.Right,fromRight,toRight);
        }
        var possible=new List<GuidePair>();
        var leftFeatures=left.Entries.Select(GuideIdentityFeatures.From).ToArray();
        var rightFeatures=right.Entries.Select(GuideIdentityFeatures.From).ToArray();
        long maximum=request.MaximumShiftMinutes*60L;
        for(int a=0;a<left.Entries.Length;a++)
        {
            token.ThrowIfCancellationRequested();
            for(int b=0;b<right.Entries.Length;b++)
            {
                var first=left.Entries[a];var second=right.Entries[b];
                long delta=(long)(second.Start-first.Start).TotalSeconds;
                if(Math.Abs(delta)>maximum)continue;
                long overlap=GuideOverlap(first,second);
                int strength=GuideIdentity(leftFeatures[a],rightFeatures[b]);
                // A generic repeated title offers weak evidence outside a
                // shared time slot. Keep long-shift suggestions for specific matches.
                if(strength==0||strength==1&&overlap==0&&Math.Abs(delta)>600)continue;
                possible.Add(new(a,b,strength,delta,(long)(second.End-first.End).TotalSeconds,overlap,
                    strength switch{3=>"Same documented program identifier",2=>"Title and issue or event",_=>"Same title in time context"}));
            }
        }
        var byLeft=possible.GroupBy(item=>item.Left).ToDictionary(group=>group.Key,group=>group.OrderBy(item=>item.Score).ToArray());
        var byRight=possible.GroupBy(item=>item.Right).ToDictionary(group=>group.Key,group=>group.OrderBy(item=>item.Score).ToArray());
        var matched=new Dictionary<int,GuidePair>();var used=new HashSet<int>();
        static bool UniqueBest(GuidePair[] entries)=>entries.Length==1||entries[0].Score!=entries[1].Score;
        foreach(var entries in byLeft.Values)
        {
            if(!UniqueBest(entries))continue;
            var candidate=entries[0];var reverse=byRight[candidate.Right];
            if(!UniqueBest(reverse)||reverse[0].Left!=candidate.Left)continue;
            matched[candidate.Left]=candidate;used.Add(candidate.Right);
        }
        var rows=new List<TvGuideCompareRow>();
        var related=new HashSet<int>();
        for(int index=0;index<left.Entries.Length;index++)
        {
            token.ThrowIfCancellationRequested();
            var first=left.Entries[index];
            if(matched.TryGetValue(index,out var pair))
            {
                var second=right.Entries[pair.Right];
                var metadata=GuideMetadataDifferences(first,second);
                string state=Math.Abs(pair.StartDelta)<=60&&Math.Abs(pair.EndDelta)<=60?"same":
                    Math.Abs(pair.StartDelta)<=60?"duration-different":
                    Math.Abs(pair.StartDelta-pair.EndDelta)<=120?"shifted":"shifted-and-duration";
                if(state=="same"&&metadata.Length>0)state="metadata-different";
                rows.Add(new(first,second,state,pair.Reason,pair.StartDelta,pair.EndDelta,pair.Overlap,MetadataDifferences:metadata));
                continue;
            }
            var ambiguous=byLeft.GetValueOrDefault(index)?.Where(item=>!used.Contains(item.Right)).Take(8).ToArray()??[];
            if(ambiguous.Length>0)
            {
                foreach(var item in ambiguous)related.Add(item.Right);
                rows.Add(new(first,null,"ambiguous","Multiple or not clearly mutually appropriate programs.",
                    Alternatives:ambiguous.Select(item=>right.Entries[item.Right]).ToArray()));
                continue;
            }
            var conflicts=right.Entries.Select((item,i)=>(Item:item,Index:i,Overlap:GuideOverlap(first,item)))
                .Where(item=>!used.Contains(item.Index)&&item.Overlap>0)
                .OrderByDescending(item=>item.Overlap).Take(8).ToArray();
            if(conflicts.Length==0)
            {rows.Add(new(first,null,"left-only","No suitable entry in the second program guide."));continue;}
            foreach(var item in conflicts)related.Add(item.Index);
            var best=conflicts[0];
            rows.Add(new(first,best.Item,"conflict","Overlap with other title or other edition.",
                (long)(best.Item.Start-first.Start).TotalSeconds,(long)(best.Item.End-first.End).TotalSeconds,best.Overlap,
                conflicts.Skip(1).Select(item=>item.Item).ToArray()));
        }
        for(int index=0;index<right.Entries.Length;index++)
        {
            token.ThrowIfCancellationRequested();
            var entry=right.Entries[index];
            if(!used.Contains(index)&&!related.Contains(index)&&entry.Start<end&&entry.End>start)
                rows.Add(new(null,entry,"right-only","No suitable entry in the first program guide."));
        }
        var specific=matched.Values.Where(item=>item.Strength>=2)
            .DistinctBy(item=>GuideIdentityKey(left.Entries[item.Left])).Select(item=>item.StartDelta).Order().ToArray();
        TvGuideCorrectionSuggestion? suggestion=null;
        if(specific.Length>=3)
        {
            double median=specific.Length%2==0?(specific[specific.Length/2-1]+specific[specific.Length/2])/2d:specific[specific.Length/2];
            int minutes=(int)Math.Round(median/60,MidpointRounding.AwayFromZero);
            int agreement=specific.Count(value=>Math.Abs(value-minutes*60L)<=90);
            int correction=request.Right.Correction-minutes;
            if(minutes!=0&&agreement>=3&&agreement*5>=specific.Length*4&&correction is >=-840 and <=840)
                suggestion=new(correction,minutes,agreement,specific.Length);
        }
        Require(root);
        return new(left.Info,right.Info,start,end,rows.OrderBy(row=>row.Left?.Start??row.Right?.Start??start).ToArray(),
            left.Truncated||right.Truncated,suggestion);
    }

    private static int GuideIdentity(GuideIdentityFeatures left,GuideIdentityFeatures right)
    {
        if(DifferentProgrammeIds(left.Keys,right.Keys))return 0;
        if(!string.IsNullOrWhiteSpace(left.Year)&&!string.IsNullOrWhiteSpace(right.Year)&&left.Year!=right.Year)return 0;
        if(left.Episode!=""&&right.Episode!=""&&left.Episode!=right.Episode)return 0;
        if(left.Keys.Intersect(right.Keys,StringComparer.Ordinal).Any())return 3;
        if(left.Match!=""&&right.Match!="")return left.Match==right.Match?2:0;
        if(!left.Titles.Intersect(right.Titles,StringComparer.Ordinal).Any())return 0;
        if(left.Episode!=""&&left.Episode==right.Episode)return 2;
        return left.Subtitle!=""&&left.Subtitle==right.Subtitle?2:1;
    }
    private static string[] GuideMetadataDifferences(TvProgramme left,TvProgramme right)
    {
        var differences=new List<string>();
        void Field(string name,string? first,string? second)
        {
            if(Words(first??"")!=Words(second??""))
                differences.Add(name+" · "+(first??"unbekannt")+" / "+(second??"unbekannt"));
        }
        void LanguageField(string name,string? first,string? second)
        {
            string Codes(string? text)=>string.Join(", ",(text??"").Split([',',';','/','|','+'],StringSplitOptions.TrimEntries)
                .Select(Code).Where(code=>code!="").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
            string a=Codes(first),b=Codes(second);
            if(a!=b)differences.Add(name+" · "+(a==""?"unbekannt":a)+" / "+(b==""?"unbekannt":b));
        }
        void Flag(string name,bool first,bool second)
        {if(first!=second)differences.Add(name+" · only in "+(first?"ersten":"zweiten")+" EPG reported");}
        Field("Category",left.Category,right.Category);
        Field("Episode",left.Episode,right.Episode);
        Field("Year",left.Year,right.Year);
        Field("Land",left.Country,right.Country);
        LanguageField("Tonsprachen",left.Language,right.Language);
        LanguageField("Original language",left.OriginalLanguage,right.OriginalLanguage);
        LanguageField("Untertitelsprachen",left.SubtitleLanguage,right.SubtitleLanguage);
        Flag("Subtitles",left.Subtitles,right.Subtitles);
        Flag("Audio description",left.AudioDescribed,right.AudioDescribed);
        Flag("Hearing impaired frame",left.HearingImpaired,right.HearingImpaired);
        Flag("Estimated end",left.EndEstimated,right.EndEstimated);
        return differences.ToArray();
    }
    private static long GuideOverlap(TvProgramme left,TvProgramme right)
    {
        var start=left.Start>right.Start?left.Start:right.Start;
        var end=left.End<right.End?left.End:right.End;
        return end>start?(long)(end-start).TotalSeconds:0;
    }
    private static string GuideIdentityKey(TvProgramme programme)=>
        ProgrammeKeys(programme).Order(StringComparer.Ordinal).FirstOrDefault()??
        Words(programme.Title)+"\n"+Words(programme.Episode??"")+"\n"+Words(programme.Subtitle??"");
}
