using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record BroadcastRecording(string Source,string Station,string Label,string Route,DateTimeOffset Start,DateTimeOffset End,
    bool Radio,string? Track=null,string? RuleId=null,string? WorkKey=null,string? EditionKey=null,string? Language=null,
    int MaximumMiB=0,int RetentionDays=0,string? AiringKey=null,bool RadioClip=false,
    DateTimeOffset? ProgrammeStart=null,DateTimeOffset? ProgrammeEnd=null,string? TunerDevice=null,string? TunerStamp=null,
    bool ExpectSubtitles=false,string? ExpectedSubtitleLanguage=null,bool ExpectAudioDescription=false,bool ExpectHearingImpaired=false,
    bool TryAlternativeOnFailure=false,string? AudioName=null,bool ContinueAfterInterruption=false,
    string? ContinuationOf=null,int PartNumber=1,DateTimeOffset? PreviousCapturedUntil=null,string? PreviousCaptureClock=null,
    TvEmbeddedRecordingSelection? StreamSelection=null,string? SharedAiringKey=null)
{
    public string Identity=>$"tv:{Station}:{Start.UtcTicks}"+(Track==null?"":":"+Track)+
        (AudioName==null?"":":track:"+Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(AudioName))))+
        (StreamSelection==null?"":":embedded:"+StreamSelection.Identity);
}
public sealed record BroadcastRefresh(int Count,int AddedStations,int RemovedStations,int ChangedStations,
    int AddedProgrammes,int RemovedProgrammes,int ChangedProgrammes,bool Preview,bool Unchanged,
    int AddedGuideChannels=0,int RemovedGuideChannels=0,int ChangedGuideChannels=0,
    int AddedGuideSources=0,int RemovedGuideSources=0,bool RecoveredCache=false,
    int AddedGuideConflicts=0,int RemovedGuideConflicts=0,int ChangedGuideConflicts=0);

