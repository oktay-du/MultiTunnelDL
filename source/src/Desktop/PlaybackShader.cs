using MultiTunnelDL.Core;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

internal static partial class PlaybackShader
{
    // The four sub-pixel filters are shared with the signed still-image model.
    // Evaluate in the player's main RGB pass before display scaling. Noise
    // suppression uses only the current frame so it can't leave motion trails.
    private static string Generate(AiPreferences preferences,bool compare,bool native,PictureLook look,bool neural,int motionWidth,VideoTone? tone=null)
    {
        AiPreferences.RequireLocal();
        var w=ModelTrust.VisionWeights();
        string Number(double v)=>v.ToString("0.0#########",CultureInfo.InvariantCulture);
        // Evaluate on each frame, including after a resize or a live variant change.
        // NATIVE_CROPPED stays stable between MAIN and PREOUTPUT. Reconstruct 2x
        // before scaling, or refine the actual visible pixels after resizing, so
        // a 4K stream keeps its detail enhancement even in a small TV window.
        string twice="NATIVE_CROPPED.w 1921 < NATIVE_CROPPED.h 1081 < *";
        if(!preferences.VideoSupersample)twice+=" OUTPUT.w NATIVE_CROPPED.w > OUTPUT.h NATIVE_CROPPED.h > + *";
        if(native)twice="0";
        string strength=Number(Math.Clamp(preferences.VideoStrength,25,100)/100.0);
        // Inline on the final RGB value in either branch. Keep highlights above
        // SDR white intact and leave the comparison half completely ungraded.
        string Grade(string rgb)=>look switch
        {
            PictureLook.CinemaVivid=>$"max(vec3(0.0),mix(vec3(dot({rgb},vec3(0.2126,0.7152,0.0722))),{rgb},1.22))*vec3(1.035,1.0,0.94)",
            PictureLook.Cinema=>$"({rgb}*vec3(1.035,1.0,0.94))",
            PictureLook.Shadows=>$"({rgb}+0.22*max({rgb},vec3(0.0))*max(vec3(1.0)-{rgb},vec3(0.0)))",
            PictureLook.Vivid=>$"max(vec3(0.0),mix(vec3(dot({rgb},vec3(0.2126,0.7152,0.0722))),{rgb},1.22))",
            PictureLook.Monochrome=>$"vec3(dot({rgb},vec3(0.2126,0.7152,0.0722)))",
            _=>rgb
        };
        string split=compare?"""
                if (HOOKED_pos.x < 0.5) return raw;
                if (HOOKED_pos.x < 0.5 + 1.0/max(target_size.x,1.0)) return vec4(1.0,1.0,1.0,raw.a);
            """:"";
        var text=new StringBuilder($$"""
            //!HOOK PREOUTPUT
            //!BIND HOOKED
            //!DESC MTDL detail
            //!WHEN {{twice}} !
            vec4 hook() {
                vec4 raw=HOOKED_tex(HOOKED_pos);
                {{split}}
                vec3 c=raw.rgb;
                vec3 n=HOOKED_texOff(vec2(0.0,-1.0)).rgb;
                vec3 s=HOOKED_texOff(vec2(0.0,1.0)).rgb;
                vec3 e=HOOKED_texOff(vec2(1.0,0.0)).rgb;
                vec3 w=HOOKED_texOff(vec2(-1.0,0.0)).rgb;
                vec3 lo=min(c,min(min(n,s),min(w,e)));
                vec3 hi=max(c,max(max(n,s),max(w,e)));
                vec3 mean4=(n+s+w+e)*0.25;
                const vec3 luma=vec3(0.2126,0.7152,0.0722);
                float contrast=dot(hi-lo,luma);
                float gate=smoothstep(0.025,0.14,contrast);
                // Sharpen luminance on edges, soften only nearly uniform surfaces.
                float detail=clamp(dot(c-mean4,luma),-0.07,0.07);
                vec3 estimate=c+vec3(0.65*gate*detail);
                {{(preferences.VideoDenoise?"estimate+=0.48*(1.0-gate)*(mean4-c);":"")}}
                vec3 filtered=mix(c,clamp(estimate,lo,hi),{{strength}});
                return vec4({{Grade("filtered")}},raw.a);
            }

            //!HOOK MAIN
            //!BIND HOOKED
            //!DESC MTDL 2x
            //!WIDTH HOOKED.w 2 *
            //!HEIGHT HOOKED.h 2 *
            //!WHEN {{twice}}
            vec4 hook() {
                vec4 raw=HOOKED_tex(HOOKED_pos);
                {{split}}
                vec2 pixel=HOOKED_pos*HOOKED_size;
                vec2 quadrant=step(vec2(0.5),fract(pixel));
                vec2 origin=(floor(pixel)+vec2(0.5))*HOOKED_pt;
                vec3 center=HOOKED_tex(origin).rgb;
                vec3 estimate=vec3(0.0);
                vec3 clean=vec3(0.0);
                float total=0.0;
                vec3 low=center, high=center;

            """);
        for(int k=0;k<9;k++)
        {
            var weights=string.Join(",",Enumerable.Range(0,4).Select(i=>Number(w[i*9+k])));
            text.AppendLine($$"""
                    {
                        vec3 s=HOOKED_tex(origin+vec2({{k%3-1}}.0,{{k/3-1}}.0)*HOOKED_pt).rgb;
                        vec4 mul=vec4({{weights}});
                        vec2 row=mix(mul.xz,mul.yw,quadrant.x);
                        estimate+=mix(row.x,row.y,quadrant.y)*s;
                        low=min(low,s);
                        high=max(high,s);
                """);
            if(preferences.VideoDenoise)
                text.AppendLine("        float edge=1.0/(1.0+dot(s-center,s-center)*175.0); clean+=s*edge; total+=edge;");
            text.AppendLine("    }");
        }
        if(preferences.VideoDenoise)text.AppendLine("    estimate+=0.45*(clean/max(total,0.0001)-center);");
        text.AppendLine($"    vec3 filtered=mix(raw.rgb,clamp(estimate,low,high),{strength});");
        text.AppendLine($"    return vec4({Grade("filtered")},raw.a);");
        text.AppendLine("}");
        if(neural)text.Append(NeuralPass(strength,split));
        if(tone!=null)text.Append(tone.Shader(split));
        if(motionWidth>0)text.Insert(0,MotionPass(motionWidth));
        return text.ToString();
    }

    internal static string Prepare(AiPreferences prefs,bool compare,bool native,PictureLook look,bool neural,int motionWidth,VideoTone? tone=null)
    {
        var bytes=Encoding.UTF8.GetBytes(Generate(prefs,compare,native,look,neural,motionWidth,tone));
        string path=Path.Combine(Storage.Root,"playback-"+Convert.ToHexString(SHA256.HashData(bytes))[..24]+".glsl");
        if(!File.Exists(path))
        {
            using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            stream.Write(bytes);
        }
        if(path.Contains(';') || (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0 ||
            new FileInfo(path).Length!=bytes.Length || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
            throw new IOException(I18n.Get("The image enhancement file could not be verified.", "c8b76ce04cdf"));
        return path;
    }
}