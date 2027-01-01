Texture2D<float4> original : register(t0);
Texture2D<float4> detail : register(t1);
RWTexture2D<float4> output : register(u0);

int luma(float3 color) {
    return (int(dot(round(saturate(color)*255),float3(54,183,19)))+128)>>8;
}

int difference(int2 p) {
    return luma(detail.Load(int3(p,0)).rgb)-luma(original.Load(int3(p,0)).rgb);
}

[numthreads(16,16,1)]
void main(uint3 thread : SV_DispatchThreadID) {
    uint width,height;
    output.GetDimensions(width,height);
    if(thread.x>=width || thread.y>=height)return;
    int2 p=int2(thread.xy);
    float4 base=original.Load(int3(p,0));
    if(p.x<2 || p.y<2 || p.x+2>=int(width) || p.y+2>=int(height)) {
        output[p]=base;
        return;
    }
    int delta=4*difference(p)-difference(p+int2(2,0))-difference(p-int2(2,0))
             -difference(p+int2(0,2))-difference(p-int2(0,2));
    output[p]=float4(saturate(base.rgb+clamp((delta+4)>>3,-14,14)/255.0),base.a);
}
