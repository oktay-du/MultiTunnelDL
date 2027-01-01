#pragma once
struct Error {const char* stage;unsigned code;};
void hr(HRESULT v,const char* stage);
struct VideoPresenter {
    virtual void prepare(ID3D12GraphicsCommandList*,ID3D12Resource*,ID3D12Resource*,ID3D12Resource*,float,bool)=0;
    virtual unsigned present()=0;
    virtual ~VideoPresenter()=default;
};
std::unique_ptr<VideoPresenter> openPresenter(unsigned,const wchar_t*,HWND,ID3D12Device*,ID3D12CommandQueue*,unsigned,unsigned);
