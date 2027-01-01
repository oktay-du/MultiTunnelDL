/* SPDX-License-Identifier: MIT
 * Adapted from the AC Ezio presentation helper, vendor_fg.hpp.
 * Keep the versioned FG ABI separate from the older upscaler headers. */
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d12.h>
#include <dxgi1_6.h>
#include <wrl/client.h>
#include <filesystem>
#include <atomic>
#include <algorithm>
#include <memory>
#include "present_ffx_framegeneration.h"
#include "present_ffx_api_framegeneration_dx12.h"
#include "xefg_swapchain_d3d12.h"
#include "xell_d3d12.h"
#include "VideoRTX.Present.h"
namespace {
using Microsoft::WRL::ComPtr;
struct Inputs {unsigned width,height,ow,oh;float delta_ms;bool reset;};
struct VendorModule {
  HMODULE module = nullptr;
  ~VendorModule() { if (module) FreeLibrary(module); }
  void Load(const std::filesystem::path& path) {
    module = LoadLibraryExW(path.c_str(), nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!module) throw Error{"fg-api", GetLastError()};
  }
  template <class T> T Export(const char* name) const {
    auto fn = reinterpret_cast<T>(GetProcAddress(module, name));
    if (!fn) throw Error{"fg-api", ERROR_PROC_NOT_FOUND};
    return fn;
  }
};

struct AmdFrameGeneration {
  VendorModule library,api;
  PfnFfxDestroyContext destroy = nullptr;
  PfnFfxConfigure configure = nullptr;
  PfnFfxDispatch dispatch = nullptr;
  ffxContext swapchain_context = nullptr, generation = nullptr;
  ComPtr<IDXGISwapChain4> swapchain;
  std::atomic<uint64_t> generated_for = 0;
  std::atomic<uint32_t> callback_error = 0;
  bool enabled = false;

  ~AmdFrameGeneration() {
    if (swapchain_context) Drain();
    if (generation) {
      Configure(false, 0, nullptr, 0, 0);
      destroy(&generation, nullptr);
    }
    if (swapchain_context) destroy(&swapchain_context, nullptr);
  }
  void Start(const std::filesystem::path& dir, ID3D12Device* device, ID3D12CommandQueue* queue,
             IDXGIFactory4* factory, HWND window, DXGI_SWAP_CHAIN_DESC1 desc, bool hdr,
             IDXGISwapChain3** output) {
    library.Load(dir / L"amd_fidelityfx_framegeneration_dx12.dll");
    api.Load(dir / L"amd_fidelityfx_loader_dx12.dll");
    const auto create = api.Export<PfnFfxCreateContext>("ffxCreateContext");
    destroy = api.Export<PfnFfxDestroyContext>("ffxDestroyContext");
    configure = api.Export<PfnFfxConfigure>("ffxConfigure");
    dispatch = api.Export<PfnFfxDispatch>("ffxDispatch");
    ffxCreateBackendDX12Desc backend{{FFX_API_CREATE_CONTEXT_DESC_TYPE_BACKEND_DX12, nullptr}, device};
    ffxCreateContextDescFrameGenerationVersion version{
        {FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATION_VERSION, &backend.header}, FFX_FRAMEGENERATION_VERSION};
    ffxCreateContextDescFrameGeneration context{
        {FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATION, &version.header},
        uint32_t(hdr ? FFX_FRAMEGENERATION_ENABLE_HIGH_DYNAMIC_RANGE : 0),
        {desc.Width, desc.Height}, {desc.Width, desc.Height}, ffxApiGetSurfaceFormatDX12(desc.Format)};
    Check(create(&generation, &context.header, nullptr));
    ffxCreateContextDescFrameGenerationSwapChainVersionDX12 swapchain_version{
        {FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATIONSWAPCHAIN_VERSION_DX12, nullptr},
        FFX_FRAMEGENERATION_SWAPCHAIN_DX12_VERSION};
    ComPtr<IDXGISwapChain4> created;
    ffxCreateContextDescFrameGenerationSwapChainForHwndDX12 swapchain_desc{
        {FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATIONSWAPCHAIN_FOR_HWND_DX12, &swapchain_version.header},
        created.GetAddressOf(), window, &desc, nullptr, factory, queue};
    Check(create(&swapchain_context, &swapchain_desc.header, nullptr));
    swapchain = created;
    hr(created->QueryInterface(IID_PPV_ARGS(output)),"fg-chain");
  }

