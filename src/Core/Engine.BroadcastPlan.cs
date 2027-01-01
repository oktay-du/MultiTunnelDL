namespace MultiTunnelDL.Core;

public sealed record RecordingPlanStatus(DateTimeOffset? Time,int Added,int Skipped,int Updated,int Failures,string Note,int Rescheduled=0);
public sealed record RecordingRuleReview(Airing Airing,DateTimeOffset Start,DateTimeOffset End,bool Eligible,string Reason,string[] Conflicts,
    string? Track=null,string? Route=null);
public sealed record BroadcastReschedule(string Id,DateTimeOffset Start,DateTimeOffset End);
public sealed partial class Engine
{
    private Task? broadcastWork;
    private DateTimeOffset nextBroadcastCheck;
    private DateTimeOffset nextContinuationCheck;
    private RecordingPlanStatus planStatus=new(null,0,0,0,0,"");
    private readonly Dictionary<string,DateTimeOffset> sourceRetry=[];
    private readonly HashSet<string> startupBroadcastRefresh=[];
    public RecordingPlanStatus RecordingStatus(){lock(gate)return planStatus;}
    private static bool SameRecordingAiring(BroadcastRecording? recording,string airing,string? shared)
        =>recording!=null&&(recording.AiringKey==airing||shared!=null&&recording.SharedAiringKey==shared);

