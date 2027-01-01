Texture2D<float> yPlane : register(t0);
Texture2D<float2> uvPlane : register(t1);
Texture2D<float4> oldColor : register(t2);
Texture2D<float4> newColor : register(t3);
Texture2D<float2> previousMotion : register(t4);
RWTexture2D<float4> converted : register(u0);
RWTexture2D<float2> vectors : register(u1);
RWTexture2D<float> depth : register(u2);
RWByteAddressBuffer cutCount : register(u3);
cbuffer Geometry : register(b0) {
    uint width;
    uint height;
    uint sourceWidth;
    uint sourceHeight;
    uint compareHistory;
    uint fullRange;
    uint predict;
};

[numthreads(16,16,1)]
void convert(uint3 thread : SV_DispatchThreadID){
    if(thread.x>=width || thread.y>=height)return;
    uint2 p=thread.xy;
    uint2 a=((p*4+1)*uint2(sourceWidth,sourceHeight))/(4*uint2(width,height));
    uint2 b=((p*4+3)*uint2(sourceWidth,sourceHeight))/(4*uint2(width,height));
    float l=(yPlane.Load(int3(a,0))+yPlane.Load(int3(b.x,a.y,0))+
        yPlane.Load(int3(a.x,b.y,0))+yPlane.Load(int3(b,0)))*0.25;
    float2 uv=uvPlane.Load(int3((a+b)/4,0))-128.0/255.0;
    if(!fullRange){l=(l-16.0/255.0)*(255.0/219.0);uv*=255.0/224.0;}
    float3 rgb=l+float3(1.5748*uv.y,-0.187324*uv.x-0.468124*uv.y,1.8556*uv.x);
    converted[p]=float4(saturate(rgb),1);
}

float luminance(float3 rgb){return dot(rgb,float3(54,183,19));}

float matchCost(int2 tile,int2 offset){
    float score=0, count=0;
    [unroll]for(int dy=0;dy<12;dy+=3)
    [unroll]for(int dx=0;dx<12;dx+=3){
        int2 p=min(tile+int2(dx,dy),int2(width-1,height-1));
        int2 q=clamp(p+offset,int2(0,0),int2(width-1,height-1));
        score+=abs(luminance(newColor.Load(int3(p,0)).rgb)-luminance(oldColor.Load(int3(q,0)).rgb));
        count+=1;
    }
    return score/count+.17*(abs(offset.x)+abs(offset.y));
}

[numthreads(8,8,1)]
void flow(uint3 thread : SV_DispatchThreadID){
    int2 tile=int2(thread.xy)*12;
    if(tile.x>=int(width) || tile.y>=int(height))return;
    int2 bestShift=0;
    if(compareHistory){
        float best=1e9;
        if(predict){
            float stationary=matchCost(tile,int2(0,0));
            int2 prior=int2(previousMotion.Load(int3(tile,0)));
            float cost=matchCost(tile,prior);
            best=min(stationary,cost);
            if(cost<stationary)bestShift=prior;
        }
        [loop]for(uint stride=8;stride>0;stride>>=1){
            if(best<1)break;
            int2 previous=bestShift;
            [unroll]for(int y=-1;y<=1;y++)
            [unroll]for(int x=-1;x<=1;x++){
                int2 test=previous+int(stride)*int2(x,y);
                float score=matchCost(tile,test);
                if(score<best){best=score;bestShift=test;}
            }
        }
        if(best>33){
            uint ignored;
            cutCount.InterlockedAdd(0,1,ignored);
            bestShift=0;
        }
    }
    float distance=length(float2(bestShift));
    [loop]for(int y=tile.y;y<min(tile.y+12,int(height));y++)
    [loop]for(int x=tile.x;x<min(tile.x+12,int(width));x++){
        vectors[int2(x,y)]=bestShift;
        depth[int2(x,y)]=0.65-min(.22,.011*distance);
    }
}
