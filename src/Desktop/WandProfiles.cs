// Keep indices 0/1 compatible with existing settings.
internal enum WandPreset { None, Live50, Cinema24, Video }
internal static class WandProfiles
{
    internal static readonly string[] Names=[I18n.Get("Automatic · Live TV and Film", "d1fac5e8065a"),"Benutzerdefiniert",I18n.Get("Cinema", "6e16ea985bbe"),I18n.Get("Cinema liquid", "33f953837787"),"Sport","Live-TV",I18n.Get("Maximum quality", "5958125627f6"),I18n.Get("Maximum liquid", "1db827d713b1"),I18n.Get("Energy saving", "0f068b08bab9")];
    internal static int Profile(DesktopAppearance s)=>s.RtxProfile is >=0 and <=8?s.RtxProfile:1;

    internal static WandPreset Match(bool live,int width,int height,double fps)
    {
        if(width<160 || height<90 || width>1920 || height>1080 || !double.IsFinite(fps) || fps<10 || fps>120)return WandPreset.None;
        if(live && width==1920 && height==1080 && Math.Abs(fps-50)<0.1)return WandPreset.Live50;
        if(Math.Abs(fps-24)<0.05)return WandPreset.Cinema24;
        return WandPreset.Video;
    }

    internal static string Title(WandPreset preset)=>preset switch{
        WandPreset.Live50=>"Live-TV",WandPreset.Cinema24=>"Film",WandPreset.Video=>"Video",_=>""
    };

    internal static VideoEffect Select(WandPreset preset,VideoRtx.Capabilities caps)
    {
        if(preset==WandPreset.None)return VideoEffect.Adaptive;
        // Keep the measured XeSS profile on RTX 40. Older RTX cards
        // use DLSS with local interpolation when NGX lacks FG. On RTX 50
        // prefer DLSS. Do not infer actual feature support from model names.
        var device=caps.Device;
        var scaler=device is {Amd:true} && caps.Fsr4?VideoEffect.Fsr4:
            device is {Amd:true} && caps.Fsr?VideoEffect.Fsr:
            device is {Nvidia:true} && caps.Sr && device.RtxSeries!=40?VideoEffect.Dlss:
            caps.Xess?VideoEffect.XeSS:caps.Fsr?VideoEffect.Fsr:
            caps.Sr?VideoEffect.Dlss:VideoEffect.Adaptive;
        if(scaler==VideoEffect.Adaptive)return scaler;
        return Stack(scaler,caps);
    }
    internal static VideoEffect Stack(VideoEffect scaler,VideoRtx.Capabilities? caps)
    {
        if(caps==null || caps.Device is {Nvidia:false})return scaler;
        if(caps.Fg)scaler|=VideoEffect.DlssFg;
        if(caps.Nr)scaler|=VideoEffect.DlssNr;
        return scaler;
    }

    internal static VideoEffect NativeRate(VideoEffect stack, VideoRtx.Capabilities caps, double fps, double target)
    {
        if(fps<1 || stack==VideoEffect.Adaptive || stack==VideoEffect.LocalFrames)return stack;
        var best=stack&~TheaterPlayer.Generators;
        // MFG 3× and 4× are available as explicit effect choices only.
        if(!caps.Fg && Math.Abs(target-2*fps)<.15){
            if(caps.Device is {Intel:true} && caps.IntelFg)return best|VideoEffect.XeFg;
            if(caps.AmdFg)return best|VideoEffect.FsrFg;
            if(caps.IntelFg)return best|VideoEffect.XeFg;
        }
        return stack;
    }
    internal static double MonitorHz(DesktopAppearance s,double reported)
        =>s.WandDetectHz && reported is >=20 and <=1000 ? reported : Math.Clamp(s.WandMonitorHz,24,500);

    // Do not quantize 23.976 to 24 or accumulate fractional drift at 59.94 Hz.
    internal static double Rate(DesktopAppearance s,double fps,double reported)
    {
        if(!double.IsFinite(fps) || fps<1)return 0;
        double hz=MonitorHz(s,reported);
        int profile=Profile(s);
        double target=2*fps;
        if(profile==1 && s.WandTarget>0)target=s.WandTarget;
        else if(profile==8)target=fps;
        else if(profile==7)target=hz;
        else if(profile==2)target=fps<35?2*fps:fps;
        else if(profile==6)target=fps;
        else if(profile==4)target=Math.Min(hz,Math.Max(3*fps,100));
        else if(s.WandMatchHz && profile!=0 && profile!=1){
            if(hz<85)target=hz;
            else if(profile==3 || fps<35){
                // At 144 Hz use every second refresh, at 120 Hz every second as well.
                target=hz/Math.Max(1,Math.Round(hz/68));
                if(Math.Abs(target-3*fps)<.15)target=3*fps;
            }
            else if(Math.Abs(hz-2*fps)<0.3)target=2*fps;
        }
        if(!s.WandBeyondHz)target=Math.Min(hz,target);
        // Never discard source frames here. The compositor handles a slower screen.
        return Math.Clamp(target,fps,Math.Min(500,6*fps));
    }

    internal static DesktopAppearance Resolve(DesktopAppearance saved,WandPreset preset)
    {
        int profile=Profile(saved);
        if(profile==1 || preset==WandPreset.None)return saved;
        bool quality=profile switch{2 or 3 or 6=>true,4 or 5 or 7 or 8=>false,_=>preset!=WandPreset.Live50};
        return saved with{
            RtxOutput=preset==WandPreset.Video?0:2, RtxStride=1, DlssQuality=quality, NrQuality=0,
            RtxNrModel=2, RtxFgLite=true, PredictMotion=saved.PredictMotion
        };
    }
}

// Hysteresis uses cost per incoming frame, not the interval between outputs.
internal sealed class WandQuality
{
    int pressure,reserve,cooldown;
    internal int Level {get;private set;}
    internal void Reset(bool quality){
        Level=quality?0:1;pressure=reserve=0;cooldown=36;
    }
    internal bool Observe(double load,bool missed,bool raise,bool reduce)
    {
        if(cooldown>0){cooldown--;return false;}
        pressure=Math.Clamp(pressure+(missed || load>1.01?2:-1),0,48);
        reserve=!missed && load<.66?reserve+1:0;
        if(reduce && pressure>=36 && Level<3)Level++;
        else if(raise && reserve>=200 && Level>0)Level--;
        else return false;
        pressure=reserve=0;cooldown=120;
        return true;
    }
}
