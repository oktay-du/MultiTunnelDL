#pragma once
#include <chrono>
struct RtxTiming {
    ComPtr<ID3D12QueryHeap> heap;
    ComPtr<ID3D12Resource> results;
    UINT64 freq=0;
    float values[10]{};
    using Clock=std::chrono::steady_clock;
    static auto start(){return Clock::now();}
    static float since(Clock::time_point t){return std::chrono::duration<float,std::milli>(Clock::now()-t).count();}
    void init(Renderer& r,U preset){
        D3D12_QUERY_HEAP_DESC desc{D3D12_QUERY_HEAP_TYPE_TIMESTAMP,6,0};
        hr(r.e.device->CreateQueryHeap(&desc,IID_PPV_ARGS(&heap)),"timestamps");
        hr(r.queue->GetTimestampFrequency(&freq),"frequency");
        results=r.allocate(DXGI_FORMAT_UNKNOWN,6*sizeof(UINT64),1,true);
    }
    void stamp(Renderer& r,U i){
        r.cmd->EndQuery(heap.Get(),D3D12_QUERY_TYPE_TIMESTAMP,i);
    }
    void end(Renderer& r){
        stamp(r,5);
        r.cmd->ResolveQueryData(heap.Get(),D3D12_QUERY_TYPE_TIMESTAMP,0,6,results.Get(),0);
    }
    void read(Renderer& r){
        void* data=nullptr;
        hr(results->Map(0,nullptr,&data),"time-map");
        auto p=static_cast<UINT64*>(data);
        for(int i=1;i<6;i++)values[i]=float(1000.0*(p[i]-p[i-1])/freq);
        D3D12_RANGE none{};
        results->Unmap(0,&none);
    }
};
