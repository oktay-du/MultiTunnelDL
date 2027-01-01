namespace MultiTunnelDL.Core;

public sealed record AirPlayGroupRequest(string[] PlaybackRevisions,string? Revision=null,bool Confirm=false);
public sealed record AirPlayGroupTarget(string Service,string Device,string Mode,string Receiver);
public sealed record AirPlayGroupReview(string Revision,string Title,string Adapter,AirPlayGroupTarget[] Targets,DateTimeOffset Until);
public sealed record AirPlayGroupMember(string Service,string Device,string Mode,string State,double PositionSeconds,double? DurationSeconds,int? VolumePercent);
public sealed record AirPlayGroupView(string Id,string Revision,string Title,string Adapter,string State,AirPlayGroupMember[] Targets,double SenderPositionSpreadMilliseconds);
public sealed record AirPlayGroupCommand(string Id,string Revision,string Command,bool Confirm,double? PositionSeconds=null,int? VolumePercent=null);

public sealed partial class Engine
{
    private sealed record AirPlayGroupDraft(AirPlayGroupReview View,string Profile,string[] Revisions,TheaterPlayEntry[] Entries);
    private sealed record AirPlayGroupPeer(Service Service,string Device,AirPlayAudioSession Audio);
    private sealed record AirPlayGroupSession(string Id,string Revision,string Title,string Adapter,string Profile,string GroupId,AirPlayGroupPeer[] Peers);
    private readonly Dictionary<string,AirPlayGroupDraft> airPlayGroupDrafts=[];
    private readonly Dictionary<string,AirPlayGroupSession> airPlayGroups=[];
    private readonly HashSet<string> airPlayGroupRemotePending=[];

