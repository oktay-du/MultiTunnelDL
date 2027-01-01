#pragma once
#ifdef MTDL_D3D12VA
#include "VideoRTX.Decode.convert.h"
#include "VideoRTX.Decode.flow.h"

// Only the four-byte scene score is read by the host. Decoded pixels,
// colour, motion and depth are held by the graphics device.
struct DecodePass {
    Renderer& r;
    ComPtr<ID3D12RootSignature> signature;
    ComPtr<ID3D12PipelineState> converter,estimator;
    ComPtr<ID3D12DescriptorHeap> heap;
    Resource y,uv,current,history,gpuMotion,gpuDepth,zero,score,scoreRead;
    bool hasHistory=false,motionValid=false;
    unsigned decodedWidth=0,decodedHeight=0;

    explicit DecodePass(Renderer& renderer):r(renderer){
        D3D12_DESCRIPTOR_RANGE range[]{
            {D3D12_DESCRIPTOR_RANGE_TYPE_SRV,5,0,0,0},
            {D3D12_DESCRIPTOR_RANGE_TYPE_UAV,4,0,0,5}};
        D3D12_ROOT_PARAMETER p[2]{};
        p[0].ParameterType=D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE;
        p[0].DescriptorTable={2,range};
        p[1].ParameterType=D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS;
        p[1].Constants={0,0,7};
        D3D12_ROOT_SIGNATURE_DESC layout{2,p,0,nullptr,D3D12_ROOT_SIGNATURE_FLAG_NONE};
        ComPtr<ID3DBlob> blob;
        hr(D3D12SerializeRootSignature(&layout,D3D_ROOT_SIGNATURE_VERSION_1,&blob,nullptr),"decode-layout");
        auto device=r.e.device.Get();
        hr(device->CreateRootSignature(0,blob->GetBufferPointer(),blob->GetBufferSize(),IID_PPV_ARGS(&signature)),"decode-root");
        D3D12_COMPUTE_PIPELINE_STATE_DESC pipeline{};
        pipeline.pRootSignature=signature.Get();
        pipeline.CS={RTX_DECODE_CONVERT,sizeof(RTX_DECODE_CONVERT)};
        hr(device->CreateComputePipelineState(&pipeline,IID_PPV_ARGS(&converter)),"decode-convert");
        pipeline.CS={RTX_DECODE_FLOW,sizeof(RTX_DECODE_FLOW)};
        hr(device->CreateComputePipelineState(&pipeline,IID_PPV_ARGS(&estimator)),"decode-flow");
        D3D12_DESCRIPTOR_HEAP_DESC descriptors{D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV,9,D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE,0};
        hr(device->CreateDescriptorHeap(&descriptors,IID_PPV_ARGS(&heap)),"decode-views");
        current=r.allocate(Renderer::format,r.w,r.h,true);
        history=r.allocate(Renderer::format,r.w,r.h);
        gpuMotion=r.allocate(DXGI_FORMAT_R32G32_FLOAT,r.w,r.h,true);
        gpuDepth=r.allocate(DXGI_FORMAT_R32_FLOAT,r.w,r.h,true);
        zero=r.allocate(DXGI_FORMAT_UNKNOWN,4,1);
        score=r.allocate(DXGI_FORMAT_UNKNOWN,4,1,true,true);
        scoreRead=r.allocate(DXGI_FORMAT_UNKNOWN,4,1,true);
        void* memory=nullptr;
        const D3D12_RANGE none{};
        hr(zero->Map(0,&none,&memory),"decode-zero");
        memset(memory,0,4);
        zero->Unmap(0,nullptr);
    }

    void copyPlane(ID3D12Resource* source,unsigned subresource,Resource& plane){
        constexpr auto common=D3D12_RESOURCE_STATE_COMMON;
        constexpr auto srcState=D3D12_RESOURCE_STATE_COPY_SOURCE;
        constexpr auto dstState=D3D12_RESOURCE_STATE_COPY_DEST;
        D3D12_RESOURCE_BARRIER barrier{};
        barrier.Type=D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
        barrier.Transition={source,subresource,common,srcState};
        r.cmd->ResourceBarrier(1,&barrier);
        r.transition(plane,Renderer::reading,dstState);
        D3D12_TEXTURE_COPY_LOCATION from{},to{};
        from.pResource=source;from.Type=D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;from.SubresourceIndex=subresource;
        to.pResource=plane.Get();to.Type=D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
        r.cmd->CopyTextureRegion(&to,0,0,0,&from,nullptr);
        std::swap(barrier.Transition.StateBefore,barrier.Transition.StateAfter);
        r.cmd->ResourceBarrier(1,&barrier);
        r.transition(plane,dstState,Renderer::reading);
    }

