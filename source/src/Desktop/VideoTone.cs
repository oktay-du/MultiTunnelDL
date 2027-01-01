using System.Globalization;

// Immutable packet shared with the rendering thread. A zero adjustment always
// leaves the corresponding channel untouched. No monitor or driver profiles.
internal sealed record VideoTone(int Temperature=0,int Red=0,int Green=0,int Blue=0,
    int Saturation=0,int Contrast=0,int Brightness=0,int Gamma=0,int Sharpness=0)
{
    internal static readonly VideoTone Original=new();
    internal int[] Values=>[Temperature,Red,Green,Blue,Saturation,Contrast,Brightness,Gamma,Sharpness];
    internal static VideoTone From(int[] a){
        int V(int i)=>Math.Clamp(a[i],i==8?0:-100,100);
        return new(V(0),V(1),V(2),V(3),V(4),V(5),V(6),V(7),V(8));
    }
    internal static VideoTone Default=>DesktopAppearance.Current.VideoColors is {} s?From(s.Values):Original;
    private static uint Pack(int a,int b,int c,int d){
        static uint V(int i)=>(uint)(Math.Clamp(i,-100,100)+100);
        return V(a)|(V(b)<<8)|(V(c)<<16)|(V(d)<<24);
    }
    internal uint Gains=>Pack(Temperature,Red,Green,Blue);
    internal uint Levels=>Pack(Saturation,Contrast,Brightness,Gamma);
    internal string Shader(string split)
    {
        if(this==Original)return "";
        string N(double x)=>x.ToString("0.0#######",CultureInfo.InvariantCulture);
        return $$"""

            //!HOOK PREOUTPUT
            //!BIND HOOKED
            //!DESC MTDL color
            vec4 hook(){
                vec4 raw=HOOKED_tex(HOOKED_pos);
                {{split}}
                const vec3 Y=vec3(0.2126,0.7152,0.0722);
                vec3 c=raw.rgb;
                if({{N(Sharpness)}}>0.0){
                    float n=dot(HOOKED_texOff(vec2(0.0,-1.0)).rgb-c,Y);
                    float s=dot(HOOKED_texOff(vec2(0.0,1.0)).rgb-c,Y);
                    float e=dot(HOOKED_texOff(vec2(1.0,0.0)).rgb-c,Y);
                    float w=dot(HOOKED_texOff(vec2(-1.0,0.0)).rgb-c,Y);
                    float detail=clamp(-.25*(n+s+e+w),-.055,.055);
                    c+=vec3(detail*{{N(Sharpness*.012)}}*smoothstep(.015,.12,abs(n)+abs(s)+abs(e)+abs(w)));
                }
                c*=vec3({{N(Math.Max(0,1+.01*Red+.0025*Temperature))}},{{N(1+.01*Green)}},{{N(Math.Max(0,1+.01*Blue-.0025*Temperature))}});
                c=mix(vec3(dot(c,Y)),c,{{N(1+.01*Saturation)}});
                c=(c-.5)*{{N(1+.01*Contrast)}}+.5+({{N(.005*Brightness)}});
                c=pow(max(c,vec3(0.0)),vec3({{N(Math.Pow(2,-.01*Gamma))}}));
                return vec4(c,raw.a);
            }

            """;
    }
}
