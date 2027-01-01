using MultiTunnelDL.Core;
internal sealed partial class TheaterWindow
{
    private sealed record Feed(TvStation Station,TvProgramme? Programme);
    private TvVersion? playingVersion;
    private int pendingAudio,pendingText;
    private bool mutedBeforeChange;
    private readonly Dictionary<string,DateTimeOffset> signalCooldowns=new(StringComparer.Ordinal);
    private static string CooldownKey(TvStation station)=>station.ReceptionOrigin??station.Id;
    private DateTimeOffset SignalRetry(TvStation station)=>signalCooldowns.GetValueOrDefault(CooldownKey(station));
    private int HeightLimit=>quality.SelectedIndex switch{1=>1080,2=>720,3=>576,4=>480,5=>360,_=>0};
    private Feed[] Feeds(TvStation chosen,TvProgramme? p)
    {
        var family=TvLibrary.Family(chosen);
        var entries=p==null?stations.Where(s=>TvLibrary.Family(s)==family)
            .Select(x=>new Feed(x,x.Now)):
            ParallelShows(chosen,p).Select(x=>new Feed(x.Station,x.Show));
        return entries.Where(f=>f.Station.LocalTuner || f.Station.Network is "HTTP" or "HTTPS")
            .DistinctBy(f=>f.Station.Id).ToArray();
    }
    private bool SuitableAudio(TvVersion version,bool strict,bool playback)=>!strict||policy.Languages.Contains(version.Language)||
        version.Station.LocalTuner&&!version.Checked||
        playback&&(!version.EmbeddedAudio&&version.BroadcastTrack==null&&version.BroadcastAudioName==null||
            version.TrackName?.StartsWith("ts:",StringComparison.Ordinal)==true&&version.Language=="");
    private TvVersion[] Best(Feed[] feeds,bool strict,bool playback=false,bool allProgrammes=false)=>TvLibrary.Rank(
        feeds.SelectMany(f=>TvLibrary.Versions(f.Station,f.Programme,Measured(f.Station),playback,allProgrammes))
            .Where(version=>SuitableAudio(version,strict,playback)),policy,false);
    private static string VersionKey(TvVersion version)=>version.Station.Id+"\n"+
        (version.EmbeddedAudio?version.Program+"\n"+version.SourcePid+"\n"+version.Language+"\n"+version.TrackLabel+"\n"+version.AudioDescription+"\n"+version.EnhancedSpeech:
            (version.Track??"")+"\n"+(version.TrackName??""));
    private async Task<HashSet<string>> InspectGroup(IEnumerable<Feed> candidates,string path,int limit,
        CancellationToken token,bool force=false)
    {
        if(signalHeight!=limit){signals.Clear();signalHeight=limit;}
        var failed=new HashSet<string>();
        foreach(var batch in candidates.Where(f=>!f.Station.LocalTuner && (force || Measured(f.Station)==null)).Take(48).Chunk(3))
        {
            token.ThrowIfCancellationRequested();
            var responses=await Task.WhenAll(batch.Select(async f=>{
                try
                {
                    if(SignalRetry(f.Station)>DateTimeOffset.UtcNow)return (f.Station,Result:(TvSignal?)null,Retry:(DateTimeOffset?)null);
                    return (f.Station,Result:(TvSignal?)await Task.Run(()=>engine.InspectStation(f.Station,path,limit,token),token),Retry:(DateTimeOffset?)null);
                }
                catch(ProviderFailureException ex){return (f.Station,Result:(TvSignal?)null,Retry:ex.Failure.RetryAt);}
                catch(Exception ex) when(ex is not OutOfMemoryException){return (f.Station,Result:(TvSignal?)null,Retry:(DateTimeOffset?)null);}
            }));
            if(IsDisposed || route.SelectedItem is not Choice pick || pick.Id!=path || signalHeight!=limit || LocalSessionGuard.Covered)
                throw new OperationCanceledException();
            foreach(var (station,response,retry) in responses)
            {
                var info=response;
                if(info!=null)
                {
                    var previous=Measured(station);
                    if(info.AudioOptions is not {Length:>0}&&previous?.DecodedAudioOptions is {Length:>0} decoded&&
                        (info.Programmes is not {Length:>0}||previous.SelectedProgramme==info.SelectedProgramme))
                        info=info with{DecodedAudioOptions=decoded,DecodedProgrammeStart=previous.DecodedProgrammeStart};
                    signals[station.Id]=info;
                }
                else
                {
                    failed.Add(station.Id);
                    if(retry is {} until && until>DateTimeOffset.UtcNow && until>SignalRetry(station))
                        signalCooldowns[CooldownKey(station)]=until;
                }
            }
            foreach(string key in signalCooldowns.Where(pair=>pair.Value<=DateTimeOffset.UtcNow).Select(pair=>pair.Key).ToArray())
                signalCooldowns.Remove(key);
            token.ThrowIfCancellationRequested();
        }
        return failed;
    }
    private async Task SignalDetails()
    {
        var channel=Chosen??throw new FormatException(I18n.Get("Select the transmitter.", "b553c7bfc386"));
        string? path=(route.SelectedItem as Choice)?.Id;
        if(string.IsNullOrWhiteSpace(path))path=null;
        var group=Feeds(channel,null).Where(feed=>feed.Station.LocalTuner || path!=null).ToArray();
        if(group.Length==0)throw new FormatException(I18n.Get("Select a protected tunnel.", "2b34127e3922"));
        Tell($"{I18n.Get("Test", "4b53d35287c8")} {group.Count(feed=>!feed.Station.LocalTuner)} {I18n.Get("Internet variants of", "554f7d4fd516")} {channel.Name} …");
        var unavailable=path==null?new HashSet<string>():await InspectGroup(group,path,HeightLimit,lifetime.Token,true);
        if(IsDisposed || LocalSessionGuard.Covered)return;
        using var dialog=new Form();
        ServicesWindow.Style(dialog,(I18n.Get("Sources ·", "a5a93887cef7") + " ")+channel.Name,new Size(960,485));
        var table=Table("Senderquellen",(I18n.Get("Channel", "c299f9b85cb2"),175),(I18n.Get("List of lists", "7343841e724e"),142),("Language",85),(I18n.Get("Soundtrack", "ba69d09bb277"),155),(I18n.Get("Country", "b6baff9358dd"),55),(I18n.Get("Image / Bitrate", "27644b3513e3"),130),("Status",172));
        var sources=TvLibrary.Sources().ToDictionary(x=>x.Id,x=>x.Name);
        foreach(var option in Best(group,false,playback:true,allProgrammes:true))
            table.Items.Add(new ListViewItem(new[]{option.Station.Name,sources.GetValueOrDefault(option.Station.SourceId)??"–",
                option.Language==""?"Unknown":option.Language,option.TrackLabel??option.TrackName??I18n.Get("Automatic", "4c2a3993c15d"),option.Country,option.Quality,unavailable.Contains(option.Station.Id)?
                SignalRetry(option.Station)>DateTimeOffset.UtcNow?
                    (I18n.Get("Waiting time until", "1169a6d5b980") + " ")+SignalRetry(option.Station).LocalDateTime.ToString("t"):I18n.Get("No reply", "7a94ba74dab8"):
                    Measured(option.Station)?.Evidence??(option.Station.LocalTuner?I18n.Get("Reproduction test", "6600d8d5b5cd"):"Unchecked")}){Tag=option});
        var bar=Bar(DockStyle.Bottom);
        TvVersion? selected=null;
        var play=ActionButton(bar,I18n.Get("Playing a Selected Variant", "4c66646c070d"),()=>{
            if(table.SelectedItems.Count==1 && table.SelectedItems[0].Tag is TvVersion version)
            {selected=version;dialog.DialogResult=DialogResult.OK;}
        },true);
        play.Enabled=false;
        table.SelectedIndexChanged+=(_,_)=>play.Enabled=table.SelectedItems.Count==1;
        table.ItemActivate+=(_,_)=>play.PerformClick();
        dialog.CancelButton=ActionButton(bar,I18n.Get("Close", "b808f6e97075"),()=>dialog.Close());
        dialog.Controls.AddRange([table,bar]);dialog.ShowDialog(this);
        if(selected!=null)StartVersions(selected.Station,null,selected);
    }
    private void StartLive()
    {
        if(Chosen is not {} station){Tell(I18n.Get("First load an activated sender list.", "9aaa729571cb"));return;}
        StartVersions(station,null);
    }
    private async void StartVersions(TvStation station,TvProgramme? programme,TvVersion? preferred=null)
    {
        if(timeGrid.Visible)SwitchGrid(false);
        StopLive();
        using var session=liveSession=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var token=session.Token;
        BroadcastCaptionChoice? captionChoice=null;
        string failure=I18n.Get("No other suitable source has provided a signal.", "b22bda98c946");
        try
        {
            string? internetPath=(route.SelectedItem as Choice)?.Id;
            if(string.IsNullOrWhiteSpace(internetPath))internetPath=null;
            if(!station.LocalTuner && internetPath==null)throw new FormatException(I18n.Get("First, choose a protected tunnel.", "5d6e7d2a5d7a"));
            int max=HeightLimit;
            var feeds=Feeds(station,programme).Where(feed=>(feed.Station.LocalTuner || internetPath!=null)&&
                (feed.Station.AutomaticReception||feed.Station.Id==preferred?.Station.Id)).ToArray();
            if(feeds.Length==0)throw new FormatException(I18n.Get("No automatic source of reception available. A variant can be selected manually under \"Sources & Quality\".", "a9725dee5740"));
            bool strict=TvLibrary.Fiction(programme??station.Now);
            var until=programme?.End;
            bool InTime(Feed f)=>programme==null ||
                f.Programme!=null && f.Programme.Start<=DateTimeOffset.Now && f.Programme.End>DateTimeOffset.Now;
            var active=feeds.Where(InTime).ToArray();
            if(active.Length==0)throw new FormatException(I18n.Get("The show is not running right now.", "6d4396825b05"));
            instruction.Text=I18n.Get("Compare available stations and soundtracks …", "466476da56d6");
            // Only this selection is consulted. Restrict parallel manifest reads and the initial latency.
            var unavailable=new HashSet<string>();
            if(internetPath!=null)
            {
                using var first=CancellationTokenSource.CreateLinkedTokenSource(token);
                first.CancelAfter(TimeSpan.FromSeconds(8));
                try{unavailable=await InspectGroup(active,internetPath,max,first.Token);}
                catch(OperationCanceledException) when(!token.IsCancellationRequested && first.IsCancellationRequested){}
            }
            token.ThrowIfCancellationRequested();
            if(LocalSessionGuard.Covered)return;
            var order=Best(active,strict,playback:true);
            TvVersion[] PreferredOrder(TvVersion[] values)
            {
                if(preferred==null||!SuitableAudio(preferred,strict,playback:true)||
                    !active.Any(feed=>feed.Station.Id==preferred.Station.Id))return values;
                string key=VersionKey(preferred);
                return values.Any(candidate=>VersionKey(candidate)==key)?
                    values.OrderBy(candidate=>VersionKey(candidate)!=key).ToArray():[preferred,..values];
            }
            order=PreferredOrder(order);
            if(order.Length==0){failure=strict?I18n.Get("Not a suitable tone language. Check the order under \"Languages\".", "ed69f956c723"):I18n.Get("The show is not running right now.", "6d4396825b05");return;}
            var retries=new Dictionary<string,(int Failures,DateTimeOffset Until)>();
            var periodRestarts=new Dictionary<string,DateTimeOffset>();
            TvVersion? resumePeriod=null;
            while(!token.IsCancellationRequested && liveSession==session)
            {
                if(until is {} stop && DateTimeOffset.Now>=stop){failure=I18n.Get("Consignment ended.", "276e3ede114a");break;}
                var now=DateTimeOffset.UtcNow;
                var stillOn=order.Where(v=>programme==null || v.Show?.End>now).ToArray();
                if(stillOn.Length==0)break;
                DateTimeOffset RetryAfter(TvVersion candidate)
                {
                    var local=retries.GetValueOrDefault(VersionKey(candidate)).Until;
                    var provider=SignalRetry(candidate.Station);
                    return local>provider?local:provider;
                }
                var choices=stillOn.Where(v=>RetryAfter(v)<=now)
                    .OrderBy(v=>unavailable.Contains(v.Station.Id)).ToArray();
                if(choices.Length==0)
                {
                    var next=stillOn.Min(RetryAfter);
                    if(until is {} end && next>=end){failure=I18n.Get("Consignment ended.", "276e3ede114a");break;}
                    instruction.Text=(I18n.Get("No signal. Try again in", "bca44f2b2e2d") + " ")+Math.Max(1,(int)Math.Ceiling((next-now).TotalSeconds))+" s …";
                    await Task.Delay(next-now>TimeSpan.FromSeconds(1)?TimeSpan.FromSeconds(1):next-now,token);
                    continue;
                }
                var version=resumePeriod!=null && choices.Any(candidate=>VersionKey(candidate)==VersionKey(resumePeriod))
                    ?resumePeriod:choices[0];
                resumePeriod=null;
                string key=VersionKey(version);
                var better=order.TakeWhile(v=>VersionKey(v)!=key).Where(v=>
                    (programme==null || v.Show?.End>now))
                    .DistinctBy(VersionKey).ToArray();
                TvVersion? restored=null;
                var began=DateTimeOffset.UtcNow;
                string path=version.Station.LocalTuner?TunerConfig.Route:internetPath!;
                try{restored=await Receive(version,better,path,internetPath,max,session,until,captionChoice,choice=>captionChoice=choice,
                    strict,candidate=>RetryAfter(candidate)<=DateTimeOffset.UtcNow);}
                catch(DashPeriodChangedException) when(!token.IsCancellationRequested &&
                    DateTimeOffset.UtcNow-periodRestarts.GetValueOrDefault(key)>TimeSpan.FromSeconds(15))
                {
                    periodRestarts[key]=DateTimeOffset.UtcNow;
                    instruction.Text=I18n.Get("New program section · Playback continues …", "d4671a8edf2c");
                    // Reopen the exact station and selected track before
                    // considering other reception sources.
                    restored=resumePeriod=version;
                }
                catch(ProviderFailureException ex) when(!token.IsCancellationRequested)
                {
                    if(ex.Failure.RetryAt is {} retry && retry>DateTimeOffset.UtcNow)
                        signalCooldowns[CooldownKey(version.Station)]=retry;
                    failure=I18n.Get("The stream provider reports a waiting time or a reception error.", "0e0cf51a1076");
                }
                catch(Exception ex) when(ex is not OutOfMemoryException && !token.IsCancellationRequested)
                {failure=I18n.Get("Source not available. No other suitable variant found.", "b0474021ae1f");}
                token.ThrowIfCancellationRequested();
                if(liveSession!=session || LocalSessionGuard.Covered)return;
                if(version.Station.LocalTuner && TunerConfig.RecordingInUse(TvLibrary.TunerEndpoint(version.Station.SourceId,version.Station.Id).Device))
                {
                    failure=I18n.Get("The home tuner is used for recording and other reception paths are tested.", "7c3cb32c8d74");
                    retries[key]=(1,DateTimeOffset.UtcNow.AddSeconds(30));
                    if(order.All(candidate=>candidate.Station.Id==version.Station.Id))break;
                    continue;
                }
                if(restored!=null)
                {
                    string restoredKey=VersionKey(restored);
                    retries.Remove(restoredKey);unavailable.Remove(restored.Station.Id);
                    order=PreferredOrder(TvLibrary.Rank(Best(active,strict,playback:true).Where(x=>VersionKey(x)!=restoredKey).Append(restored)
                        .Where(candidate=>SuitableAudio(candidate,strict,playback:true)),policy,false));
                }
                else
                {
                    int previous=DateTimeOffset.UtcNow-began>TimeSpan.FromMinutes(1)?0:retries.GetValueOrDefault(key).Failures;
                    int failures=Math.Min(previous+1,6);
                    retries[key]=(failures,DateTimeOffset.UtcNow.AddSeconds(Math.Min(300,3*(1<<failures))));
                    var refreshed=PreferredOrder(Best(active,strict,playback:true));
                    if(refreshed.Length>0)order=refreshed;
                    else break;
                }
            }
        }
        catch(OperationCanceledException){}
        catch(Exception e) when(e is not OutOfMemoryException)
        {failure=e is FormatException && !e.Message.Contains("://")?e.Message:"Transmitter or protected connection not available.";}
        finally
        {
            if(liveSession==session)
            {
                StopLive();
                if(!IsDisposed){instruction.Text=failure;Tell(failure);}
            }
        }
    }

