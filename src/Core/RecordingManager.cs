namespace MultiTunnelDL.Core;

internal static class RecordingManager
{
    internal static string TunerDevice(DownloadItem item)
    {
        if(item.Recording is not {} rec || rec.Route!=TunerConfig.Route)return "";
        if(rec.TunerDevice is {Length:>0} stored)return stored;
        try
        {
            var target=TvLibrary.TunerEndpoint(rec.Source,rec.Station);
            if(target.Address.AbsoluteUri==item.Url)return target.Device.ToString();
        }
        catch(Exception error) when(error is FormatException or IOException or UnauthorizedAccessException){}
        return item.Host;
    }
    internal static bool Conflicts(BroadcastRecording existing, string station, string? track,
        DateTimeOffset start, DateTimeOffset end,string? audioName=null,TvEmbeddedRecordingSelection? streamSelection=null)
    {
        if(existing.Station!=station||existing.Start>=end||existing.End<=start)return false;
        if(existing.StreamSelection is {} first&&streamSelection is {} second)
        {
            if(first.Programme.HasValue&&second.Programme.HasValue&&first.Programme!=second.Programme)return false;
            if(first.VideoPid.HasValue&&second.VideoPid.HasValue&&first.VideoPid!=second.VideoPid)return false;
            if(first.AudioPids is {Length:>0} a&&second.AudioPids is {Length:>0} b&&!a.Intersect(b).Any())return false;
        }
        return (existing.AudioName==null||audioName==null||existing.AudioName==audioName)&&
            (existing.Track==null||track==null||existing.Track.Split('+').Intersect(track.Split('+'),StringComparer.Ordinal).Any());
    }

    internal static string[] CapacityConflicts(State state,string source,string? tuner,DateTimeOffset start,DateTimeOffset end,
        string? excluded=null,TvConfig? settings=null)
    {
        settings??=TvLibrary.PlannerSettings();
        var constraint=tuner==null?TvLibrary.ProviderCapacity(settings,source):
            new TvReceptionCapacity("tuner:"+tuner,TvLibrary.TunerCapacity(settings,tuner),"Home tuner");
        if(constraint==null)return [];
        var events=new List<(DateTimeOffset Time,bool Start,string Id)>();
        foreach(var job in state.Jobs)
        {
            if(job.Id==excluded || job.Status is "Finished" or "Error" || job.Recording is not {} recording ||
                recording.Start>=end || recording.End<=start)continue;
            bool same=tuner!=null?recording.Route==TunerConfig.Route && TunerDevice(job)==tuner:
                recording.Route!=TunerConfig.Route && TvLibrary.ProviderCapacity(settings,recording.Source)?.Key==constraint.Key;
            if(!same)continue;
            events.Add((recording.Start>start?recording.Start:start,true,job.Id));
            events.Add((recording.End<end?recording.End:end,false,job.Id));
        }
        var concurrent=new HashSet<string>(StringComparer.Ordinal);
        var conflicts=new HashSet<string>(StringComparer.Ordinal);
        // End events precede starts at the same instant. Back-to-back
        // recordings use one receiver slot.
        foreach(var item in events.OrderBy(item=>item.Time).ThenBy(item=>item.Start))
        {
            if(item.Start)concurrent.Add(item.Id);else concurrent.Remove(item.Id);
            if(concurrent.Count>=constraint.Limit)conflicts.UnionWith(concurrent);
        }
        return conflicts.Order(StringComparer.Ordinal).ToArray();
    }
}
