namespace MultiTunnelDL.Core;

internal sealed record TvReceptionPreference(int Priority,bool Automatic);
public sealed record TvReceptionView(string Source,string Station,string Name,string Family,
    int Priority,bool Automatic,string Revision);
public sealed record TvReceptionChange(string Source,string Station,int Priority=0,bool Automatic=true,
    string? Revision=null,bool Confirm=false);

public static partial class TvLibrary
{
    private static TvReceptionView ReviewReception(TvConfig config,string source,string id)
    {
        var line=Station(source,id);
        var preference=config.ReceptionPreferences.GetValueOrDefault(id)??new TvReceptionPreference(0,true);
        string family=config.StationFamilies.GetValueOrDefault(id)??line.FamilyIdentity??
            DefaultFamily(line.Name,line.GuideKey,id,line.Radio);
        string revision=RuleRevision(new{Profile=Storage.Root,Source=source,Line=line,Family=family,Preference=preference});
        return new(source,id,line.Name,family,preference.Priority,preference.Automatic,revision);
    }

    public static TvReceptionView Reception(string source,string station)
    {
        lock(Gate)return ReviewReception(Read(),source,station);
    }

    public static TvReceptionView SaveReception(TvReceptionChange change)
    {
        lock(Gate)
        {
            var config=Read();
            var current=ReviewReception(config,change.Source,change.Station);
            if(!change.Confirm||change.Revision!=current.Revision)
                throw new FormatException(I18n.Diagnostic("Re-select the sender source and confirm the change.", "12d52bbca48e"));
            if(change.Priority is <-10 or >10)
                throw new FormatException(I18n.Diagnostic("Select the reception priority between -10 and 10.", "a3a52f9ccb98"));
            if(change.Automatic&&change.Priority==0)config.ReceptionPreferences.Remove(change.Station);
            else config.ReceptionPreferences[change.Station]=new(change.Priority,change.Automatic);
            Save(config);
            return ReviewReception(config,change.Source,change.Station);
        }
    }
}