  uint32_t Configure(bool active, uint64_t frame, ID3D12Resource* hudless, uint32_t width, uint32_t height) {
    if (!swapchain || (!enabled && !active)) return 0;
    ffxConfigureDescFrameGeneration config{};
    config.header.type = FFX_API_CONFIGURE_DESC_TYPE_FRAMEGENERATION;
    config.swapChain = swapchain.Get();
    config.frameGenerationEnabled = active;
    config.frameID = frame;
    config.generationRect = {0, 0, int32_t(width), int32_t(height)};
    config.HUDLessColor = ffxApiGetResourceDX12(hudless, FFX_API_RESOURCE_STATE_COMMON);
    config.frameGenerationCallbackUserContext = this;
    config.frameGenerationCallback = [](ffxDispatchDescFrameGeneration* params, void* context) {
      auto& self = *static_cast<AmdFrameGeneration*>(context);
      const auto result = self.dispatch(&self.generation, &params->header);
      self.callback_error.store(result);
      if (result == FFX_API_RETURN_OK && params->numGeneratedFrames) self.generated_for.fetch_add(params->numGeneratedFrames);
      return result;
    };
    const auto result = configure(&generation, &config.header);
    if (result == FFX_API_RETURN_OK) enabled = active;
    return result;
  }

  uint32_t Prepare(ID3D12GraphicsCommandList* list, uint64_t frame, const Inputs& input,
                   ID3D12Resource* motion, ID3D12Resource* depth, ID3D12Resource* hudless) {
    const auto config = Configure(true, frame, hudless, input.ow, input.oh);
    if (config) return config;
    ffxDispatchDescFrameGenerationPrepareV2 params{};
    params.header.type = FFX_API_DISPATCH_DESC_TYPE_FRAMEGENERATION_PREPARE_V2;
    params.frameID = frame;
    params.commandList = list;
    params.renderSize = {input.width, input.height};

    params.motionVectorScale = {1.f, 1.f};
    params.frameTimeDelta = std::clamp(input.delta_ms, 1.f, 250.f);
    params.reset = input.reset != 0;
    params.cameraNear = .1f;
    params.cameraFar = 1000.f;
    params.cameraFovAngleVertical = 1.f;
    params.viewSpaceToMetersFactor = 1.f;
    params.depth = ffxApiGetResourceDX12(depth, FFX_API_RESOURCE_STATE_COMMON);
    params.motionVectors = ffxApiGetResourceDX12(motion, FFX_API_RESOURCE_STATE_COMMON);

    params.cameraUp[1]=params.cameraRight[0]=params.cameraForward[2]=1;
    return dispatch(&generation, &params.header);
  }
  void Drain() {
    ffxDispatchDescFrameGenerationSwapChainWaitForPresentsDX12 wait{
        {FFX_API_DISPATCH_DESC_TYPE_FRAMEGENERATIONSWAPCHAIN_WAIT_FOR_PRESENTS_DX12, nullptr}};
    dispatch(&swapchain_context, &wait.header);
  }
 private:
  static void Check(ffxReturnCode_t result) {
    if (result != FFX_API_RETURN_OK) throw Error{"fg-api", 0xA0000000u | result};
  }
};
struct IntelFrameGeneration {
  VendorModule xe_ll, xe_fg;
  xell_context_handle_t latency = nullptr;
  xefg_swapchain_handle_t context = nullptr;
  decltype(&xellDestroyContext) destroy_ll = nullptr;
  decltype(&xefgSwapChainDestroy) destroy_fg = nullptr;
  decltype(&xellAddMarkerData) marker = nullptr;
  decltype(&xellSleep) sleep = nullptr;
  decltype(&xefgSwapChainD3D12TagFrameResource) tag_resource = nullptr;
  decltype(&xefgSwapChainTagFrameConstants) tag_constants = nullptr;
  decltype(&xefgSwapChainSetPresentId) set_id = nullptr;
  decltype(&xefgSwapChainSetEnabled) set_enabled = nullptr;
  decltype(&xefgSwapChainGetLastPresentStatus) get_status = nullptr;
  bool enabled = false;

