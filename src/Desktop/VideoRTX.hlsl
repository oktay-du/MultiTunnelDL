// Last pass for both the decoded frame and its interpolated predecessor.
// Texture reads are RGBA. mpv's bitmap overlay consumes opaque BGRA.
cbuffer Controls : register(b0) { uint width; uint height; uint options; uint gain; uint tone; uint sharp; }
Texture2D<float4> image : register(t0);
Texture2D<float4> midpoint : register(t1);
Texture2D<float4> third : register(t2);
Texture2D<float4> fourth : register(t3);
RWByteAddressBuffer result : register(u0);
SamplerState linearClamp : register(s0);
float3 sampleAt(int2 p,uint index) {
    int3 pos=int3(clamp(p,0,int2(width,height)-1),0);
    // When the window is small, resolve the 2x SR image on the GPU.
    // A bilinear sample at the crossing of four texels is a 2x2 box.
    return index==0?image.Load(pos).rgb:index==1?midpoint.Load(pos).rgb:index==2?third.Load(pos).rgb:fourth.Load(pos).rgb;
}
static const float3 Y=float3(.2126,.7152,.0722);
#include "VideoRTX.Weights.hlsli"
[numthreads(16,16,1)]
void main(uint3 t : SV_DispatchThreadID) {
    if(t.x>=width || t.y>=height)return;
    int2 p=int2(t.xy);
    float3 c=sampleAt(p,t.z);
    float3 a=sampleAt(p+int2(0,-1),t.z)-c;
    float3 b=sampleAt(p+int2(0,1),t.z)-c;
    float3 d=sampleAt(p+int2(1,0),t.z)-c;
    float3 f=sampleAt(p+int2(-1,0),t.z)-c;
    float n=dot(a,Y),s=dot(b,Y),e=dot(d,Y),w=dot(f,Y);
    float edges=abs(n)+abs(s)+abs(e)+abs(w);
    float amount=min(100u,(options>>8)&127u)*0.01;
    // Flatten small quantization steps only in smooth gradients. Keep the
    // dither spatially stable on static scenes and across both FG phases.
    if((options&32768) && edges<.065){
        float3 u=sampleAt(p+int2(3,1),t.z)-c;
        float3 v=sampleAt(p-int2(3,1),t.z)-c;
        float3 r=sampleAt(p+int2(1,-3),t.z)-c;
        float3 l=sampleAt(p-int2(1,-3),t.z)-c;
        float3 extent=max(max(abs(u),abs(v)),max(abs(r),abs(l)));
        float gate=saturate(1-edges*16)*saturate(1-max(extent.r,max(extent.g,extent.b))*35);
        float dith=(frac(52.982*frac(dot(float2(p),float2(.06711056,.00583715))))-.5)/255;
        c+=gate*(.22*(u+v+r+l)+dith);
    }
    if(options&4){
        uint level=(options>>6)&3;
        float strength=level==0?.085:(level==1?.155:.205);
        float boundary=level==0?6.0:(level==1?4.0:3.0);
        c+=(a+b+d+f)*(strength*saturate(1-edges*boundary));
    }
    if(options&2){
        float4 x=float4(2*(n+s+e+w),2*edges,4*(abs(n-s)+abs(e-w)),4*abs(n+s-e-w));
        float y=0;
        [unroll]for(int k=0;k<8;k++)
            y+=weights[k][5]*max(0.0,dot(x,float4(weights[k][0],weights[k][1],weights[k][2],weights[k][3]))+weights[k][4]);
        float lo=min(0,min(min(n,s),min(e,w)));
        float hi=max(0,max(max(n,s),max(e,w)));
        c+=clamp(y*.125,max(-.085,lo-.022),min(.085,hi+.022))*amount;
    }else{
        c+=clamp(-.12*(n+s+e+w),-.045,.045)*amount;
    }
    // Separate edge-limited luminance sharpening for all three upscalers.
    if(sharp>0){
        float detail=clamp(-.25*(n+s+e+w),-.055,.055);
        c+=detail*(sharp*.012)*smoothstep(.015,.12,edges);
    }
    uint look=(options>>3)&7u;
    if(look==5)c=lerp(dot(c,Y).xxx,c,1.22);
    if(look==1 || look==5)c*=float3(1.035,1,.94);
    if(look==2)c+=.22*saturate(c)*saturate(1-c);
    if(look==3)c=lerp(dot(c,Y).xxx,c,1.22);
    if(look==4)c=dot(c,Y).xxx;
    if(gain!=0x64646464u || tone!=0x64646464u){
        float4 k=(float4(gain&255,(gain>>8)&255,(gain>>16)&255,gain>>24)-100.0)*.01;
        float4 g=(float4(tone&255,(tone>>8)&255,(tone>>16)&255,tone>>24)-100.0)*.01;
        c*=max(0,1+k.yzw+float3(.25,0,-.25)*k.x);
        c=lerp(dot(c,Y).xxx,c,1+g.x);
        c=(c-.5)*(1+g.y)+.5+g.z*.5;
        if(g.w!=0)c=pow(saturate(c),exp2(-g.w));
    }
    uint3 rgb=(uint3)round(saturate(c)*255.0);
    if(options&0x10000u){
        uint stride=(width+63u)&~63u;
        uint planeHeight=(height+1u)&~1u;
        result.Store(4*((t.z*planeHeight+t.y)*stride+t.x),0xff000000u|(rgb.b<<16)|(rgb.g<<8)|rgb.r);
        return;
    }
    result.Store(4*((t.z*height+t.y)*width+t.x),0xff000000u|(rgb.r<<16)|(rgb.g<<8)|rgb.b);
}
