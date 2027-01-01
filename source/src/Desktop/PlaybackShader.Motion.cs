using System.Globalization;
using System.Text;
internal static partial class PlaybackShader
{
    // We supply adjacent pictures at half-frame intervals. The GPU sees (A,A)
    // then (A,B), (B,B), ... Matched tiles move halfway on interpolated frames.
    // On a local cut use the earlier sample instead of a double exposure.
    private static string MotionPass(int width)=>$$"""
        //!HOOK MAIN
        //!BIND HOOKED
        //!DESC MTDL motion midpoint
        //!WIDTH HOOKED.w 2 /
        //!WHEN HOOKED.w {{width*2}} =
        vec3 pair_sample(vec2 uv,float page) {
            vec2 v=clamp(uv,0.5*HOOKED_pt,vec2(0.5,1.0)-0.5*HOOKED_pt);
            return HOOKED_tex(v+vec2(page,0.0)).rgb;
        }
        float pair_difference(vec2 uv,vec2 offset) {
            vec3 d=abs(pair_sample(uv-offset,0.0)-pair_sample(uv+offset,0.5));
            return dot(d,vec3(0.25,0.55,0.20));
        }
        float pair_cost(vec2 p,vec2 stepv){
            vec2 x=vec2(2.0*HOOKED_pt.x,0.0);
            vec2 y=vec2(0.0,2.0*HOOKED_pt.y);
            vec2 d=stepv*HOOKED_pt;
            return (2.0*pair_difference(p,d)+pair_difference(p+x,d)+pair_difference(p-x,d)
                +pair_difference(p+y,d)+pair_difference(p-y,d))/6.0 + length(stepv)*0.002;
        }
        vec4 hook(){
            vec2 p=HOOKED_pos*vec2(0.5,1.0);
            vec3 a=pair_sample(p,0.0), b=pair_sample(p,0.5);
            float diff=max(abs(a.r-b.r),max(abs(a.g-b.g),abs(a.b-b.b)));
            if(diff<0.004)return vec4(a,1.0);
            vec2 best=vec2(0.0);
            float cost=pair_cost(p,best);
            for(int level=0;level<4;level++){
                float stride=4.0*exp2(-float(level));
                vec2 origin=best;
                for(int dir=0;dir<4;dir++){
                    vec2 v=origin+(dir<2?vec2(dir==0?stride:-stride,0.0):vec2(0.0,dir==2?stride:-stride));
                    float error=pair_cost(p,v);
                    if(error<cost){cost=error;best=v;}
                }
                if(cost<0.007)break;
            }
            vec2 delta=best*HOOKED_pt;
            vec3 mid=0.5*(pair_sample(p-delta,0.0)+pair_sample(p+delta,0.5));
            return vec4(mix(mid,a,smoothstep(0.13,0.33,cost)),1.0);
        }

        """;

    // TrainWandDetail.cs: one hidden layer of eight rectified neurons.
    // No external files or shader text are downloaded at playback time.
    private static readonly double[,] weights={
        {0.66673183,0.63137604,-0.11834461,-0.03700247,-0.11737354,-0.32897384},
        {0.15581251,-0.39285868,-0.42791930,0.00110077,-0.33329688,-0.08542813},
        {-0.51934428,0.08666940,-0.34395220,0.05129774,-0.01772158,0.12939943},
        {-0.68541766,0.17909185,0.14869700,-0.01742322,-0.05939372,0.23219411},
        {0.70931415,-0.17506435,0.11157021,0.08937833,-1.03006556,0.66746657},
        {-0.04421628,-0.29333308,-0.11588724,0.01794842,-0.48441238,-0.00796393},
        {0.01423880,0.04467690,-0.27577506,-0.49152680,-0.34539840,-0.05040971},
        {-0.05335043,-0.18447391,0.09484270,-0.13930480,-0.26219440,-0.23516148}
    };
    private static string NeuralPass(string strength,string split)
    {
        var code=new StringBuilder($$"""

            //!HOOK PREOUTPUT
            //!BIND HOOKED
            //!DESC MTDL neural detail
            vec4 hook(){
                vec4 raw=HOOKED_tex(HOOKED_pos);
                {{split}}
                const vec3 Y=vec3(0.2126,0.7152,0.0722);
                float c=dot(raw.rgb,Y);
                float n=dot(HOOKED_texOff(vec2(0.0,-1.0)).rgb,Y)-c;
                float s=dot(HOOKED_texOff(vec2(0.0,1.0)).rgb,Y)-c;
                float e=dot(HOOKED_texOff(vec2(1.0,0.0)).rgb,Y)-c;
                float w=dot(HOOKED_texOff(vec2(-1.0,0.0)).rgb,Y)-c;
                vec4 x=vec4(2.0*(n+s+e+w),2.0*(abs(n)+abs(s)+abs(e)+abs(w)),
                            4.0*(abs(n-s)+abs(e-w)),4.0*abs(n+s-e-w));
                float y=0.0;

            """);
        for(int i=0;i<8;i++)
        {
            string F(int j)=>weights[i,j].ToString("F8",CultureInfo.InvariantCulture);
            code.AppendLine($"    y+=({F(5)})*max(0.0,dot(x,vec4({F(0)},{F(1)},{F(2)},{F(3)}))+({F(4)}));");
        }
        code.AppendLine($$"""
                float lo=min(0.0,min(min(n,s),min(e,w)));
                float hi=max(0.0,max(max(n,s),max(e,w)));
                float residual=clamp(y*0.125,max(-0.085,lo-0.022),min(0.085,hi+0.022));
                return vec4(max(vec3(0.0),raw.rgb+vec3(residual*{{strength}})),raw.a);
            }
            """);
        return code.ToString();
    }
}