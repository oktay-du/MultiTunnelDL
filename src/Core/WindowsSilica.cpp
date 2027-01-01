#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <appmodel.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Security.Authorization.AppCapabilityAccess.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Microsoft.Windows.AI.h>
#include <winrt/Microsoft.Windows.AI.Text.h>
#include <array>
#include <string_view>
#include <cstdio>
#include <string>
#include <algorithm>

using namespace winrt;
using namespace winrt::Microsoft::Windows::AI;
using namespace winrt::Microsoft::Windows::AI::Text;

// No caller-supplied model, path, URL, command or text argument. The parent's
// local-only summary request never calls EnsureReadyAsync (Windows Update).
static int state(){
    switch(LanguageModel::GetReadyState()){
        case AIFeatureReadyState::Ready:return 0;
        case AIFeatureReadyState::NotReady:return 10;
        case AIFeatureReadyState::NotSupportedOnCurrentSystem:return 11;
        case AIFeatureReadyState::DisabledByUser:return 12;
        case AIFeatureReadyState::CapabilityMissing:return 13;
        case AIFeatureReadyState::NotCompatibleWithSystemHardware:return 14;
        case AIFeatureReadyState::OSUpdateNeeded:return 15;
        default:return 16;
    }
}
int wmain(int argc,wchar_t** argv) noexcept{
    try{
        if(argc!=2)return 20;
        std::wstring_view op=argv[1];
        bool summarize=op==L"--summary" || op==L"--summary-phi" || op==L"--summary-aion";
        bool generate=op==L"--generate" || op==L"--generate-phi" || op==L"--generate-aion";
        if(!summarize && !generate && op!=L"--identity" && op!=L"--status" && op!=L"--prepare" &&
           op!=L"--access" && op!=L"--request")return 20;
        UINT32 bytes=0;
        if(GetCurrentPackageId(&bytes,nullptr)!=ERROR_INSUFFICIENT_BUFFER || bytes>4096)return 40;
        alignas(PACKAGE_ID) BYTE id[4096]{};
        if(GetCurrentPackageId(&bytes,id)!=ERROR_SUCCESS)return 40;
        auto p=reinterpret_cast<PACKAGE_ID*>(id);
        if(!p->name || !p->publisher || std::wstring_view(p->name)!=L"MultiTunnelDL.Silica" ||
           std::wstring_view(p->publisher)!=L"CN=MultiTunnelDL")return 40;
        if(op==L"--access" || op==L"--request"){
            using namespace winrt::Windows::Security::Authorization::AppCapabilityAccess;
            init_apartment(apartment_type::single_threaded);
            auto cap=AppCapability::Create(L"systemAIModels");
            auto access=cap.CheckAccess();
            if(op==L"--request" && access==AppCapabilityAccessStatus::UserPromptRequired){
                HWND window=CreateWindowExW(WS_EX_APPWINDOW,L"STATIC",L"MultiTunnelDL – Access to local Windows AI",
                    WS_VISIBLE|WS_CAPTION|WS_SYSMENU|SS_CENTER|SS_CENTERIMAGE, CW_USEDEFAULT,CW_USEDEFAULT,440,110,
                    nullptr,nullptr,GetModuleHandle(nullptr),nullptr);
                if(!window)return 43;
                SetForegroundWindow(window);
                auto consent=cap.RequestAccessAsync();
                const auto start=GetTickCount64();
                while(consent.Status()==winrt::Windows::Foundation::AsyncStatus::Started){
                    if(!IsWindow(window) || GetTickCount64()-start>115000){consent.Cancel();return 53;}
                    MSG message{};
                    while(PeekMessage(&message,nullptr,0,0,PM_REMOVE)){TranslateMessage(&message);DispatchMessage(&message);}
                    MsgWaitForMultipleObjects(0,nullptr,FALSE,50,QS_ALLINPUT);
                }
                access=consent.GetResults();
                DestroyWindow(window);
            }
            return 50+static_cast<int>(access);
        }
        init_apartment(apartment_type::multi_threaded);
        int current=state();
        if(op==L"--prepare" && current==10){
            LanguageModel::EnsureReadyAsync().get();
            return state();
        }
        if(current || (!summarize && !generate && op!=L"--identity"))return current;
        // The model is chosen by Windows. Pin a named request to the actual
        // instance, including after a change of the Windows rollout ring.
        auto model=LanguageModel::CreateAsync().get();
        std::string name,version;
        if(auto details=model.try_as<ILanguageModel4>()){
            name=to_string(details.ModelName());
            version=to_string(details.ModelVersion());
        }
        auto clean=[](std::string& value){
            if(value.size()>128 || std::any_of(value.begin(),value.end(),[](unsigned char ch){return ch<32 || ch==127;}))value.clear();
        };
        clean(name);clean(version);
        if(op==L"--identity"){
            HANDLE out=GetStdHandle(STD_OUTPUT_HANDLE);
            if(GetFileType(out)!=FILE_TYPE_PIPE)return 20;
            std::string data=name+"\n"+version;
            DWORD written=0;
            return WriteFile(out,data.data(),static_cast<DWORD>(data.size()),&written,nullptr) && written==data.size()?0:22;
        }
        std::string family;
        for(unsigned char ch:name){
            if(ch>='A' && ch<='Z')ch+='a'-'A';
            if(ch>='a' && ch<='z')family+=static_cast<char>(ch);
        }
        if(op.ends_with(L"-aion") && family.find("aion")==std::string::npos)return 24;
        if(op.ends_with(L"-phi") && family.find("phisilica")==std::string::npos && family.find("phigpu")==std::string::npos)return 24;
        HANDLE input=GetStdHandle(STD_INPUT_HANDLE), output=GetStdHandle(STD_OUTPUT_HANDLE);
        if(GetFileType(input)!=FILE_TYPE_PIPE || GetFileType(output)!=FILE_TYPE_PIPE)return 20;
        std::array<char,24577> buffer{};
        DWORD count=0,n=0;
        while(count<buffer.size()){
            if(!ReadFile(input,buffer.data()+count,static_cast<DWORD>(buffer.size()-count),&n,nullptr)){
                if(GetLastError()==ERROR_BROKEN_PIPE)break;
                return 20;
            }
            if(!n)break;
            count+=n;
        }
        if(!count || count>=buffer.size() || memchr(buffer.data(),0,count))return 20;
        auto text=to_hstring(std::string_view(buffer.data(),count));
        SecureZeroMemory(buffer.data(),buffer.size());
        if(text.size()>6000)return 20;
        auto result=generate?model.GenerateResponseAsync(text).get():TextSummarizer(model).SummarizeAsync(text).get();
        if(result.Status()!=LanguageModelResponseStatus::Complete)return 21;
        auto reply=to_string(result.Text());
        if(reply.empty() || reply.size()>64000)return 21;
        DWORD actual=0;
        return WriteFile(output,reply.data(),static_cast<DWORD>(reply.size()),&actual,nullptr) && actual==reply.size()?0:22;
    }catch(const hresult_error& error){
        return error.code()==REGDB_E_CLASSNOTREG?41:(error.code()==E_ACCESSDENIED?42:43);
    }catch(...){return 43;}
}
