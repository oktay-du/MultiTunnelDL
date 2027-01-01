using System.Globalization;

namespace MultiTunnelDL.Core;

public sealed record TvDescriptionMixSettings(int MainPercent=72,int DescriptionPercent=100,int DescriptionPan=0,int DuckPercent=0)
{
    internal TvDescriptionMixSettings Validate()
    {
        if(MainPercent is <0 or >150||DescriptionPercent is <0 or >200||DescriptionPan is < -100 or >100||DuckPercent is <0 or >100)
            throw new FormatException(I18n.Diagnostic("Audio description: Select main tone 0-150 %, description 0-200%, balance −100 to +100 and lowering 0-100%.", "ffd771aff5e3"));
        return this;
    }
}

internal static class TvDescriptionMix
{
    internal static TvDescriptionMixSettings Snapshot()
    {
        if(LocalUsers.Locked)return new();
        try{return TvLibrary.Preferences().EffectiveDescriptionMix.Validate();}
        catch(IOException)when(LocalUsers.Locked){return new();}
    }
    // Labels come from a validated local track ID or a fixed FFmpeg input.
    // All user parameters are bounded numbers, never arbitrary filter syntax.
    internal static string Graph(string main,string description,string output,TvDescriptionMixSettings settings,
        int relativeDelay=0,bool resetTimestamps=true,int? ordinal=null,bool alignToZero=false)
    {
        settings.Validate();
        if(relativeDelay is < -80 or >80)throw new FormatException(I18n.Diagnostic("Audio description is outside the time limit.", "1f6ec9392283"));
        static string Decimal(double value)=>value.ToString("0.######",CultureInfo.InvariantCulture);
        string Leg(string source,int delay,int level,string label,string pan="")=>
            $"[{source}]aresample=48000:async=1"+(alignToZero?":first_pts=0":"")+",aformat=sample_fmts=fltp:channel_layouts=stereo"+
            (resetTimestamps?",asetpts=PTS-STARTPTS":"")+(delay==0?"":$",adelay={delay.ToString(CultureInfo.InvariantCulture)}:all=1")+
            $",volume={Decimal(level/100d)}"+pan+$"[{label}]";
        double angle=(settings.DescriptionPan+100)/200d*(Math.PI/2);
        string balance=settings.DescriptionPan==0?"":$@",pan=stereo|c0={Decimal(Math.Cos(angle)*Math.Sqrt(2))}*c0|c1={Decimal(Math.Sin(angle)*Math.Sqrt(2))}*c1";
        string suffix=ordinal?.ToString(CultureInfo.InvariantCulture)??"",baseLabel="main"+suffix,descriptionLabel="description"+suffix;
        string graph=Leg(main,Math.Max(0,-relativeDelay),settings.MainPercent,baseLabel)+";"+
            Leg(description,Math.Max(0,relativeDelay),settings.DescriptionPercent,descriptionLabel,balance);
        string mixMain=baseLabel,mixDescription=descriptionLabel;
        if(settings.DuckPercent>0)
        {
            string trigger="trigger"+suffix,voice="voice"+suffix,ducked="ducked"+suffix;
            graph+=$";[{descriptionLabel}]asplit=2[{trigger}][{voice}];[{baseLabel}][{trigger}]sidechaincompress=threshold=0.025:ratio=8:attack=35:release=350:link=maximum:detection=rms:mix="+
                Decimal(settings.DuckPercent/100d)+$"[{ducked}]";
            mixMain=ducked;mixDescription=voice;
        }
        return graph+$";[{mixMain}][{mixDescription}]amix=inputs=2:duration=first:dropout_transition=0:normalize=0,alimiter=limit=0.95:latency=1[{output}]";
    }
}
