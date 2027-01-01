// Standalone offline reader for the synthetic Windows Sandbox dialogs only.
// The parent supplies the window handle. No desktop traversal, global hooks,
// clipboard or text/value patterns. SAPI writes only to a guest-local stream.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <ole2.h>
#include <uiautomation.h>
#include <sapi.h>
#include <wrl.h>
#include <atomic>
#include <memory>
#include <string>
#include <mutex>
#include <deque>
#include <cstdio>
#include <algorithm>

using Microsoft::WRL::ComPtr;
using namespace std;
static bool env(const wchar_t* name, const wchar_t* expected) {
    wchar_t buf[256]{};
    auto len=GetEnvironmentVariableW(name,buf,256);
    return len && len<256 && !_wcsicmp(buf,expected);
}

struct Feed {
    const DWORD pid;
    const HWND owner;
    mutex sync;
    deque<wstring> entries;
    atomic<bool> unsafe{false};
    Feed(DWORD p, HWND w):pid(p),owner(w){}
    bool active() const {
        DWORD actual=0;
        return owner==GetForegroundWindow() && GetWindowThreadProcessId(owner,&actual) && actual==pid;
    }
    bool owns(IUIAutomationElement* el) const {
        int p=0;
        // The managed provider sometimes returns 0 for an in-process virtual
        // child. Each event subscription and focus traversal is scoped to this HWND.
        return el && active() && SUCCEEDED(el->get_CurrentProcessId(&p)) && (p==0 || DWORD(p)==pid);
    }
    void push(wstring s) {
        if (s.empty() || !active()) return;
        if (s.size()>1200 || s.find(L"TestSecret")!=wstring::npos) {unsafe=true;return;}
        for(auto& c:s) if(c<32)c=L' ';
        lock_guard<mutex> lock(sync);
        if (entries.size()>40) {unsafe=true;return;}
        if (entries.empty() || entries.back()!=s)entries.push_back(move(s));
    }
    wstring next(){
        lock_guard<mutex> lock(sync);
        if(entries.empty())return {};
        auto value=move(entries.front());entries.pop_front();return value;
    }
    wstring label(IUIAutomationElement* el) {
        if(!owns(el))return {};
        BOOL masked=TRUE; CONTROLTYPEID type=0;
        if(FAILED(el->get_CurrentIsPassword(&masked)) || FAILED(el->get_CurrentControlType(&type)))return {};
        BSTR b=nullptr;
        if(FAILED(el->get_CurrentName(&b)) || !b)return {};
        wstring s(b,SysStringLen(b));SysFreeString(b);
        if (s.empty())return {};
        if(masked)return s+L", protected input field";
        switch(type) {
            case UIA_ButtonControlTypeId: s+=L", button";break;
            case UIA_EditControlTypeId:s+=L", text box";break;
            case UIA_ListItemControlTypeId:s+=L", Listeneintrag";break;
            case UIA_DataGridControlTypeId:s+=L", table";break;
            case UIA_CheckBoxControlTypeId:s+=L", check boxes";break;
        }
        ComPtr<IUIAutomationTogglePattern> toggle;
        ToggleState state{};
        if(SUCCEEDED(el->GetCurrentPatternAs(UIA_TogglePatternId, IID_PPV_ARGS(&toggle))) && toggle &&
            SUCCEEDED(toggle->get_CurrentToggleState(&state)))
            s+=state==ToggleState_On?L", selected":state==ToggleState_Off?L", voted out":L", partially selected";
        return s;
    }
};

struct Listener final : IUIAutomationNotificationEventHandler,IUIAutomationEventHandler {
    atomic<ULONG> refs{1};
    shared_ptr<Feed> feed;
    explicit Listener(shared_ptr<Feed> f):feed(move(f)){}
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid,void** pp) override {
        if(!pp)return E_POINTER;
        if(iid==IID_IUnknown || iid==__uuidof(IUIAutomationNotificationEventHandler))
            *pp=static_cast<IUIAutomationNotificationEventHandler*>(this);
        else if(iid==__uuidof(IUIAutomationEventHandler))*pp=static_cast<IUIAutomationEventHandler*>(this);
        else {*pp=nullptr;return E_NOINTERFACE;}
        AddRef();return S_OK;
    }
    ULONG STDMETHODCALLTYPE AddRef() override {return ++refs;}
    ULONG STDMETHODCALLTYPE Release() override {auto n=--refs;if(!n)delete this;return n;}
    HRESULT STDMETHODCALLTYPE HandleNotificationEvent(IUIAutomationElement* sender,NotificationKind,NotificationProcessing,BSTR display,BSTR) override {
        try {if(display && feed->owns(sender))feed->push(wstring(display,SysStringLen(display)));}
        catch(...){feed->unsafe=true;}
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE HandleAutomationEvent(IUIAutomationElement* sender,EVENTID) override {
        try {feed->push(feed->label(sender));}catch(...){feed->unsafe=true;}
        return S_OK;
    }
};