    private static bool CanTryRecordingAlternative(State state,TvRecordingRule rule,string airing,string station,
        DateTimeOffset end,DateTimeOffset now,string? shared=null)
    {
        if(!rule.TryAlternativeOnFailure || rule.Station!=null || end<=now.AddMinutes(1))return false;
        var previous=state.Jobs.Where(j=>SameRecordingAiring(j.Recording,airing,shared)).Take(3).ToArray();
        // Keep every failed job, including any captured part. A restart is a
        // separate recording and must use a previously untried station.
        return previous.Length is >0 and <3 && previous.All(j=>j.Status=="Error" &&
            j.Recording is {} recording && recording.RuleId==rule.Id && recording.Station!=station);
    }
    private static DownloadItem? FindShiftedRecording(State state,TvRecordingRule rule,string source,string station,TvProgramme programme,
        string? edition,DateTimeOffset start,DateTimeOffset now,string? track=null)
    {
        if(edition==null || start<=now || programme.End<=now)return null;
        var candidates=state.Jobs.Where(j=>j.Status=="Waiting" && j.Bytes==0 && j.File=="" && j.CompletedAt==null &&
            j.Host!="" && j.Recording is {} r && r.RuleId==rule.Id &&
            (r.Route==rule.Route||rule.AllowLocalTuners&&r.Route==TunerConfig.Route) && r.Station==station &&
            r.Source==source && r.EditionKey==edition && r.Track==track && r.ProgrammeStart!=null && r.Start>now &&
            (r.ProgrammeStart!=programme.Start || r.ProgrammeEnd!=programme.End) &&
            Math.Abs((r.ProgrammeStart.Value-programme.Start).TotalMinutes)<=120).Take(2).ToArray();
        if(candidates.Length!=1)return null;
        var previous=candidates[0].Recording!;
        if(TvLibrary.Programme(source,station).Any(p=>p.Start==previous.ProgrammeStart && p.End==previous.ProgrammeEnd &&
            TvLibrary.RecordingEdition(previous.Language??"",p,track)==edition))return null;
        return candidates[0];
    }
    public RecordingRuleReview[] ReviewBroadcastRule(TvRecordingRule rule,CancellationToken token,int limit=100)
    {
        var hits=TvLibrary.PreviewRule(rule,token,limit);
        var config=TvLibrary.PlannerSettings();
        lock(gate)return ReviewRuleHits(state,rule,hits,config,token);
    }
    public static RecordingRuleReview[] SavedBroadcastRule(TvRecordingRule rule,CancellationToken token,int limit=100)
    {
        TvLibrary.Require();
        var hits=TvLibrary.PreviewRule(rule,token,limit);
        return ReviewRuleHits(Storage.Read(),rule,hits,TvLibrary.PlannerSettings(),token);
    }
    private static RecordingRuleReview[] ReviewRuleHits(State state,TvRecordingRule rule,Airing[] hits,TvConfig config,CancellationToken token)
    {
        var now=DateTimeOffset.UtcNow;
        var result=new List<RecordingRuleReview>(hits.Length);
        var active=state.Jobs.Where(j=>j.Recording is {} r && r.End>now &&
            j.Status is not ("Finished" or "Error")).ToArray();
        var openIds=active.Select(j=>j.Id).ToHashSet(StringComparer.Ordinal);
        long used=state.Jobs.Where(j=>j.Recording?.RuleId==rule.Id && j.File!="")
            .Aggregate(0L,(sum,j)=>sum+Math.Min(long.MaxValue-sum,Math.Max(0,j.Bytes)));
        var linkedEvents=TvLibrary.EventGroupsMap();
        foreach(var airing in hits)
        foreach(var track in TvLibrary.RuleTracks(rule,airing.Station,airing.Show))
        {
            token.ThrowIfCancellationRequested();
            var station=airing.Station;
            var show=airing.Show;
            var start=show.Start.AddMinutes(-rule.Before);
            var end=show.End.AddMinutes(rule.After);
            if(show.ConflictCount>0&&!show.ConflictResolved)
            {result.Add(new(airing,start,end,false,"Contradictory EPG entries. Select a program variant first.",[],track));continue;}
            string? tunerHost=null;
            if(station.LocalTuner)
            {
                try{tunerHost=TvLibrary.TunerEndpoint(station.SourceId,station.Id).Device.ToString();}
                catch(Exception e) when(e is FormatException or IOException or UnauthorizedAccessException)
                {result.Add(new(airing,start,end,false,"Home network tuner not available.",[]));continue;}
            }
            var conflicts=active.Where(j=>j.Recording is {} r && RecordingManager.Conflicts(r,station.Id,track,start,end))
                .Select(j=>j.Id).ToArray();
            string? edition=now>show.Start.AddSeconds(5)?null:TvLibrary.RecordingEdition(station.Language,show,track);
            var shifted=FindShiftedRecording(state,rule,station.SourceId,station.Id,show,edition,start,now,track);
            if(shifted!=null)conflicts=conflicts.Where(id=>id!=shifted.Id).ToArray();
            conflicts=conflicts.Concat(RecordingManager.CapacityConflicts(state,station.SourceId,tunerHost,start,end,shifted?.Id,config))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            var same=rule.SkipExisting && edition!=null?state.Jobs.Where(j=>j.Recording?.EditionKey==edition &&
                j.Id!=shifted?.Id && (HasCompleteRecordingEdition(j,edition,rule) || openIds.Contains(j.Id))).Select(j=>j.Id).ToArray():[];
            string key=TvLibrary.RuleStationKey(station.Id,show.Start,track);
            string airingKey=TvLibrary.RecordingAiringKey(station.Id,station.GuideKey,station.Language,show,track);
            string? shared=TvLibrary.SharedRecordingAiringKey(station,show,track,linkedEvents);
            string identity=$"tv:{station.Id}:{start.UtcTicks}"+(track==null?"":":"+track);
            bool alternative=CanTryRecordingAlternative(state,rule,airingKey,station.Id,end,now,shared);
            bool planned=config.RuleHistory.ContainsKey(key) ||
                !alternative && (config.RuleHistory.ContainsKey(airingKey)||shared!=null&&config.RuleHistory.ContainsKey(shared)) ||
                state.Jobs.Any(j=>j.Recording?.Identity==identity || !alternative && SameRecordingAiring(j.Recording,airingKey,shared));
            string? reason=null;
            if(planned && shifted==null)reason="This broadcast date has already been planned.";
            else if(same.Length>0){reason="Appropriate version is available or planned.";conflicts=same;}
            else if(conflicts.Length>0)reason="Conflict of admission in the selected period.";
            else if(rule.MaximumMiB>0 && used>=rule.MaximumMiB*1024L*1024)reason="memory limit of this rule is reached.";
            else if(end-start>TimeSpan.FromDays(1))reason="Pre- and post-seeding takes longer than 24 hours.";
            else if(active.Length>=32 && shifted==null)reason="32 recordings already open.";
            result.Add(new(airing,start,end,reason==null,reason??(shifted!=null?
                "The previous date has been postponed and can be adjusted.":alternative?
                "A replacement recording via a further suitable transmitter is retained.":rule.Enabled?
                "Title and filter match. Reception is checked at start.":"Title and filter fit. Rule is paused."),conflicts,track,
                TvLibrary.RuleRoute(rule,station)));
        }
        return result.ToArray();
    }
    public void RequestRecordingPlan()
    {
        lock(gate)
        {
            if(!BackgroundNetworkEnabled || !started || state.QueueHeld)
                throw new FormatException(I18n.Diagnostic("The queue must be running so that planned recordings can start.", "bddbdfc4c8bf"));
            nextBroadcastCheck=default;
            ScheduleBroadcastWork();
        }
    }

