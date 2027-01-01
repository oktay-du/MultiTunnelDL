using System.Globalization;
using MultiTunnelDL.Core;

internal sealed partial class TheaterPlayer
{
    private int? liveProgrammeScope;
    private TvTransportProgramme[] liveProgrammeTables=[];
    private TvAudioOption[] liveMixedOptions=[];
    private string? selectedReceiverMix,selectedReceiverGraph;
    internal TvAudioOption[] LiveMixedAudioOptions=>liveMixedOptions;
    internal string? SelectedReceiverMix=>selectedReceiverMix;
    internal void SetBroadcastProgrammeScope(int? program,TvTransportProgramme[] observed,TvAudioOption[]? options=null)
    {liveProgrammeScope=program;liveProgrammeTables=observed;liveMixedOptions=options?.Where(option=>option.ReceiverMixed).ToArray()??[];}
    private bool LiveTrackAllowed(string prefix,string type)
    {
        if(live==null)return true;
        if(type=="audio"&&Flag(prefix+"dependent"))return false;
        if(type=="audio"&&TrackNumber(prefix+"src-id") is int audioPid&&
            liveProgrammeTables.SelectMany(item=>item.Tracks).Any(track=>track.Pid==audioPid&&track.DependentAudio))return false;
        if(liveProgrammeScope is not int program||Flag(prefix+"external"))return true;
        var memberships=TrackPrograms(prefix);
        if(memberships.Length>0)return memberships.Contains(program);
        if(TrackNumber(prefix+"src-id") is int pid&&liveProgrammeTables.FirstOrDefault(item=>item.Number==program) is {} table)
            return table.Tracks.Any(track=>track.Pid==pid);
        return Flag(prefix+"selected");
    }
    private int? TrackNumber(string property)
    {
        double value=Number(property);
        return value is >0 and <=int.MaxValue?(int)value:null;
    }
    private int[] TrackPrograms(string prefix)
    {
        int count=(int)Math.Clamp(Number(prefix+"program-ids/count"),0,128);
        var programs=Enumerable.Range(0,count).Select(index=>TrackNumber(prefix+"program-ids/"+index))
            .OfType<int>().Distinct().ToArray();
        return programs.Length>0?programs:TrackNumber(prefix+"program-id") is int first?[first]:[];
    }
    internal int? CurrentBroadcastProgramme(TvTransportProgramme[] programmes)
    {
        int count=(int)Math.Clamp(Number("track-list/count"),0,128);
        foreach(string kind in new[]{"video","audio"})
        for(int index=0;index<count;index++)
        {
            string prefix="track-list/"+index+"/";
            if(Value(prefix+"type")!=kind||!Flag(prefix+"selected"))continue;
            var ids=TrackPrograms(prefix);
            if(ids.Length==1)return ids[0];
            if(TrackNumber(prefix+"src-id") is int pid)
            {
                var matches=programmes.Where(program=>program.Tracks.Any(track=>track.Pid==pid)).ToArray();
                if(matches.Length==1)return matches[0].Number;
            }
        }
        return null;
    }
    internal bool SelectBroadcastVideo(TvVersion preferred)
    {
        if(preferred.Station.Radio||preferred.Program==null&&preferred.VideoPid==null)return true;
        int count=(int)Math.Clamp(Number("track-list/count"),0,128);
        for(int index=0;index<count;index++)
        {
            string prefix="track-list/"+index+"/";
            if(Value(prefix+"type")!="video"||Flag(prefix+"image"))continue;
            int? pid=TrackNumber(prefix+"src-id");
            var programs=TrackPrograms(prefix);
            if(preferred.VideoPid is int videoPid&&pid!=videoPid)continue;
            if(preferred.Program is int program&&
                (programs.Length>0&&!programs.Contains(program)||programs.Length==0&&preferred.VideoPid==null))continue;
            if(Flag(prefix+"selected"))return true;
            if(TrackNumber(prefix+"id") is not int id)continue;
            Apply("vid",id.ToString(CultureInfo.InvariantCulture));
            return Flag(prefix+"selected");
        }
        return false;
    }
    internal TvAudioOption[] EmbeddedAudioOptions()
    {
        int count=(int)Math.Clamp(Number("track-list/count"),0,128);
        var tracks=new List<TvAudioOption>();
        for(int index=0;index<count;index++)
        {
            string prefix="track-list/"+index+"/";
            if(Value(prefix+"type")!="audio")continue;
            int id=(int)Number(prefix+"id");
            if(id<=0)continue;
            string title=TvLibrary.Title(Value(prefix+"title"),100);
            string language=TvLibrary.Code(Value(prefix+"lang"));
            bool described=Flag(prefix+"visual-impaired");
            bool speech=title.Contains("clear speech",StringComparison.OrdinalIgnoreCase) ||
                title.Contains("Language intelligibility",StringComparison.OrdinalIgnoreCase) ||
                title.Contains("dialogue enhancement",StringComparison.OrdinalIgnoreCase);
            var programs=TrackPrograms(prefix);
            tracks.Add(new(title==""?(I18n.Get("Soundtrack", "ba69d09bb277") + " ")+id:title,"mpv:"+id.ToString(CultureInfo.InvariantCulture),
                language==""?null:language,Flag(prefix+"default"),true,described,speech,true,
                programs.Length==1?programs[0]:null,TrackNumber(prefix+"src-id"),ProgramIds:programs,
                Dependent:Flag(prefix+"dependent")));
        }
        return tracks.ToArray();
    }
    internal TvAudioOption? SelectBroadcastAudio(TvAudioOption[] tracks,TvVersion preferred,TvPolicy policy,bool strict,int? program=null)
    {
        int? desired=preferred.Program??program;
        var candidates=tracks.Where(track=>track.Available&&!track.Dependent&&
                (!strict||policy.Languages.Contains(TvLibrary.Code(track.Language)))&&
                (!preferred.SourcePid.HasValue||track.SourcePid==preferred.SourcePid)&&
                (!preferred.ReceiverMixed||track.ReceiverMixed&&track.MixMainPid==preferred.MixMainPid)&&
                (!desired.HasValue||track.Program==desired||track.ProgramIds?.Contains(desired.Value)==true||
                    preferred.SourcePid.HasValue&&track.SourcePid==preferred.SourcePid))
            .OrderBy(track=>policy.LanguageRank(TvLibrary.Code(track.Language)))
            .ThenBy(track=>policy.PreferAudioDescription && !track.AudioDescription)
            .ThenBy(track=>policy.PreferEnhancedSpeech && !track.EnhancedSpeech)
            .ThenByDescending(track=>track.Default).ToArray();
        bool SameFormat(TvAudioOption option)=>TvLibrary.Code(option.Language)==preferred.Language &&
            option.AudioDescription==preferred.AudioDescription&&option.EnhancedSpeech==preferred.EnhancedSpeech&&option.ReceiverMixed==preferred.ReceiverMixed;
        var selected=candidates.FirstOrDefault(track=>track.Selector==preferred.TrackName&&SameFormat(track))??
            candidates.FirstOrDefault(track=>preferred.TrackLabel!=null&&track.Name==preferred.TrackLabel&&SameFormat(track))??
            (preferred.Language!=""?candidates.FirstOrDefault(SameFormat):null)??candidates.FirstOrDefault();
        if(selected==null)return null;
        var ordered=new[]{selected}.Concat(candidates.Where(option=>option!=selected));
        foreach(var option in ordered)
        {
            if(option.ReceiverMixed)
            {
                try{SelectReceiverMix(option,policy.EffectiveDescriptionMix);return option;}
                catch(IOException){if(preferred.ReceiverMixed)return null;continue;}
            }
            if(!option.Selector.StartsWith("mpv:",StringComparison.Ordinal) ||
                !int.TryParse(option.Selector.AsSpan(4),NumberStyles.None,CultureInfo.InvariantCulture,out int id) || id<=0)
                throw new FormatException(I18n.Get("Invalid local soundtrack.", "08912ae4430a"));
            SelectSingleAudio(id);return option;
        }
        return null;
    }