  ~IntelFrameGeneration() {
    if (context) destroy_fg(context);
    if (latency) destroy_ll(latency);
  }
  void Start(const std::filesystem::path& dir, ID3D12Device* device, ID3D12CommandQueue* queue,
             IDXGIFactory4* factory, HWND window, const DXGI_SWAP_CHAIN_DESC1& desc,
             IDXGISwapChain3** output) {
    xe_ll.Load(dir / L"libxell.dll");
    xe_fg.Load(dir / L"libxess_fg.dll");
    destroy_ll = xe_ll.Export<decltype(destroy_ll)>("xellDestroyContext");
    destroy_fg = xe_fg.Export<decltype(destroy_fg)>("xefgSwapChainDestroy");
    marker = xe_ll.Export<decltype(marker)>("xellAddMarkerData");
    sleep = xe_ll.Export<decltype(sleep)>("xellSleep");
    tag_resource = xe_fg.Export<decltype(tag_resource)>("xefgSwapChainD3D12TagFrameResource");
    tag_constants = xe_fg.Export<decltype(tag_constants)>("xefgSwapChainTagFrameConstants");
    set_id = xe_fg.Export<decltype(set_id)>("xefgSwapChainSetPresentId");
    set_enabled = xe_fg.Export<decltype(set_enabled)>("xefgSwapChainSetEnabled");
    get_status = xe_fg.Export<decltype(get_status)>("xefgSwapChainGetLastPresentStatus");
    Check(xe_ll.Export<decltype(&xellD3D12CreateContext)>("xellD3D12CreateContext")(device, &latency));
    Check(xe_fg.Export<decltype(&xefgSwapChainD3D12CreateContext)>("xefgSwapChainD3D12CreateContext")(device, &context));
    Check(xe_fg.Export<decltype(&xefgSwapChainSetLatencyReduction)>("xefgSwapChainSetLatencyReduction")(context, latency));
    xell_sleep_params_t sleep_options{};
    sleep_options.bLowLatencyMode = 1;
    Check(xe_ll.Export<decltype(&xellSetSleepMode)>("xellSetSleepMode")(latency, &sleep_options));
    xefg_swapchain_d3d12_init_params_t params{};
    params.maxInterpolatedFrames = 1;
    params.uiMode = XEFG_SWAPCHAIN_UI_MODE_BACKBUFFER_HUDLESS;
    Check(xe_fg.Export<decltype(&xefgSwapChainD3D12InitFromSwapChainDesc)>("xefgSwapChainD3D12InitFromSwapChainDesc")(
        context, window, &desc, nullptr, queue, factory, &params));
    Check(xe_fg.Export<decltype(&xefgSwapChainSetUiCompositionState)>("xefgSwapChainSetUiCompositionState")(
        context, XEFG_SWAPCHAIN_UI_COMPOSITION_STATE_ENABLED));
    Check(xe_fg.Export<decltype(&xefgSwapChainD3D12GetSwapChainPtr)>("xefgSwapChainD3D12GetSwapChainPtr")(
        context, IID_PPV_ARGS(output)));
  }
  uint32_t Enable(bool active) {
    if (active == enabled) return 0;
    const auto result = set_enabled(context, active);
    if (result < 0) return uint32_t(result);
    enabled = active;
    return 0;
  }
  void Begin(uint32_t frame) const {
    sleep(latency, frame);
    marker(latency, frame, XELL_INPUT_SAMPLE);
    marker(latency, frame, XELL_SIMULATION_START);
  }
  void RenderBegin(uint32_t frame) const {
    marker(latency, frame, XELL_SIMULATION_END);
    marker(latency, frame, XELL_RENDERSUBMIT_START);
  }
  uint32_t Prepare(ID3D12GraphicsCommandList* list, uint32_t frame, const Inputs& input,
                   ID3D12Resource* motion, ID3D12Resource* depth, ID3D12Resource* hudless) {
    const auto enable = Enable(true);
    if (enable) return enable;
    xefg_swapchain_frame_constant_data_t constants{};

    for(int i=0;i<4;i++) constants.viewMatrix[i*5]=constants.projectionMatrix[i*5]=1;
    constants.motionVectorScaleX = 1.f;
    constants.motionVectorScaleY = 1.f;
    constants.resetHistory = input.reset;
    constants.frameRenderTime = std::clamp(input.delta_ms, 1.f, 250.f);
    auto result = tag_constants(context, frame, &constants);
    if (result < 0) return uint32_t(result);
    constexpr xefg_swapchain_resource_type_t types[] = {
        XEFG_SWAPCHAIN_RES_MOTION_VECTOR, XEFG_SWAPCHAIN_RES_DEPTH, XEFG_SWAPCHAIN_RES_HUDLESS_COLOR};
    ID3D12Resource* resources[] = {motion, depth, hudless};
    for (unsigned i = 0; i < std::size(resources); ++i) {
      xefg_swapchain_d3d12_resource_data_t tag{types[i], XEFG_SWAPCHAIN_RV_ONLY_NOW, {},
          {i==2?input.ow:input.width, i==2?input.oh:input.height}, resources[i], D3D12_RESOURCE_STATE_COMMON};
      result = tag_resource(context, list, frame, &tag);
      if (result < 0) return uint32_t(result);
    }
    return 0;
  }
  uint32_t BeforePresent(uint32_t frame) const {
    marker(latency, frame, XELL_RENDERSUBMIT_END);
    marker(latency, frame, XELL_PRESENT_START);
    const auto result = set_id(context, frame);
    return result < 0 ? uint32_t(result) : 0;
  }
  xefg_swapchain_present_status_t AfterPresent(uint32_t frame) const {
    marker(latency, frame, XELL_PRESENT_END);
    xefg_swapchain_present_status_t status{};
    const auto result = get_status(context, &status);
    if (result < 0) status.frameGenResult = result;
    return status;
  }
 private:
  static void Check(int result) {
    if (result < 0) throw Error{"fg-api", uint32_t(result)};
  }
};


struct Presenter final:VideoPresenter {
  AmdFrameGeneration amd;
  IntelFrameGeneration intel;
  ComPtr<IDXGIFactory4> factory;
  ComPtr<IDXGISwapChain3> chain;
  unsigned w,h,frame=0,misses=0;
  bool isAmd;
  uint64_t prior=0;
  Presenter(unsigned type,const wchar_t* root,HWND window,ID3D12Device* device,ID3D12CommandQueue* queue,unsigned width,unsigned height)
    :w(width),h(height),isAmd(type==1) {
    if(!IsWindow(window))throw Error{"fg-window",0};
    hr(CreateDXGIFactory1(IID_PPV_ARGS(&factory)),"fg-factory");
    DXGI_SWAP_CHAIN_DESC1 desc{};
    desc.Width=w;desc.Height=h;desc.Format=DXGI_FORMAT_R8G8B8A8_UNORM;
    desc.SampleDesc.Count=1;desc.BufferCount=3;
    desc.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT|DXGI_USAGE_SHADER_INPUT;
    desc.SwapEffect=DXGI_SWAP_EFFECT_FLIP_DISCARD;
    desc.Scaling=DXGI_SCALING_STRETCH;
    desc.AlphaMode=DXGI_ALPHA_MODE_IGNORE;
    if(isAmd)amd.Start(root,device,queue,factory.Get(),window,desc,false,&chain);
    else intel.Start(root,device,queue,factory.Get(),window,desc,&chain);
    if(!chain)throw Error{"fg-chain",0};
  }
  ~Presenter(){
    if(isAmd)amd.Drain();
    else if(intel.context)intel.Enable(false);
  }
  void prepare(ID3D12GraphicsCommandList* list,ID3D12Resource* color,ID3D12Resource* motion,ID3D12Resource* depth,float delta,bool reset) override {
    ++frame;
    if(!isAmd){intel.Begin(frame);intel.RenderBegin(frame);}
    auto size=depth->GetDesc();
    Inputs args{unsigned(size.Width),size.Height,w,h,delta,reset};
    auto err=isAmd?amd.Prepare(list,frame,args,motion,depth,color):intel.Prepare(list,frame,args,motion,depth,color);
    if(err)throw Error{"fg-prepare",err};
    ComPtr<ID3D12Resource> back;
    hr(chain->GetBuffer(chain->GetCurrentBackBufferIndex(),IID_PPV_ARGS(&back)),"fg-buffer");
    D3D12_RESOURCE_BARRIER b[2]{};
    b[0].Transition={color,D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES,D3D12_RESOURCE_STATE_COMMON,D3D12_RESOURCE_STATE_COPY_SOURCE};
    b[1].Transition={back.Get(),D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES,D3D12_RESOURCE_STATE_PRESENT,D3D12_RESOURCE_STATE_COPY_DEST};
    list->ResourceBarrier(2,b);
    list->CopyResource(back.Get(),color);
    for(auto& a:b)std::swap(a.Transition.StateBefore,a.Transition.StateAfter);
    list->ResourceBarrier(2,b);
  }
  unsigned present() override {
    if(!isAmd)if(auto err=intel.BeforePresent(frame))throw Error{"xefg-id",err};
    auto result=chain->Present(0,0);
    hr(result,"fg-present");
    unsigned generated=0;
    if(isAmd){
      if(auto code=amd.callback_error.load())throw Error{"fsr-dispatch",code};
      auto total=amd.generated_for.load();
      generated=total>prior?1:0;
      prior=total;
    }else{
      auto status=intel.AfterPresent(frame);
      if(status.frameGenResult<0)throw Error{"xefg-status",unsigned(status.frameGenResult)};
      generated=status.framesPresented==2?1:0;
    }
    if(generated)misses=0;
    else if(++misses>30)throw Error{"fg-no-output",frame};
    return generated;
  }
};
}
std::unique_ptr<VideoPresenter> openPresenter(unsigned type,const wchar_t* dir,HWND window,ID3D12Device* device,ID3D12CommandQueue* queue,unsigned width,unsigned height){
    return std::make_unique<Presenter>(type,dir,window,device,queue,width,height);
}
