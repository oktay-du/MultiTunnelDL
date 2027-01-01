#pragma once
#include <bcrypt.h>
#include <string>
// This experimental backend is opt-in. The Community 310.9.16 build is
// unsigned. Pin both the executable and the DLL for the whole session.
// The helper renders its own offscreen surfaces and exits with this worker.
struct NrModule {
    HANDLE lock=INVALID_HANDLE_VALUE;
    ~NrModule(){if(lock!=INVALID_HANDLE_VALUE)CloseHandle(lock);}
    void pin(const wchar_t* path,bool helper=false){
        std::wstring file(path);
        if(file.size()<22 || file.size()>1023 || file[1]!=L':' || file[2]!=L'\\' ||
           GetDriveTypeW(file.substr(0,3).c_str())!=DRIVE_FIXED ||
           !file.ends_with(helper?L"\\gitc-uplift-helper64.exe":L"\\nvngx_dlssnr.dll"))throw Error{"nr-path",0};
        lock=CreateFileW(path,GENERIC_READ,FILE_SHARE_READ,nullptr,OPEN_EXISTING,FILE_FLAG_OPEN_REPARSE_POINT|FILE_FLAG_SEQUENTIAL_SCAN,nullptr);
        BY_HANDLE_FILE_INFORMATION info{};
        if(lock==INVALID_HANDLE_VALUE || !GetFileInformationByHandle(lock,&info) ||
           (info.dwFileAttributes&FILE_ATTRIBUTE_REPARSE_POINT) || info.nFileSizeHigh || info.nFileSizeLow!=(helper?3350528:276162560))throw Error{"nr-file",0};
        wchar_t resolved[2048]={};
        auto size=GetFinalPathNameByHandleW(lock,resolved,2048,FILE_NAME_NORMALIZED);
        if(size<5 || size>=2048 || _wcsicmp(resolved+4,path))throw Error{"nr-redirect",0};
        BYTE digest[32]{};
        struct Hash {
            BCRYPT_HASH_HANDLE h=nullptr;
            ~Hash(){if(h)BCryptDestroyHash(h);}
        } hash;
        if(BCryptCreateHash(BCRYPT_SHA256_ALG_HANDLE,&hash.h,nullptr,0,nullptr,0,0)<0)throw Error{"nr-hash",1};
        std::vector<BYTE> block(1024*1024);
        DWORD bytes=0;
        while(true){
            if(!ReadFile(lock,block.data(),DWORD(block.size()),&bytes,nullptr))throw Error{"nr-read",GetLastError()};
            if(!bytes)break;
            if(BCryptHashData(hash.h,block.data(),bytes,0)<0)throw Error{"nr-hash",2};
        }
        if(BCryptFinishHash(hash.h,digest,32,0)<0)throw Error{"nr-hash",3};
        constexpr BYTE expected[]={0xCD,0xFA,0x6C,0x1E,0xC7,0x84,0x86,0x71,0x82,0x16,0x4C,0x78,0x36,0xF3,0x24,0xF0,0x87,0xB5,0xC9,0xF3,0x74,0xD0,0xC9,0xFE,0x46,0xF5,0x49,0x99,0xFE,0xAB,0xF3,0xED};
        constexpr BYTE other[]={0xA8,0xA2,0x37,0xA9,0x67,0x46,0x9C,0x45,0x5A,0x84,0x65,0x49,0x32,0xB5,0x13,0xAB,0x65,0x6F,0xBA,0xA1,0xE0,0xC4,0x45,0x04,0xB1,0xE1,0xBF,0x08,0x90,0xF9,0x02,0xB8};
        constexpr BYTE runtime[]={0x95,0x70,0x90,0x62,0xC8,0xD3,0x44,0x77,0xC6,0x6C,0x54,0x01,0x81,0x17,0xD7,0x92,0x91,0xE2,0x62,0x9F,0xFF,0xDB,0x64,0x82,0xA0,0x94,0xA4,0xBA,0xF1,0x4F,0x18,0x47};
        if(helper?memcmp(digest,runtime,32):(memcmp(digest,expected,32) && memcmp(digest,other,32)))throw Error{"nr-digest",0};
    }
};

