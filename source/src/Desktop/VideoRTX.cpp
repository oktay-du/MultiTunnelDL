// Isolated D3D12 off-screen processor for decoded SDR frames. No URLs, app
// credentials, driver overrides or screen capture. All input comes via stdin.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d12.h>
#include <dxgi1_6.h>
#include <wrl/client.h>
#include <cstdint>
#include <cstdio>
#include <cmath>
#include <vector>
#include <algorithm>
#include <thread>
#include <io.h>
#include <fcntl.h>
#include "nvsdk_ngx_helpers.h"
#include "nvsdk_ngx_helpers_dlssg_d3d.h"
using Microsoft::WRL::ComPtr;
using U=unsigned;
#include <memory>
#include "VideoRTX.Present.h"
void hr(HRESULT v,const char* stage){if(FAILED(v))throw Error{stage,U(v)};}
void ngx(NVSDK_NGX_Result v,const char* stage){if(NVSDK_NGX_FAILED(v))throw Error{stage,U(v)};}
#include "VideoRTX.Neural.h"
#include "VideoRTX.Streamline.h"
struct Engine {
    std::unique_ptr<SlVideo> sl;
    void useStreamline(const wchar_t* root){
        sl=std::make_unique<SlVideo>();
        sl->start(root);
    }
    ComPtr<ID3D12Device> device;
    NVSDK_NGX_Parameter* params=nullptr;
    bool initialized=false;
    bool sr=false,fg=false;
    uint64_t selected=0;
    U vendor=0,maxGenerated=0;
    void init(const wchar_t* path,bool transferOnly){
        ComPtr<IDXGIFactory1> f;
        if(sl)f=sl->dxgi;else hr(CreateDXGIFactory1(IID_PPV_ARGS(&f)),"dxgi");
        for(U i=0;i<32;++i){
            ComPtr<IDXGIAdapter1> a;
            if(FAILED(f->EnumAdapters1(i,&a)))break;
            DXGI_ADAPTER_DESC1 d{};
            if(FAILED(a->GetDesc1(&d)) || (d.Flags&DXGI_ADAPTER_FLAG_SOFTWARE))continue;
            const uint64_t id=(uint64_t(U(d.AdapterLuid.HighPart))<<32)|d.AdapterLuid.LowPart;
            if(selected?selected!=id:d.VendorId!=0x10de)continue;
            if(!transferOnly && d.VendorId!=0x10de)continue;
            if(SUCCEEDED((sl?sl->create:&D3D12CreateDevice)(a.Get(),D3D_FEATURE_LEVEL_12_0,IID_PPV_ARGS(&device)))){
                vendor=d.VendorId;break;
            }
        }
        if(!device)throw Error{"adapter",0};
        if(sl)sl->attach(device.Get());
        if(transferOnly)return;
        wchar_t temp[MAX_PATH+1]{};
        auto len=GetTempPathW(MAX_PATH,temp);
        if(!len || len>=MAX_PATH)throw Error{"local",0};
        NVSDK_NGX_FeatureCommonInfo options{};
        options.PathListInfo={&path,1};
        options.LoggingInfo.MinimumLoggingLevel=NVSDK_NGX_LOGGING_LEVEL_VERBOSE;
        options.LoggingInfo.LoggingCallback=[](const char* msg,NVSDK_NGX_Logging_Level,NVSDK_NGX_Feature){
            // Forward only the applied driver model ID to the player.
            if(msg && strstr(msg,"Override Reported: ModelPreset") && strstr(msg,"Applied: Yes")){
                auto value=strstr(msg,"Value: ");
                unsigned id=0;
                if(value && sscanf_s(value,"Value: %u",&id)==1){
                    if(strstr(msg,"[SuperSampling]") && id>=10 && id<=13)fprintf(stderr,"SR %c\n",int('A'+id-1));
                    if(strstr(msg,"[FrameGeneration]") && id>=1 && id<=3)fprintf(stderr,"FG %c\n",int('A'+id-1));
                }
            }
#ifdef MTDL_BENCH
            if(msg && (strstr(msg,"preset")||strstr(msg,"Preset")||strstr(msg,"model selected")))
                fprintf(stderr,"NGX %.220s\n",msg);
#endif
        };
        options.LoggingInfo.DisableOtherLoggingSinks=true;
        ngx(NVSDK_NGX_D3D12_Init_with_ProjectID("af641552-d684-4671-ba95-f0c317834d42",NVSDK_NGX_ENGINE_TYPE_CUSTOM,
                    "MultiTunnelDL-1",temp,device.Get(),&options),"init");
        initialized=true;
        ngx(NVSDK_NGX_D3D12_GetCapabilityParameters(&params),"capabilities");
        int s=0,g=0,v=0;
        sr=NVSDK_NGX_SUCCEED(params->Get(NVSDK_NGX_Parameter_SuperSampling_Available,&s)) && s;
        fg=NVSDK_NGX_SUCCEED(params->Get(NVSDK_NGX_Parameter_FrameGeneration_Available,&g)) && g;
        if(fg && NVSDK_NGX_FAILED(params->Get(NVSDK_NGX_DLSSG_Parameter_MultiFrameCountMax,&maxGenerated)))
            maxGenerated=1;
    }
    ~Engine(){
        if(params)NVSDK_NGX_D3D12_DestroyParameters(params);
        if(initialized)NVSDK_NGX_D3D12_Shutdown1(device.Get());
    }
};