    private TheaterPlayEntry[] GroupEntries(string[] revisions)
    {
        if(revisions==null||revisions.Length is <2 or >8||revisions.Any(id=>string.IsNullOrWhiteSpace(id)||id.Length!=32)||
            revisions.Distinct(StringComparer.Ordinal).Count()!=revisions.Length)
            throw new FormatException(I18n.Diagnostic("Select two to eight different tested AirPlay playback actions.", "abc00304b452"));
        var result=new List<TheaterPlayEntry>();
        foreach(string revision in revisions)
        {
            if(!theaterPlays.TryGetValue(revision,out var entry)||entry.Until<=DateTimeOffset.UtcNow||
                entry.Request.Command!="play"||entry.Browse.Service.Kind!="airplay"||entry.Browse.Service.AirPlayPairing==null||
                entry.Media?.Adapter==null||entry.Inspection?.Inspection.Seconds is not (>0 and <=604800)||entry.Plan is not {CanPlay:true,AudioStream:not null}||
                AirPlaySendAudioFormat.Find(entry.Plan.Mode) is not {Buffered:true}||GetService(entry.Browse.Service.Name)!=entry.Browse.Service)
                throw new FormatException(I18n.Diagnostic("Each target requires a valid preview with AirPlay 2, PTP and buffered audio.", "e682206dafc6"));
            TvLibrary.Require(entry.Browse.Profile);
            result.Add(entry);
        }
        var first=result[0];
        if(result.Any(entry=>entry.Browse.Profile!=first.Browse.Profile||entry.Media!.File!=first.Media!.File||
            entry.Media.Bytes!=first.Media.Bytes||entry.Media.Modified!=first.Media.Modified||!entry.Media.Adapter!.Equals(first.Media.Adapter)||
            entry.Plan!.AudioStream!=first.Plan!.AudioStream||entry.Inspection!.Sample!=first.Inspection!.Sample)||
            result.Select(entry=>entry.Browse.Service.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=result.Count||
            result.Select(entry=>entry.Media!.Receiver).Distinct().Count()!=result.Count)
            throw new FormatException(I18n.Diagnostic("The group needs the same tested file and audio track, a common private adapter and different receivers.", "6b1200b23c78"));
        return result.ToArray();
    }

    public AirPlayGroupReview PreviewAirPlayGroup(AirPlayGroupRequest request)
    {
        lock(gate)
        {
            var entries=GroupEntries(request.PlaybackRevisions);
            var now=DateTimeOffset.UtcNow;
            foreach(string id in airPlayGroupDrafts.Where(pair=>pair.Value.View.Until<=now).Select(pair=>pair.Key).ToArray())
                airPlayGroupDrafts.Remove(id);
            if(airPlayGroupDrafts.Count>=8)airPlayGroupDrafts.Remove(airPlayGroupDrafts.MinBy(pair=>pair.Value.View.Until).Key);
            string revision=Guid.NewGuid().ToString("N");
            var first=entries[0];
            var view=new AirPlayGroupReview(revision,first.Media!.Title,first.Media.Adapter!.ToString(),
                entries.Select(entry=>new AirPlayGroupTarget(entry.Browse.Service.Name,entry.Request.Device,entry.Plan!.Mode,
                    entry.Media!.Receiver.ToString())).ToArray(),entries.Min(entry=>entry.Until));
            airPlayGroupDrafts[revision]=new(view,first.Browse.Profile,request.PlaybackRevisions.ToArray(),entries);
            return view;
        }
    }

    private bool CurrentGroupPeer(AirPlayGroupPeer peer)=>theaterRelays.TryGetValue(peer.Service.Name,out var entry)&&
        entry.Device==peer.Device&&ReferenceEquals(entry.Relay,peer.Audio)&&peer.Audio.Active;

    private AirPlayGroupView GroupView(AirPlayGroupSession group)
    {
        var members=group.Peers.Select(peer=>new AirPlayGroupMember(peer.Service.Name,peer.Device,peer.Audio.Mode,
            CurrentGroupPeer(peer)?peer.Audio.Status:"stopped",peer.Audio.PositionSeconds,peer.Audio.DurationSeconds,peer.Audio.VolumePercent)).ToArray();
        var active=members.Where(member=>member.State!="stopped").ToArray();
        string state=active.Length==0?"stopped":active.Length!=members.Length?"degraded":
            active.All(member=>member.State=="paused")?"paused":active.All(member=>member.State=="playing")?"playing":"preparing";
        double spread=active.Length<2?0:(active.Max(member=>member.PositionSeconds)-active.Min(member=>member.PositionSeconds))*1000;
        return new(group.Id,group.Revision,group.Title,group.Adapter,state,members,spread);
    }

    public AirPlayGroupView[] AirPlayGroups()
    {
        TvLibrary.Require();lock(gate)return airPlayGroups.Values.Where(group=>group.Profile==Storage.Root).Select(GroupView).ToArray();
    }

    public async Task<AirPlayGroupView> StartAirPlayGroup(AirPlayGroupRequest request,CancellationToken token)
    {
        if(offlineFixture||!request.Confirm||request.Revision==null||request.PlaybackRevisions==null)throw new FormatException(I18n.Diagnostic("Check and confirm the entire AirPlay group.", "b52fb855cf20"));
        using var operation=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        await theaterActions.WaitAsync(operation.Token).ConfigureAwait(false);
        AirPlayGroupDraft draft;
        var started=new List<AirPlayGroupPeer>();
        try
        {
            lock(gate)
            {
                if(!airPlayGroupDrafts.TryGetValue(request.Revision,out var found)||found.View.Until<=DateTimeOffset.UtcNow||
                    !found.Revisions.SequenceEqual(request.PlaybackRevisions,StringComparer.Ordinal)||
                    !GroupEntries(request.PlaybackRevisions).SequenceEqual(found.Entries))
                    throw new FormatException(I18n.Diagnostic("The AirPlay group preview has been changed or expired.", "93844703158c"));
                draft=found;
                foreach(string key in airPlayGroups.Where(pair=>pair.Value.Peers.All(peer=>!CurrentGroupPeer(peer))).Select(pair=>pair.Key).ToArray())
                    airPlayGroups.Remove(key);
                if(airPlayGroups.Count>=4)throw new IOException(I18n.Diagnostic("The number of simultaneous AirPlay groups has been reached.", "c34effe40abe"));
                if(airPlayGroups.Values.SelectMany(group=>group.Peers).Any(peer=>CurrentGroupPeer(peer)&&
                    draft.Entries.Any(entry=>entry.Browse.Service.Name.Equals(peer.Service.Name,StringComparison.OrdinalIgnoreCase))))
                    throw new IOException(I18n.Diagnostic("A selected recipient already belongs to an ongoing AirPlay group.", "b81753d1030c"));
                airPlayGroupDrafts.Remove(found.View.Revision);
                foreach(string revision in found.Revisions)theaterPlays.Remove(revision);
            }
            var anchor=new AirPlayGroupAnchor(draft.Entries.Length);
            using var preparation=CancellationTokenSource.CreateLinkedTokenSource(operation.Token);
            preparation.CancelAfter(TimeSpan.FromSeconds(45));
            async Task StartMember(TheaterPlayEntry entry)
            {
                try
                {
                    if(!await StartLocalTheater(entry,preparation.Token,anchor).ConfigureAwait(false))
                        throw new IOException(I18n.Diagnostic("An AirPlay group device could not be started.", "899ee26d4060"));
                    lock(gate)
                    {
                        var audio=ActiveAirPlayAudio(entry.Browse.Service,entry.Request.Device)??throw new IOException(I18n.Diagnostic("An AirPlay group device has been terminated.", "b4a1d40fe792"));
                        started.Add(new(entry.Browse.Service,entry.Request.Device,audio));
                    }
                }
                catch(Exception error){anchor.Fail(error);await preparation.CancelAsync().ConfigureAwait(false);throw;}
            }
            await Task.WhenAll(draft.Entries.Select(StartMember)).ConfigureAwait(false);
            await anchor.Confirmed.WaitAsync(preparation.Token).ConfigureAwait(false);
            lock(gate)
            {
                TvLibrary.Require(draft.Profile);
                if(started.Any(peer=>!CurrentGroupPeer(peer)))throw new IOException(I18n.Diagnostic("The AirPlay group was changed during the launch.", "2ed7c6b120f0"));
                var ordered=draft.Entries.Select(entry=>started.Single(peer=>peer.Service==entry.Browse.Service)).ToArray();
                var group=new AirPlayGroupSession(Guid.NewGuid().ToString("N"),Guid.NewGuid().ToString("N"),draft.View.Title,
                    draft.View.Adapter,draft.Profile,anchor.GroupId,ordered);
                airPlayGroups.Add(group.Id,group);
                foreach(var peer in group.Peers)peer.Audio.SetGroupRemote(command=>ReceiveGroupRemote(group.Id,peer.Audio,command));
                return GroupView(group);
            }
        }
        catch
        {
            await StopGroupPeers(started.ToArray()).ConfigureAwait(false);throw;
        }
        finally{theaterActions.Release();}
    }

    private bool ReceiveGroupRemote(string id,AirPlayAudioSession source,AirPlayMediaRemote.RemoteCommand command)
    {
        lock(gate)
        {
            if(LocalUsers.Locked||!airPlayGroups.TryGetValue(id,out var group)||group.Profile!=Storage.Root||
                !group.Peers.Any(peer=>ReferenceEquals(peer.Audio,source))||group.Peers.Any(peer=>!CurrentGroupPeer(peer)))return false;
            if(!airPlayGroupRemotePending.Add(id))return true;
        }
        _=ApplyGroupRemote(id,command);
        return true;
    }

    private async Task ApplyGroupRemote(string id,AirPlayMediaRemote.RemoteCommand command)
    {
        try
        {
            AirPlayGroupCommand request;
            lock(gate)
            {
                if(!airPlayGroups.TryGetValue(id,out var group)||group.Profile!=Storage.Root||group.Peers.Any(peer=>!CurrentGroupPeer(peer)))return;
                string name=command.Name=="toggle"?(group.Peers.All(peer=>peer.Audio.Status=="paused")?"resume":"pause"):command.Name;
                double? position=command.Position;
                if(name=="seek"&&position is double seconds)
                {
                    if(command.Relative)seconds+=group.Peers.Min(peer=>peer.Audio.PositionSeconds);
                    double length=group.Peers.Min(peer=>peer.Audio.DurationSeconds??0);
                    if(length<=0)return;
                    position=Math.Clamp(seconds,0,Math.Max(0,length-0.01));
                }
                request=new(id,group.Revision,name,true,position);
            }
            await CommandAirPlayGroup(request,lifetime.Token).ConfigureAwait(false);
        }
        catch(Exception error)when(error is not OutOfMemoryException){}
        finally{lock(gate)airPlayGroupRemotePending.Remove(id);}
    }
    private async Task StopGroupPeers(AirPlayGroupPeer[] peers)
    {
        lock(gate)
            foreach(var peer in peers)
                if(theaterRelays.TryGetValue(peer.Service.Name,out var entry)&&ReferenceEquals(entry.Relay,peer.Audio))
                    theaterRelays.Remove(peer.Service.Name);
        await Task.WhenAll(peers.Select(peer=>peer.Audio.DisposeAsync().AsTask())).ConfigureAwait(false);
    }

    public async Task<AirPlayGroupView> CommandAirPlayGroup(AirPlayGroupCommand request,CancellationToken token)
    {
        TvLibrary.Require();
        if(!request.Confirm||request.Command is not ("pause" or "resume" or "seek" or "volume" or "stop")||
            (request.Command=="seek"?(request.PositionSeconds is not double position||!double.IsFinite(position)||position<0||position>604800):request.PositionSeconds.HasValue)||
            (request.Command=="volume"?request.VolumePercent is not (>=0 and <=100):request.VolumePercent.HasValue))
            throw new FormatException(I18n.Diagnostic("Select a valid confirmed AirPlay group action.", "8a89af925fc1"));
        using var operation=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        await theaterActions.WaitAsync(operation.Token).ConfigureAwait(false);
        try
        {
            AirPlayGroupSession group;AirPlayGroupPeer[] peers;
            lock(gate)
            {
                if(!airPlayGroups.TryGetValue(request.Id,out var found)||found.Revision!=request.Revision||found.Profile!=Storage.Root)
                    throw new FormatException(I18n.Diagnostic("Reload the active AirPlay group.", "dd2005f071a6"));
                group=found;peers=group.Peers.Where(CurrentGroupPeer).ToArray();
                if(request.Command!="stop"&&(peers.Length!=group.Peers.Length||peers.Length==0))
                    throw new IOException(I18n.Diagnostic("The AirPlay group is incomplete and remaining expenses can be terminated.", "9573f078f20e"));
            }
            if(request.Command=="stop")
            {
                await StopGroupPeers(group.Peers).ConfigureAwait(false);lock(gate)return GroupView(group);
            }
            var command=request.Command;
            double? positionSeconds=request.PositionSeconds;AirPlayGroupAnchor? anchor=null;
            if(command=="resume"||command=="seek"&&!peers.All(peer=>peer.Audio.Status=="paused"))
            {
                positionSeconds??=peers.Min(peer=>peer.Audio.PositionSeconds);
                command="seek";anchor=new AirPlayGroupAnchor(peers.Length,group.GroupId);
            }
            if(positionSeconds.HasValue&&peers.Any(peer=>peer.Audio.DurationSeconds is not double seconds||positionSeconds.Value>=seconds))
                throw new FormatException(I18n.Diagnostic("The selected group position is outside the common soundtrack.", "20f4ca61d477"));
            try
            {
                using var boundary=CancellationTokenSource.CreateLinkedTokenSource(operation.Token);
                boundary.CancelAfter(TimeSpan.FromSeconds(25));
                await Task.WhenAll(peers.Select(peer=>peer.Audio.Command(command,positionSeconds,request.VolumePercent,boundary.Token,anchor))).ConfigureAwait(false);
                if(anchor!=null)await anchor.Confirmed.WaitAsync(boundary.Token).ConfigureAwait(false);
                lock(gate)
                {
                    group=group with{Revision=Guid.NewGuid().ToString("N")};airPlayGroups[group.Id]=group;
                    return GroupView(group);
                }
            }
            catch(Exception error)
            {
                anchor?.Fail(error);await StopGroupPeers(peers).ConfigureAwait(false);throw;
            }
        }
        finally{theaterActions.Release();}
    }
}