// GITC Uplift 2.1.0 (MIT, Hussain Abdullah). Only the documented v15
// BLOCK transport. The helper owns its device and lifetime, not the player.
// The ABI is fixed-width, no pointers, paths supplied only by local setup.
struct NrSession {
    using Q=uint64_t;
    struct Control {
        U magic,version,bytes,pid;
        char build[64];
        volatile LONG state;
        LUID adapter;
        U pad; Q heartbeat;
        char error[256];
        Q generation; char settings[16384];
        struct Request {
            U kind,seq;
            LUID adapter;
            U api,transport;
            char path[1024],data[1024],app[256];
            Q generation,budget,usage;
            U drag,defaults,marker,allowed,point,retry,mask,drain,mv,present,ew,eh;
            U width,height,format,space; Q kmt;
            U revision,mapped;
            char problem[256];
            Q input,output; U when,maskFresh,motion,reserved;
            BYTE shareStop[288];
        } request;
        struct Reply {
            U seq,ok,ready,running,waited,submitted,wrote,signalled,busy,pad;
            Q completed[2];
            char error[256];
            Q handles[5],block,length;
            U pitch,reserved;
            Q extra[4];
            Q counters[5];
            U phase,hasBytes,suspended,passes,done,exhausted,deviceLost,applied;
            U fields[18];
            char message[12][256];
            BYTE tail[4116];
        } reply;
        U written,read;
        BYTE log[32768];
    };
    static_assert(sizeof(Control)==60280 && offsetof(Control,request)==16752);
    struct File {
        HANDLE h=nullptr;
        ~File(){if(h)CloseHandle(h);}
    } map,request,response,self,child;
    Control* c=nullptr;
    BYTE* frame=nullptr;
    U pitch=0;
    NrModule nr,helper;
    bool debug=false;
    bool sharedTexture=false;
    ComPtr<ID3D12Resource> sharedColor;
    ~NrSession(){
        if(child.h && WaitForSingleObject(child.h,0)==WAIT_TIMEOUT){
            if(c && c->state==1){
                c->request.kind=8; ++c->request.seq; SetEvent(request.h);
            }
            if(WaitForSingleObject(child.h,1200)==WAIT_TIMEOUT)TerminateProcess(child.h,1);
        }
        if(frame)UnmapViewOfFile(frame);
        if(c)UnmapViewOfFile(c);
    }
    void exchange(U kind){
        auto& q=c->request;
        q.kind=kind;++q.seq;
        HANDLE targets[]={response.h,child.h};
        if(!SetEvent(request.h) || WaitForMultipleObjects(2,targets,FALSE,18000)!=WAIT_OBJECT_0)
            throw Error{"nr-timeout",kind};
        auto& r=c->reply;
        if(!r.ok || r.seq!=q.seq || r.deviceLost){
            if(debug)fprintf(stderr,"nr reply %.220s\n",r.error);
            throw Error{"nr-reply",kind};
        }
        c->read=c->written;
    }
    void configure(U level,U network){
        if(level>3 || network>2)throw Error{"nr-preset",network};
        sprintf_s(c->settings,"Enabled=1\nResolutionMode=%u\nResolutionPresent=%u\nPreset=%u\n",level,level,network);
    }
    void open(ID3D12Device* device,const wchar_t* root,const wchar_t* file,U w,U h,bool test=false,U level=0,U network=0,bool useSharedTexture=false){
        sharedTexture=useSharedTexture;
        debug=test;
        std::wstring exe=std::wstring(root)+L"\\gitc-uplift-helper64.exe";
        helper.pin(exe.c_str(),true);nr.pin(file);
        SECURITY_ATTRIBUTES sa{sizeof(sa),nullptr,TRUE};
        map.h=CreateFileMappingW(INVALID_HANDLE_VALUE,&sa,PAGE_READWRITE,0,sizeof(Control),nullptr);
        request.h=CreateEventW(&sa,FALSE,FALSE,nullptr);
        response.h=CreateEventW(&sa,FALSE,FALSE,nullptr);
        self.h=OpenProcess(SYNCHRONIZE,TRUE,GetCurrentProcessId());
        if(!map.h || !response.h || !request.h || !self.h)throw Error{"nr-ipc",GetLastError()};
        c=static_cast<Control*>(MapViewOfFile(map.h,FILE_MAP_ALL_ACCESS,0,0,sizeof(Control)));
        if(!c)throw Error{"nr-share",GetLastError()};
        c->magic=0x464c5055;c->version=15;c->bytes=sizeof(Control);
        strcpy_s(c->build,"2.1.0+d633e09");
        c->adapter=device->GetAdapterLuid();
        c->generation=1;
        configure(level,network);
        auto& q=c->request;
        q.adapter=c->adapter;q.api=5;q.transport=sharedTexture?4:1;
        wchar_t temp[MAX_PATH+1]{};
        auto n=GetTempPathW(MAX_PATH,temp);
        if(!n || n>=MAX_PATH ||
           !WideCharToMultiByte(CP_UTF8,WC_ERR_INVALID_CHARS,file,-1,q.path,1024,nullptr,nullptr) ||
           !WideCharToMultiByte(CP_UTF8,WC_ERR_INVALID_CHARS,temp,-1,q.data,1024,nullptr,nullptr))
            throw Error{"nr-config",0};
        strcpy_s(q.app,"MultiTunnelDL.VideoRTX.exe");
        q.generation=1;q.allowed=1;q.width=w;q.height=h;
        q.format=DXGI_FORMAT_R8G8B8A8_UNORM;q.space=1;q.when=1;
        HANDLE shared[]={map.h,request.h,response.h,self.h};
        SIZE_T size=0;
        InitializeProcThreadAttributeList(nullptr,1,0,&size);
        std::vector<BYTE> buffer(size);
        STARTUPINFOEXW start{};
        start.StartupInfo.cb=sizeof(start);
        start.lpAttributeList=reinterpret_cast<LPPROC_THREAD_ATTRIBUTE_LIST>(buffer.data());
        if(!InitializeProcThreadAttributeList(start.lpAttributeList,1,0,&size))throw Error{"nr-attributes",GetLastError()};
        PROCESS_INFORMATION pi{};
        wchar_t args[256]{};
        swprintf_s(args,L"gitc-uplift-helper64.exe --block %p --request %p --reply %p --game %p",map.h,request.h,response.h,self.h);
        bool started=UpdateProcThreadAttribute(start.lpAttributeList,0,PROC_THREAD_ATTRIBUTE_HANDLE_LIST,shared,sizeof(shared),nullptr,nullptr)
            && CreateProcessW(exe.c_str(),args,nullptr,nullptr,TRUE,EXTENDED_STARTUPINFO_PRESENT|CREATE_NO_WINDOW,
                              nullptr,root,&start.StartupInfo,&pi);
        auto error=GetLastError();
        DeleteProcThreadAttributeList(start.lpAttributeList);
        if(!started)throw Error{"nr-start",error};
        child.h=pi.hProcess;CloseHandle(pi.hThread);
        for(int i=0;i<1000 && !c->state && WaitForSingleObject(child.h,10)==WAIT_TIMEOUT;++i){}
        if(c->state!=1 || c->pid!=pi.dwProcessId){
            if(debug)fprintf(stderr,"nr %.240s\n",c->error);
            throw Error{"nr-handshake",U(c->state)};
        }
        exchange(1);
    }
    // SHARED_CPU orders the devices via the IPC reply. Pixel data crosses
    // processes in a single same-adapter GPU allocation.
    bool acquireTexture(ID3D12Device* device){
        exchange(2);
        auto& r=c->reply;
        if(r.handles[0]){
            File fromHelper;
            if(!DuplicateHandle(child.h,HANDLE(r.handles[0]),GetCurrentProcess(),&fromHelper.h,0,FALSE,
                                DUPLICATE_SAME_ACCESS|DUPLICATE_CLOSE_SOURCE))
                throw Error{"nr-shared-handle",GetLastError()};
            ComPtr<ID3D12Resource> incoming;
            hr(device->OpenSharedHandle(fromHelper.h,IID_PPV_ARGS(&incoming)),"nr-open-texture");
            const auto d=incoming->GetDesc();
            if(d.Dimension!=D3D12_RESOURCE_DIMENSION_TEXTURE2D || d.Width!=c->request.width ||
               d.Height!=c->request.height || d.Format!=DXGI_FORMAT_R8G8B8A8_UNORM ||
               d.DepthOrArraySize!=1 || d.MipLevels!=1 || d.SampleDesc.Count!=1)
                throw Error{"nr-texture-format",0};
            sharedColor=std::move(incoming);
        }
        if(r.exhausted)throw Error{"nr-unavailable",r.phase};
        return r.ready && sharedColor;
    }
    bool enhanceTexture(){
        exchange(3);
        const auto& r=c->reply;
        if(r.exhausted)throw Error{"nr-unavailable",r.phase};
        return r.wrote && r.signalled && r.submitted && r.applied;
    }
    bool render(const uint32_t* rgba,uint32_t* dst){
        auto& q=c->request;
        auto& r=c->reply;
        exchange(2);
        if(r.block){
            if(frame){UnmapViewOfFile(frame);frame=nullptr;}
            pitch=r.pitch;
            if(pitch<4*q.width || pitch>4*q.width+4096 || r.length<Q(pitch)*(q.height-1)+4*q.width || r.length>128ull*1024*1024)
                throw Error{"nr-size",pitch};
            File texture;
            if(!DuplicateHandle(child.h,HANDLE(r.block),GetCurrentProcess(),&texture.h,0,FALSE,DUPLICATE_SAME_ACCESS|DUPLICATE_CLOSE_SOURCE))
                throw Error{"nr-surface",GetLastError()};
            frame=static_cast<BYTE*>(MapViewOfFile(texture.h,FILE_MAP_READ|FILE_MAP_WRITE,0,0,size_t(r.length)));
            if(!frame)throw Error{"nr-map",GetLastError()};
            q.mapped=1;
        }
        if(frame && r.ready){
            for(U y=0;y<q.height;y++)memcpy(frame+y*pitch,rgba+y*q.width,q.width*4);
            exchange(3);
            if(r.wrote && r.signalled && r.submitted && r.applied){
                for(U y=0;y<q.height;y++)memcpy(dst+y*q.width,frame+y*pitch,q.width*4);
                return true;
            }
        }
        if(debug && (q.seq<6 || q.seq%30==0)){
            fprintf(stderr,"nr state=%u ready=%u wrote=%u applied=%u passes=%u\n",r.phase,r.ready,r.wrote,r.applied,r.done);
            for(int i:{0,1,2,4,5})if(*r.message[i])fprintf(stderr,"  %.160s\n",r.message[i]);
        }
        if(r.exhausted)throw Error{"nr-unavailable",r.phase};
        return false;
    }
};