// Two video frames in, one rendered preview out. The GUI never loads NGX.
// The decoder supplies no geometry, so use a coarse block flow and a conservative
// near/far proxy. These estimates are hints and cannot recover scene geometry.
using Pixels=std::vector<uint32_t>;
struct Guides {
    std::vector<float> mv,z;
    bool cut=false;
    Guides(const Pixels& now,const Pixels* prev,int w,int h,const std::vector<float>* predicted=nullptr):mv(2*w*h),z(w*h,0.65f){
        if(!prev)return;
        auto luma=[](uint32_t v){return int(54*(v&255)+183*((v>>8)&255)+19*((v>>16)&255))>>8;};
        constexpr int groups=6;
        int failures[groups]={};
        int n=w*h<155000?1:groups;
        auto rows=[&](int group){
        for(int y=group*12;y<h;y+=n*12)for(int x=0;x<w;x+=12){
            int dx=0,dy=0;
            float best=1e9f;
            auto cost=[&](int a,int b){
                int sum=0,points=0;
                for(int j=y;j<std::min(h,y+12);j+=3)for(int i=x;i<std::min(w,x+12);i+=3){
                    int k=std::clamp(j+b,0,h-1)*w+std::clamp(i+a,0,w-1);
                    sum+=abs(luma(now[j*w+i])-luma((*prev)[k]));
                    ++points;
                }
                return float(sum)/points+0.17f*(abs(a)+abs(b));
            };
            // Reproject a block with its last accepted motion. Always check
            // against a stationary candidate to avoid propagating drift.
            if(predicted && predicted->size()==mv.size()){
                int k=2*(y*w+x);
                int px=int((*predicted)[k]),py=int((*predicted)[k+1]);
                best=cost(0,0);
                float score=cost(px,py);
                if(score<best){best=score;dx=px;dy=py;}
            }
            for(int stride:{8,4,2,1}){
                if(best<1.0f)break;
                int sx=dx,sy=dy;
                for(int j=-1;j<=1;j++)for(int i=-1;i<=1;i++){
                    int a=sx+stride*i,b=sy+stride*j;
                    float c=cost(a,b);
                    if(c<best){best=c;dx=a;dy=b;}
                }
            }
            if(best>33){++failures[group];dx=dy=0;}
            for(int j=y;j<std::min(h,y+12);j++)for(int i=x;i<std::min(w,x+12);i++){
                int k=j*w+i;
                mv[2*k]=float(dx);mv[2*k+1]=float(dy);
                z[k]=0.65f-std::min(0.22f,0.011f*std::sqrt(float(dx*dx+dy*dy)));
            }
        }
        };
        std::vector<std::jthread> workers;
        for(int k=1;k<n;k++)workers.emplace_back(rows,k);
        rows(0);
        workers.clear();
        int bad=0;
        for(auto v:failures)bad+=v;
        cut=bad*2>((w+11)/12)*((h+11)/12);
    }
};