    internal void SelectSingleAudio(int id)
    {
        if(id<=0)throw new FormatException(I18n.Get("Invalid soundtrack.", "c24ef75f6fe4"));
        if(selectedReceiverMix!=null){Apply("lavfi-complex","");selectedReceiverMix=selectedReceiverGraph=null;}
        Apply("aid",id.ToString(CultureInfo.InvariantCulture));
    }

    internal void SelectReceiverMix(TvAudioOption option,TvDescriptionMixSettings settings)
    {
        string[] parts=option.Selector.Split(':');
        if(!option.ReceiverMixed||parts.Length!=3||parts[0]!="mpvmix"||
            !int.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out int main)||
            !int.TryParse(parts[2],NumberStyles.None,CultureInfo.InvariantCulture,out int description)||
            main<=0||description<=0||main==description)
            throw new FormatException(I18n.Get("Invalid receiver mixture.", "f2377482c7e5"));
        string graph=TvDescriptionMix.Graph("aid"+main.ToString(CultureInfo.InvariantCulture),
            "aid"+description.ToString(CultureInfo.InvariantCulture),"ao",settings,resetTimestamps:false);
        try
        {
            if(selectedReceiverGraph!=graph)Apply("lavfi-complex",graph);
            selectedReceiverMix=option.Selector;selectedReceiverGraph=graph;
        }
        catch(IOException)
        {
            try{Apply("lavfi-complex",selectedReceiverGraph??"");}
            catch(IOException){selectedReceiverMix=selectedReceiverGraph=null;}
            throw;
        }
    }
}

internal enum BroadcastAudioState{Waiting,Accepted,Rejected}

// Shared by normal live playback, picture-in-picture and multi-view. The
// selected decoder remains muted until the user's language policy is known
// to be satisfied. Decoder-local track IDs never become provider parameters.
internal sealed class BroadcastAudioDecision(TvVersion version,TvPolicy policy,bool strict,bool split,BroadcastSink? sink=null)
{
    private long readySince=-1;
    private BroadcastAudioState state;
    internal bool Embedded=>version.Station.LocalTuner||version.EmbeddedAudio||
        !split&&version.BroadcastTrack==null&&version.BroadcastAudioName==null;
    internal TvAudioOption[] Tracks{get;private set;}=[];
    internal TvAudioOption? Selected{get;private set;}
    internal int? Programme{get;private set;}
    internal BroadcastAudioState State=>state;