    private async Task<TvVersion?> Receive(TvVersion version,TvVersion[] better,string path,string? internetPath,int height,
        CancellationTokenSource owner,DateTimeOffset? end,BroadcastCaptionChoice? captionChoice,
        Action<BroadcastCaptionChoice> rememberCaption,bool strict,Func<TvVersion,bool> mayRestore)
    {
        using var source=CancellationTokenSource.CreateLinkedTokenSource(owner.Token);
        var token=source.Token;
        using var output=new BroadcastSink();
        using var interrupt=token.Register(output.Dispose);
        var station=version.Station;
        bool audioReady=false;
        string liveProfile=Storage.Root;
        if(station.Radio)
        {
            output.RadioBuffer.Configure(TvLibrary.RadioBufferDuration());
            liveRadio=output;liveRadioRoute=path;
        }
        playingStation=station.Id;playingVersion=version;
        instruction.Visible=true;instruction.Text=(I18n.Get("Connecting with", "489f77a6e022") + " ")+station.Name+" …";
        string connection=station.LocalTuner?I18n.Get("Home tuner", "3089b354e94b"):route.Text;
        string playing=$"{station.Name}   ·   {version.Info}   ·   {connection}";
        nowPlaying.Text=playing;
        var transfer=Task.Run(()=>engine.PlayBroadcast(station.SourceId,station.Id,path,output,height,token,version.BroadcastTrack,
            audioName:version.BroadcastAudioName,requireAudioDescription:version.BroadcastAudioDescription),token);
        try
        {
            bool split=await output.Tracks.Task.WaitAsync(TimeSpan.FromSeconds(14),token);
            token.ThrowIfCancellationRequested();
            if(IsDisposed || owner!=liveSession || LocalSessionGuard.Covered)return null;
            TheaterPlayer.PrepareBroadcastCaptions(output,captionChoice);
            var player=channelPlayer=new TheaterPlayer(liveSurface.Handle,null,output,split,video:!station.Radio);
            var audioDecision=new BroadcastAudioDecision(version,policy,strict,split,output);
            tvWand.Bind(player);
            player.Silent=true;
            player.Move(0,true);
            pause.Enabled=true;mute.Enabled=false;
            if(transport.Controls.OfType<TrackBar>().FirstOrDefault() is {} volume)player.Volume=volume.Value;
            mute.Text=mutedBeforeChange?"Ton an":I18n.Get("Clay of clay", "53b5658e3ccd");
            channelList.Invalidate();
            int last=-1;
            long changed=Environment.TickCount64,check=changed+45000;
            bool configured=false;
            string lastRadioTitle="";
            string lastWish="";
            long lastGaps=0;
            while(owner==liveSession && !player.Stopped && !token.IsCancellationRequested)
            {
                await Task.Delay(250,token);
                if(owner!=liveSession || channelPlayer!=player || LocalSessionGuard.Covered)return null;
                if(end.HasValue && DateTimeOffset.Now>=end)return null;
                if(transfer.IsFaulted)await transfer;
                string title=station.Radio?output.RadioTitle:"";
                string wish=station.Radio?output.RadioBuffer.WishStatus:"";
                long gaps=output.PacketGaps;
                if(title!=lastRadioTitle || gaps!=lastGaps || wish!=lastWish)
                {
                    lastRadioTitle=title;
                    lastGaps=gaps;
                    lastWish=wish;
                    nowPlaying.Text=playing+(title.Length==0?"":"   ·   "+title)+
                        (gaps==0?"":$"   ·   {gaps} Missing transport packages")+(wish==""?"":"   ·   "+wish);
                }
                if(station.Radio && output.RadioBuffer.TakeWish() is {} completed)
                    _=SaveRadioWish(liveProfile,station,path,completed);
                if(player.Ready && !configured)
                {
                    var decision=audioDecision.Update(player);
                    if(decision!=BroadcastAudioState.Waiting)
                    {
                        configured=true;
                        if(audioDecision.Embedded&&audioDecision.Tracks.Length>0)
                        {
                            var tracks=audioDecision.Tracks;
                            var oldSignal=Measured(station);
                            var programmes=output.TransportProgrammes;
                            signals[station.Id]=new TvSignal(player.Resolution.Height,oldSignal?.Rate??0,
                                station.LocalTuner?tracks.Select(track=>track.Language??"").Where(language=>language!="").Distinct().ToArray():oldSignal?.Tracks??[],
                                DateTimeOffset.UtcNow,I18n.Get("Decoded soundtracks", "037c8e860cde"),station.LocalTuner?tracks:oldSignal?.AudioOptions,tracks,version.Show?.Start,
                                programmes.Length>0?programmes:oldSignal?.Programmes,audioDecision.Programme??oldSignal?.SelectedProgramme);
                            if(audioDecision.Selected is {} selectedTrack)
                            {
                                version=version with{Language=TvLibrary.Code(selectedTrack.Language),Track=selectedTrack.Language,TrackName=selectedTrack.Selector,
                                    TrackLabel=selectedTrack.Name,AudioDescription=selectedTrack.AudioDescription,EnhancedSpeech=selectedTrack.EnhancedSpeech,
                                    Checked=true,EmbeddedAudio=true,Program=selectedTrack.Program??version.Program,
                                    SourcePid=selectedTrack.SourcePid??version.SourcePid,VideoPid=selectedTrack.VideoPid??version.VideoPid};
                                playingVersion=version;
                                playing=$"{station.Name}   ·   {version.Info}   ·   {connection}";
                            }
                        }
                        if(decision==BroadcastAudioState.Rejected)return null;
                        player.RestoreBroadcastCaptions(captionChoice,policy);
                        audioReady=true;player.Silent=mutedBeforeChange;mute.Enabled=true;
                        if(pendingAudio!=0 || pendingText!=0)player.SetTiming(pendingAudio,pendingText);
                        if(!station.Radio && player.Resolution.Height>0)
                        {
                            var old=Measured(station);
                            signals[station.Id]=new TvSignal(player.Resolution.Height,old?.Rate??0,old?.Tracks??[],
                                DateTimeOffset.UtcNow,old==null?I18n.Get("Decoded image", "12e13ed73088"):(I18n.Get("Decoded image ·", "838045cb1f67") + " ")+old.Evidence,
                                old?.AudioOptions,old?.DecodedAudioOptions,old?.DecodedProgrammeStart,old?.Programmes,old?.SelectedProgramme);
                            nowPlaying.Text=playing=$"{station.Name}   ·   {version.Info}   ·   "+
                                $"{player.Resolution.Width} × {player.Resolution.Height}   ·   {connection}";
                        }
                        else nowPlaying.Text=playing;
                    }
                }
                int position=player.Position;
                long now=Environment.TickCount64;
                if(paused || position!=last){changed=now;last=position;}
                if(now-changed>(player.Ready?7500:15000))return null;
                if(!paused && player.Ready && internetPath!=null && better.Length>0 && now>=check)
                {
                    check=now+60000;
                    var wanted=better.Where(x=>end==null || x.Show?.End>DateTimeOffset.Now).Select(VersionKey).ToHashSet(StringComparer.Ordinal);
                    var retry=better.Where(x=>!x.Station.LocalTuner && wanted.Contains(VersionKey(x))&&mayRestore(x)).DistinctBy(x=>x.Station.Id)
                        .Select(x=>new Feed(x.Station,x.Show)).Take(3).ToArray();
                    var failed=await InspectGroup(retry,internetPath,height,token,true);
                    var recovered=Best(retry,TvLibrary.Fiction(version.Show),playback:true).FirstOrDefault(v=>!failed.Contains(v.Station.Id) &&
                        wanted.Contains(VersionKey(v)) && policy.LanguageRank(v.Language)<=policy.LanguageRank(version.Language));
                    if(recovered!=null && !paused)return recovered;
                }
            }
            if(transfer.IsFaulted)await transfer;
            return null;
        }
        finally
        {
            source.Cancel();
            if(station.Radio)
            {
                if(!LocalSessionGuard.Covered && !lifetime.IsCancellationRequested)
                {
                    output.RadioBuffer.FinishWish();
                    if(output.RadioBuffer.TakeWish() is {} completed)_=SaveRadioWish(liveProfile,station,path,completed);
                }
                output.RadioBuffer.CancelWish();output.RadioBuffer.Configure(0);
            }
            if(ReferenceEquals(liveRadio,output)){liveRadio=null;liveRadioRoute=null;}
            if(owner==liveSession)
            {
                if(channelPlayer?.ManualBroadcastCaptionChoice is {} selectedCaption)rememberCaption(selectedCaption);
                else if(output.Captions.UserSelected)
                {
                    var status=output.Captions.Status;
                    var selected=status.Tracks.FirstOrDefault(track=>track.Id==status.Selected);
                    rememberCaption(selected==null?new("off"):new("live",selected.Name,selected.Language,selected.HearingImpaired));
                }
                if(channelPlayer is {Ready:true} p)
                {
                    pendingText=p.CaptionMs;pendingAudio=p.AudioMs;
                    if(audioReady)mutedBeforeChange=p.Silent;
                }
                channelPlayer?.Dispose();channelPlayer=null;tvWand.Bind(null);
                playingStation=null;playingVersion=null;paused=false;pause.Text="Pause";pause.Enabled=mute.Enabled=false;
            }
            // Let the old transport unwind without delaying the next signal.
            _=transfer.ContinueWith(t=>{_=t.Exception;},CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted,TaskScheduler.Default);
        }
    }
    private async Task SaveRadioWish(string profile,TvStation station,string path,Func<RadioClip> completed)
    {
        try
        {
            var clip=await Task.Run(completed,lifetime.Token);
            var result=await engine.SaveRadioClip(profile,station.SourceId,station.Id,path,clip,lifetime.Token);
            Tell((I18n.Get("Title Wish Saved ·", "017561bf0a20") + " ")+result.Name);
        }
        catch(Exception e) when(e is not OutOfMemoryException)
        {
            if(!IsDisposed && !lifetime.IsCancellationRequested)Problem(e);
        }
    }
}
