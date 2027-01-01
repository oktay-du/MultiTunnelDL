using System.Net;

namespace MultiTunnelDL.Core;

internal sealed record TvProviderLimit(string Name,int Capacity);
internal sealed record TvReceptionCapacity(string Key,int Limit,string Name);
public sealed record BroadcastCapacityChange(string? Source=null,string? Tuner=null,string? Provider=null,int? Capacity=null,
    string? Revision=null,bool Confirm=false);
public sealed record BroadcastCapacityReview(string Revision,string? Source,string? Tuner,string? Provider,int Capacity,
    string[] AffectedSources,int? RequestedCapacity=null,string? RequestedProvider=null);

public static partial class TvLibrary
{
    internal static TvReceptionCapacity? ProviderCapacity(TvConfig config,string source)
    {
        if(!config.RecordingProviders.TryGetValue(source,out string? group) ||
            !config.RecordingProviderLimits.TryGetValue(group,out var limit) || limit.Capacity is <1 or >32)return null;
        return new("provider:"+Storage.Root+"|"+group,limit.Capacity,limit.Name);
    }
    internal static TvReceptionCapacity? ProviderCapacity(string source)
    {
        lock(Gate)return ProviderCapacity(Read(),source);
    }
    internal static int TunerCapacity(TvConfig config,string address)=>Math.Clamp(config.RecordingTunerLimits.GetValueOrDefault(address,1),1,32);
    internal static int TunerCapacity(IPAddress address)
    {
        lock(Gate)return TunerCapacity(Read(),address.ToString());
    }
    public static BroadcastCapacityReview ReviewCapacity(BroadcastCapacityChange change)
    {
        lock(Gate)return ReviewCapacity(Read(),change);
    }
    private static BroadcastCapacityReview ReviewCapacity(TvConfig config,BroadcastCapacityChange change)
    {
        bool tuner=change.Tuner!=null;
        if(tuner==(change.Source!=null))throw new FormatException(I18n.Diagnostic("Select exactly a station list or a home network tuner.", "54d6c345101c"));
        var allowed=change.Capacity;
        if(allowed is <0 or >32 || tuner && allowed==0)throw new FormatException(I18n.Diagnostic("The reception capacity shall be between 1 and 32.", "91c1d240b1b6"));
        if(tuner)
        {
            if(!IPAddress.TryParse(change.Tuner,out var address) || !TunerConfig.PrivateAddress(address) || change.Provider!=null)
                throw new FormatException(I18n.Diagnostic("Select a stored private tuner IP.", "539ba873d6cc"));
            string key=address.ToString();
            // Only devices already present in a locally imported tuner list
            // or explicitly configured RTSP/multicast source are editable.
            var sources=config.Added.Values.Where(item=>item.Tuner && TunerDevices(item).Contains(key)).Select(item=>item.Id)
                .Order(StringComparer.Ordinal).ToArray();
            if(sources.Length==0)throw new FormatException(I18n.Diagnostic("This home network tuner is not associated with a stored station list.", "b27e64e0a456"));
            int current=TunerCapacity(config,key);
            string revision=RuleRevision(new{Profile=Storage.Root,Tuner=key,Current=current,Requested=allowed,Sources=sources});
            return new(revision,null,key,null,current,sources,allowed,null);
        }
        var source=Resolve(config,change.Source!);
        if(source.Kind=="EPG" || source.Tuner)throw new FormatException(I18n.Diagnostic("Select a public TV or radio list.", "67909727160a"));
        var old=ProviderCapacity(config,source.Id);
        string? provider=null;
        if(allowed>0)
        {
            provider=Title(change.Provider,80);
            if(provider.Length==0)provider=old?.Name??source.Publisher;
            if(string.IsNullOrWhiteSpace(provider))provider=source.Name;
            if(provider.Length>80)provider=provider[..80];
        }
        string? group=provider==null?config.RecordingProviders.GetValueOrDefault(source.Id):ProviderGroup(provider);
        var affected=config.RecordingProviders.Where(pair=>pair.Value==group).Select(pair=>pair.Key)
            .Append(source.Id).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        int capacity=old?.Limit??0;
        string revisionSource=RuleRevision(new{Profile=Storage.Root,source.Id,Current=old,Requested=allowed,Provider=provider,
            Target=group==null?null:config.RecordingProviderLimits.GetValueOrDefault(group),Sources=affected});
        return new(revisionSource,source.Id,null,old?.Name,capacity,affected,allowed,provider);
    }
    internal static BroadcastCapacityReview SaveCapacity(BroadcastCapacityChange change)
    {
        lock(Gate)
        {
            var config=Read();
            var review=ReviewCapacity(config,change);
            if(!change.Confirm || change.Revision!=review.Revision || review.RequestedCapacity==null)
                throw new FormatException(I18n.Diagnostic("Check and confirm the changed reception capacity again.", "d8301bd1683f"));
            int capacity=review.RequestedCapacity.Value;
            if(review.Tuner is {} tuner)
            {
                if(capacity==1)config.RecordingTunerLimits.Remove(tuner);
                else config.RecordingTunerLimits[tuner]=capacity;
            }
            else
            {
                string source=review.Source!;
                if(capacity==0)config.RecordingProviders.Remove(source);
                else
                {
                    string key=ProviderGroup(review.RequestedProvider!);
                    config.RecordingProviders[source]=key;
                    config.RecordingProviderLimits[key]=new(review.RequestedProvider!,capacity);
                }
                foreach(var unused in config.RecordingProviderLimits.Keys.Where(key=>!config.RecordingProviders.ContainsValue(key)).ToArray())
                    config.RecordingProviderLimits.Remove(unused);
            }
            Save(config);
            return ReviewCapacity(config,new(review.Source,review.Tuner));
        }
    }
    private static string ProviderGroup(string name)=>Hash(name.Trim().ToUpperInvariant());
    internal static string[] TunerDevices(string source)
    {
        lock(Gate)return TunerDevices(Resolve(Read(),source));
    }
    private static string[] TunerDevices(TvDefinition source)
    {
        if(!source.Tuner)return [];
        var snapshot=CachedBroadcast(Storage.Root,source.Id);
        var devices=new HashSet<string>(StringComparer.Ordinal);
        foreach(var line in snapshot?.Stations??[])
        {
            try
            {
                var device=source.MulticastInterface!=null && source.MulticastSender!=null && line.Protocol is ("UDP" or "RTP")?
                    TunerConfig.ParseMulticast(line.Url,source.MulticastInterface,source.MulticastSender).Device:
                    TunerConfig.Parse(line.Url).Endpoint.Address;
                devices.Add(device.ToString());
            }
            catch(Exception error) when(error is FormatException or IOException or UnauthorizedAccessException){}
        }
        return devices.ToArray();
    }
}

public sealed partial class Engine
{
    public BroadcastCapacityReview ChangeBroadcastCapacity(BroadcastCapacityChange change)
    {
        lock(gate)return TvLibrary.SaveCapacity(change);
    }
}