static int listen(DWORD pid,HWND owner) {
    auto feed=make_shared<Feed>(pid,owner);
    DWORD actual=0;
    if(!IsWindow(owner) || !GetWindowThreadProcessId(owner,&actual) || actual!=pid)return 3;
    ComPtr<IUIAutomation5> client;
    ComPtr<IUIAutomationElement> root;
    if(FAILED(CoCreateInstance(CLSID_CUIAutomation8,nullptr,CLSCTX_INPROC_SERVER,IID_PPV_ARGS(&client))) ||
        FAILED(client->ElementFromHandle(owner,&root)) || !root)return 4;
    ComPtr<ISpVoice> voice;
    ComPtr<ISpStream> stream;
    if(FAILED(CoCreateInstance(CLSID_SpVoice,nullptr,CLSCTX_INPROC_SERVER,IID_PPV_ARGS(&voice))) ||
       FAILED(CoCreateInstance(CLSID_SpStream,nullptr,CLSCTX_INPROC_SERVER,IID_PPV_ARGS(&stream))))return 5;
    WAVEFORMATEX format{WAVE_FORMAT_PCM,1,22050,44100,2,16,0};
    if(FAILED(stream->BindToFile(L"guest-reader.wav",SPFM_CREATE_ALWAYS,&SPDFID_WaveFormatEx,&format,0)) ||
       FAILED(voice->SetOutput(stream.Get(),FALSE)))return 6;
    voice->SetRate(2);
    ComPtr<Listener> handler;handler.Attach(new Listener(feed));
    if(FAILED(client->AddNotificationEventHandler(root.Get(),TreeScope_Subtree,nullptr,handler.Get())) ||
       FAILED(client->AddAutomationEventHandler(UIA_LiveRegionChangedEventId,root.Get(),TreeScope_Subtree,nullptr,handler.Get())))return 7;
    ComPtr<IUIAutomationTreeWalker> walker;
    if(FAILED(client->get_RawViewWalker(&walker)))return 12;
    puts("READY");fflush(stdout);
    wstring last;
    unsigned int count=0;
    ULONGLONG until=GetTickCount64()+60000;
    int rc=0;
    while(IsWindow(owner) && GetTickCount64()<until) {
        if(feed->unsafe){rc=8;break;}
        if(!feed->active()){Sleep(40);continue;}
        ComPtr<IUIAutomationElement> focused;
        if(SUCCEEDED(client->GetFocusedElement(&focused)) && focused && feed->owns(focused.Get())){
            auto current=focused;
            for(int depth=0;current && depth<40;++depth){
                BOOL same=FALSE;
                UIA_HWND h=nullptr;
                current->get_CurrentNativeWindowHandle(&h);
                if((h && GetAncestor(static_cast<HWND>(h),GA_ROOT)==owner) ||
                    (SUCCEEDED(client->CompareElements(current.Get(),root.Get(),&same)) && same)){
                    auto caption=feed->label(focused.Get());
                    if(!caption.empty() && last!=caption){last=caption;feed->push(move(caption));}
                    break;
                }
                ComPtr<IUIAutomationElement> parent;
                if(FAILED(walker->GetParentElement(current.Get(),&parent)))break;
                current=move(parent);
            }
        }
        auto line=feed->next();
        if(line.empty()){Sleep(40);continue;}
        if(!feed->active())continue;
        ULARGE_INTEGER pos{},end{};
        if(FAILED(stream->Seek({},STREAM_SEEK_CUR,&pos)) ||
           FAILED(voice->Speak(line.c_str(),SPF_IS_NOT_XML,nullptr)) ||
           FAILED(stream->Seek({},STREAM_SEEK_CUR,&end)) || end.QuadPart<=pos.QuadPart+256){rc=9;break;}
        string out(line.size()*4+1,0);
        auto size=WideCharToMultiByte(CP_UTF8,WC_ERR_INVALID_CHARS,line.c_str(),-1,out.data(),int(out.size()),nullptr,nullptr);
        if(!size){rc=10;break;}
        printf("SAID %llu %s\n",end.QuadPart-pos.QuadPart,out.c_str());fflush(stdout);++count;
    }
    client->RemoveAllEventHandlers();
    voice.Reset();stream->Close();
    DeleteFileW(L"guest-reader.wav");
    if(rc)return rc;
    return count && !feed->unsafe && !IsWindow(owner)?0:11;
}

int wmain(int argc,wchar_t** argv){
    wchar_t here[MAX_PATH]{};
    if(argc!=3 || !env(L"USERNAME",L"WDAGUtilityAccount") || !env(L"MTDL_UIA_ISOLATED",L"1") ||
       !env(L"MTDL_SECOND_READER",L"offline-voice") || !env(L"MULTITUNNELDL_DATA",L"C:\\mt\\UiData") ||
       !GetCurrentDirectoryW(MAX_PATH,here) || _wcsicmp(here,L"C:\\mt\\dist\\Windows") ||
       GetFileAttributesW(L"C:\\LabOut")==INVALID_FILE_ATTRIBUTES)return 1;
    if(FAILED(CoInitializeEx(nullptr,COINIT_MULTITHREADED)))return 2;
    int rc=listen(wcstoul(argv[1],nullptr,10),reinterpret_cast<HWND>(_wcstoui64(argv[2],nullptr,10)));
    CoUninitialize();return rc;
}
