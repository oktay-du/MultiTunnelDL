#pragma once
#include <chrono>
#include "ffx_api_dx12.h"
#include "ffx_upscale.h"
#include "xess_d3d12.h"
// D3D12 FidelityFX 3.1 API (SDK 1.1.3) and XeSS 2.0.1 headers.
struct VideoUpscaler {
    U vendor=0;
    HMODULE dll=nullptr;
    ffxContext fsr=nullptr;
    xess_context_handle_t xess=nullptr;
    template<typename T> T fn(const char* name){
        auto ptr=GetProcAddress(dll,name);
        if(!ptr)throw Error{"api",GetLastError()};
        return reinterpret_cast<T>(ptr);
    }
    ~VideoUpscaler() noexcept{
        if(xess)if(auto destroy=reinterpret_cast<decltype(&xessDestroyContext)>(GetProcAddress(dll,"xessDestroyContext")))destroy(xess);
        if(fsr)if(auto destroy=reinterpret_cast<PfnFfxDestroyContext>(GetProcAddress(dll,"ffxDestroyContext")))destroy(&fsr,nullptr);
        if(dll)FreeLibrary(dll);
    }
    void init(Renderer& r,U preset,const wchar_t* root){
        if(preset<5)return;
        vendor=preset;
        wchar_t path[32768]{};
        // Only the adjacent, pinned version locked by VideoRtx is allowed.
        if(swprintf_s(path,L"%ls\\%ls",root,vendor==5?L"amd_fidelityfx_dx12.dll":vendor==7?L"amd_fidelityfx_upscaler_dx12.dll":L"libxess.dll")<0)
            throw Error{"runtime-path",0};
        dll=LoadLibraryExW(path,nullptr,LOAD_LIBRARY_SEARCH_SYSTEM32);
        if(!dll)throw Error{"runtime-load",GetLastError()};
        if(vendor==5 || vendor==7){
            ffxCreateBackendDX12Desc backend{};
            backend.header.type=FFX_API_CREATE_CONTEXT_DESC_TYPE_BACKEND_DX12;
            backend.device=r.e.device.Get();
            ffxCreateContextDescUpscale create{};
            create.header.type=FFX_API_CREATE_CONTEXT_DESC_TYPE_UPSCALE;
            create.header.pNext=&backend.header;
            create.flags=FFX_UPSCALE_ENABLE_AUTO_EXPOSURE;
            create.maxRenderSize={r.w,r.h};create.maxUpscaleSize={r.ow,r.oh};
            // FSR 4 uses the versioned SDK 2 provider interface. Do not
            // accept automatic substitution of the bundled FSR 3 provider.
            ffxOverrideVersion selected{};
            struct ApiVersion {ffxCreateContextDescHeader header; uint32_t version;} api{};
            if(vendor==7){
                uint64_t count=32,ids[32]{};
                const char* names[32]{};
                ffxQueryDescGetVersions q{{FFX_API_QUERY_DESC_TYPE_GET_VERSIONS,nullptr},
                    FFX_API_CREATE_CONTEXT_DESC_TYPE_UPSCALE,backend.device,&count,ids,names};
                if(fn<PfnFfxQuery>("ffxQuery")(nullptr,&q.header))throw Error{"fsr4-query",0};
                unsigned best=0;
                for(U i=0;i<count && i<32;i++){
                    if(!names[i])continue;
                    auto name=names[i];
                    while(*name && (*name<'0'||*name>'9'))++name;
                    unsigned major=0,minor=0,patch=0;
                    if(sscanf_s(name,"%u.%u.%u",&major,&minor,&patch)<2 || major!=4)continue;
                    unsigned score=1+(minor<<12)+patch;
                    if(score>best){selected.versionId=ids[i];best=score;}
                }
                if(!selected.versionId)throw Error{"fsr4-device",0};
                api.header={0x0001000bu,&backend.header};
                api.version=(4u<<22)|(1u<<12)|2u;
                selected.header={FFX_API_DESC_TYPE_OVERRIDE_VERSION,&api.header};
                create.header.pNext=&selected.header;
            }
            auto code=fn<PfnFfxCreateContext>("ffxCreateContext")(&fsr,&create.header,nullptr);
            if(code)throw Error{"fsr-create",code};
            if(vendor==7){
                struct Provider {ffxQueryDescHeader header; uint64_t id; const char* name;} actual{{6u,nullptr}};
                if(fn<PfnFfxQuery>("ffxQuery")(&fsr,&actual.header) || actual.id!=selected.versionId)
                    throw Error{"fsr4-provider",0};
            }
        }else{
            auto code=fn<decltype(&xessD3D12CreateContext)>("xessD3D12CreateContext")(r.e.device.Get(),&xess);
            if(code<0)throw Error{"xess-create",U(code)};
            xess_d3d12_init_params_t init{};
            init.outputResolution={r.ow,r.oh};
            init.qualitySetting=r.h*5>r.oh*3?XESS_QUALITY_SETTING_QUALITY:XESS_QUALITY_SETTING_PERFORMANCE;
            init.initFlags=XESS_INIT_FLAG_LDR_INPUT_COLOR;
            code=fn<decltype(&xessD3D12Init)>("xessD3D12Init")(xess,&init);
            if(code<0)throw Error{"xess-init",U(code)};
        }
    }
    void upscale(Renderer& r,bool reset,float dt){
        if(vendor==5 || vendor==7){
            ffxDispatchDescUpscale d{};
            d.header.type=FFX_API_DISPATCH_DESC_TYPE_UPSCALE;
            d.commandList=r.cmd.Get();
            d.color=ffxApiGetResourceDX12(r.color.Get());
            d.motionVectors=ffxApiGetResourceDX12(r.motion.Get());
            d.depth=ffxApiGetResourceDX12(r.depth.Get());
            d.output=ffxApiGetResourceDX12(r.output.Get(),FFX_API_RESOURCE_STATE_UNORDERED_ACCESS);
            d.renderSize={r.w,r.h};d.upscaleSize={r.ow,r.oh};
            d.motionVectorScale={1,1};d.frameTimeDelta=dt;d.reset=reset;d.preExposure=1;
            d.cameraNear=.1f;d.cameraFar=1000;d.cameraFovAngleVertical=1.0f;d.viewSpaceToMetersFactor=1;
            auto code=fn<PfnFfxDispatch>("ffxDispatch")(&fsr,&d.header);
            if(code)throw Error{"fsr-dispatch",code};
        }else{
            xess_d3d12_execute_params_t d{};
            d.pColorTexture=r.color.Get();d.pDepthTexture=r.depth.Get();
            d.pVelocityTexture=r.motion.Get();d.pOutputTexture=r.output.Get();
            d.exposureScale=1;d.resetHistory=reset;d.inputWidth=r.w;d.inputHeight=r.h;
            auto code=fn<decltype(&xessD3D12Execute)>("xessD3D12Execute")(xess,r.cmd.Get(),&d);
            if(code<0)throw Error{"xess-exec",U(code)};
        }
    }
};