public sealed partial class Engine
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Profile,string Source),byte> broadcastRefreshes=new();
    private readonly SemaphoreSlim broadcastRefreshSlots=new(2,2);

    private sealed record BroadcastResponse(byte[] Bytes,Uri Address,TvRevision Revision,bool Unchanged);
    private static async Task<BroadcastResponse> BroadcastRead(HttpClient http,Uri address,int limit,
        CancellationToken token,Action<DateTimeOffset>? defer=null,TvRevision? revision=null,bool allowHttp=false)
    {
        for(int hops=0;hops<=4;hops++)
        {
            if(!(allowHttp?TvLibrary.PublicList(address.AbsoluteUri,out _):PublicPluginUrl(address)) ||
                address.UserInfo!="" || address.Fragment!="")
                throw new IOException(I18n.Diagnostic("The public source address is invalid.", "9066c48ee585"));
            using var request=new HttpRequestMessage(HttpMethod.Get,address);
            request.Options.Set(Transport.NoRedirect,true);
            if(address.Scheme=="http")request.Options.Set(Transport.BroadcastMedia,true);
            else request.Options.Set(Transport.BuiltinDownload,true);
            if(revision?.Address==address.AbsoluteUri)
            {
                if(EntityTagHeaderValue.TryParse(revision.ETag,out var tag) && tag.Tag!="*")
                    request.Headers.IfNoneMatch.Add(tag);
                if(revision.LastModified is {} modified)
                    request.Headers.IfModifiedSince=modified;
            }
            using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
            if((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is Uri redirect)
            {
                var next=new Uri(address,redirect);
                if(address.Scheme=="https" && next.Scheme!="https")throw new IOException(I18n.Diagnostic("The forwarding would turn HTTPS off.", "fb37d265a471"));
                address=next;
                continue;
            }
            if((int)response.StatusCode is 429 or 503)
            {
                var when=response.Headers.RetryAfter?.Date??DateTimeOffset.UtcNow.Add(response.Headers.RetryAfter?.Delta??TimeSpan.FromMinutes(5));
                defer?.Invoke(when);
                throw new IOException($"{I18n.Diagnostic("The source asks for a break until", "3036ffe3cf5a")} {when.LocalDateTime:g}.");
            }
            if(response.StatusCode==HttpStatusCode.NotModified)
            {
                if(revision?.Address!=address.AbsoluteUri ||
                    request.Headers.IfNoneMatch.Count==0 && request.Headers.IfModifiedSince==null)
                    throw new IOException(I18n.Diagnostic("Source reports unchanged data without a suitable stored version.", "c26ed3803d45"));
                return new([],address,new(address.AbsoluteUri,response.Headers.ETag?.ToString()??revision.ETag,
                    response.Content.Headers.LastModified??revision.LastModified),true);
            }
            if(response.StatusCode!=HttpStatusCode.OK)throw new IOException($"{I18n.Diagnostic("Source responds with HTTP", "2161c5c639e7")} {(int)response.StatusCode}.");
            if(response.Content.Headers.ContentLength>limit)throw new IOException(I18n.Diagnostic("The source is too big.", "9583558a01bf"));
            await using var stream=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var output=new MemoryStream();
            byte[] buffer=new byte[65536];
            while(true)
            {
                int count=await stream.ReadAsync(buffer,token).ConfigureAwait(false);
                if(count==0)break;
                if(output.Length+count>limit)throw new IOException(I18n.Diagnostic("The list is too big.", "48b964a4cedd"));
                output.Write(buffer,0,count);
            }
            if(response.Content.Headers.ContentLength is long expected && output.Length!=expected)
                throw new IOException(I18n.Diagnostic("The source was incompletely transferred.", "5fdab4797b27"));
            return new(output.ToArray(),address,new(address.AbsoluteUri,response.Headers.ETag?.ToString(),
                response.Content.Headers.LastModified),false);
        }
        throw new IOException(I18n.Diagnostic("Too many redirects when loading the source.", "b1134cd7acf2"));
    }

    public async Task<int> RefreshBroadcast(string id,string route,CancellationToken token)
        =>(await RefreshBroadcastDetails(id,route,false,token).ConfigureAwait(false)).Count;

    public async Task<BroadcastRefresh> RefreshBroadcastDetails(string id,string route,bool preview,CancellationToken token,
        TvSourceRefreshRequest? approved=null)
    {
        string root=Storage.Root;
        if(!broadcastRefreshes.TryAdd((root,id),0))
            throw new IOException(I18n.Diagnostic("This source is already being updated.", "e1f766b1e68a"));
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        bool entered=false;
        try
        {
            await broadcastRefreshSlots.WaitAsync(stop.Token).ConfigureAwait(false);entered=true;
            TvLibrary.Require(root);
            return await RefreshBroadcastCore(id,route,preview,stop.Token,approved,root).ConfigureAwait(false);
        }
        finally
        {
            broadcastRefreshes.TryRemove((root,id),out _);
            if(entered)broadcastRefreshSlots.Release();
        }
    }

    private async Task<BroadcastRefresh> RefreshBroadcastCore(string id,string route,bool preview,CancellationToken token,
        TvSourceRefreshRequest? approved,string root)
    {
        RequireNetworkAction("https","fetch");
        var source=TvLibrary.Selected(id);
        if(source.Local || !TvLibrary.PublicList(source.Url,out var uri))
            throw new FormatException(I18n.Diagnostic("Update local sources by re-importing.", "b3125a15d9bc"));
        if(string.IsNullOrWhiteSpace(route) || route==DirectRoute)
            throw new FormatException(I18n.Diagnostic("Please select a protected tunnel for the update.", "c3e91c3e22e6"));
        async Task<BroadcastRefresh> Load(HttpClient client,CancellationToken ct)
        {
            TvLibrary.Require(root);
            if(TvLibrary.Selected(id)!=source)throw new OperationCanceledException(I18n.Diagnostic("Source has been changed.", "143fb99a54bb"));
            var cache=TvLibrary.CacheForRefresh(root,id);
            var previous=cache.Snapshot;
            bool epg=source.Kind=="EPG";
            void Pause(DateTimeOffset until)=>TvLibrary.WaitUntil(root,source,until);
            var data=await BroadcastRead(client,uri,epg?TvLibrary.XmlMax:TvLibrary.PlayMax,ct,Pause,
                previous?.ListRevision,uri.Scheme=="http").ConfigureAwait(false);
            TvLine[] lines=[];
            string[]? discovered=null;
            if(!epg)
            {
                if(data.Unchanged){lines=previous!.Stations;discovered=previous.DiscoveredGuides;}
                else (lines,discovered)=TvLibrary.ParsePlaylistDetailed(source,data.Bytes,data.Address.AbsoluteUri,previous?.Stations,ct);
            }
            TvProgramme[] programme=[];
            TvGuideChannel[]? guideChannels=null;
            TvGuideConflict[]? guideConflicts=null;
            TvRevision? guideRevision=null;
            if(epg)
            {
                var parsedGuide=data.Unchanged?new TvGuideData(previous!.Programmes,previous.GuideChannels??[],previous.GuideConflicts):
                    TvLibrary.ParseGuideDetails(data.Bytes,ct);
                programme=parsedGuide.Programmes;guideChannels=parsedGuide.Channels;guideConflicts=parsedGuide.Conflicts;
            }
            else if(TvLibrary.PublicList(source.Guide,out var guide))
            {
                var guideData=await BroadcastRead(client,guide,TvLibrary.XmlMax,ct,Pause,
                    previous?.GuideRevision,guide.Scheme=="http").ConfigureAwait(false);
                var parsed=guideData.Unchanged?new TvGuideData(previous!.Programmes,previous.GuideChannels??[],previous.GuideConflicts):
                    TvLibrary.ParseGuideDetails(guideData.Bytes,ct);
                programme=parsed.Programmes;guideChannels=parsed.Channels;guideConflicts=parsed.Conflicts;
                guideRevision=guideData.Revision;
            }
            ct.ThrowIfCancellationRequested();
            var current=new TvSnapshot(id,lines,programme,DateTimeOffset.UtcNow,data.Revision,guideRevision,guideChannels,discovered,guideConflicts);
            var changes=TvLibrary.CompareBroadcast(previous,current,epg,preview) with{RecoveredCache=cache.Damaged};
            if(!preview)
                TvLibrary.Commit(root,source,current,refreshRevision:cache.Revision);
            return changes;
        }
        return await ThroughService(uri,(http,_,ct)=>Load(http,ct),token,route,TimeSpan.FromMinutes(4),jobRoute:true,
            captureConfiguration:(profile,_)=>{
                TvLibrary.Require(root);
                if(profile==null || profile.Id!=route || TvLibrary.Selected(id)!=source ||
                    approved!=null&&PreviewBroadcastRefresh(approved).Revision!=approved.Revision)
                    throw new FormatException(I18n.Diagnostic("Source or tunnel has been changed since confirmation.", "ed5ad072df4a"));
            },
            protectedOperation:(t,ct)=>Load(t.Client,ct)).ConfigureAwait(false);
    }

    internal Task<byte[]> BroadcastLogo(string source,string station,string route,CancellationToken token)
    {
        RequireNetworkAction("https","fetch");
        var entry=TvLibrary.Station(source,station);
        if(!TvLibrary.Public(entry.Logo,out var uri))throw new FormatException(I18n.Diagnostic("No retrievable station logo.", "5eab68dd03a5"));
        return ThroughService<byte[]>(uri,(_,_,_)=>throw new IOException(),token,route,TimeSpan.FromSeconds(15),jobRoute:true,
            protectedOperation:async (transport,ct)=>(await BroadcastRead(transport.Client,uri,2*1024*1024,ct)).Bytes);
    }

    internal Task<TvSignal> InspectStation(TvStation station,string route,int height,CancellationToken token)
        =>InspectStation(TvLibrary.ReviewStationAccess(station.SourceId,station.Id),route,height,token);

    private async Task<TvSignal> InspectStation(TvStationAccess station,string route,int height,CancellationToken token,
        string? confirmedRouteStamp=null)
    {
        RequireNetworkAction("hls","fetch");
        var line=station.Line;
        if(!TvLibrary.PublicMedia(line.Url,out var uri) || string.IsNullOrEmpty(route) || route==DirectRoute)
            throw new FormatException(I18n.Diagnostic("A protected tunnel and a public transmitter address are required.", "62cd1edaa4aa"));
        if(height is <0 or >4320)throw new FormatException(I18n.Diagnostic("Select a maximum resolution up to 4320.", "2235bdb920fe"));
        string stamp=confirmedRouteStamp??LiveBroadcastRouteStamp(route);
        using var capacity=await ReceptionCapacity.AcquireProvider(station.Source,false,token).ConfigureAwait(false);
        var result=await ThroughService<TvSignal>(uri,(_,_,_)=>throw new IOException(),capacity?.Token??token,route,TimeSpan.FromSeconds(9),jobRoute:true,
            captureConfiguration:(profile,_)=>{
                TvLibrary.VerifyStationAccess(station);
                if(profile==null||profile.Id!=route||TheaterRouteStamp(profile)!=stamp)
                    throw new IOException(I18n.Diagnostic("The protected tunnel has been changed.", "6e4e04603dfa"));
            },
            protectedOperation:async (transport,ct)=>{
                using var http=new StationClient(transport.Client,DateTimeOffset.UtcNow.AddSeconds(9),uri.Scheme=="http");
                using var raw=await http.Prepare(uri,ct,line.Radio).ConfigureAwait(false);
                if(raw!=null)
                {
                    await using var stream=await raw.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    byte[] sample=new byte[DirectMediaExtension(raw.Content.Headers.ContentType?.MediaType,raw.RequestMessage?.RequestUri)==".ts"?256*1024:2048];
                    int received=await stream.ReadAsync(sample.AsMemory(0,2048),ct).ConfigureAwait(false);
                    if(received==0)throw new IOException(I18n.Diagnostic("Empty data stream.", "93dbe9964ecb"));
                    long rate=IcyStream.Bitrate(raw);
                    if(sample.Length>2048)
                    {
                        using var inspection=CancellationTokenSource.CreateLinkedTokenSource(ct);
                        inspection.CancelAfter(TimeSpan.FromSeconds(2));
                        try
                        {
                            while(received<sample.Length)
                            {
                                int count=await stream.ReadAsync(sample.AsMemory(received),inspection.Token).ConfigureAwait(false);
                                if(count==0)break;
                                received+=count;
                            }
                        }
                        catch(OperationCanceledException) when(!ct.IsCancellationRequested && inspection.IsCancellationRequested){}
                        var measured=TransportStreamSignal.Inspect(sample.AsSpan(0,received));
                        return new TvSignal(measured.Height,measured.Rate,[],DateTimeOffset.UtcNow,
                            measured.Programmes is {Length:>0}||measured.Rate>0||measured.Height>0?"MPEG-TS sample":"Reception checked",
                            Programmes:measured.Programmes,SelectedProgramme:measured.SelectedProgramme);
                    }
                    return new TvSignal(0,rate,[],DateTimeOffset.UtcNow,rate>0?"ICY indication":"Reception checked");
                }
                if(http.IsDash)return await Dash.InspectBroadcast(http,uri,height,ct,state.Settings.HlsFfmpegPath).ConfigureAwait(false);
                var info=await Hls.InspectBroadcast(http,uri,height,ct).ConfigureAwait(false);
                if(info.MediaSegments==0)throw new IOException(I18n.Diagnostic("No segments available.", "cd9a34051b25"));
                return new TvSignal(info.Height??0,info.Bandwidth??0,info.AudioOptions
                    .Where(t=>t.Available && t.Separate && !string.IsNullOrEmpty(t.Language))
                    .Select(t=>t.Language!).Distinct().ToArray(),DateTimeOffset.UtcNow,AudioOptions:info.AudioOptions.Where(option=>option.Separate)
                        .Select(option=>new TvAudioOption(option.Name,option.Name,option.Language,option.Default,option.Available,
                            option.AudioDescription,option.EnhancedSpeech)).ToArray());
            }).ConfigureAwait(false);
        TvLibrary.VerifyStationAccess(station);
        if(LiveBroadcastRouteStamp(route)!=stamp)throw new IOException(I18n.Diagnostic("The protected tunnel has been changed.", "6e4e04603dfa"));
        return result;
    }

    internal async Task PlayBroadcast(string source,string station,string route,BroadcastSink output,int height,CancellationToken token,string? track=null,
        bool? hlsSubtitles=null,string? hlsSubtitleLanguage=null,string? audioName=null,bool requireAudioDescription=false)
    {
        try
        {
            RequireNetworkAction("hls","fetch");
            var access=TvLibrary.ReviewStationAccess(source,station);
            var entry=access.Line;
            if(route==TunerConfig.Route)
            {
                if(audioName!=null || requireAudioDescription)throw new FormatException(I18n.Diagnostic("The HLS audio track selection belongs to an Internet station.", "701dc164a1b5"));
                if(offlineFixture)throw new IOException(I18n.Diagnostic("Home network reception is turned off in offline mode.", "02d93ceb4a65"));
                string root=Storage.Root;
                var target=TvLibrary.TunerEndpoint(source,station);
                output.EnableTransportInspection();
                void EnsureAllowed()
                {
                    TvLibrary.Require(root);
                    RequireNetworkAction("hls","fetch");
                    if(TvLibrary.TunerEndpoint(source,station)!=target)
                        throw new OperationCanceledException(I18n.Diagnostic("The Homenet Tuner has been changed.", "725906b41f23"));
                }
                using var lease=await TunerConfig.Acquire(target.Device,false,token).ConfigureAwait(false);
                try
                {
                    await ReceiveTuner(target,bytes=>output.Video.WriteAsync(bytes,lease.Token),
                        ()=>output.Ready(false),output.AddPacketGaps,EnsureAllowed,lease.Token).ConfigureAwait(false);
                }
                catch(OperationCanceledException) when(lease.Token.IsCancellationRequested && !token.IsCancellationRequested)
                {throw new IOException(I18n.Diagnostic("The Homenet Tuner was needed for a planned recording.", "2ca80c47a10e"));}
                return;
            }
            if(!TvLibrary.PublicMedia(entry.Url,out var uri))throw new FormatException(I18n.Diagnostic("This transmitter does not have a supported public stream address.", "ea518613e307"));
            string routeStamp=LiveBroadcastRouteStamp(route);
            using var session=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
            string? revoked=null;
            var monitor=MonitorBroadcastAccess(access,route,routeStamp,session,reason=>Volatile.Write(ref revoked,reason));
            try
            {
            using var providerLease=await ReceptionCapacity.AcquireProvider(source,false,session.Token).ConfigureAwait(false);
            await ThroughService<bool>(uri,(_,_,_)=>throw new IOException(),providerLease?.Token??session.Token,route,TimeSpan.FromHours(24),jobRoute:true,
                captureConfiguration:(profile,_)=>{
                    TvLibrary.VerifyStationAccess(access);
                    if(profile==null||profile.Id!=route||TheaterRouteStamp(profile)!=routeStamp)
                        throw new IOException(I18n.Diagnostic("The protected transmitter route has been changed.", "ca719e8d9a09"));
                },
                protectedOperation:async (transport,ct)=>
                {
                    using var http=new StationClient(transport.Client,DateTimeOffset.UtcNow.AddHours(24),uri.Scheme=="http");
                    var preferences=TvLibrary.Preferences();
                    using var media=await http.Prepare(uri,ct,entry.Radio).ConfigureAwait(false);
                    if(media!=null)
                    {
                        if(track!=null || audioName!=null || requireAudioDescription)
                            throw new IOException(I18n.Diagnostic("The selected soundtrack is not available in this direct stream.", "955f1106748a"));
                        output.Ready(false);
                        if(DirectMediaExtension(media.Content.Headers.ContentType?.MediaType,media.RequestMessage?.RequestUri)==".ts")
                            output.EnableTransportInspection();
                        if(entry.Radio)output.RadioBuffer.Format(DirectMediaExtension(media.Content.Headers.ContentType?.MediaType,media.RequestMessage?.RequestUri));
                        await using var input=await media.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                        await IcyStream.Copy(input,IcyStream.Interval(media),bytes=>
                        {
                            if(entry.Radio)output.RadioBuffer.Add(bytes);
                            return output.Video.WriteAsync(bytes,ct);
                        },(position,title)=>output.SetRadioTitle(title,position),ct).ConfigureAwait(false);
                        return true;
                    }
                    if(http.IsDash)
                    {
                        await Dash.PlayBroadcast(http,uri,height,track,output,ct,audioName,requireAudioDescription,
                            preferences.PreferAudioDescription,preferences.PreferEnhancedSpeech,hlsSubtitles,hlsSubtitleLanguage,
                            preferences.SubtitleLanguages??preferences.Languages,preferences.PreferHearingImpairedCaptions,state.Settings.HlsFfmpegPath).ConfigureAwait(false);
                        return true;
                    }
                    output.EnableTransportInspection();
                    await Hls.Save(http,uri.AbsoluteUri,"",(_,_)=>{},ct,maximumHeight:height,segmentRetries:2,
                        liveDuration:TimeSpan.FromHours(24),audioLanguage:track,audioName:audioName,playback:output,
                        liveSubtitleLanguage:hlsSubtitles==false?null:hlsSubtitleLanguage,
                        preferredSubtitles:hlsSubtitles==false?[]:preferences.SubtitleLanguages??preferences.Languages,
                        enableAnyLiveSubtitle:hlsSubtitles==true,requireAudioDescription:requireAudioDescription,
                        preferHearingImpaired:preferences.PreferHearingImpairedCaptions,
                        preferAudioDescription:preferences.PreferAudioDescription,preferEnhancedSpeech:preferences.PreferEnhancedSpeech)
                        .ConfigureAwait(false);
                    return true;
                }).ConfigureAwait(false);
            }
            catch(OperationCanceledException)when(Volatile.Read(ref revoked)!=null&&!token.IsCancellationRequested)
            {throw new IOException(Volatile.Read(ref revoked));}
            finally
            {
                session.Cancel();
                await monitor.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        catch(Exception e){output.Tracks.TrySetException(e);throw;}
        finally{output.Complete();}
    }

    public object RecordBroadcast(string sourceId,string stationId,string route,DateTimeOffset start,DateTimeOffset end,
        string? title=null,string? track=null,TvProgramme? programme=null,bool captureSubtitles=false,string? subtitleLanguage=null,
        string? audioName=null,bool requireAudioDescription=false,bool requireHearingImpaired=false,bool continueAfterInterruption=false,
        TvEmbeddedRecordingSelection? streamSelection=null)
        =>ScheduleRecording(sourceId,stationId,route,start,end,title,null,TvLibrary.RecordingTrack(route,track,streamSelection!=null),programme,
            captureSubtitles,subtitleLanguage,audioName,requireAudioDescription,requireHearingImpaired,continueAfterInterruption,streamSelection);

    private object ScheduleRecording(string sourceId,string stationId,string route,DateTimeOffset start,DateTimeOffset end,string? title,
        TvRecordingRule? rule,string? track=null,TvProgramme? programme=null,bool captureSubtitles=false,string? subtitleLanguage=null,
        string? audioName=null,bool requireAudioDescription=false,bool requireHearingImpaired=false,bool continueAfterInterruption=false,
        TvEmbeddedRecordingSelection? streamSelection=null,string? sharedAiringKey=null)
    {
        var station=TvLibrary.Station(sourceId,stationId);
        if(programme is {ConflictCount:>0,ConflictResolved:false})
            throw new FormatException(I18n.Diagnostic("First, select one of the conflicting EPG program variants.", "91f13c43e29b"));
        bool local=route==TunerConfig.Route;
        audioName=Hls.AudioName(audioName);
        streamSelection=TvLibrary.RecordingStreams(streamSelection,audioName,station.Radio);
        if(local && audioName!=null)throw new FormatException(I18n.Diagnostic("The named HLS audio track belongs to an Internet recording.", "b958dbbc8a80"));
        TunerTarget? tuner=null;
        Uri uri;
        if(local){tuner=TvLibrary.TunerEndpoint(sourceId,stationId);uri=tuner.Address;}
        else if(!TvLibrary.PublicMedia(station.Url,out uri))
            throw new FormatException(I18n.Diagnostic("For recording, this transmitter requires a direct public HTTP or HTTPS stream.", "777cc6e95abc"));
        var now=DateTimeOffset.UtcNow;
        if(end<=now || end<=start || end-start>TimeSpan.FromDays(1) || start>now.AddDays(60))
            throw new FormatException(I18n.Diagnostic("Select a future shipment with a maximum duration of 24 hours.", "6275fd6fc747"));
        bool radio=station.Radio;
        string captions=TvLibrary.Code(rule?.SubtitleLanguage??subtitleLanguage);
        if(!string.IsNullOrWhiteSpace(rule?.SubtitleLanguage??subtitleLanguage) && captions=="")
            throw new FormatException(I18n.Diagnostic("Select a valid subtitle language.", "aee11eb5d6b8"));
        var label=TvLibrary.Title(title,90);
        string? edition=programme==null || start>programme.Start || end<programme.End ||
            now>programme.Start.AddSeconds(5)?null:TvLibrary.RecordingEdition(station.Language,programme,track);
        string? airingKey=programme==null?null:TvLibrary.RecordingAiringKey(stationId,station.GuideKey,station.Language,programme,track);
        var recording=new BroadcastRecording(sourceId,stationId,SanitizeFileName(station.Name+(label!=""?" - "+label:"")+
            start.ToLocalTime().ToString(" yyyy-MM-dd HH-mm")+(track==null?"":" "+track)+
                (audioName==null || audioName.StartsWith("dash:",StringComparison.Ordinal)?"":" "+TvLibrary.Title(audioName,50))+
                (streamSelection?.Programme is int number?" P"+number:"")+
                (streamSelection?.AudioPids is {Length:>0} pids?" A"+string.Join("-",pids):"")),
            route,start,end,radio,track,rule?.Id,
            programme==null?null:TvLibrary.WorkIdentity(programme),edition,track??programme?.Language??station.Language,
            rule?.MaximumMiB??0,rule?.RetentionDays??0,airingKey,ProgrammeStart:programme?.Start,ProgrammeEnd:programme?.End,
            TunerDevice:tuner?.Device.ToString(),TunerStamp:tuner?.Stamp,ExpectSubtitles:rule?.RequireSubtitles==true || captureSubtitles || captions!="",
            ExpectedSubtitleLanguage:captions==""?null:captions,ExpectAudioDescription:rule?.RequireAudioDescription==true || requireAudioDescription || streamSelection?.DescriptionPids is {Length:>0},
            ExpectHearingImpaired:rule?.RequireHearingImpaired==true || requireHearingImpaired,
            TryAlternativeOnFailure:rule?.TryAlternativeOnFailure==true,AudioName:audioName,
            ContinueAfterInterruption:continueAfterInterruption || rule?.ContinueAfterInterruption==true,StreamSelection:streamSelection,
            SharedAiringKey:sharedAiringKey);
        lock(gate)
        {
            if(rule!=null)
            {
                var config=TvLibrary.PlannerSettings();
                if(!started || state.QueueHeld || lifetime.IsCancellationRequested ||
                    !config.Rules.TryGetValue(rule.Id,out var current) || !TvLibrary.SameRule(current,rule) ||
                    !TvLibrary.RuleScopeMatches(current,sourceId,stationId,config.Favorites.Contains(stationId),
                        config.ReceptionPreferences.GetValueOrDefault(stationId)?.Automatic??true))
                    throw new OperationCanceledException(I18n.Diagnostic("The recording schedule has been changed.", "d650cb97ce16"));
                if(programme!=null && FindShiftedRecording(state,rule,sourceId,stationId,programme,edition,start,now,track) is {} shifted)
                {
                    if(rule.SkipExisting && edition!=null && state.Jobs.Any(j=>j.Id!=shifted.Id &&
                        HasCompleteRecordingEdition(j,edition,rule)))
                        throw new FormatException(I18n.Diagnostic("A suitable version is already available.", "8741ebc3b223"));
                    if(state.Jobs.Any(j=>j.Id!=shifted.Id && j.Recording is {} other && j.Status is not ("Finished" or "Error") &&
                        RecordingManager.Conflicts(other,stationId,track,start,end,audioName,streamSelection)) ||
                        RecordingManager.CapacityConflicts(state,sourceId,tuner?.Device.ToString(),start,end,shifted.Id).Length>0)
                        throw new FormatException(I18n.Diagnostic("The shifted item overlaps with another recording.", "8a3b62959243"));
                    int index=state.Jobs.IndexOf(shifted);
                    var replacement=shifted with{Recording=recording,NotBefore=start,Priority=rule.Priority};
                    var events=state.TaskEvents.ToArray();
                    long sequence=state.TaskEventSequence;
                    state.Jobs[index]=replacement;
                    TaskEvent(replacement,"rescheduled");
                    try{Storage.Save(state);}
                    catch
                    {
                        state.Jobs[index]=shifted;state.TaskEvents.Clear();state.TaskEvents.AddRange(events);state.TaskEventSequence=sequence;
                        throw;
                    }
                    return new BroadcastReschedule(replacement.Id,recording.Start,recording.End);
                }
                if(rule.SkipExisting && edition!=null && state.Jobs.Any(j=>j.Recording is {} prior && prior.EditionKey==edition &&
                    (HasCompleteRecordingEdition(j,edition,rule) || prior.End>now &&
                        j.Status is ("Waiting" or "Downloading" or "Paused"))))
                    throw new FormatException(I18n.Diagnostic("A suitable version is already available or planned.", "6ae47b26e7ef"));
                if(airingKey!=null && state.Jobs.Any(j=>SameRecordingAiring(j.Recording,airingKey,sharedAiringKey)) &&
                    !CanTryRecordingAlternative(state,rule,airingKey,stationId,end,now,sharedAiringKey))
                    throw new FormatException(I18n.Diagnostic("Another way of receiving this program has already been planned.", "5f7cdfad166b"));
                if(state.Jobs.Count(j=>j.Recording is {} pending && pending.End>now && j.Status is not ("Error" or "Finished"))>=32)
                    throw new FormatException(I18n.Diagnostic("Already 32 open recordings. Further regular dates follow after completion.", "8b0ce9cf0b38"));
            }
            if(!local && (string.IsNullOrWhiteSpace(route) || route is "direct" || !DownloadCandidates().Any(p=>p!=null && p.Id==route)))
                throw new FormatException(I18n.Diagnostic("Please choose an active protected tunnel.", "cac6388a5e5a"));
            if(state.Jobs.Any(j=>j.Recording is { } r && RecordingManager.Conflicts(r,stationId,track,start,end,audioName,streamSelection) &&
                    j.Status is not ("Error" or "Finished")))
                throw new FormatException(I18n.Diagnostic("An overlapping recording is already planned for this transmitter.", "61032b9ce6fc"));
            if(RecordingManager.CapacityConflicts(state,sourceId,tuner?.Device.ToString(),start,end).Length>0)
                throw new FormatException(I18n.Diagnostic("The reception capacity of the home network tuner or provider is occupied during this period.", "378b521b4cf5"));
            var receipt=Enqueue([uri.AbsoluteUri],route,tuner?.Kind??"hls",recording:recording,priority:rule?.Priority);
            if(!state.Jobs.Any(j=>ReferenceEquals(j.Recording,recording)))
                throw new FormatException(I18n.Diagnostic("Recording not added. Start time already present or link excluded by a filter.", "21db57bd1612"));
            return receipt;
        }
    }

    private static bool? ExpectedRecordingFeatures(DownloadItem job,TvRecordingRule? requested=null)
    {
        if(job.Recording is not {} rec)return null;
        bool subtitles=requested?.RequireSubtitles??rec.ExpectSubtitles;
        string language=TvLibrary.Code(requested?.SubtitleLanguage??rec.ExpectedSubtitleLanguage);
        bool description=requested?.RequireAudioDescription??rec.ExpectAudioDescription;
        bool hearing=requested?.RequireHearingImpaired??rec.ExpectHearingImpaired;
        var selectedAudio=rec.Track?.Split('+').Select(TvLibrary.Code).Where(code=>code!="").ToArray()??[];
        if(!subtitles && language=="" && !description && !hearing && selectedAudio.Length==0&&rec.StreamSelection==null)return null;
        var media=job.BroadcastVerification;
        if(media==null || media.Status=="header")return null;
        string? captionStatus=job.HlsMedia?.LiveSubtitleStatus??job.DashMedia?.LiveSubtitleStatus;
        if((subtitles || language!="") && captionStatus=="embedded-partial")return false;
        if(hearing && captionStatus=="embedded-partial" && media.HearingImpairedEvidence=="manifest-declared-subtitle")return false;
        return (!subtitles || media.SubtitleTracks is >0) &&
            (language=="" || media.SubtitleLanguages?.Contains(language,StringComparer.Ordinal)==true) &&
            (!description || media.AudioDescription==true) && (!hearing || media.HearingImpaired==true) &&
            selectedAudio.All(code=>media.AudioLanguages?.Contains(code,StringComparer.Ordinal)==true)&&
            (rec.StreamSelection==null||media.SelectionVerified==true);
    }

    private static bool HasCompleteRecordingEdition(DownloadItem job,string edition,TvRecordingRule? requested=null)
    {
        if(job.Recording is not {} recorded || recorded.EditionKey!=edition || job.Status!="Finished" ||
            job.BroadcastPartialSaved || job.BroadcastPacketGaps!=0 || string.IsNullOrWhiteSpace(job.File) || !File.Exists(job.File))
            return false;
        if(recorded.ContinuationOf!=null)return false;
        bool expects=recorded.Track!=null||recorded.StreamSelection!=null || (requested!=null?requested.RequireSubtitles || !string.IsNullOrWhiteSpace(requested.SubtitleLanguage) ||
            requested.RequireAudioDescription || requested.RequireHearingImpaired:recorded.ExpectSubtitles ||
            !string.IsNullOrWhiteSpace(recorded.ExpectedSubtitleLanguage) || recorded.ExpectAudioDescription || recorded.ExpectHearingImpaired);
        if(expects && ExpectedRecordingFeatures(job,requested)!=true)return false;
        if(recorded.ProgrammeStart is {} begin && recorded.ProgrammeEnd is {} end)
            return job.BroadcastCaptureStarted is {} captured && captured<=begin.AddSeconds(5) &&
                job.BroadcastCaptureEnded is {} finished && finished>=end.AddSeconds(-5);
        return true;
    }

    private sealed class StationClient:HttpClient
    {
        private readonly StationHandler station;
        internal bool IsDash{get;private set;}
        private StationClient(StationHandler handler):base(handler)
        {
            station=handler;
            Timeout=System.Threading.Timeout.InfiniteTimeSpan;
        }
        internal StationClient(HttpClient transport,DateTimeOffset end,bool allowHttp=false,Action? ensureCurrent=null):
            this(new StationHandler(transport,end,allowHttp,ensureCurrent)){}
        internal void EnsureCurrent()=>station.EnsureCurrent();
        internal async Task<HttpResponseMessage?> Prepare(Uri url,CancellationToken ct,bool radio=false)
        {
            IsDash=url.AbsolutePath.EndsWith(".mpd",StringComparison.OrdinalIgnoreCase);
            if(IsDash)return null;
            if(url.AbsolutePath.EndsWith(".m3u8",StringComparison.OrdinalIgnoreCase))return null;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(35));
            using var request=new HttpRequestMessage(HttpMethod.Get,url);
            if(radio)request.Headers.TryAddWithoutValidation("Icy-MetaData","1");
            var initial=await SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token).ConfigureAwait(false);
            try
            {
                initial.EnsureSuccessStatusCode();
                string? type=initial.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
                if(type=="application/dash+xml" || initial.RequestMessage?.RequestUri?.AbsolutePath.EndsWith(".mpd",StringComparison.OrdinalIgnoreCase)==true)
                {
                    IsDash=true;
                    station.Supply(url,initial);
                    return null;
                }
                if(type is "application/x-mpegurl" or "application/vnd.apple.mpegurl" or "audio/mpegurl" or "audio/x-mpegurl" ||
                    initial.RequestMessage?.RequestUri?.AbsolutePath.EndsWith(".m3u8",StringComparison.OrdinalIgnoreCase)==true)
                {
                    // Reuse this first playlist, including its actual redirect base.
                    station.Supply(url,initial);
                    return null;
                }
                if(DirectMediaExtension(type,initial.RequestMessage?.RequestUri??url)!=null)return initial;
                throw new IOException(I18n.Diagnostic("Unknown stream format: Select an HLS or DASH link or direct audio or TV stream.", "0d530a0742c8"));
            }
            catch{initial.Dispose();throw;}
        }
    }
    private static string? DirectMediaExtension(string? contentType,Uri? address=null)=>contentType?.ToLowerInvariant() switch
    {
        "audio/mpeg" or "audio/mp3" or "audio/x-mpeg" or "audio/x-mp3"=>".mp3",
        "audio/aac" or "audio/aacp" or "audio/x-aac"=>".aac",
        "audio/ogg" or "application/ogg" or "audio/x-ogg" or "application/x-ogg"=>".ogg",
        "audio/flac" or "audio/x-flac"=>".flac",
        "video/mp2t" or "video/mpegts"=>".ts",
        "audio/mp4"=>".m4a","video/mp4"=>".mp4","video/webm"=>".webm","audio/webm"=>".webm",
        "audio/wav" or "audio/x-wav" or "audio/wave"=>".wav",
        "video/x-matroska" or "audio/x-matroska"=>".mkv",
        "application/octet-stream" when address!=null&&Path.GetExtension(address.AbsolutePath).ToLowerInvariant() is (".oga" or ".opus")=>".ogg",
        "application/octet-stream" when address!=null && Path.GetExtension(address.AbsolutePath).ToLowerInvariant() is
            (".mp4" or ".m4a" or ".webm" or ".mkv" or ".mp3" or ".aac" or ".flac" or ".ogg" or ".wav" or ".ts")
            =>Path.GetExtension(address.AbsolutePath).ToLowerInvariant(),
        _=>null
    };
    private sealed class StationHandler(HttpClient transport,DateTimeOffset end,bool allowHttp,Action? ensureCurrent):HttpMessageHandler
    {
        private HttpResponseMessage? first;
        private Uri? original;
        internal void EnsureCurrent()=>ensureCurrent?.Invoke();
        internal void Supply(Uri address,HttpResponseMessage playlist)
        {
            original=address;
            first=playlist;
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing)Interlocked.Exchange(ref first,null)?.Dispose();
            base.Dispose(disposing);
        }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            EnsureCurrent();
            if(request.Method!=HttpMethod.Get || request.RequestUri is not Uri uri || !Allowed(uri))
                throw new IOException(I18n.Diagnostic("Invalid reference in the transmitter stream.", "1d5985b711f0"));
            if(DateTimeOffset.UtcNow>end.AddSeconds(20))throw new IOException(I18n.Diagnostic("The recording window has expired.", "179a64586e15"));
            if(original==uri && request.Headers.Range==null && Interlocked.Exchange(ref first,null) is {} cached)return cached;
            for(int hops=0;hops<=4;hops++)
            {
                EnsureCurrent();
                if(!Allowed(uri))throw new IOException(I18n.Diagnostic("Unauthorized sender address.", "8bf240bafaa3"));
                using var outbound=new HttpRequestMessage(HttpMethod.Get,uri);
                if(request.Headers.Range!=null)outbound.Headers.Range=request.Headers.Range;
                if(request.Headers.IfRange!=null)outbound.Headers.IfRange=request.Headers.IfRange;
                foreach(var encoding in request.Headers.AcceptEncoding)outbound.Headers.AcceptEncoding.Add(encoding);
                if(request.Headers.Contains("Icy-MetaData"))
                    outbound.Headers.TryAddWithoutValidation("Icy-MetaData","1");
                outbound.Options.Set(Transport.BroadcastMedia,true);
                if(!allowHttp)outbound.Options.Set(Transport.BuiltinDownload,true);
                outbound.Options.Set(Transport.NoRedirect,true);
                var response=await transport.SendAsync(outbound,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
                if((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308))return response;
                using(response)
                {
                    if(response.Headers.Location is not Uri target)throw new IOException(I18n.Diagnostic("The sender refers to an invalid address.", "713e2e2b0b16"));
                    var next=new Uri(uri,target);
                    if(uri.Scheme=="https" && next.Scheme!="https")throw new IOException(I18n.Diagnostic("Forwarding would turn off HTTPS.", "f081489b2224"));
                    uri=next;
                }
            }
            throw new IOException(I18n.Diagnostic("Too many redirects in the transmitter stream.", "2970a40bfe92"));
        }
        private bool Allowed(Uri uri)=>allowHttp?TvLibrary.PublicMedia(uri.AbsoluteUri,out _):TvLibrary.Public(uri.AbsoluteUri,out _);
    }

    private StationClient? RecordingClient(DownloadItem item,Transport transport,string? route)
    {
        if(item.Recording is not { } rec)return null;
        if(item.Kind!="hls" || !transport.HasProtectedPeerTransport || rec.Route!=route || route==DirectRoute ||
            rec.Start>DateTimeOffset.UtcNow || rec.End<=DateTimeOffset.UtcNow || rec.End-rec.Start>TimeSpan.FromDays(1))
            throw new IOException(I18n.Diagnostic("Recording window or protected connection not available.", "03a766bd076d"));
        var access=TvLibrary.ReviewStationAccess(rec.Source,rec.Station);
        if(!TvLibrary.PublicMedia(access.Line.Url,out var address) || address.AbsoluteUri!=item.Url)
            throw new IOException(I18n.Diagnostic("Send address changed. Please reschedule the recording.", "e111a78d35de"));
        string routeStamp=LiveBroadcastRouteStamp(route);
        var accessGate=new object();
        void EnsureAllowed()
        {
            lock(accessGate)
            {
                access=TvLibrary.VerifyStationAccess(access);
                RequireNetworkAction("hls","fetch");
                if(LiveBroadcastRouteStamp(route)!=routeStamp)
                    throw new IOException(I18n.Diagnostic("The selected reception tunnel has been changed.", "f237ae36a599"));
            }
        }
        EnsureAllowed();
        return new StationClient(transport.Client,rec.End,address.Scheme=="http",EnsureAllowed);
    }
    private void EnsureRecordingBudget(DownloadItem item,long nextBytes)
    {
        if(item.Recording is not {MaximumMiB:>0,RuleId:not null} rec)return;
        lock(gate)
        {
            long remaining=rec.MaximumMiB*1024L*1024;
            foreach(var job in state.Jobs.Where(j=>j.Id!=item.Id && j.Recording?.RuleId==rec.RuleId && j.File!=""))
                remaining=Math.Max(0,remaining-Math.Max(0,job.Bytes));
            if(nextBytes>remaining)throw new IOException(I18n.Diagnostic("The storage limit of the recording rule was reached.", "8116490baafc"));
        }
    }

    private async Task<string> RecordLocalTuner(DownloadItem item,string path,DownloadPacer pacer,
        Action<long,long?> progress,CancellationToken token)
    {
        var rec=item.Recording??throw new FormatException(I18n.Diagnostic("Recording is missing.", "3363dcaac8be"));
        if(!TunerConfig.IsKind(item.Kind) || rec.Route!=TunerConfig.Route || item.RequiredRoute!=TunerConfig.Route ||
            rec.Start>DateTimeOffset.UtcNow || rec.End<=DateTimeOffset.UtcNow || rec.End-rec.Start>TimeSpan.FromDays(1))
            throw new FormatException(I18n.Diagnostic("Invalid home network recording.", "fc1218ed8178"));
        string root=Storage.Root;
        var target=TvLibrary.TunerEndpoint(rec.Source,rec.Station);
        if(target.Address.AbsoluteUri!=item.Url || target.Kind!=item.Kind ||
            rec.TunerStamp!=null && rec.TunerStamp!=target.Stamp)throw new IOException(I18n.Diagnostic("Homenet tuner has been changed.", "0ea89b7c4d29"));
        void EnsureAllowed()
        {
            TvLibrary.Require(root);
            RequireNetworkAction("hls","fetch");
            if(TvLibrary.TunerEndpoint(rec.Source,rec.Station)!=target)
                throw new OperationCanceledException(I18n.Diagnostic("The Homenet Tuner has been changed.", "725906b41f23"));
        }
        EnsureAllowed();
        using var lease=await TunerConfig.Acquire(target.Device,true,token).ConfigureAwait(false);
        EnsureAllowed();
        using var window=CancellationTokenSource.CreateLinkedTokenSource(lease.Token);
        var remaining=rec.End-DateTimeOffset.UtcNow;
        if(remaining<=TimeSpan.Zero)throw new IOException(I18n.Diagnostic("The recording window is over.", "2a0695148c79"));
        window.CancelAfter(remaining);
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read,65536,true);
        lock(gate){item.BroadcastCaptureStarted=null;item.BroadcastCaptureEnded=null;item.BroadcastPacketGaps=0;}
        try
        {
            await ReceiveTuner(target,async bytes=>
            {
                long prior=output.Position;
                EnsureRecordingBudget(item,checked(prior+bytes.Length));
                await pacer.Pace(bytes.Length,window.Token).ConfigureAwait(false);
                try
                {
                    await output.WriteAsync(bytes,token).ConfigureAwait(false);
                    progress(output.Position,null);
                    lock(gate)item.BroadcastCaptureStarted??=DateTimeOffset.UtcNow;
                }
                catch{output.SetLength(prior);output.Position=prior;throw;}
            },()=>{},count=>{lock(gate)item.BroadcastPacketGaps+=count;},EnsureAllowed,window.Token).ConfigureAwait(false);
        }
        catch(OperationCanceledException) when(!token.IsCancellationRequested && window.IsCancellationRequested){}
        finally{lock(gate)item.BroadcastCaptureEnded=DateTimeOffset.UtcNow;}
        token.ThrowIfCancellationRequested();
        if(output.Position==0 || DateTimeOffset.UtcNow<rec.End.AddSeconds(-3))
            throw new IOException(I18n.Diagnostic("Home network reception was terminated prematurely.", "b1b2f94891e9"));
        if(item.BroadcastPacketGaps>0)
            throw new IOException(I18n.Diagnostic("The received partial receptacle is retained.", "650aada60ed7"));
        return rec.Label+".ts";
    }

    private static Task ReceiveTuner(TunerTarget target,Func<ReadOnlyMemory<byte>,ValueTask> write,Action ready,
        Action<int> gaps,Action ensureAllowed,CancellationToken token)=>target.Multicast?
        MulticastTuner.Receive(target,write,ready,gaps,ensureAllowed,token):target.Http?
        HttpTuner.Receive(target,write,ready,gaps,ensureAllowed,token):
        RtspTuner.Receive(target.Address,target.Endpoint,target.Udp,write,ready,gaps,ensureAllowed,token);

    private async Task<string> RecordDirectMedia(HttpResponseMessage response,DownloadItem item,string path,DownloadPacer pacer,
        Action<long,long?> progress,CancellationToken token,Action? ensureCurrent=null)
    {
        var rec=item.Recording!;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        var remaining=rec.End-DateTimeOffset.UtcNow;
        if(remaining<=TimeSpan.Zero)throw new IOException(I18n.Diagnostic("The recording window is over.", "2a0695148c79"));
        limit.CancelAfter(remaining);
        string ext=DirectMediaExtension(response.Content.Headers.ContentType?.MediaType,response.RequestMessage?.RequestUri)??
            throw new IOException(I18n.Diagnostic("The recording does not support this format.", "871f9d0141b1"));
        await using var input=await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
        await using var output=new FileStream(path,FileMode.Create,FileAccess.Write,FileShare.Read,65536,true);
        lock(gate)
        {
            item.RadioTitles=null;
            item.BroadcastCaptureStarted=item.BroadcastCaptureEnded=null;
        }
        void TitleChanged(long position,string title)
        {
            lock(gate)
            {
                if((item.RadioTitles?.Length??0)>=2048)return;
                item.RadioTitles=[..(item.RadioTitles??[]),new(position,DateTimeOffset.UtcNow,title)];
            }
        }
        try
        {
            long nextReview=0;
            await IcyStream.Copy(input,IcyStream.Interval(response),async bytes=>
            {
                if(Environment.TickCount64>=nextReview)
                {
                    ensureCurrent?.Invoke();
                    nextReview=Environment.TickCount64+2000;
                }
                long prior=output.Position;
                EnsureRecordingBudget(item,checked(prior+bytes.Length));
                await pacer.Pace(bytes.Length,limit.Token).ConfigureAwait(false);
                try
                {
                    await output.WriteAsync(bytes,token).ConfigureAwait(false);
                    progress(output.Position,null);
                    lock(gate)item.BroadcastCaptureStarted??=DateTimeOffset.UtcNow;
                }
                catch{output.SetLength(prior);output.Position=prior;throw;}
            },rec.Radio?TitleChanged:null,limit.Token).ConfigureAwait(false);
        }
        catch(OperationCanceledException) when(!token.IsCancellationRequested && limit.IsCancellationRequested){}
        finally{lock(gate)item.BroadcastCaptureEnded=DateTimeOffset.UtcNow;}
        token.ThrowIfCancellationRequested();
        ensureCurrent?.Invoke();
        if(output.Position==0 || DateTimeOffset.UtcNow<rec.End.AddSeconds(-3))
            throw new IOException(I18n.Diagnostic("The transmitter stream was terminated prematurely.", "04085b6cecd1"));
        return rec.Label+ext;
    }
}