    bool prepare(const AVD3D12VAFrame& frame,unsigned sourceWidth,unsigned sourceHeight,
                 bool previous,bool fullRange,bool predict){
        const auto desc=frame.texture->GetDesc();
        if(desc.Format!=DXGI_FORMAT_NV12 || desc.Width<sourceWidth || desc.Width>2048 ||
           desc.Height<sourceHeight || desc.Height>1152 || desc.MipLevels!=1 ||
           frame.subresource_index<0 || frame.subresource_index>=desc.DepthOrArraySize ||
           !frame.sync_ctx.fence)
            throw Error{"decode-surface-format",unsigned(desc.Format)};
        if(!y || decodedWidth!=desc.Width || decodedHeight!=desc.Height){
            decodedWidth=unsigned(desc.Width);decodedHeight=desc.Height;
            y=r.allocate(DXGI_FORMAT_R8_UNORM,decodedWidth,decodedHeight);
            uv=r.allocate(DXGI_FORMAT_R8G8_UNORM,decodedWidth/2,decodedHeight/2);
            hasHistory=false;
        }
        hr(r.queue->Wait(frame.sync_ctx.fence,frame.sync_ctx.fence_value),"decode-frame-fence");
        copyPlane(frame.texture,unsigned(frame.subresource_index),y);
        copyPlane(frame.texture,unsigned(frame.subresource_index)+desc.DepthOrArraySize,uv);
        auto device=r.e.device.Get();
        auto descriptor=heap->GetCPUDescriptorHandleForHeapStart();
        auto stride=device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        for(auto texture:{y.Get(),uv.Get(),history.Get(),current.Get(),r.motion.Get()}){
            device->CreateShaderResourceView(texture,nullptr,descriptor);
            descriptor.ptr+=stride;
        }
        for(auto texture:{current.Get(),gpuMotion.Get(),gpuDepth.Get()}){
            device->CreateUnorderedAccessView(texture,nullptr,nullptr,descriptor);
            descriptor.ptr+=stride;
        }
        D3D12_UNORDERED_ACCESS_VIEW_DESC storage{};
        storage.ViewDimension=D3D12_UAV_DIMENSION_BUFFER;
        storage.Format=DXGI_FORMAT_R32_TYPELESS;
        storage.Buffer.NumElements=1;
        storage.Buffer.Flags=D3D12_BUFFER_UAV_FLAG_RAW;
        device->CreateUnorderedAccessView(score.Get(),nullptr,&storage,descriptor);
        constexpr auto writing=Renderer::writing, reading=Renderer::reading;
        constexpr auto src=D3D12_RESOURCE_STATE_COPY_SOURCE,dst=D3D12_RESOURCE_STATE_COPY_DEST;
        r.transition(score,writing,dst);
        r.cmd->CopyBufferRegion(score.Get(),0,zero.Get(),0,4);
        r.transition(score,dst,writing);
        ID3D12DescriptorHeap* heaps[]{heap.Get()};
        r.cmd->SetDescriptorHeaps(1,heaps);
        r.cmd->SetComputeRootSignature(signature.Get());
        r.cmd->SetComputeRootDescriptorTable(0,heap->GetGPUDescriptorHandleForHeapStart());
        const unsigned constants[]{r.w,r.h,sourceWidth,sourceHeight,previous && hasHistory,fullRange,predict && previous && hasHistory && motionValid};
        r.cmd->SetComputeRoot32BitConstants(1,7,constants,0);
        r.cmd->SetPipelineState(converter.Get());
        r.cmd->Dispatch((r.w+15)/16,(r.h+15)/16,1);
        r.transition(current,writing,reading);
        r.cmd->SetPipelineState(estimator.Get());
        r.cmd->Dispatch((r.w+95)/96,(r.h+95)/96,1);
        for(auto pair:{std::pair{std::addressof(current),std::addressof(r.color)},std::pair{std::addressof(current),std::addressof(history)},
                       std::pair{std::addressof(gpuMotion),std::addressof(r.motion)},std::pair{std::addressof(gpuDepth),std::addressof(r.depth)}}){
            auto before=pair.first==std::addressof(current)?reading:writing;
            r.transition(*pair.first,before,src);
            r.transition(*pair.second,reading,dst);
            r.cmd->CopyResource(pair.second->Get(),pair.first->Get());
            r.transition(*pair.first,src,before);
            r.transition(*pair.second,dst,reading);
        }
        r.transition(current,reading,writing);
        r.transition(score,writing,src);
        r.cmd->CopyBufferRegion(scoreRead.Get(),0,score.Get(),0,4);
        r.transition(score,src,writing);
        r.send();
        void* mapped=nullptr;
        const D3D12_RANGE range{0,4},none{};
        hr(scoreRead->Map(0,&range,&mapped),"decode-scene");
        unsigned count=*static_cast<const unsigned*>(mapped);
        scoreRead->Unmap(0,&none);
        const bool cut=previous && hasHistory && count*2>((r.w+11)/12)*((r.h+11)/12);
        motionValid=previous && hasHistory && !cut;
        hasHistory=true;
        return cut;
    }
};
#endif
