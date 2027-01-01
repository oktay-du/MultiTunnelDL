using System.Runtime.InteropServices;
using MultiTunnelDL.Core;

internal enum PictureLook { Neutral, Cinema, Shadows, Vivid, Monochrome, CinemaVivid }
internal enum VideoEffect { Adaptive, Native, NvidiaVsr, IntelVsr, NvidiaHdr, AmdFrc, Motion, LocalFrames, Dlss=16, DlssFg=32, DlssNr=128, Fsr=256, XeSS=512, Fsr4=1024, FsrFg=2048, XeFg=4096, Mfg3=8192, Mfg4=16384 }

internal sealed partial class TheaterPlayer
{
    // The VO's adapter can differ from the default GPU on hybrid notebooks.
    // Process only fixed renderer messages in memory. Never retain any mpv log text.
    [UnmanagedFunctionPointer(C)] private delegate int RequestMessages(nint ctx,[MarshalAs(Utf8)] string level);
    private readonly RequestMessages messages=Fn<RequestMessages>("request_log_messages");
    private string adapter="";
    private bool confirmed,processorFailed,shaderFailed;
    private VideoEffect bound;
    private int unconfirmedTicks;
    private string fallback="";
    internal bool Neural {get;set;}
    internal bool MotionBound=>bound==VideoEffect.Motion;
    internal double DisplayRate=>Number("display-fps");
    internal double SourceRate=>Number("container-fps");
    private int pairWidth,pairHeight;
    private double pairRate;
    internal PictureLook Look {get;set;}
    internal static string LookName(PictureLook look)=>look switch
    {
        PictureLook.Cinema=>I18n.Get("Cinema · warm colors", "24d77a80e8e7"),
        PictureLook.CinemaVivid=>I18n.Get("Cinema + Bright Colours", "216001ad2f02"),
        PictureLook.Shadows=>I18n.Get("Lightening dark areas", "12c5a425b6a8"),
        PictureLook.Vivid=>I18n.Get("Strong colours", "4072599e41d1"),
        PictureLook.Monochrome=>I18n.Get("Black and white", "317c9be7723a"),
        _=>"Neutral"
    };
    internal VideoEffect Effect {get;private set;}
    internal string AdapterName=>adapter switch{"10de"=>"NVIDIA","8086"=>"Intel","1002"=>"AMD","1414"=>"Software",_=>"Direct3D 11"};
    internal static string EffectName(VideoEffect effect)=>effect switch
    {
        VideoEffect.DlssNr|VideoEffect.Dlss|VideoEffect.DlssFg=>I18n.Get("NR + DLSS + Frame Generation", "b8b1c5c0c6bb"),
        VideoEffect.DlssNr=>"DLSS 5 Neural Rendering · Community",
        VideoEffect.Fsr4=>"AMD FSR 4",
        VideoEffect.Fsr=>"AMD FSR 3.1",
        VideoEffect.XeSS=>"Intel XeSS",
        VideoEffect.Dlss=>"NVIDIA DLSS Super Resolution",
        VideoEffect.DlssFg=>"NVIDIA DLSS Frame Generation · 2×",
        VideoEffect.Mfg3=>"NVIDIA Multi Frame Generation · 3×",
        VideoEffect.Mfg4=>"NVIDIA Multi Frame Generation · 4×",
        VideoEffect.FsrFg=>"AMD FSR Frame Generation · 2×",
        VideoEffect.XeFg=>"Intel Xe Frame Generation · 2×",
        _ when GpuEffect(effect)=>string.Join(" + ",new[]{
            effect.HasFlag(VideoEffect.DlssNr)?"Neural Rendering":null,
            (effect&Scalers)!=0?ScalerName(effect):null,
            (effect&Generators)!=0?EffectName(effect&Generators):null}.Where(x=>x!=null)),
        VideoEffect.NvidiaVsr=>"NVIDIA RTX Video Super Resolution",
        VideoEffect.IntelVsr=>"Intel Video Super Resolution",
        VideoEffect.NvidiaHdr=>"NVIDIA RTX Video HDR",
        VideoEffect.LocalFrames=>"Variable Zwischenbilder · CPU",
        VideoEffect.Motion=>"Zwischenbilder 2× · GPU",
        VideoEffect.AmdFrc=>"AMD AMF · Zwischenbilder 2×",
        VideoEffect.Native=>I18n.Get("Details without 2x scaling", "2c5b7f6e644d"),
        _=>I18n.Get("Automatic scaling", "385ad6e51d3f")
    };
    private static bool IsProcessor(VideoEffect value)=>value is not (VideoEffect.Adaptive or VideoEffect.Native);
    internal bool SupportsEffect(VideoEffect effect)
    {
        var (w,h)=Resolution;
        if(w<1 || h<1)return false;
        var gen=effect&Generators;
        if(gen!=0 && (((int)gen&((int)gen-1))!=0))return false;
        if(gen is VideoEffect.FsrFg or VideoEffect.XeFg or VideoEffect.Mfg3 or VideoEffect.Mfg4){
            var prefs=DesktopAppearance.Current;
            if(!prefs.WandBeyondHz && Factor(gen)*SourceRate>WandProfiles.MonitorHz(prefs,DisplayRate)+.15)return false;
        }
        if(GpuEffect(effect))return (effect&~(AllRtx|Scalers|Generators))==0 && (effect&Scalers) is (0 or VideoEffect.Dlss or VideoEffect.Fsr or VideoEffect.Fsr4 or VideoEffect.XeSS) && RtxSupport is {} caps && RtxFormat &&
            (caps.Device==null || caps.Device.Luid==PlaybackDevice?.Luid) &&
            (!effect.HasFlag(VideoEffect.Fsr4) || caps.Fsr4) &&
            (!effect.HasFlag(VideoEffect.DlssNr) || caps.Nr) &&
            (!effect.HasFlag(VideoEffect.Dlss) || caps.Sr) &&
            (!effect.HasFlag(VideoEffect.Fsr) || caps.Fsr) &&
            (!effect.HasFlag(VideoEffect.XeSS) || caps.Xess) &&
            (!effect.HasFlag(VideoEffect.FsrFg) || caps.AmdFg) &&
            (!effect.HasFlag(VideoEffect.XeFg) || caps.IntelFg) &&
            (!effect.HasFlag(VideoEffect.Mfg3) || caps.Mfg3 && caps.Fg) &&
            (!effect.HasFlag(VideoEffect.Mfg4) || caps.Mfg4 && caps.Fg) &&
            (!effect.HasFlag(VideoEffect.DlssFg) || caps.Fg);
        return effect switch
        {
            VideoEffect.LocalFrames=>RtxFormat,
            VideoEffect.NvidiaVsr=>adapter=="10de" && w<=1920 && h<=1080,
            VideoEffect.IntelVsr=>adapter=="8086" && w<=1920 && h<=1080,
            VideoEffect.NvidiaHdr=>adapter=="10de" && Value("video-params/gamma") is "bt.1886" or "srgb" or "gamma2.2" or "gamma2.4",
            VideoEffect.Motion=>w<=1920 && h<=1080 && w%2==0 && h%2==0 && SourceRate is >=10 and <double.PositiveInfinity &&
                Value("video-params/gamma") is not ("pq" or "hlg") && Number("video-params/rotate")==0 &&
                Math.Abs(Number("video-params/aspect")-(double)w/h)<0.005,
            VideoEffect.AmdFrc=>adapter=="1002",
            _=>true
        };
    }
    internal void ChooseEffect(VideoEffect value)
    {
        if(!SupportsEffect(value))throw new InvalidOperationException(I18n.Get("Not available for this image format or the current GPU.", "f9a7c6256ef8"));
        Effect=value;
        fallback="";
    }
    private void ObserveRenderer(nint data)
    {
        if(data==0)return;
        string prefix=Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(data))??"";
        bool vo=prefix.StartsWith("vo/",StringComparison.Ordinal);
        bool vf=bound==VideoEffect.Motion && prefix.Contains("lavfi",StringComparison.Ordinal) || prefix.Contains("d3d11vpp",StringComparison.Ordinal) || prefix.Contains("amf_frc",StringComparison.Ordinal);
        if(!vo && !vf && prefix!="vf")return;
        var line=Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(data,16))?.Trim()??"";
        int offset=line.StartsWith("Device ID: ",StringComparison.Ordinal)?11:
            line.StartsWith("Using device ",StringComparison.Ordinal)?13:0;
        if(vo && offset>0 && line.Length>offset+4 && line[offset+4]==':')
        {
            adapter=line.Substring(offset,4).ToLowerInvariant();
            if(!IsProcessor(bound))messages(handle,"warn");
        }
        int level=Marshal.ReadInt32(data,24);
        if(vo && level<=30 && (line.Contains("Failed to parse user shader",StringComparison.OrdinalIgnoreCase) ||
            line.Contains("Failed compiling shader",StringComparison.OrdinalIgnoreCase) ||
            line.Contains("User hook tried resizing",StringComparison.OrdinalIgnoreCase) ||
            line.Contains("Failed to compile shader",StringComparison.OrdinalIgnoreCase)))shaderFailed=true;
        if(!IsProcessor(bound) || !vf)return;
        if(level<=20 || line.Contains("Failed to enable",StringComparison.OrdinalIgnoreCase) ||
            line.Contains("VideoProcessorBlt failed",StringComparison.OrdinalIgnoreCase))processorFailed=true;
        if(line==(bound switch
        {
            VideoEffect.NvidiaVsr=>"NVIDIA RTX Super Resolution enabled.",
            VideoEffect.IntelVsr=>"Intel Video Super Resolution enabled.",
            VideoEffect.NvidiaHdr=>"NVIDIA RTX Video HDR enabled.",
            _=>null
        }))
        {
            confirmed=true;
            messages(handle,"warn");
        }
    }
    // This private, config-free player has no other vf filters. No user text is
    // interpolated into the filter graph. Corrected audio/subtitle delays survive.
    private void BindEffect(VideoEffect effect)
    {
        if(!IsProcessor(effect))effect=VideoEffect.Adaptive;
        if(effect==bound)return;
        DetachRtx(GpuEffect(effect) || effect==VideoEffect.LocalFrames);
        if(effect==VideoEffect.Motion)
        {
            (pairWidth,pairHeight)=Resolution;
            pairRate=SourceRate;
        }
        var chain=effect switch
        {
            VideoEffect.NvidiaVsr=>"@mtdl:d3d11vpp=scale=2:scaling-mode=nvidia",
            VideoEffect.IntelVsr=>"@mtdl:d3d11vpp=scale=2:scaling-mode=intel",
            VideoEffect.NvidiaHdr=>"@mtdl:d3d11vpp=nvidia-true-hdr=yes",
            // Both inputs retain their absolute time base. After doubling the
            // cadence, shift the second stream back one tick to form (A,A),
            // (A,B), (B,B) ... 2x-wide transport frames. The GPU unpacks them.
            VideoEffect.Motion=>"@mtdl:lavfi=[fps=fps="+(2*pairRate).ToString("0.######",System.Globalization.CultureInfo.InvariantCulture)+
                ",split=2[a][b];[b]trim=start_frame=1,setpts=PTS-1[c];[a][c]hstack=inputs=2:shortest=1,setsar=1/2]",
            VideoEffect.AmdFrc=>"@upload:format=d3d11,@mtdl:amf_frc=profile=auto:mv-search=performance:future-frame=no:fallback=yes",
            _=>""
        };
        messages(handle,chain.Length>0?"v":"warn");
        Apply("vf",chain);
        if(GpuEffect(effect) || effect==VideoEffect.LocalFrames)rtx=new RtxStream(this,effect);
        bound=effect;
        confirmed=processorFailed=false;
        unconfirmedTicks=0;
    }
    internal string? CheckEffects(AiPreferences prefs)
    {
        if(!Enhanced || lightFilter)return null;
        if(shaderFailed)
        {
            Enhance(false,prefs);
            return I18n.Get("The image filter could not be loaded. Original image active.", "2509d2fdb341");
        }
        if(!IsProcessor(bound))return null;
        bool playing=!Flag("pause") && !Flag("paused-for-cache") && !Flag("seeking");
        if(rtx is {} stream)
        {
            confirmed=stream.Rendered>0;
            if(!stream.Failed && SupportsEffect(bound))
            {
                if(!DesktopAppearance.Current.WandSync)CorrectAudio(0);
                else if(confirmed && Math.Abs(stream.Delay-correction)>=4)CorrectAudio(stream.Delay);
                return null;
            }
            if(stream.UsingD3D12VA && stream.Failed && SupportsEffect(bound)){
                if(Environment.GetEnvironmentVariable("MTDL_D3D12VA_TEST")=="1")Console.Error.WriteLine("Decoder diagnostic "+stream.Failure);
                d3d12DecoderUnavailable=true;
                BindEffect(VideoEffect.Adaptive);
                Enhance(true,prefs,Comparing);
                return I18n.Get("DX12 output active · Decoder uses the compatible path.", "e6a6ba499fbb");
            }
            if(stream.DirectDx12 && stream.Failed && SupportsEffect(bound)){
                dx12OutputUnavailable=true;
                BindEffect(VideoEffect.Adaptive);
                Enhance(true,prefs,Comparing);
                return I18n.Get("DX12 output could not be continued · previous video output active.", "b177b835cf78");
            }
            if((bound&(VideoEffect.FsrFg|VideoEffect.XeFg|VideoEffect.Mfg3|VideoEffect.Mfg4))!=0){
                var rest=bound&~Generators;
                Effect=rest!=0 && SupportsEffect(rest)?rest:VideoEffect.Native;
                Enhance(true,prefs);
                return (I18n.Get("Native intermediate images not available ·", "c281736366cc") + " ")+EffectName(Effect)+" aktiv";
            }
            if(bound.HasFlag(VideoEffect.Fsr4) && Preset!=WandPreset.None && SupportsEffect(VideoEffect.Fsr))
            {
                // A working probe may still fail at the movie's render size.
                // Fall back once, keeping the user's filters and timings.
                Effect=(bound&~Scalers)|VideoEffect.Fsr;
                Enhance(true,prefs);
                return I18n.Get("FSR 4 not available for this video · AMD FSR 3.1 active", "3e8843a97b3c");
            }
            if(stream.Overloaded && bound.HasFlag(VideoEffect.DlssNr) && bound!=VideoEffect.DlssNr &&
               SupportsEffect(VideoEffect.DlssNr))
            {
                Preset=WandPreset.None;
                Effect=VideoEffect.DlssNr;
                Enhance(true,prefs);
                return I18n.Get("High graphics load · Neural rendering and image filters remain selected.", "94b730c50144");
            }
            processorFailed=true;
        }
        if(MotionBound)
        {
            if(Resolution!=(pairWidth,pairHeight) || Math.Abs(SourceRate-pairRate)>0.2)processorFailed=true;
            if(!confirmed && Number("video-out-params/w")==pairWidth*2 && Number("estimated-vf-fps")>=1.78*pairRate)
            {
                confirmed=true;
                messages(handle,"warn");
            }
        }
        if(!confirmed && bound==VideoEffect.AmdFrc && Number("container-fps") is >0 and var fps &&
            Number("estimated-vf-fps")>=1.8*fps)
        {
            confirmed=true;
            messages(handle,"warn");
        }
        if(playing && !confirmed)unconfirmedTicks++;
        if(!processorFailed && unconfirmedTicks<7 && SupportsEffect(bound))return null;
        var old=bound;
        Preset=WandPreset.None;
        Effect=VideoEffect.Native;
        Enhance(true,prefs,Comparing);
        fallback=EffectName(old)+(" " + I18n.Get("not available · Detailed filter active", "1dee1364d56b"));
        return fallback;
    }
    internal string EffectInfo()
    {
        if(!Enhanced || lightFilter)return AdapterName;
        if(rtx!=null)return (Preset==WandPreset.None?"":WandProfiles.Title(Preset)+" · ")+EffectName(bound)+" · "+rtx.Status;
        if(fallback.Length>0)return fallback;
        if(!IsProcessor(bound))return AdapterName+" · "+EffectName(Effect);
        string status=confirmed?(bound is VideoEffect.AmdFrc or VideoEffect.Motion?I18n.Get("Increased frame rate", "0470269e475f"):I18n.Get("Driver confirmed", "a034b19c482d")):I18n.Get("Confirmation pending", "37e6cdacfc9a");
        return EffectName(bound)+" · "+status;
    }
    internal string MotionInfo()
    {
        var fps=Number("container-fps");
        var output=Number("estimated-vf-fps");
        var hz=Number("display-fps");
        string rates=fps>0?$"{fps:0.##} fps":"";
        if(output>0 && bound is (VideoEffect.AmdFrc or VideoEffect.Motion))rates+=$" → {output:0.##} fps";
        if(rtx is {FramesPerSecond:>0} stream)rates+=$" · {stream.FramesPerSecond} {I18n.Get("Give pictures/s", "c8f6252c2582")}";
        if(hz>0)rates+=$" · {hz:0.##} Hz";
        if(Flag("interpolation"))rates+=Flag("display-sync-active")?(" " + I18n.Get("· Display sync active", "627b61454edf")):(" " + I18n.Get("· Smoothing selected", "a10b3dda69dd"));
        return rates.Trim(' ','·');
    }
}
