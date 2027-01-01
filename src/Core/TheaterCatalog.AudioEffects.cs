using System.Globalization;

namespace MultiTunnelDL.Core;

public sealed record MediaAudioEffects(bool Enabled=false,int[]? Bands=null,int PreampDb=0,
    string Dynamics="off",bool Limiter=true,string ReplayGain="no",string Channels="original",int Balance=0)
{
    public static int[] Frequencies=>[31,62,125,250,500,1000,2000,4000,8000,16000];
    internal bool Valid=>(Bands==null||Bands.Length==10&&Bands.All(value=>value is >=-12 and <=12))&&
        PreampDb is >=-18 and <=6&&Dynamics is ("off" or "night" or "speech")&&
        ReplayGain is ("no" or "track" or "album")&&Channels is ("original" or "stereo" or "mono")&&
        Balance is >=-100 and <=100&&(Channels!="mono"||Balance==0);
    internal int[] BandValues()=>Bands?.ToArray()??new int[10];
    internal static string Context(string? type)=>type switch
    {
        "music"=>"music","audiobook" or "podcast" or "speech"=>"speech","radio"=>"radio",_=>"video"
    };
    internal static string[] Contexts=>["video","music","speech","radio"];

    // Only numeric values and fixed, local filters are ever accepted by the player.
    internal string Graph()
    {
        if(!Valid)throw new FormatException(I18n.Diagnostic("Invalid sound filter settings.", "6248ee08fd2e"));
        if(!Enabled)return "";
        var chain=new List<string>();
        var gains=BandValues();
        if(PreampDb!=0)chain.Add("volume="+PreampDb.ToString(CultureInfo.InvariantCulture)+"dB");
        if(gains.Any(gain=>gain!=0))
        {
            chain.Add("aresample=48000");
            var frequencies=Frequencies;
            for(int i=0;i<gains.Length;i++)
            {
                if(gains[i]==0)continue;
                chain.Add($"equalizer=f={frequencies[i]}:t=o:w=1:g={gains[i]}");
            }
        }
        if(Dynamics=="night")
            chain.Add("acompressor=threshold=0.10:ratio=4:attack=12:release=220:knee=2.5:makeup=1.4:link=maximum:detection=rms");
        if(Dynamics=="speech")
        {
            chain.Add("highpass=f=80");
            chain.Add("equalizer=f=2500:t=o:w=2:g=2");
            chain.Add("acompressor=threshold=0.16:ratio=2.5:attack=15:release=180:knee=2.5:makeup=1.2");
        }
        if(Channels=="mono")chain.Add("aformat=channel_layouts=mono");
        else if(Channels=="stereo"||Balance!=0)chain.Add("aformat=channel_layouts=stereo");
        if(Balance!=0)
        {
            string left=(Balance>0?1-Balance/100d:1).ToString("0.00",CultureInfo.InvariantCulture);
            string right=(Balance<0?1+Balance/100d:1).ToString("0.00",CultureInfo.InvariantCulture);
            chain.Add($"pan=stereo|FL={left}*FL|FR={right}*FR");
        }
        if(Limiter)chain.Add("alimiter=limit=0.891:attack=5:release=75:level=0:latency=1");
        if(chain.Count==0)return "";
        chain.Insert(0,"aformat=sample_fmts=fltp");
        return "lavfi=graph=["+string.Join(",",chain)+"]";
    }
}

public sealed record MediaAudioEffectsView(string Context,MediaAudioEffects Options,string Revision);
public sealed record MediaAudioEffectsChange(string Context,MediaAudioEffects Options,string Revision,bool Confirm=false);

internal static partial class TheaterCatalog
{
    internal static MediaAudioEffectsView AudioEffects(string context)
    {
        if(!MediaAudioEffects.Contexts.Contains(context,StringComparer.Ordinal))throw new FormatException("Unknown sound profile.");
        lock(Gate)
        {
            var options=Read().AudioEffects.GetValueOrDefault(context);
            if(options?.Valid!=true)options=new();
            options=options with{Bands=options.BandValues()};
            return new(context,options,MetadataRevision(new{Profile=Storage.Root,Context=context,Options=options}));
        }
    }
    internal static MediaAudioEffectsView SaveAudioEffects(MediaAudioEffectsChange change)
    {
        lock(Gate)
        {
            var current=AudioEffects(change.Context);
            if(!change.Confirm||change.Options?.Valid!=true||change.Revision!=current.Revision)
                throw new FormatException(I18n.Diagnostic("Re-view and confirm the valid sound filter settings.", "f41563a1c3f5"));
            var data=Read();
            data.AudioEffects[change.Context]=change.Options with{Bands=change.Options.BandValues()};
            Save(data);
            return AudioEffects(change.Context);
        }
    }
}

public sealed partial class Engine
{
    public static MediaAudioEffectsView MediaAudioPreferences(string context)=>TheaterCatalog.AudioEffects(context);
    public static MediaAudioEffectsView ChangeMediaAudioPreferences(MediaAudioEffectsChange change)=>TheaterCatalog.SaveAudioEffects(change);
}