using Resource=ComPtr<ID3D12Resource>;
struct Renderer {
    Engine& e;
    U w,h,ow,oh;
    bool fg;
    ComPtr<ID3D12CommandQueue> queue;
    ComPtr<ID3D12CommandAllocator> allocator;
    ComPtr<ID3D12GraphicsCommandList> cmd;
    ComPtr<ID3D12Fence> fence;
    UINT64 serial=0,frameId=0;
    NVSDK_NGX_Handle* feature=nullptr;
    Resource color,motion,depth,output;
    // Batches never overlap. Reuse the upload/readback heaps after the fence.
    Resource colorStage,depthStage,motionStage,readStage;
    static constexpr auto format=DXGI_FORMAT_R8G8B8A8_UNORM;
    static constexpr auto reading=D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
    static constexpr auto writing=D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
    Renderer(Engine& engine,U width,U height,bool interpolate,U targetWidth=0,U targetHeight=0):e(engine),w(width),h(height),
        ow(targetWidth?targetWidth:interpolate?w:2*w),oh(targetHeight?targetHeight:interpolate?h:2*h),fg(interpolate){
        D3D12_COMMAND_QUEUE_DESC desc{};
        hr(e.device->CreateCommandQueue(&desc,IID_PPV_ARGS(&queue)),"queue");
        hr(e.device->CreateCommandAllocator(desc.Type,IID_PPV_ARGS(&allocator)),"allocator");
        hr(e.device->CreateCommandList(0,desc.Type,allocator.Get(),nullptr,IID_PPV_ARGS(&cmd)),"commands");
        hr(e.device->CreateFence(0,D3D12_FENCE_FLAG_NONE,IID_PPV_ARGS(&fence)),"fence");
        {
            color=allocate(format,w,h);
            depth=allocate(DXGI_FORMAT_R32_FLOAT,w,h);
            motion=allocate(DXGI_FORMAT_R32G32_FLOAT,w,h);
        }
        output=allocate(format,ow,oh,true);
    }
    ~Renderer(){if(feature)NVSDK_NGX_D3D12_ReleaseFeature(feature);}
    Resource allocate(DXGI_FORMAT fmt,UINT64 width,U height,bool out=false,bool gpuBuffer=false){
        bool buffer=fmt==DXGI_FORMAT_UNKNOWN;
        D3D12_HEAP_PROPERTIES heap{};
        heap.Type=buffer && !gpuBuffer?(out?D3D12_HEAP_TYPE_READBACK:D3D12_HEAP_TYPE_UPLOAD):D3D12_HEAP_TYPE_DEFAULT;
        heap.CreationNodeMask=heap.VisibleNodeMask=1;
        D3D12_RESOURCE_DESC d{};
        d.Dimension=buffer?D3D12_RESOURCE_DIMENSION_BUFFER:D3D12_RESOURCE_DIMENSION_TEXTURE2D;
        d.Width=width;d.Height=height;d.DepthOrArraySize=1;d.MipLevels=1;d.SampleDesc.Count=1;
        d.Format=fmt;
        if(buffer)d.Layout=D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
        if((!buffer || gpuBuffer) && out)d.Flags=D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
        auto state=buffer && !gpuBuffer?(out?D3D12_RESOURCE_STATE_COPY_DEST:D3D12_RESOURCE_STATE_GENERIC_READ):(out?writing:reading);
        Resource r;
        hr(e.device->CreateCommittedResource(&heap,D3D12_HEAP_FLAG_NONE,&d,state,nullptr,IID_PPV_ARGS(&r)),"texture");
        return r;
    }
    void send(){
        hr(cmd->Close(),"close");
        ID3D12CommandList* batch[]={cmd.Get()};
        queue->ExecuteCommandLists(1,batch);
        hr(queue->Signal(fence.Get(),++serial),"signal");
        if(fence->GetCompletedValue()<serial){
            HANDLE done=CreateEventW(nullptr,FALSE,FALSE,nullptr);
            if(!done || FAILED(fence->SetEventOnCompletion(serial,done)) || WaitForSingleObject(done,14000)!=WAIT_OBJECT_0)
                ExitProcess(10);
            CloseHandle(done);
        }
        hr(e.device->GetDeviceRemovedReason(),"removed");

        hr(allocator->Reset(),"reset");
        hr(cmd->Reset(allocator.Get(),nullptr),"commands");
    }
    void transition(Resource& r,D3D12_RESOURCE_STATES before,D3D12_RESOURCE_STATES after){
        D3D12_RESOURCE_BARRIER b{};
        b.Type=D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
        b.Transition={r.Get(),D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES,before,after};
        cmd->ResourceBarrier(1,&b);
    }
    void transfer(Resource& image,void* pixels,bool receive=false){
        D3D12_TEXTURE_COPY_LOCATION tex{},mem{};
        tex.pResource=image.Get();tex.Type=D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
        mem.Type=D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
        auto desc=image->GetDesc();
        UINT64 size=0,row=0;
        e.device->GetCopyableFootprints(&desc,0,1,0,&mem.PlacedFootprint,nullptr,&row,&size);
        auto& buffer=receive?readStage:image.Get()==motion.Get()?motionStage:image.Get()==depth.Get()?depthStage:colorStage;
        if(!buffer)buffer=allocate(DXGI_FORMAT_UNKNOWN,size,1,receive);
        if(buffer->GetDesc().Width<size)throw Error{"size",0};
        mem.pResource=buffer.Get();
        auto copy=[&](){
            void* ptr=nullptr;
            D3D12_RANGE none{};
            hr(buffer->Map(0,receive?nullptr:&none,&ptr),"map");
            for(U i=0;i<desc.Height;i++){
                auto cpu=static_cast<BYTE*>(pixels)+row*i;
                auto gpu=static_cast<BYTE*>(ptr)+mem.PlacedFootprint.Footprint.RowPitch*i;
                memcpy(receive?cpu:gpu,receive?gpu:cpu,size_t(row));
            }
            buffer->Unmap(0,receive?&none:nullptr);
        };
        if(receive){
            transition(image,writing,D3D12_RESOURCE_STATE_COPY_SOURCE);
            cmd->CopyTextureRegion(&mem,0,0,0,&tex,nullptr);
            transition(image,D3D12_RESOURCE_STATE_COPY_SOURCE,writing);
            send();copy();
        }else{
            copy();
            transition(image,reading,D3D12_RESOURCE_STATE_COPY_DEST);
            cmd->CopyTextureRegion(&tex,0,0,0,&mem,nullptr);
            transition(image,D3D12_RESOURCE_STATE_COPY_DEST,reading);
        }
    }
    void createStage(bool fg,NVSDK_NGX_Parameter* params,NVSDK_NGX_Handle*& feature,U preset=0,U count=1){
        if(fg){
            NVSDK_NGX_Parameter_SetUI(params,NVSDK_NGX_DLSSG_Parameter_LiteCandidateBlendingEnabled,preset);
            // MultiFrameCountMax is a read-only NGX capability, not a request.
            if(count>1 && count>e.maxGenerated)throw Error{"mfg-limit",e.maxGenerated};
            NVSDK_NGX_DLSSG_Create_Params args{ow,oh,format,w,h,false};
            ngx(NGX_D3D12_CREATE_DLSSG(cmd.Get(),1,1,&feature,params,&args),"create-fg");
        }else{
            // Hints belong to SR and must precede feature creation. NGX can
            // override them. A parameter readback alone is not proof of a model.
            if(preset){
                static constexpr U models[]={0, NVSDK_NGX_DLSS_Hint_Render_Preset_J,
                    NVSDK_NGX_DLSS_Hint_Render_Preset_K, NVSDK_NGX_DLSS_Hint_Render_Preset_L,
                    NVSDK_NGX_DLSS_Hint_Render_Preset_M};
                if(preset>=5)throw Error{"sr-preset",preset};
                for(const char* key:{NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_DLAA,
                    NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_Quality,
                    NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_Balanced,
                    NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_Performance,
                    NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_UltraPerformance,
                    NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_UltraQuality})
                    NVSDK_NGX_Parameter_SetUI(params,key,models[preset]);
            }
            NVSDK_NGX_DLSS_Create_Params args{};
            args.Feature={w,h,ow,oh,ow>=2*w-1?NVSDK_NGX_PerfQuality_Value_MaxPerf:NVSDK_NGX_PerfQuality_Value_MaxQuality};
            args.InFeatureCreateFlags=NVSDK_NGX_DLSS_Feature_Flags_AutoExposure|NVSDK_NGX_DLSS_Feature_Flags_MVLowRes;
            ngx(NGX_D3D12_CREATE_DLSS_EXT(cmd.Get(),1,1,&feature,params,&args),"create-sr");
        }
        if(!feature)throw Error{"feature",0};
        send();
    }
    void create(){createStage(fg,e.params,feature);}
    void interpolate(Resource& surface,Resource& target,NVSDK_NGX_Parameter* params,NVSDK_NGX_Handle* feature,bool reset,U index=1,U count=1){
            NVSDK_NGX_D3D12_DLSSG_Eval_Params in{};
            in.pBackbuffer=surface.Get();in.pMVecs=motion.Get();in.pDepth=depth.Get();in.pOutputInterpFrame=target.Get();
            NVSDK_NGX_DLSSG_Opt_Eval_Params opt{};
            opt.reset=reset;opt.orthoProjection=true;opt.cameraMotionIncluded=true;
            opt.motionVectorsInvalidValue=-FLT_MAX;
            opt.mvecScale[0]=1.0f/w;opt.mvecScale[1]=1.0f/h;
            for(int i=0;i<4;i++){
                opt.clipToCameraView[i][i]=opt.cameraViewToClip[i][i]=opt.clipToLensClip[i][i]=1.0f;
                opt.prevClipToClip[i][i]=opt.clipToPrevClip[i][i]=1.0f;
            }
            opt.mvecsSubrectSize=opt.depthSubrectSize={w,h};
            opt.backbufferSubrectSize=opt.outputInterpSubrectSize={ow,oh};
            NVSDK_NGX_Parameter_SetULL(params,NVSDK_NGX_DLSSG_Parameter_BackbufferFrameID,index==1?++frameId:frameId);
            opt.multiFrameCount=count;opt.multiFrameIndex=index;
            ngx(NGX_D3D12_EVALUATE_DLSSG(cmd.Get(),feature,params,&in,&opt),"evaluate-fg");
    }
    void upscale(NVSDK_NGX_Parameter* params,NVSDK_NGX_Handle* feature,bool reset,float dt){
            NVSDK_NGX_D3D12_DLSS_Eval_Params in{};
            in.Feature.pInColor=color.Get();in.Feature.pInOutput=output.Get();
            in.pInMotionVectors=motion.Get();in.pInDepth=depth.Get();
            in.InReset=reset;in.InMVScaleX=in.InMVScaleY=1;
            in.InRenderSubrectDimensions={w,h};in.InFrameTimeDeltaInMsec=dt;
            ngx(NGX_D3D12_EVALUATE_DLSS_EXT(cmd.Get(),feature,params,&in),"evaluate-sr");
    }
    bool evaluate(Pixels& frame,const Pixels* prev,float dt,bool readbackNext=false){
        bool reset=false;
        {
            Guides g(frame,prev,w,h);
            transfer(color,frame.data());
            transfer(depth,g.z.data());
            transfer(motion,g.mv.data());
            reset=!prev || g.cut;
            if(fg)interpolate(color,output,e.params,feature,reset);
            else upscale(e.params,feature,reset,dt);
        }
        if(!readbackNext || (fg && reset))send();
        return !reset;
    }
};