    internal BroadcastAudioState Update(TheaterPlayer player)
    {
        if(state!=BroadcastAudioState.Waiting||!player.Ready)return state;
        if(!Embedded)
        {
            if(strict&&!policy.Languages.Contains(version.Language))
                return state=BroadcastAudioState.Rejected;
            // The selected manifest track identifies the delivered audio.
            // If the decoder also reports a language, a conflicting explicit
            // tag is grounds for trying another version.
            var observed=player.EmbeddedAudioOptions().Select(track=>TvLibrary.Code(track.Language))
                .Where(code=>code!="").Distinct().ToArray();
            if(strict&&observed.Length>0&&!observed.Contains(version.Language))
                return state=BroadcastAudioState.Rejected;
            return state=BroadcastAudioState.Accepted;
        }
        if(readySince<0)readySince=Environment.TickCount64;
        if(!player.SelectBroadcastVideo(version))
            return state=Environment.TickCount64-readySince<3500?BroadcastAudioState.Waiting:BroadcastAudioState.Rejected;
        var programmes=sink?.TransportProgrammes??[];
        Programme=version.Program??player.CurrentBroadcastProgramme(programmes);
        var decoded=player.EmbeddedAudioOptions().Select(track=>Enrich(track,programmes,Programme)).ToArray();
        Tracks=decoded.Concat(MixedOptions(decoded,programmes,Programme)).ToArray();
        if(Tracks.Length==0&&Environment.TickCount64-readySince<3500)return state;
        Selected=player.SelectBroadcastAudio(Tracks,version,policy,strict,Programme);
        if((strict||version.SourcePid.HasValue||version.Program.HasValue)&&Selected==null)
            return state=Environment.TickCount64-readySince<3500?BroadcastAudioState.Waiting:BroadcastAudioState.Rejected;
        player.SetBroadcastProgrammeScope(Programme,programmes,Tracks);
        return state=BroadcastAudioState.Accepted;
    }
    private static IEnumerable<TvAudioOption> MixedOptions(TvAudioOption[] decoded,TvTransportProgramme[] programmes,int? selected)
    {
        if(selected is not int program)return [];
        var info=programmes.FirstOrDefault(item=>item.Number==program);
        if(info==null)return [];
        var result=new List<TvAudioOption>();
        foreach(var pair in TvLibrary.TransportDescriptionPairs(info))
        {
            var main=decoded.FirstOrDefault(track=>track.SourcePid==pair.Main.Pid&&track.Program==program&&!track.Dependent);
            var description=decoded.FirstOrDefault(track=>track.SourcePid==pair.Description.Pid&&track.Program==program&&track.Dependent);
            if(main==null||description==null||!main.Selector.StartsWith("mpv:",StringComparison.Ordinal)||
                !description.Selector.StartsWith("mpv:",StringComparison.Ordinal))continue;
            result.Add(description with{Name="Main sound + Audio description",
                Selector="mpvmix:"+main.Selector[4..]+":"+description.Selector[4..],Language=pair.Language,Available=true,
                AudioDescription=true,Dependent=false,ReceiverMixed=true,MixMainPid=pair.Main.Pid});
        }
        return result;
    }
    private static TvAudioOption Enrich(TvAudioOption option,TvTransportProgramme[] programmes,int? selected)
    {
        if(option.SourcePid is not int pid)return option;
        var matches=programmes.Where(program=>!program.ConditionalAccess&&
            program.Tracks.Any(track=>track.Pid==pid&&track.Kind=="audio"&&!track.ConditionalAccess)).ToArray();
        if(matches.Length==0)return option;
        var program=matches.FirstOrDefault(item=>item.Number==(selected??option.Program))??
            (matches.Length==1?matches[0]:null);
        if(program==null)return option with{ProgramIds=matches.Select(item=>item.Number).ToArray()};
        var stream=program.Tracks.Single(track=>track.Pid==pid);
        var languages=stream.Languages.Select(language=>language.Code).Distinct(StringComparer.Ordinal).ToArray();
        string declared=languages.Length==1?languages[0]:"";
        string code=TvLibrary.Code(option.Language);
        if(code==""&&declared!="")code=declared;
        else if(code!=""&&declared!=""&&code!=declared)code="";
        return option with{Language=code==""?null:code,Program=program.Number,
            ProgramIds=matches.Select(item=>item.Number).ToArray(),
            VideoPid=program.Tracks.FirstOrDefault(track=>track.Kind=="video"&&!track.ConditionalAccess)?.Pid,
            Dependent=option.Dependent||stream.DependentAudio,
            AudioDescription=option.AudioDescription||code!=""&&stream.Languages.Any(language=>language.Code==code&&language.AudioDescription),
            EnhancedSpeech=option.EnhancedSpeech||code!=""&&stream.Languages.Any(language=>language.Code==code&&language.HearingImpaired)};
    }
}
