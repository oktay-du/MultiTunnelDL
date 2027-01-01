#pragma once
struct SlPresenter final:VideoPresenter{
    SlVideo& s;
    HWND owner;
    unsigned w,h,count,stalls=0,flags=0;
    bool configured=false,enabled=false;
    ComPtr<IDXGISwapChain3> chain;
    ComPtr<ID3D12CommandQueue> queue;
    SlPresenter(SlVideo& ctx,HWND window,ID3D12CommandQueue* q,unsigned width,unsigned height,unsigned requested):
      s(ctx),owner(GetAncestor(window,GA_ROOT)),w(width),h(height),count(requested),queue(q){
        DXGI_SWAP_CHAIN_DESC1 d{};
        d.Width=w;d.Height=h;d.BufferCount=2;d.Format=DXGI_FORMAT_R8G8B8A8_UNORM;
        d.SampleDesc.Count=1;d.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT|DXGI_USAGE_SHADER_INPUT;
        d.SwapEffect=DXGI_SWAP_EFFECT_FLIP_DISCARD;d.Scaling=DXGI_SCALING_STRETCH;
        d.AlphaMode=DXGI_ALPHA_MODE_IGNORE;
        ComPtr<IDXGIFactory5> newer;
        BOOL allow=FALSE;
        if(SUCCEEDED(s.dxgi.As(&newer)) && SUCCEEDED(newer->CheckFeatureSupport(DXGI_FEATURE_PRESENT_ALLOW_TEARING,&allow,sizeof(allow))) && allow){
            d.Flags=DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING;flags=DXGI_PRESENT_ALLOW_TEARING;
        }
        ComPtr<IDXGISwapChain1> made;
        hr(s.dxgi->CreateSwapChainForHwnd(q,window,&d,nullptr,nullptr,&made),"sl-swap");
        hr(made.As(&chain),"sl-swap3");
    }
    ~SlPresenter(){s.off();}
    void prepare(ID3D12GraphicsCommandList* list,ID3D12Resource* color,ID3D12Resource* motion,ID3D12Resource* depth,float,bool reset)override{
        ++s.frame;
        s.token=nullptr;
        s.check(s.newToken(s.token,&s.frame),"sl-frame");
        if(!s.token)throw Error{"sl-token",0};
        s.check(s.sleep(*s.token),"sl-sleep");
        s.mark(sl::PCLMarker::eSimulationStart);
        s.mark(sl::PCLMarker::eSimulationEnd);
        s.mark(sl::PCLMarker::eRenderSubmitStart);
        auto size=motion->GetDesc();
        unsigned rw=unsigned(size.Width),rh=size.Height;
        sl::Constants c{};
        for(auto a:{&c.cameraViewToClip,&c.clipToCameraView,&c.clipToLensClip,&c.clipToPrevClip,&c.prevClipToClip}){
            a->setRow(0,{1,0,0,0});a->setRow(1,{0,1,0,0});a->setRow(2,{0,0,1,0});a->setRow(3,{0,0,0,1});
        }
        c.cameraPos={0,0,0};c.cameraRight={1,0,0};c.cameraUp={0,1,0};c.cameraFwd={0,0,1};
        c.cameraNear=.1f;c.cameraFar=1000;c.cameraFOV=1;c.cameraAspectRatio=float(w)/h;
        c.motionVectorsInvalidValue=-FLT_MAX;c.depthInverted=sl::eFalse;c.cameraMotionIncluded=sl::eTrue;
        c.motionVectors3D=sl::eFalse;c.cameraPinholeOffset={0,0};c.orthographicProjection=sl::eFalse;c.reset=(reset || !s.limit)?sl::eTrue:sl::eFalse;
        c.jitterOffset={0,0};c.mvecScale={1.f/rw,1.f/rh};
        s.check(s.constants(c,*s.token,s.view),"sl-constants");
        sl::Extent low{0,0,rw,rh},high{0,0,w,h};
        sl::Resource mv{sl::ResourceType::eTex2d,motion,D3D12_RESOURCE_STATE_COMMON};
        sl::Resource z{sl::ResourceType::eTex2d,depth,D3D12_RESOURCE_STATE_COMMON};
        sl::Resource image{sl::ResourceType::eTex2d,color,D3D12_RESOURCE_STATE_COMMON};
        constexpr auto life=sl::ResourceLifecycle::eValidUntilPresent;
        const sl::ResourceTag labels[]={{&mv,sl::kBufferTypeMotionVectors,life,&low},
            {&z,sl::kBufferTypeDepth,life,&low},{&image,sl::kBufferTypeHUDLessColor,life,&high},
            {nullptr,sl::kBufferTypeBackbuffer,life,&high}};
        s.check(s.tags(*s.token,s.view,labels,4,nullptr),"sl-tags");
        sl::DLSSGOptions o{};
        o.mode=s.limit>=count?sl::DLSSGMode::eOn:sl::DLSSGMode::eOff;
        o.numFramesToGenerate=s.limit>=count?count:1;
        o.flags=sl::DLSSGFlags::eRetainResourcesWhenOff;
        o.numBackBuffers=2;o.colorWidth=w;o.colorHeight=h;o.mvecDepthWidth=rw;o.mvecDepthHeight=rh;
        o.colorBufferFormat=o.hudLessBufferFormat=DXGI_FORMAT_R8G8B8A8_UNORM;
        o.mvecBufferFormat=DXGI_FORMAT_R32G32_FLOAT;o.depthBufferFormat=DXGI_FORMAT_R32_FLOAT;
        o.enableUserInterfaceRecomposition=sl::eFalse;
        // The frame token counter survives resize and quality changes. A new
        // swap chain still needs its own off -> on transition after probing.
        bool requested=o.mode==sl::DLSSGMode::eOn;
        if(!configured || enabled!=requested){
            s.check(s.set(s.view,o),"sl-enable");
            configured=true;enabled=requested;
        }
        ComPtr<ID3D12Resource> back;
        hr(chain->GetBuffer(chain->GetCurrentBackBufferIndex(),IID_PPV_ARGS(&back)),"sl-buffer");
        D3D12_RESOURCE_BARRIER b[2]{};
        b[0].Transition={color,D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES,D3D12_RESOURCE_STATE_COMMON,D3D12_RESOURCE_STATE_COPY_SOURCE};
        b[1].Transition={back.Get(),D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES,D3D12_RESOURCE_STATE_PRESENT,D3D12_RESOURCE_STATE_COPY_DEST};
        list->ResourceBarrier(2,b);list->CopyResource(back.Get(),color);
        for(auto& a:b)std::swap(a.Transition.StateBefore,a.Transition.StateAfter);
        list->ResourceBarrier(2,b);
    }
    unsigned present()override{
        s.mark(sl::PCLMarker::eRenderSubmitEnd);
        s.mark(sl::PCLMarker::ePresentStart);
        hr(chain->Present(0,flags),"sl-present");
        s.mark(sl::PCLMarker::ePresentEnd);
        sl::DLSSGState state{};
        s.check(s.state(s.view,state,nullptr),"sl-state");
        if(auto value=state.lastPresentInputsProcessingCompletionFenceValue;state.inputsProcessingCompletionFence && value)
            hr(queue->Wait(static_cast<ID3D12Fence*>(state.inputsProcessingCompletionFence),value),"sl-wait");
        s.limit=state.numFramesToGenerateMax;
        if(s.frame==3 || s.frame==14 || s.frame==21)
            fprintf(stderr,"sl-presented %08x\n",(s.limit<<16)|state.numFramesActuallyPresented);
        if(state.status!=sl::DLSSGStatus::eOk)throw Error{"sl-status",unsigned(state.status)};
        if(state.numFramesActuallyPresented==count+1){stalls=0;return count;}
        // NVIDIA may pause generated presents in the background. Keep the
        // real video running and resume interpolation when focus comes back.
        if(GetForegroundWindow()!=owner || IsIconic(owner)){stalls=0;return 0;}
        if(++stalls>55 || (stalls>4 && s.limit<count))throw Error{"sl-limit",s.limit};
        return 0;
    }
};