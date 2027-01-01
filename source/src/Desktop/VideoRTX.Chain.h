#pragma once
#include <optional>
#include <emmintrin.h>
#include <memory>
#include "VideoRTX.Filter.h"
#include "VideoRTX.NrColor.h"
#include "VideoRTX.Upscale.h"
#include "VideoRTX.DecodePass.h"
#ifdef MTDL_BENCH
#include "RtxTiming.h"
#endif

// Input-size Neural Rendering -> SR -> interpolation.
// Apply the same final shader to both outputs. Never reuse original pixels
// for the second half of a pair (that would alternate two different grades).
struct VideoChain : Renderer {
    static constexpr U SR=16,FG=32,NR=128;
    struct Stage {
        NVSDK_NGX_Handle* handle=nullptr;
        NVSDK_NGX_Parameter* params=nullptr;
        ~Stage(){
            if(handle)NVSDK_NGX_D3D12_ReleaseFeature(handle);
            if(params)NVSDK_NGX_D3D12_DestroyParameters(params);
        }
        void open(Renderer& r,bool gen,U preset=0,U count=1){
            ngx(NVSDK_NGX_D3D12_AllocateParameters(&params),"stage-params");
            r.createStage(gen,params,handle,preset,count);
        }
    } scaling,frames;
    VideoUpscaler scaler;
    NrSession& neural;
    std::vector<float> prediction;
    Resource mid,target,more[2],graded;
    Resource nrCorrected;
#ifdef MTDL_D3D12VA
    std::unique_ptr<DecodePass> decodeFx;
#endif
    Resource cutHold;
    bool holdAtCut=false,cutHistory=false;
    bool profileFrame=false;
    double finishWait=0,finishGpu=0,finishMid=0,finishCopy=0;
    ComPtr<ID3D12RootSignature> nrRoot;
    ComPtr<ID3D12PipelineState> nrPipeline;
    ComPtr<ID3D12DescriptorHeap> nrViews;
    std::unique_ptr<VideoPresenter> presenter;
    ComPtr<IDXGISwapChain3> directSwap;
    struct FramePacingTimer {
        HANDLE handle=CreateWaitableTimerExW(nullptr,nullptr,CREATE_WAITABLE_TIMER_HIGH_RESOLUTION,TIMER_ALL_ACCESS);
        ~FramePacingTimer(){if(handle)CloseHandle(handle);}
        void wait(double ms){
            if(ms<=0)return;
            LARGE_INTEGER due{};
            due.QuadPart=-static_cast<LONGLONG>(ms*10000);
            if(!handle || !SetWaitableTimer(handle,&due,0,nullptr,nullptr,FALSE)){
                Sleep(static_cast<DWORD>(ms));
                return;
            }
            WaitForSingleObject(handle,100);
        }
    } pacing;
    // Only the original's display deadline runs in the pool. Decode, NR and
    // commands for the next pair can proceed while the compositor waits.
    PTP_WORK originalJob=nullptr;
    int64_t presented[3]{},previousOriginal=0,midpointTime=0;
    HRESULT originalStatus=S_OK;
    double halfInterval=0;
    bool originalPending=false,captureOutput=false;
    static void CALLBACK showOriginal(PTP_CALLBACK_INSTANCE,void* context,PTP_WORK){
        auto& self=*static_cast<VideoChain*>(context);
        self.pacing.wait(self.halfInterval-between(self.midpointTime,stamp()));
        self.originalStatus=self.directSwap->Present(0,0);
        self.previousOriginal=stamp();
    }
    int64_t finishPendingOriginal(){
        if(!originalPending)return 0;
        WaitForThreadpoolWorkCallbacks(originalJob,FALSE);
        originalPending=false;
        hr(originalStatus,"dx12-present-original");
        return previousOriginal;
    }
    ~VideoChain(){
        if(originalJob){
            WaitForThreadpoolWorkCallbacks(originalJob,FALSE);
            CloseThreadpoolWork(originalJob);
        }
    }
    static int64_t stamp(){
        LARGE_INTEGER now{};
        QueryPerformanceCounter(&now);
        return now.QuadPart;
    }
    static double between(int64_t start,int64_t end){
        static const double ticks=[](){LARGE_INTEGER frequency{};QueryPerformanceFrequency(&frequency);return frequency.QuadPart/1000.0;}();
        return (end-start)/ticks;
    }
    U slots=1;
    bool resetFrame=true;
    float interval=40;
    ComPtr<ID3D12RootSignature> signature;
    ComPtr<ID3D12PipelineState> pipeline;
    ComPtr<ID3D12DescriptorHeap> heap;
#ifdef MTDL_BENCH
    RtxTiming timer;
#endif
    U mask,bytes;
    Pixels enhanced;
    U grade[3]{0x64646464,0x64646464,0};
    std::vector<short> diffY;
    // NR can shift the entire palette. Retain only its local luminance
    // residual relative to the ungraded input, before SR and interpolation.
    void retainSourceColor(const Pixels& src){
        diffY.resize(src.size());
        auto y=[](U p){return int(((p&255)*54+((p>>8)&255)*183+((p>>16)&255)*19+128)>>8);};
        for(size_t i=0;i<src.size();++i)diffY[i]=short(y(enhanced[i])-y(src[i]));
        auto load=[](const short* a){return _mm_loadu_si128(reinterpret_cast<const __m128i*>(a));};
        auto zero=_mm_setzero_si128();
        auto add=[&](size_t i,__m128i delta){
            auto pix=_mm_loadu_si128(reinterpret_cast<const __m128i*>(&src[i]));
            auto a=_mm_add_epi16(_mm_unpacklo_epi8(pix,zero),_mm_unpacklo_epi16(delta,delta));
            auto b=_mm_add_epi16(_mm_unpackhi_epi8(pix,zero),_mm_unpackhi_epi16(delta,delta));
            auto result=_mm_or_si128(_mm_packus_epi16(a,b),_mm_set1_epi32(0xff000000u));
            _mm_storeu_si128(reinterpret_cast<__m128i*>(&enhanced[i]),result);
        };
        for(U row=0;row<h;row++){
            size_t i=size_t(row)*w,end=i+w;
            if(row<2 || row+2>=h){std::copy_n(src.data()+i,w,enhanced.data()+i);continue;}
            enhanced[i]=src[i];enhanced[i+1]=src[i+1];i+=2;
            for(;i+10<=end;i+=8){
                auto p=diffY.data()+i;
                auto sum=_mm_add_epi16(_mm_add_epi16(load(p-2),load(p+2)),_mm_add_epi16(load(p-2*w),load(p+2*w)));
                auto delta=_mm_sub_epi16(_mm_slli_epi16(load(p),2),sum);
                delta=_mm_srai_epi16(_mm_add_epi16(delta,_mm_set1_epi16(4)),3);
                delta=_mm_min_epi16(_mm_max_epi16(delta,_mm_set1_epi16(-14)),_mm_set1_epi16(14));
                add(i,_mm_unpacklo_epi16(delta,delta));
                add(i+4,_mm_unpackhi_epi16(delta,delta));
            }
            for(;i<end;i++)enhanced[i]=src[i];
        }
    }
    std::vector<BYTE> last;
    bool history=false;
    VideoChain(Engine& engine,U width,U height,U bits,NrSession& session,U outW,U outH,U preset,U lite,const wchar_t* root,U backend=0,HWND hwnd=nullptr):
        Renderer(engine,width,height,!(bits&SR),outW,outH),neural(session),mask(bits),bytes(ow*oh*4){
        if(!e.initialized && !e.sl && (bits!=SR || preset<5) && !(bits==0 && backend && (backend<3 || backend>=5)))throw Error{"stack-device",bits};
        if((bits&SR && preset<5 && !e.sr) || (bits&FG && !e.fg))throw Error{"unsupported",bits};
        if(bits&NR){
            auto& q=neural.c->request;
            if(q.width!=w || q.height!=h){
                if(neural.frame){UnmapViewOfFile(neural.frame);neural.frame=nullptr;}
                neural.pitch=0;q.width=w;q.height=h;q.mapped=0;
            }
            if(neural.sharedTexture)initNrColor();
            else enhanced.resize(w*h);
        }
#ifdef MTDL_BENCH
        timer.init(*this,preset);
#endif
        scaler.init(*this,preset,root);
        if((bits&SR) && !scaler.vendor)scaling.open(*this,false,preset);
        if(bits&FG){
            mid=allocate(format,ow,oh,true);
            slots=backend==3 || backend==4?backend-1:1;
            for(U i=1;i<slots;i++)more[i-1]=allocate(format,ow,oh,true);
            frames.open(*this,true,lite,slots);
            if(backend!=7)last.resize(bytes);
        }
        if((backend==5 || backend==6) || backend==1 || backend==2){
            if(backend>=5)presenter=std::make_unique<SlPresenter>(*e.sl,hwnd,queue.Get(),ow,oh,backend-3);
            else presenter=openPresenter(backend,root,hwnd,e.device.Get(),queue.Get(),ow,oh);
            graded=allocate(format,ow,oh);
        }
        if(backend==7){
            ComPtr<IDXGIFactory2> factory;
            hr(CreateDXGIFactory2(0,IID_PPV_ARGS(&factory)),"dx12-factory");
            DXGI_SWAP_CHAIN_DESC1 swap{};
            swap.Width=ow;swap.Height=oh;swap.Format=format;
            swap.SampleDesc.Count=1;swap.BufferCount=2;swap.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;
            swap.SwapEffect=DXGI_SWAP_EFFECT_FLIP_DISCARD;
            swap.Scaling=DXGI_SCALING_STRETCH;
            ComPtr<IDXGISwapChain1> created;
            hr(factory->CreateSwapChainForHwnd(queue.Get(),hwnd,&swap,nullptr,nullptr,&created),"dx12-swap");
            hr(created.As(&directSwap),"dx12-swap3");
        }
        auto size=directSwap?((ow+63)&~63u)*((oh+1)&~1u)*4*2:
            presenter?((ow+63)&~63u)*oh*4:bytes*(mid?slots+1:1);
        target=allocate(DXGI_FORMAT_UNKNOWN,size,1,true,true);
        if(!presenter && !directSwap)readStage=allocate(DXGI_FORMAT_UNKNOWN,size,1,true);
        initFilter();
        if(directSwap){
            originalJob=CreateThreadpoolWork(showOriginal,this,nullptr);
            if(!originalJob)throw Error{"dx12-presentation-work",GetLastError()};
        }
    }
    void initNrColor(){
        nrCorrected=allocate(format,w,h,true);
        D3D12_DESCRIPTOR_RANGE ranges[2]{
            {D3D12_DESCRIPTOR_RANGE_TYPE_SRV,2,0,0,0},
            {D3D12_DESCRIPTOR_RANGE_TYPE_UAV,1,0,0,2}};
        D3D12_ROOT_PARAMETER parameter{};
        parameter.ParameterType=D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE;
        parameter.DescriptorTable={2,ranges};
        D3D12_ROOT_SIGNATURE_DESC desc{1,&parameter,0,nullptr,D3D12_ROOT_SIGNATURE_FLAG_NONE};
        ComPtr<ID3DBlob> blob;
        hr(D3D12SerializeRootSignature(&desc,D3D_ROOT_SIGNATURE_VERSION_1,&blob,nullptr),"nr-color-layout");
        hr(e.device->CreateRootSignature(0,blob->GetBufferPointer(),blob->GetBufferSize(),IID_PPV_ARGS(&nrRoot)),"nr-color-root");
        D3D12_COMPUTE_PIPELINE_STATE_DESC state{};
        state.pRootSignature=nrRoot.Get();state.CS={RTX_NR_COLOR,sizeof(RTX_NR_COLOR)};
        hr(e.device->CreateComputePipelineState(&state,IID_PPV_ARGS(&nrPipeline)),"nr-color-pipeline");
        D3D12_DESCRIPTOR_HEAP_DESC table{D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV,3,D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE,0};
        hr(e.device->CreateDescriptorHeap(&table,IID_PPV_ARGS(&nrViews)),"nr-color-views");
    }
    bool renderNrTexture(){
        if(!neural.acquireTexture(e.device.Get()))return false;
        auto& shared=neural.sharedColor;
        transition(color,reading,D3D12_RESOURCE_STATE_COPY_SOURCE);
        transition(shared,D3D12_RESOURCE_STATE_COMMON,D3D12_RESOURCE_STATE_COPY_DEST);
        cmd->CopyResource(shared.Get(),color.Get());
        transition(color,D3D12_RESOURCE_STATE_COPY_SOURCE,reading);
        transition(shared,D3D12_RESOURCE_STATE_COPY_DEST,D3D12_RESOURCE_STATE_COMMON);
        send();
        if(!neural.enhanceTexture())return false;
        if(!history)fprintf(stderr,"nr-shared-texture 00000001\n");
        auto descriptor=nrViews->GetCPUDescriptorHandleForHeapStart();
        const auto stride=e.device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        e.device->CreateShaderResourceView(color.Get(),nullptr,descriptor);
        descriptor.ptr+=stride;
        e.device->CreateShaderResourceView(shared.Get(),nullptr,descriptor);
        descriptor.ptr+=stride;
        D3D12_UNORDERED_ACCESS_VIEW_DESC write{};
        write.Format=format;write.ViewDimension=D3D12_UAV_DIMENSION_TEXTURE2D;
        e.device->CreateUnorderedAccessView(nrCorrected.Get(),nullptr,&write,descriptor);
        transition(shared,D3D12_RESOURCE_STATE_COMMON,reading);
        ID3D12DescriptorHeap* descriptors[]{nrViews.Get()};
        cmd->SetDescriptorHeaps(1,descriptors);
        cmd->SetComputeRootSignature(nrRoot.Get());
        cmd->SetPipelineState(nrPipeline.Get());
        cmd->SetComputeRootDescriptorTable(0,nrViews->GetGPUDescriptorHandleForHeapStart());
        cmd->Dispatch((w+15)/16,(h+15)/16,1);
        transition(shared,reading,D3D12_RESOURCE_STATE_COMMON);
        transition(nrCorrected,writing,D3D12_RESOURCE_STATE_COPY_SOURCE);
        transition(color,reading,D3D12_RESOURCE_STATE_COPY_DEST);
        cmd->CopyResource(color.Get(),nrCorrected.Get());
        transition(color,D3D12_RESOURCE_STATE_COPY_DEST,reading);
        transition(nrCorrected,D3D12_RESOURCE_STATE_COPY_SOURCE,writing);
        return true;
    }
    void initFilter(){
        D3D12_DESCRIPTOR_RANGE range{D3D12_DESCRIPTOR_RANGE_TYPE_SRV,4,0,0,0};
        D3D12_ROOT_PARAMETER args[3]{};
        args[0].ParameterType=D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE;
        args[0].DescriptorTable={1,&range};
        args[1].ParameterType=D3D12_ROOT_PARAMETER_TYPE_UAV;
        args[2].ParameterType=D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS;
        args[2].Constants={0,0,6};
        D3D12_STATIC_SAMPLER_DESC sampler{};
        sampler.Filter=D3D12_FILTER_MIN_MAG_LINEAR_MIP_POINT;
        sampler.AddressU=sampler.AddressV=sampler.AddressW=D3D12_TEXTURE_ADDRESS_MODE_CLAMP;
        sampler.MaxAnisotropy=1;sampler.ComparisonFunc=D3D12_COMPARISON_FUNC_ALWAYS;
        D3D12_ROOT_SIGNATURE_DESC desc{3,args,1,&sampler,D3D12_ROOT_SIGNATURE_FLAG_NONE};
        ComPtr<ID3DBlob> blob;
        hr(D3D12SerializeRootSignature(&desc,D3D_ROOT_SIGNATURE_VERSION_1,&blob,nullptr),"filter-layout");
        hr(e.device->CreateRootSignature(0,blob->GetBufferPointer(),blob->GetBufferSize(),IID_PPV_ARGS(&signature)),"filter-root");
        D3D12_COMPUTE_PIPELINE_STATE_DESC cs{};
        cs.pRootSignature=signature.Get();cs.CS={RTX_FILTER,sizeof(RTX_FILTER)};
        hr(e.device->CreateComputePipelineState(&cs,IID_PPV_ARGS(&pipeline)),"filter-cs");
        D3D12_DESCRIPTOR_HEAP_DESC table{D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV,4,D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE,0};
        hr(e.device->CreateDescriptorHeap(&table,IID_PPV_ARGS(&heap)),"filter-heap");
        auto offset=heap->GetCPUDescriptorHandleForHeapStart();
        e.device->CreateShaderResourceView(output.Get(),nullptr,offset);
        offset.ptr+=e.device->GetDescriptorHandleIncrementSize(table.Type);
        e.device->CreateShaderResourceView(mid?mid.Get():output.Get(),nullptr,offset);
        for(auto& texture:more){
            offset.ptr+=e.device->GetDescriptorHandleIncrementSize(table.Type);
            e.device->CreateShaderResourceView(texture?texture.Get():output.Get(),nullptr,offset);
        }
    }
    void copyToBackbuffer(U plane,Resource& back,bool hold=false){
        hr(directSwap->GetBuffer(directSwap->GetCurrentBackBufferIndex(),IID_PPV_ARGS(&back)),"dx12-backbuffer");
        D3D12_TEXTURE_COPY_LOCATION src{},dest{};
        src.pResource=hold?cutHold.Get():target.Get();src.Type=D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
        const U pitch=((ow+63)&~63u)*4;
        src.PlacedFootprint.Offset=UINT64(plane)*pitch*((oh+1)&~1u);
        src.PlacedFootprint.Footprint={format,ow,oh,1,pitch};
        dest.pResource=back.Get();dest.Type=D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
        transition(back,D3D12_RESOURCE_STATE_PRESENT,D3D12_RESOURCE_STATE_COPY_DEST);
        cmd->CopyTextureRegion(&dest,0,0,0,&src,nullptr);
        transition(back,D3D12_RESOURCE_STATE_COPY_DEST,D3D12_RESOURCE_STATE_PRESENT);
    }
    U finish(BYTE* dst,U options,bool pair){
        if(mid)transition(mid,writing,reading);
        for(auto& t:more)if(t)transition(t,writing,reading);
        if(presenter || directSwap)options|=0x10000;
        ID3D12DescriptorHeap* heaps[]={heap.Get()};
        cmd->SetDescriptorHeaps(1,heaps);
        cmd->SetComputeRootSignature(signature.Get());
        cmd->SetPipelineState(pipeline.Get());
        cmd->SetComputeRootDescriptorTable(0,heap->GetGPUDescriptorHandleForHeapStart());
        cmd->SetComputeRootUnorderedAccessView(1,target->GetGPUVirtualAddress());
        U rw=ow,rh=oh;
        U length=rw*rh*4;
        U constants[]={rw,rh,options,grade[0],grade[1],grade[2]};
        cmd->SetComputeRoot32BitConstants(2,6,constants,0);
        cmd->Dispatch((rw+15)/16,(rh+15)/16,pair?slots+1:1);
        transition(output,reading,writing);
        if(mid)transition(mid,reading,writing);
        for(auto& t:more)if(t)transition(t,reading,writing);
        transition(target,writing,D3D12_RESOURCE_STATE_COPY_SOURCE);
        if(presenter){
            D3D12_TEXTURE_COPY_LOCATION src{},dest{};
            src.pResource=target.Get();src.Type=D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
            src.PlacedFootprint.Footprint={format,ow,oh,1,((ow+63)&~63u)*4};
            dest.pResource=graded.Get();dest.Type=D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
            transition(graded,reading,D3D12_RESOURCE_STATE_COPY_DEST);
            cmd->CopyTextureRegion(&dest,0,0,0,&src,nullptr);
            transition(target,D3D12_RESOURCE_STATE_COPY_SOURCE,writing);
            transition(graded,D3D12_RESOURCE_STATE_COPY_DEST,D3D12_RESOURCE_STATE_COMMON);
            transition(motion,reading,D3D12_RESOURCE_STATE_COMMON);
            transition(depth,reading,D3D12_RESOURCE_STATE_COMMON);
            presenter->prepare(cmd.Get(),graded.Get(),motion.Get(),depth.Get(),interval,resetFrame);
            send();
            U frames=1+presenter->present();
            for(auto t:{std::addressof(motion),std::addressof(depth),std::addressof(graded)})transition(*t,D3D12_RESOURCE_STATE_COMMON,reading);
            return length*frames;
        }
        if(directSwap){
            Resource back;
            auto waitStart=profileFrame?stamp():0;
            presented[0]=finishPendingOriginal();
            auto waitEnd=profileFrame?stamp():0;
            if(profileFrame){finishWait=between(waitStart,waitEnd);finishGpu=finishMid=0;}
            presented[1]=presented[2]=0;
            const bool holding=holdAtCut && cutHistory && !pair;
            const bool twoPresents=pair || holding;
            if(twoPresents){
                if(holding)transition(cutHold,D3D12_RESOURCE_STATE_COPY_DEST,D3D12_RESOURCE_STATE_COPY_SOURCE);
                copyToBackbuffer(holding?0:1,back,holding);
                if(holding)transition(cutHold,D3D12_RESOURCE_STATE_COPY_SOURCE,D3D12_RESOURCE_STATE_COPY_DEST);
                send();
                const auto recordDone=profileFrame?stamp():0;
                hr(directSwap->Present(0,0),"dx12-present-midpoint");
                if(profileFrame){finishGpu=between(waitEnd,recordDone);finishMid=between(recordDone,stamp());}
                presented[1]=stamp();
            }
            copyToBackbuffer(0,back);
            const U pitch=((ow+63)&~63u)*4;
            if(cutHold){
                cmd->CopyBufferRegion(cutHold.Get(),0,target.Get(),0,UINT64(pitch)*oh);
                cutHistory=true;
            }
            if(captureOutput){
                if(!readStage)readStage=allocate(DXGI_FORMAT_UNKNOWN,UINT64(pitch)*oh,1,true);
                cmd->CopyBufferRegion(readStage.Get(),0,target.Get(),0,UINT64(pitch)*oh);
            }
            transition(target,D3D12_RESOURCE_STATE_COPY_SOURCE,writing);
            send();
            if(profileFrame)finishCopy=between(twoPresents?presented[1]:waitEnd,stamp());
            if(twoPresents){
                midpointTime=presented[1];
                halfInterval=interval*.5;
                originalPending=true;
                SubmitThreadpoolWork(originalJob);
            }else{
                hr(directSwap->Present(0,0),"dx12-present-original");
                presented[2]=stamp();
            }
            if(captureOutput){
                void* mapped=nullptr;
                const D3D12_RANGE input{0,SIZE_T(pitch)*oh};
                hr(readStage->Map(0,&input,&mapped),"dx12-snapshot");
                const BYTE* source=static_cast<const BYTE*>(mapped);
                for(U y=0;y<oh;y++)for(U x=0;x<ow;x++){
                    const BYTE* pixel=source+y*pitch+x*4;
                    BYTE* write=dst+(y*ow+x)*4;
                    write[0]=pixel[2];write[1]=pixel[1];write[2]=pixel[0];write[3]=255;
                }
                const D3D12_RANGE noWrites{};
                readStage->Unmap(0,&noWrites);
            }
            return pair?length*2:length;
        }
        cmd->CopyBufferRegion(readStage.Get(),0,target.Get(),0,pair?length*(slots+1):length);
        transition(target,D3D12_RESOURCE_STATE_COPY_SOURCE,writing);
#ifdef MTDL_BENCH
        timer.end(*this);
#endif
        send();
#ifdef MTDL_BENCH
        timer.read(*this);
        auto readStart=timer.start();
#endif
        void* ptr=nullptr;
        hr(readStage->Map(0,nullptr,&ptr),"filter-read");
        memcpy(dst,ptr,pair?length*(slots+1):length);
        D3D12_RANGE none{};
        readStage->Unmap(0,&none);
        if(mid){
            for(U i=1;pair && i<=slots;i++){
                if(!memcmp(last.data(),dst+i*length,length))pair=false;
                for(U j=0;j<i;j++)if(!memcmp(dst+j*length,dst+i*length,length))pair=false;
            }
            memcpy(last.data(),dst,length);
        }
#ifdef MTDL_BENCH
        timer.values[8]=timer.since(readStart);
#endif
        return pair?length*(slots+1):length;
    }
#ifdef MTDL_D3D12VA
    U runDecoded(D3D12VideoDecoder& decoder,double pts,bool pair,BYTE* dst,float dt,float cadence,U controls){
        if(!directSwap || !(mask&SR) || !mid)throw Error{"decode-effects",0};
        if(!decodeFx){
            decodeFx=std::make_unique<DecodePass>(*this);
            // GPU history is used only to maintain the cadence at a cut:
            // no temporal model evaluates an intermediate between scenes.
            cutHold=allocate(DXGI_FORMAT_UNKNOWN,UINT64(((ow+63)&~63u)*4)*oh,1,true,true);
            transition(cutHold,writing,D3D12_RESOURCE_STATE_COPY_DEST);
        }
        static const bool profile=GetEnvironmentVariableW(L"MTDL_XESS_TRACE",nullptr,0)!=0;
        profileFrame=profile && ((pts>=78 && pts<81) || (pts>=90 && pts<94) || (pts>=118 && pts<121));
        const auto start=profileFrame?stamp():0;
        auto& frame=decoder.at(pts);
        const auto decoded=profileFrame?stamp():0;
        const auto* AV=decoder.shown;
        if(AV->colorspace!=AVCOL_SPC_UNSPECIFIED && AV->colorspace!=AVCOL_SPC_BT709)
            throw Error{"decode-colorspace",unsigned(AV->colorspace)};
        if(AV->color_trc==AVCOL_TRC_SMPTE2084 || AV->color_trc==AVCOL_TRC_ARIB_STD_B67)
            throw Error{"decode-hdr",0};
        const bool cut=decodeFx->prepare(frame,decoder.width,decoder.height,pair,AV->color_range==AVCOL_RANGE_JPEG,(controls&32768)!=0);
        const bool reset=!pair || cut;
        const auto motionDone=profileFrame?stamp():0;
        if(mask&NR){
            bool ok=renderNrTexture();
            for(U i=0;!ok && i<(history?3u:80u);i++){Sleep(history?2:20);ok=renderNrTexture();}
            if(!ok)throw Error{"nr-frame",neural.c->reply.phase};
        }
        const auto nrDone=profileFrame?stamp():0;
        if(!history)fprintf(stderr,"decode-d3d12va 00000001\n");
        history=true;
        if(scaler.vendor)scaler.upscale(*this,reset,dt);
        else upscale(scaling.params,scaling.handle,reset,dt);
        transition(output,writing,reading);
        interval=cadence;resetFrame=reset;holdAtCut=pair && cut;
        interpolate(output,mid,frames.params,frames.handle,reset);
        const auto recorded=profileFrame?stamp():0;
        const auto result=finish(dst,(controls&0x7fff)|((controls>>14)&0x8000),!reset);
        if(profileFrame)fprintf(stderr,
            "dxtrace %.4f src=%.4f raw=%.2f motion=%.2f nr=%.2f record=%.2f wait=%.2f gpu=%.2f present=%.2f copy=%.2f total=%.2f size=%u dt=%.1f cut=%d\n",
            pts,decoder.timestamp,between(start,decoded),between(decoded,motionDone),between(motionDone,nrDone),
            between(nrDone,recorded),finishWait,finishGpu,finishMid,finishCopy,between(start,stamp()),h,dt,int(cut));
        return result;
    }
#endif
    U run(Pixels& src,const Pixels* prev,BYTE* dst,float dt,U controls){
        uint32_t* rgba=src.data();
        std::optional<Guides> hints;
        std::exception_ptr failed;
        std::jthread analysis;
        auto prior=(controls&32768) && prev?&prediction:nullptr;
        auto estimate=[&]{
#ifdef MTDL_BENCH
            auto tick=timer.start();
#endif
            hints.emplace(src,prev,w,h,prior);
#ifdef MTDL_BENCH
            timer.values[7]=timer.since(tick);
#endif
        };
        if((mask&NR) && (mask&(SR|FG)) && prev){
            // The helper uses a separate device. Estimate motion on the raw
            // pair in parallel and leave its inputs immutable until both finish.
            analysis=std::jthread([&]{
                try{estimate();}
                catch(...){failed=std::current_exception();}
            });
        }
        if(mask&NR){
#ifdef MTDL_BENCH
            auto nrBegin=std::chrono::steady_clock::now();
#endif
            if(neural.sharedTexture)transfer(color,rgba);
            auto render=[&]{return neural.sharedTexture?renderNrTexture():neural.render(rgba,enhanced.data());};
            bool ok=render();
            // Allow the auxiliary device to initialise on the first still.
            for(U i=0;!ok && i<(history?3u:80u);i++){Sleep(history?2:20);ok=render();}
            if(!ok)throw Error{"nr-frame",neural.c->reply.phase};
#ifdef MTDL_BENCH
            timer.values[0]=std::chrono::duration<float,std::milli>(std::chrono::steady_clock::now()-nrBegin).count();
#endif
            if(!neural.sharedTexture){
                retainSourceColor(src);
                rgba=enhanced.data();
            }
            history=true;
        }
#ifdef MTDL_BENCH
        auto waitStart=timer.start();
        timer.stamp(*this,0);
#endif
        bool reset=!prev;
        if((mask&(SR|FG)) || presenter){
            if(analysis.joinable())analysis.join();
            if(failed)std::rethrow_exception(failed);
            if(!hints)estimate();
            reset|=hints->cut;
#ifdef MTDL_BENCH
            timer.values[9]=timer.since(waitStart);
#endif
            transfer(depth,hints->z.data());
            transfer(motion,hints->mv.data());
            if((controls&32768) && !hints->cut)prediction.swap(hints->mv);
            else prediction.clear();
        }
        if(mask&SR){
            if(!neural.sharedTexture)transfer(color,rgba);
#ifdef MTDL_BENCH
            timer.stamp(*this,1);
#endif
            if(scaler.vendor)scaler.upscale(*this,reset,dt);
            else upscale(scaling.params,scaling.handle,reset,dt);
        }else if(neural.sharedTexture){
            transition(color,reading,D3D12_RESOURCE_STATE_COPY_SOURCE);
            transition(output,writing,D3D12_RESOURCE_STATE_COPY_DEST);
            cmd->CopyResource(output.Get(),color.Get());
            transition(output,D3D12_RESOURCE_STATE_COPY_DEST,writing);
            transition(color,D3D12_RESOURCE_STATE_COPY_SOURCE,reading);
        }else{
            transition(output,writing,reading);
            transfer(output,rgba);
            transition(output,reading,writing);
        }
#ifdef MTDL_BENCH
        if(!(mask&SR))timer.stamp(*this,1);
        timer.stamp(*this,2);
#endif
        transition(output,writing,reading);
#ifdef MTDL_BENCH
        timer.stamp(*this,3);
#endif
        interval=dt;resetFrame=reset;
        if(mid)for(U i=0;i<slots;i++)interpolate(output,i?more[i-1]:mid,frames.params,frames.handle,reset,i+1,slots);
#ifdef MTDL_BENCH
        timer.stamp(*this,4);
#endif
        return finish(dst,(controls&0x7fff)|((controls>>14)&0x8000),mid && !reset);
    }
};
int stackVideo(Engine& e,const wchar_t* root,const wchar_t* path,const wchar_t* decoderDir){
    U spec[4]{};
    if(fread(spec,4,4,stdin)!=4)return 5;
    auto [w,h,ms,mask]=spec;
    U backend=mask>>16;
    mask&=0xffff;
    HWND window=nullptr;
    if(backend>7 || bool(e.sl)!=(backend==5 || backend==6) ||
       ((backend==3 || backend==4 || backend==7) && !(mask&VideoChain::FG)))return 5;
    if(backend>=5 || backend==1 || backend==2){
        if(bool(mask&VideoChain::FG)!=(backend==7) || fread(&window,sizeof(HWND),1,stdin)!=1 ||
           !IsWindow(window) || !(GetWindowLongW(window,GWL_STYLE)&WS_CHILD))return 5;
    }
    if(w<160 || h<90 || w>1920 || h>1080 || ms<1 || ms>100 || (!mask && !window) || (mask&~176u) ||
       bool(mask&VideoChain::NR)!=bool(path))return 5;
    SharedPixels shared;
    U capacity=std::min(1920u,w*(mask&VideoChain::SR?2:1))*std::min(1080u,h*(mask&VideoChain::SR?2:1))*4;
    if(!shared.attach(capacity*((backend==3 || backend==4)?backend:(mask&VideoChain::FG)?2:1)))return 5;
#ifdef MTDL_D3D12VA
    D3D12VideoDecoder decoder;
    if(decoderDir){
        HANDLE input=nullptr;
        if(backend!=7 || fread(&input,sizeof(input),1,stdin)!=1 || !input)return 5;
        decoder.open(decoderDir,input,e.device.Get(),w,h);
    }
#else
    if(decoderDir)throw Error{"decode-build",0};
#endif
    NrSession neural;
    std::unique_ptr<VideoChain> chain;
    Pixels now,previous;
    // The two horizontal sampling positions depend only on the render plan.
    std::vector<std::pair<U,U>> taps;
    U ready=0x4f58474e,controls=0,plan=0,models=0;
    if(fwrite(&ready,4,1,wire)!=1 || fflush(wire))return 9;
    while(fread(&controls,4,1,stdin)==1){
        U sizes=0;
        if(fread(&sizes,4,1,stdin)!=1)return 5;
        const bool capture=(controls&(1u<<31))!=0;
        if(capture && backend!=7)return 5;
        controls&=~(1u<<31);
        U grade[3]{0x64646464,0x64646464,0};
        if(controls&(1u<<30)){
            controls&=~(1u<<30);
            if(fread(grade,4,3,stdin)!=3 || grade[2]>100)return 5;
            for(U i=0;i<8;i++)if(((grade[i/4]>>((i%4)*8))&255)>200)return 5;
        }
        U inputSlot=0;
        if(backend==7 && (fread(&inputSlot,4,1,stdin)!=1 || inputSlot>1))return 5;
        BYTE* frameBytes=shared.ptr+size_t(inputSlot)*capacity;
        double mediaTime=0;
        float mediaCadence=0;
        if(decoderDir && (fread(&mediaTime,sizeof(mediaTime),1,stdin)!=1 ||
            fread(&mediaCadence,sizeof(mediaCadence),1,stdin)!=1 || !std::isfinite(mediaCadence) ||
            mediaCadence<1 || mediaCadence>300))return 5;
        U outW=sizes&2047u,outH=(sizes>>16)&2047u;
        U preset=(sizes>>11)&7u,network=(sizes>>14)&3u;
        U lite=(sizes>>29)&1u;
        if((lite && !(mask&VideoChain::FG)) || (sizes>>30))return 5;
        if(preset>7 || network>2 || (preset && !(mask&VideoChain::SR)) || (network && !path))return 5;
        U selection=sizes&0x2000f800u;
        U step=1+((sizes>>27)&3u);
        if(step>3)return 5;
        if(outW<160 || outH<90 || outW>1920 || outH>1080 || outW*outH*4>capacity)return 5;
        U height=(controls>>16)&2047u;
        U nrLevel=(controls>>27)&3u;
        if(!height || height>h || height<90 || (controls>>30) || ((controls>>6)&3u)==3 || ((controls>>8)&127)>100 ||
           ((controls>>3)&7)>5)return 5;
        U width=height==h?w:std::max(160u,(w*height/h+1)&~1u);
        if(width>w || outW<width || outH<height || outW>width*2+2 || outH>height*2 ||
           (!(mask&VideoChain::SR) && (width!=outW || height!=outH)))return 5;
        bool rebuild=!chain || models!=selection || plan!=((controls>>16)&8191u) || outW!=chain->ow || outH!=chain->oh;
        if(rebuild){
            chain.reset();
            if(mask&VideoChain::NR){
                if(!neural.c)neural.open(e.device.Get(),root,path,width,height,false,nrLevel,network,backend==7);
                else if(((plan>>27)&3u)!=nrLevel || ((models>>14)&3u)!=network){
                    auto& c=*neural.c;
                    neural.configure(nrLevel,network);
                    c.request.generation=++c.generation;
                }
            }
            chain=std::make_unique<VideoChain>(e,width,height,mask,neural,outW,outH,preset,lite,root,backend,window);
            if(height!=h){
                taps.resize(width);
                for(U x=0;x<width;x++)taps[x]={(4*x+1)*w/(4*width),(4*x+3)*w/(4*width)};
            }
            if(!decoderDir){now.resize(width*height);previous.resize(width*height);}
            plan=(controls>>16)&8191u;models=selection;
        }
#ifdef MTDL_BENCH
        auto scaleStart=RtxTiming::start();
#endif
        U count=0;
#ifdef MTDL_D3D12VA
        if(decoderDir){
            std::copy_n(grade,3,chain->grade);
            chain->captureOutput=capture;
            count=chain->runDecoded(decoder,mediaTime,(controls&1)&&!rebuild,frameBytes,float(ms*step),mediaCadence,controls);
        }else
#endif
        {
        // Resolve the decoded BGRA plane before NR. Area samples reduce
        // aliasing without repeating the full 1080p upload for every stage.
        auto pixels=reinterpret_cast<const uint32_t*>(frameBytes);
        auto convert=[](U x){return 0xff000000|(x&0x00ff00)|((x&255)<<16)|((x>>16)&255);};
        if(height==h){
            for(size_t i=0;i<now.size();i++)now[i]=convert(pixels[i]);
        }else{
            // Round alternating halves in opposite directions to avoid a systematic dark bias.
            auto mean=[](U a,U b){return (a&b)+(((a^b)&0xfefefefe)>>1);};
            auto ceilMean=[&](U a,U b){return mean(a,b)+((a^b)&0x01010101);};
            for(U y=0;y<height;y++){
                U top=((4*y+1)*h/(4*height))*w,bot=((4*y+3)*h/(4*height))*w;
                for(U x=0;x<width;x++){
                    auto [left,right]=taps[x];
                    now[y*width+x]=convert(ceilMean(mean(pixels[top+left],pixels[top+right]),mean(pixels[bot+left],pixels[bot+right])));
                }
            }
        }
#ifdef MTDL_BENCH
        chain->timer.values[6]=RtxTiming::since(scaleStart);
#endif
        chain->captureOutput=capture;
        std::copy_n(grade,3,chain->grade);
        count=chain->run(now,(controls&1)&&!rebuild?&previous:nullptr,frameBytes,float(ms*step),controls);
        now.swap(previous);
        }
#ifdef MTDL_BENCH
        if(fwrite(chain->timer.values,sizeof(float),10,wire)!=10)return 9;
#endif
        if(fwrite(&count,4,1,wire)!=1)return 9;
        if(backend==7 && fwrite(chain->presented,sizeof(int64_t),3,wire)!=3)return 9;
        if(fflush(wire))return 9;
    }
    return 0;
}
