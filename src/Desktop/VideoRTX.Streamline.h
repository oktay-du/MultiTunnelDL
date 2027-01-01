// Optional Streamline presentation in the isolated player worker only.
// Adapted from Ezio Trilogy's presentation helper (c) 2026 Hartapfel, MIT.
#pragma once
#include <filesystem>
#include <sl.h>
#include <sl_dlss_g.h>
#include <sl_reflex.h>
struct SlVideo {
    HMODULE layer=nullptr, addon=nullptr;
    bool started=false;
    PFun_slShutdown* shutdown=nullptr;
    PFun_slGetFeatureFunction* lookup=nullptr;
    PFun_slSetConstants* constants=nullptr;
    PFun_slGetNewFrameToken* newToken=nullptr;
    PFun_slSetTagForFrame* tags=nullptr;
    PFun_slDLSSGSetOptions* set=nullptr;
    PFun_slDLSSGGetState* state=nullptr;
    PFun_slReflexSleep* sleep=nullptr;
    PFun_slPCLSetMarker* marker=nullptr;
    decltype(&CreateDXGIFactory2) factory=nullptr;
    decltype(&D3D12CreateDevice) create=nullptr;
    const sl::ViewportHandle view{0};
    sl::FrameToken* token=nullptr;
    unsigned frame=0,limit=0;
    ComPtr<IDXGIFactory4> dxgi;
    ComPtr<ID3D12Device> keep;
    static void check(sl::Result r,const char* action){
        if(r!=sl::Result::eOk)throw Error{action,unsigned(r)};
    }
    template<class T>T* get(const char* name){
        auto p=GetProcAddress(layer,name);
        if(!p)throw Error{name,GetLastError()};
        return reinterpret_cast<T*>(p);
    }
    template<class T>void api(sl::Feature id,const char* name,T*& target){
        void* p=nullptr;
        check(lookup(id,name,p),name);
        if(!p)throw Error{name,0};
        target=reinterpret_cast<T*>(p);
    }
    void start(const wchar_t* root){
        auto load=[&](const wchar_t* file){
            auto mod=LoadLibraryExW((std::filesystem::path(root)/file).c_str(),nullptr,
                LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR|LOAD_LIBRARY_SEARCH_SYSTEM32);
            if(!mod)throw Error{"sl-load",GetLastError()};
            return mod;
        };
        addon=load(L"MFGUnlocker.dll");
        layer=load(L"sl.interposer.dll");
        shutdown=get<PFun_slShutdown>("slShutdown");
        constants=get<PFun_slSetConstants>("slSetConstants");
        tags=get<PFun_slSetTagForFrame>("slSetTagForFrame");
        newToken=get<PFun_slGetNewFrameToken>("slGetNewFrameToken");
        lookup=get<PFun_slGetFeatureFunction>("slGetFeatureFunction");
        const sl::Feature features[]={sl::kFeatureReflex,sl::kFeaturePCL,sl::kFeatureDLSS_G};
        sl::Preferences options{};
        options.featuresToLoad=features; options.numFeaturesToLoad=3;
        options.pathsToPlugins=&root;options.numPathsToPlugins=1;
        options.projectId="af641552-d684-4671-ba95-f0c317834d42";
        options.engine=sl::EngineType::eCustom;options.engineVersion="MultiTunnelDL-1";
        options.flags=sl::PreferenceFlags::eDisableCLStateTracking|sl::PreferenceFlags::eUseDXGIFactoryProxy|
                      sl::PreferenceFlags::eUseFrameBasedResourceTagging;
        options.logLevel=sl::LogLevel::eOff;
        if(GetEnvironmentVariableW(L"MTDL_SL_DEBUG",nullptr,0)){
            options.logLevel=sl::LogLevel::eVerbose;
            options.logMessageCallback=[](sl::LogType t,const char* m){
                if(m && (t!=sl::LogType::eInfo || strstr(m,"[FrameGeneration]") || strstr(m,"interpolat")))fprintf(stderr,"diagnostic %.430s\n",m);
            };
        }
        check(get<PFun_slInit>("slInit")(options,sl::kSDKVersion),"sl-init");
        started=true;
        factory=get<decltype(CreateDXGIFactory2)>("CreateDXGIFactory2");
        create=get<decltype(D3D12CreateDevice)>("D3D12CreateDevice");
        hr(factory(0,IID_PPV_ARGS(&dxgi)),"sl-factory");
    }
    void attach(ID3D12Device* device){
        keep=device;
        check(get<PFun_slSetD3DDevice>("slSetD3DDevice")(device),"sl-device");
        auto luid=device->GetAdapterLuid();
        sl::AdapterInfo info{};info.deviceLUID=reinterpret_cast<uint8_t*>(&luid);info.deviceLUIDSizeInBytes=sizeof(luid);
        check(get<PFun_slIsFeatureSupported>("slIsFeatureSupported")(sl::kFeatureDLSS_G,info),"sl-support");
        PFun_slReflexSetOptions* reflex=nullptr;
        api(sl::kFeatureReflex,"slReflexSetOptions",reflex);
        api(sl::kFeatureReflex,"slReflexSleep",sleep);
        api(sl::kFeaturePCL,"slPCLSetMarker",marker);
        sl::ReflexOptions ro{};ro.mode=sl::ReflexMode::eLowLatency;
        check(reflex(ro),"sl-reflex");
        api(sl::kFeatureDLSS_G,"slDLSSGSetOptions",set);
        api(sl::kFeatureDLSS_G,"slDLSSGGetState",state);
    }
    void mark(sl::PCLMarker m){check(marker(m,*token),"sl-marker");}
    void off(){
        if(set){sl::DLSSGOptions o{};o.mode=sl::DLSSGMode::eOff;set(view,o);}
        limit=0;
    }
    ~SlVideo(){if(started){off();shutdown();}}
};
#include "VideoRTX.StreamlineFrame.h"