// A stream keeps the feature, command queue and temporal history alive. A
// discontinuity (seek, dropped source frame, edit) never yields a synthetic pair.
struct SharedPixels {
    BYTE* ptr=nullptr;
    ~SharedPixels(){if(ptr)UnmapViewOfFile(ptr);}
    bool attach(size_t bytes){
        uint64_t value=0;
        if(fread(&value,8,1,stdin)!=1 || !value || value>UINT32_MAX)return false;
        auto mapping=reinterpret_cast<HANDLE>(value);
        ptr=static_cast<BYTE*>(MapViewOfFile(mapping,FILE_MAP_READ|FILE_MAP_WRITE,0,0,bytes));
        CloseHandle(mapping);
        return ptr!=nullptr;
    }
};
// Streamline emits its own text on stdout. Reserve the original pipe
// for video replies before loading any vendor plug-in.
static FILE* wire=stdout;
void reservePipe(){
    auto fd=_dup(_fileno(stdout));
    if(fd<0 || !(wire=_fdopen(fd,"wb")))throw Error{"sl-pipe",0};
    _setmode(fd,_O_BINARY);
    FILE* sink=nullptr;
    if(freopen_s(&sink,"NUL","w",stdout) || !SetStdHandle(STD_OUTPUT_HANDLE,reinterpret_cast<HANDLE>(_get_osfhandle(_fileno(stdout)))))throw Error{"sl-out",0};
}
#include "VideoRTX.Decode.h"
#include "VideoRTX.Chain.h"
int video(Engine& e,bool fg,bool mapped){
    U spec[3]{};
    if(fread(spec,4,3,stdin)!=3)return 5;
    U w=spec[0],h=spec[1],ms=spec[2];
    if(w<160 || h<90 || w>1920 || h>1080 || ms<1 || ms>100)return 5;
    SharedPixels shared;
    if(mapped && !shared.attach(w*h*4*(fg?1:4)))return 5;
    Renderer r(e,w,h,fg);
    r.create();
    Pixels a(w*h),b(w*h),result(r.ow*r.oh);
    auto swizzle=[](Pixels& frame){
        for(auto& px:frame)px=0xff000000|(px&0x00ff00)|((px&255)<<16)|((px>>16)&255);
    };
    U ready=0x4f58474e;
    if(fwrite(&ready,4,1,stdout)!=1 || fflush(stdout))return 9;
    U step=0;
    bool first=true;
    while(fread(&step,4,1,stdin)==1){
        if(step>1)return 5;
        if(mapped)memcpy(b.data(),shared.ptr,b.size()*4);
        else if(fread(b.data(),4,b.size(),stdin)!=b.size())return 5;
        swizzle(b);
        bool pair=r.evaluate(b,step && !first?&a:nullptr,float(ms),true);
        U count=0;
        if(!fg || pair){
            r.transfer(r.output,result.data(),true);
            // A driver may return a repeated surface during warm-up. Don't
            // present a repeat as a generated frame or count it in the HUD.
            auto differs=[&](const Pixels& orig){
                for(size_t i=0;i<orig.size();++i)if((orig[i]^result[i])&0xffffff)return true;
                return false;
            };
            if(!fg || (differs(b) && differs(a))){
                swizzle(result);
                count=U(result.size()*4);
            }
        }
        if(mapped && count)memcpy(shared.ptr,result.data(),count);
        if(fwrite(&count,4,1,stdout)!=1 || (!mapped && count && fwrite(result.data(),1,count,stdout)!=count) || fflush(stdout))return 9;
        first=false;b.swap(a);
    }
    return 0;
}