    // Called under gate. Reads only saved, explicitly enabled rules. No automatic
    // contact with a source unless the user has assigned that list an interval.
    private void ScheduleBroadcastWork()
    {
        var now=DateTimeOffset.UtcNow;
        if(started && !state.QueueHeld && BackgroundNetworkEnabled && !LocalUsers.Locked &&
            !lifetime.IsCancellationRequested && now>=nextContinuationCheck)
        {
            nextContinuationCheck=now.AddSeconds(15);
            _=ContinueInterruptedRecordings();
        }
        if(!started || state.QueueHeld || !BackgroundNetworkEnabled || now<nextBroadcastCheck ||
            broadcastWork is {IsCompleted:false} || lifetime.IsCancellationRequested)return;
        nextBroadcastCheck=now.AddMinutes(3);
        if(LocalUsers.Locked || !TvLibrary.HasSettings())return;
        string root=Storage.Root;
        broadcastWork=Task.Run(()=>BroadcastWork(root,lifetime.Token));
    }
    private async Task BroadcastWork(string root,CancellationToken token)
    {
        int updated=0,errors=0,added=0,skipped=0,rescheduled=0;
        string message="";
        void Check()
        {
            token.ThrowIfCancellationRequested();
            TvLibrary.Require(root);
            lock(gate)if(!started || state.QueueHeld)throw new OperationCanceledException();
        }
        void Fill()
        {
            Check();
            var config=TvLibrary.PlannerSettings();
            var rules=config.Rules.Values.Where(x=>x.Enabled).OrderByDescending(x=>x.Priority).ToArray();
            if(rules.Length==0)return;
            var now=DateTimeOffset.UtcNow;
            var until=now.AddDays(7);
            var stations=TvLibrary.Stations().Where(s=>rules.Any(r=>TvLibrary.RuleStationMatches(r,s))).ToArray();
            var guide=TvLibrary.Schedule(stations,token);
            if(guide.Count==0){message="There is no program data for the selected transmitters.";return;}
            var work=new Dictionary<string,List<(TvRecordingRule Rule,TvStation Channel,TvProgramme Listing,string Key,string? Track,string? Shared)>>();
            var linkedEvents=TvLibrary.EventGroupsMap();
            var earliest=new PriorityQueue<string,(long Time,int Priority)>();
            var seen=new HashSet<string>(config.RuleHistory.Keys);
            int queued;
            lock(gate)
            {
                queued=state.Jobs.Count(x=>x.Recording!=null && x.Recording.End>now && x.Status is not ("Error" or "Finished"));
                foreach(var job in state.Jobs)
                    if(job.Recording is {} rec)
                    {
                        seen.Add(rec.Identity);
                        if(rec.AiringKey!=null)seen.Add(rec.AiringKey);
                        if(rec.SharedAiringKey!=null)seen.Add(rec.SharedAiringKey);
                    }
            }
            int left=Math.Max(0,32-queued);
            if(left==0)message="Already 32 open recordings. New dates follow after completion.";
            foreach(var s in stations)
            {
                Check();
                if(!guide.TryGetValue(s.Id,out var rows))continue;
                foreach(var p in rows)
                {
                    if(p.Start>=until)break;
                    if(p.End<=now || p.Start<now.AddDays(-1) || p.End-p.Start>TimeSpan.FromDays(1))continue;
                    if(p.ConflictCount>0&&!p.ConflictResolved&&rules.Any(rule=>TvLibrary.MatchesRule(rule,s,p)))
                    {skipped++;message="Some EPG dates require a confirmed program variant.";continue;}
                    foreach(var rule in rules.Where(r=>TvLibrary.MatchesRule(r,s,p)))
                    foreach(var track in TvLibrary.RuleTracks(rule,s,p))
                    {
                        var key=TvLibrary.RuleStationKey(s.Id,p.Start,track);
                        var begin=p.Start.AddMinutes(-rule.Before);
                        string airing=TvLibrary.RecordingAiringKey(s.Id,s.GuideKey,s.Language,p,track);
                        string? shared=TvLibrary.SharedRecordingAiringKey(s,p,track,linkedEvents);
                        string grouping=shared??airing;
                        string identity=$"tv:{s.Id}:{begin.UtcTicks}"+(track==null?"":":"+track);
                        if(seen.Contains(key) || seen.Contains(airing) || seen.Contains(grouping) || seen.Contains(identity) || left==0)
                        {
                            lock(gate)
                                if(FindShiftedRecording(state,rule,s.SourceId,s.Id,p,TvLibrary.RecordingEdition(s.Language,p,track),begin,now,track)==null &&
                                    !(left>0 && !seen.Contains(key) && !seen.Contains(identity) &&
                                        CanTryRecordingAlternative(state,rule,airing,s.Id,p.End.AddMinutes(rule.After),now,shared)))
                                    continue;
                        }
                        if(!work.TryGetValue(grouping,out var alternatives))
                        {
                            alternatives=[];
                            work.Add(grouping,alternatives);
                            earliest.Enqueue(grouping,(-begin.UtcTicks,rule.Priority));
                            if(work.Count>128)
                            {
                                var evicted=earliest.Dequeue();
                                work.Remove(evicted);
                                if(evicted==grouping)continue;
                            }
                        }
                        if(alternatives.Count<16 && !alternatives.Any(a=>a.Channel.Id==s.Id && a.Track==track))
                            alternatives.Add((rule,s,p,key,track,shared));
                    }
                }
            }
            var preferences=TvLibrary.Preferences();
            foreach(var group in work.OrderBy(g=>g.Value.Min(p=>p.Listing.Start.AddMinutes(-p.Rule.Before)))
                .ThenByDescending(g=>g.Value.Max(p=>p.Rule.Priority)))
            {
                Check();
                bool scheduled=false;
                foreach(var plan in group.Value.OrderByDescending(a=>a.Rule.Priority)
                    .ThenByDescending(a=>a.Channel.ReceptionPriority)
                    .ThenBy(a=>preferences.CountryRank(TvLibrary.Region(a.Channel)))
                    .ThenByDescending(a=>a.Channel.LastSuccess))
                {
                    var r=plan.Rule;var s=plan.Channel;var p=plan.Listing;
                    if(left<=0)
                    {
                        lock(gate)
                            if(FindShiftedRecording(state,r,s.SourceId,s.Id,p,TvLibrary.RecordingEdition(s.Language,p,plan.Track),
                                p.Start.AddMinutes(-r.Before),DateTimeOffset.UtcNow,plan.Track)==null)continue;
                    }
                    try
                    {
                        var result=ScheduleRecording(s.SourceId,s.Id,TvLibrary.RuleRoute(r,s),p.Start.AddMinutes(-r.Before),p.End.AddMinutes(r.After),p.Caption,r,plan.Track,p,
                            sharedAiringKey:plan.Shared);
                        if(result is BroadcastReschedule)rescheduled++;
                        else{added++;left--;}
                        scheduled=true;
                        TvLibrary.RememberScheduled(root,plan.Key,p.End,group.Key);
                        break;
                    }
                    catch(FormatException){}
                }
                if(!scheduled){skipped++;message="Some appointments overlap or source, filters or tunnels prevent the recording.";}
            }
        }
        try
        {
            // Plan current programmes first so a slow guide cannot delay an imminent recording.
            Fill();
            var cfg=TvLibrary.PlannerSettings();
            bool? unrestricted=null;
            bool costRead=false;
            foreach(var (id,policy) in cfg.AutoUpdates)
            {
                Check();
                var now=DateTimeOffset.UtcNow;
                string startupKey=root+"\n"+id;
                bool startup=policy.OnStartup && !startupBroadcastRefresh.Contains(startupKey);
                bool due=policy.Hours is 6 or 12 or 24 or 48 &&
                    cfg.Updated.GetValueOrDefault(id)<=now.AddHours(-policy.Hours);
                if(!cfg.Enabled.Contains(id) || !startup && !due ||
                    cfg.Retry.GetValueOrDefault(id)>now || sourceRetry.GetValueOrDefault(id)>now)continue;
                if(TvLibrary.PlannerSettings().AutoUpdates.GetValueOrDefault(id)!=policy)continue;
                if(policy.PauseMetered)
                {
                    if(!costRead){unrestricted=WindowsNetworkCost.Unrestricted();costRead=true;}
                    if(unrestricted!=true)
                    {
                        message="Automatic list retrievals pause when the connection is clocked or unknown.";
                        continue;
                    }
                }
                try
                {
                    await RefreshBroadcast(id,policy.Route,token).ConfigureAwait(false);
                    updated++;
                    startupBroadcastRefresh.Add(startupKey);
                    sourceRetry.Remove(id);
                }
                catch(Exception ex) when(!token.IsCancellationRequested && ex is not OutOfMemoryException)
                {
                    sourceRetry[id]=DateTimeOffset.UtcNow.AddMinutes(30);errors++;
                    message="Automatic update failed. Previous program data is retained.";
                }
            }
            if(updated>0)Fill();
        }
        catch(OperationCanceledException){message="Planning interrupted.";}
        catch(Exception e) when(e is not OutOfMemoryException){errors++;message="Check stored sources and program guides.";}
        finally
        {
            lock(gate)planStatus=new(DateTimeOffset.UtcNow,added,skipped,updated,errors,message,rescheduled);
        }
    }
}
