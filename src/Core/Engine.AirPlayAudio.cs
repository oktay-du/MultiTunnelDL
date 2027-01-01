namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private AirPlayAudioSession? ActiveAirPlayAudio(Service service,string device)
    {
        lock(gate)return theaterRelays.TryGetValue(service.Name,out var entry)&&entry.Device==device&&
            entry.Relay is AirPlayAudioSession {Active:true} audio?audio:null;
    }
    private TheaterPage? ActiveAirPlayAudioPage(Service service)
    {
        lock(gate)
        {
            if(!theaterRelays.TryGetValue(service.Name,out var entry) || entry.Relay is not AirPlayAudioSession {Active:true} audio)return null;
            var previous=theaterBrowses.Values.Where(browse=>browse.Service==service)
                .OrderByDescending(browse=>browse.Until).FirstOrDefault()?.Page.Devices.FirstOrDefault(device=>device.Id==entry.Device);
            var device=previous??new TheaterDevice(entry.Device,service.Name,"Playback",AcceptsLocal:true,
                AirPlay2Control:service.Kind=="airplay",AirPlay2Audio:service.Kind=="airplay",AirPlayPtp:audio.ClockProtocol=="PTP");
            var actions=new List<string>{"play","stop",audio.Status=="paused"?"resume":"pause","volume"};
            if(audio.DurationSeconds is >0)actions.Add("seek");
            return new([device with{Status=(service.Kind=="raop"?"AirPlay 1 / RAOP":"AirPlay-Audio")+" · "+audio.FormatLabel+" · "+audio.ClockProtocol+(audio.FairPlayAuthenticated?" · FairPlay registered":"")+" · "+(audio.Status=="paused"?"Pause":audio.Status=="starting"?"Start prepared":"Playback")+(audio.MediaRemoteStatus is {} remote?" · "+remote:""),
                Actions=actions.ToArray(),ActionsReported=true,ControlRevision=audio.Revision,PositionSeconds=audio.PositionSeconds,
                DurationSeconds=audio.DurationSeconds,VolumePercent=audio.VolumePercent}],[],service.Kind);
        }
    }
    private async Task CloseAirPlayAudio(string name)
    {
        AirPlayAudioSession? audio=null;
        lock(gate)
            if(theaterRelays.TryGetValue(name,out var current) && current.Relay is AirPlayAudioSession existing)
            {
                theaterRelays.Remove(name);audio=existing;
            }
        if(audio!=null)await audio.DisposeAsync().ConfigureAwait(false);
    }
    private async Task<bool> StartAirPlayAudio(TheaterPlayEntry review,Func<bool> allowed,CancellationToken token,AirPlayGroupAnchor? groupAnchor=null)
    {
        var media=review.Media??throw new FormatException(I18n.Diagnostic("Select local soundtrack.", "509be5d53f21"));
        var inspected=review.Inspection??throw new FormatException(I18n.Diagnostic("Check the soundtrack first.", "b78e56f42bee"));
        var service=review.Browse.Service;
        if(AirPlayMirrorBusy(service.Name))throw new IOException(I18n.Diagnostic("End the ongoing AirPlay screen sharing first.", "59308cf78ecf"));
        var plan=review.Plan!;
        var device=review.Browse.Page.Devices.FirstOrDefault(device=>device.Id==review.Request.Device &&
            (device.AirPlay2Audio||service.Kind=="raop"&&device.Id=="raop"));
        if(media.Adapter==null || device==null)
            throw new FormatException(I18n.Diagnostic("Select AirPlay coupled audio and private adapters.", "5b80d70971e9"));
        RequireNetworkAction("https","fetch");
        await CloseAirPlayVideo(service.Name).ConfigureAwait(false);
        await RevokeTheaterRelay(service.Name,review.Request.Device).ConfigureAwait(false);
        bool Permitted()=>allowed() && AllowsNetworkAction("https","fetch");
        var audio=service.Kind=="raop"?
            await AirPlayAudioSession.OpenLegacy(service,media.Adapter,media.Receiver,media.File,inspected.Ffmpeg,inspected.Inspection,
                plan,inspected.Sample,inspected.Modified,Permitted,lifetime.Token,token).ConfigureAwait(false):
            await AirPlayAudioSession.Open(service,AirPlaySession(service),media.Adapter,media.Receiver,media.File,
                inspected.Ffmpeg,inspected.Inspection,plan,inspected.Sample,inspected.Modified,device.AirPlayPtp,device.AirPlayAudioFormats,device.AirPlayBufferedFormats,Permitted,lifetime.Token,token,groupAnchor).ConfigureAwait(false);
        try
        {
            lock(gate)
            {
                token.ThrowIfCancellationRequested();
                if(!audio.Active || !Permitted())throw new IOException(I18n.Diagnostic("The AirPlay audio output has been terminated.", "4f24278bb721"));
                theaterRelays[service.Name]=new(review.Request.Device,audio,plan.Mode,plan.OutputMime,"software");
            }
            return true;
        }
        catch{await audio.DisposeAsync().ConfigureAwait(false);throw;}
    }
}