int wmain(int argc,wchar_t** argv){
    SetErrorMode(SEM_FAILCRITICALERRORS|SEM_NOGPFAULTERRORBOX);
    SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32|LOAD_LIBRARY_SEARCH_APPLICATION_DIR);
    uint64_t selected=0;
    if(argc>1 && !wcsncmp(argv[argc-1],L"--gpu=",6)){
        const auto arg=argv[--argc]+6;
        if(wcslen(arg)!=16 || wcsspn(arg,L"abcdefABCDEF0123456789")!=16)return 2;
        selected=wcstoull(arg,nullptr,16);
        if(!selected)return 2;
    }
    const wchar_t* decoderDir=nullptr;
    if(argc>1 && !wcsncmp(argv[argc-1],L"--decoder-bin=",14))decoderDir=argv[--argc]+14;
    if(argc>3 || (decoderDir && (argc<2 || wcscmp(argv[1],L"map-stack"))))return 2;
    wchar_t module[32768]={};
    DWORD length=GetModuleFileNameW(nullptr,module,32768);
    if(!length || length>=32768)return 2;
    auto slash=wcsrchr(module,L'\\');
    if(!slash)return 2;
    *slash=0;
    try{
        Engine e;
        e.selected=selected;
        if(argc==2 && !wcsncmp(argv[1],L"check-fg-",9)){
            if(wcslen(argv[1])!=10 || argv[1][9]<L'1' || argv[1][9]>L'6')return 2;
            U backend=argv[1][9]-L'0';
            bool multi=backend==3 || backend==4;
            if(backend>=5){reservePipe();e.useStreamline(module);}
            e.init(module,!multi);
            if(multi && !e.fg)return 6;
            if(multi && e.maxGenerated<backend-1)throw Error{"mfg-limit",e.maxGenerated};
            constexpr U w=1280,h=720;
            HWND hwnd=nullptr;
            struct ProbeWindow {
                HWND& window;
                HWND previous=GetForegroundWindow();
                ~ProbeWindow(){
                    if(!window)return;
                    if(GetForegroundWindow()==window && IsWindow(previous))SetForegroundWindow(previous);
                    DestroyWindow(window);
                }
            } cleanup{hwnd};
            if(!multi){
                hwnd=CreateWindowExW(WS_EX_TOOLWINDOW,L"STATIC",L"",WS_POPUP,0,0,w,h,nullptr,nullptr,nullptr,nullptr);
                if(!hwnd)return 5;
                // DLSS-G suppresses interpolation on an invisible swap chain.
                if(backend>=5){
                    SetWindowPos(hwnd,nullptr,24,24,320,180,SWP_SHOWWINDOW);
                    SetForegroundWindow(hwnd);
                }
            }
            NrSession nr;
            VideoChain chain(e,w,h,multi?VideoChain::FG:0,nr,w,h,0,0,module,backend,hwnd);
            Pixels a(w*h),b(w*h),out(w*h*4);
            U good=0;
            for(U i=0;i<(backend>=5?60u:15u) && good<3;i++){
                MSG msg;
                while(PeekMessageW(&msg,nullptr,0,0,PM_REMOVE))DispatchMessageW(&msg);
                for(U y=0;y<h;y++)for(U x=0;x<w;x++){
                    U xx=x+(backend>=5?8:10)*i;
                    a[w*y+x]=0xff000000u|((xx*3&255)<<16)|((y&255)<<8)|((xx^y)&255);
                }
                U n=chain.run(a,i?&b:nullptr,reinterpret_cast<BYTE*>(out.data()),33,0);
                if(i && n==(backend>=5?backend-2:multi?backend:2)*w*h*4){
                    bool valid=true;
                    if(multi)for(U k=1;k<backend;k++){
                        auto start=out.begin()+k*w*h;
                        if(std::count_if(start,start+w*h,[](U p){return (p&0xffffff)!=0;})<w*h/2)valid=false;
                    }
                    if(valid)good++;
                }
                a.swap(b);
                Sleep(18);
            }
            if(good<3)throw Error{"fg-unconfirmed",good};
            fprintf(wire,"FG %u %04x OK\n",backend,e.vendor);fflush(wire);
            return 0;
        }
        if(argc==2 && !wcsncmp(argv[1],L"check-scale-",12)){
            if(wcslen(argv[1])!=13 || argv[1][12]<L'5' || argv[1][12]>L'7')return 2;
            U preset=argv[1][12]-L'0';
            e.init(module,true);
            constexpr U w=640,h=360,ow=1280,oh=720;
            NrSession nr;
            VideoChain testChain(e,w,h,VideoChain::SR,nr,ow,oh,preset,0,module);
            Pixels raw(w*h),out(ow*oh);
            for(U i=0;i<w*h;i++){
                U x=i%w,y=i/w;
                raw[i]=0xff000000u|((x*255/w)<<16)|((y*255/h)<<8)|((x+y)&255);
            }
            if(testChain.run(raw,nullptr,reinterpret_cast<BYTE*>(out.data()),40,0)!=ow*oh*4)return 7;
            U lo=255,hi=0,lit=0;
            for(U c:out){lo=std::min(lo,c&255);hi=std::max(hi,c&255);lit+=(c&0xffffff)!=0;}
            if(hi-lo<70 || lit<ow*oh/2)return 8;
            printf("SCALE %u %04x OK\n",preset,e.vendor);
            return 0;
        }
        bool test=argc==2 && !wcscmp(argv[1],L"transport");
        bool portable=argc==2 && !wcscmp(argv[1],L"map-scale");
        bool streamLayer=argc>=2 && (!wcscmp(argv[1],L"sl-stack") || !wcscmp(argv[1],L"sl-scale"));
        if(streamLayer){reservePipe();e.useStreamline(module);portable=!wcscmp(argv[1],L"sl-scale");}
        if(streamLayer || portable || (argc>=2 && !wcscmp(argv[1],L"map-stack"))){
            e.init(module,portable);
            _setmode(_fileno(stdin),_O_BINARY);
            _setmode(_fileno(stdout),_O_BINARY);
            return stackVideo(e,module,argc==3?argv[2]:nullptr,decoderDir);
        }
        if(argc==3){
            if(wcscmp(argv[1],L"check-nr"))return 2;
            e.init(module,true);
            ComPtr<IDXGIFactory4> factory;
            ComPtr<IDXGIAdapter1> adapter;
            DXGI_ADAPTER_DESC1 info{};
            hr(CreateDXGIFactory1(IID_PPV_ARGS(&factory)),"nr-factory");
            hr(factory->EnumAdapterByLuid(e.device->GetAdapterLuid(),IID_PPV_ARGS(&adapter)),"nr-adapter");
            hr(adapter->GetDesc1(&info),"nr-adapter-name");
            constexpr U w=960,h=540;
            NrSession nr;
            nr.open(e.device.Get(),module,argv[2],w,h,true);
            Pixels in(w*h),out(w*h);
            for(U i=0;i<w*h;i++){
                U x=i%w,y=i/w;
                in[i]=0xff000000 | ((x*9+y*5)&255) | ((x*255/w)<<8) | ((y*255/h)<<16);
            }
            for(int i=0;i<150;++i){
                if(!nr.render(in.data(),out.data())){Sleep(35);continue;}
                U changed=0,lit=0,lo=255,hi=0;
                for(U k=0;k<w*h;++k){
                    lo=std::min(lo,out[k]&255u);hi=std::max(hi,out[k]&255u);
                    changed+=((in[k]^out[k])&0xffffff)!=0;lit+=(out[k]&0xffffff)!=0;
                }
                printf("NR %ux%u applied=%u passes=%u changed=%u lit=%u range=%u gpu=%ls\n",w,h,nr.c->reply.applied,nr.c->reply.done,changed,lit,hi-lo,info.Description);
                return changed>100 && lit>w*h/8 && hi-lo>40?0:7;
            }
            return 8;
        }
        e.init(module,test);
        if(test){
            Renderer r(e,327,191,true);
            Pixels first(327*191),copy(first.size());
            for(U i=0;i<first.size();i++)first[i]=0xff000000|(i*37);
            r.transfer(r.color,first.data());
            r.transition(r.color,Renderer::reading,D3D12_RESOURCE_STATE_COPY_SOURCE);
            r.transition(r.output,Renderer::writing,D3D12_RESOURCE_STATE_COPY_DEST);
            r.cmd->CopyResource(r.output.Get(),r.color.Get());
            r.transition(r.output,D3D12_RESOURCE_STATE_COPY_DEST,Renderer::writing);
            r.transfer(r.output,copy.data(),true);
            if(first!=copy)return 6;
            Guides stable(first,&copy,327,191);
            if(stable.cut || std::any_of(stable.mv.begin(),stable.mv.end(),[](float a){return a!=0.f;}))return 7;
            puts("D3D12 pixel transfer OK");
            return 0;
        }
        if(argc==1){printf("NGX SR=%d FG=%d\n",int(e.sr),int(e.fg));return 0;}
        auto command=argv[1];
        bool mapped=!wcsncmp(command,L"map-",4);
        if(mapped)command+=4;
        bool stream=!wcscmp(command,L"stream-fg") || !wcscmp(command,L"stream-sr");
        bool fg=!wcscmp(command,L"fg") || !wcscmp(command,L"stream-fg");
        if(fg?!e.fg:(!e.sr || (!stream && wcscmp(argv[1],L"sr"))))throw Error{"unsupported",0};
        _setmode(_fileno(stdin),_O_BINARY);
        _setmode(_fileno(stdout),_O_BINARY);
        if(stream)return video(e,fg,mapped);
        U input[3]{};
        if(fread(input,4,3,stdin)!=3)return 5;
        U w=input[0],h=input[1],delta=input[2];
        if(w<160 || h<90 || w>1920 || h>1080 || delta<1 || delta>250)return 5;
        Pixels a(w*h),b(w*h);
        for(auto p:{&a,&b}){
            if(fread(p->data(),4,p->size(),stdin)!=p->size())return 5;
            for(auto& pixel:*p)pixel=0xff000000|(pixel&0x00ff00)|((pixel&255)<<16)|((pixel>>16)&255);
        }
        Renderer r(e,w,h,fg);
        r.create();r.evaluate(a,nullptr,float(delta));if(!r.evaluate(b,&a,float(delta)) && fg)throw Error{"cut",0};
        Pixels result(r.ow*r.oh);
        r.transfer(r.output,result.data(),true);
        if(std::none_of(result.begin(),result.end(),[](U x){return (x&0xffffff)!=0;}))return 8;
        for(auto& px:result)px=0xff000000|(px&0x00ff00)|((px&255)<<16)|((px>>16)&255);
        if(fwrite(result.data(),4,result.size(),stdout)!=result.size())return 9;
        return 0;
    }catch(Error ex){fprintf(stderr,"%s %08x\n",ex.stage,ex.code);return 3;}
    catch(...){return 4;}
}
