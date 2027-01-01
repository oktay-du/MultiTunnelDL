// The temporary AWDL adapter belongs to this session only. All IP Helper
// operations are scoped to the LUID returned by WintunCreateAdapter.
#include <ws2ipdef.h>
#include <iphlpapi.h>
#pragma comment(lib,"iphlpapi.lib")

namespace awdl_tun {
    using create_fn=void* (WINAPI*)(LPCWSTR,LPCWSTR,const GUID*);
    using close_fn=void (WINAPI*)(void*);
    using luid_fn=void (WINAPI*)(void*,NET_LUID*);
    using start_fn=void* (WINAPI*)(void*,DWORD);
    using end_fn=void (WINAPI*)(void*);
    using event_fn=HANDLE (WINAPI*)(void*);
    using receive_fn=BYTE* (WINAPI*)(void*,DWORD*);
    using release_fn=void (WINAPI*)(void*,const BYTE*);
    using allocate_fn=BYTE* (WINAPI*)(void*,DWORD);
    using send_fn=void (WINAPI*)(void*,const BYTE*);

    void check_status(ULONG status) {
        if(status!=NO_ERROR)check_hresult(HRESULT_FROM_WIN32(status));
    }
    template<class T> T lookup(HMODULE module,const char* name) {
        auto result=reinterpret_cast<T>(GetProcAddress(module,name));
        if(!result)check_hresult(HRESULT_FROM_WIN32(ERROR_PROC_NOT_FOUND));
        return result;
    }
    struct session {
        HMODULE module=nullptr;
        void* adapter=nullptr;
        void* ring=nullptr;
        close_fn close=nullptr;
        end_fn end=nullptr;
        event_fn read_event=nullptr;
        receive_fn receive=nullptr;
        release_fn release=nullptr;
        allocate_fn allocate=nullptr;
        send_fn send=nullptr;
        NET_LUID luid{};
        NET_IFINDEX index=0;
        MIB_UNICASTIPADDRESS_ROW address{};
        bool address_added=false;

        ~session() {
            if(ring&&end)end(ring);
            if(address_added)DeleteUnicastIpAddressEntry(&address);
            if(adapter&&close)close(adapter);
            if(module)FreeLibrary(module);
        }
        void isolate(ADDRESS_FAMILY family,bool required) {
            MIB_IPINTERFACE_ROW row{};
            InitializeIpInterfaceEntry(&row);
            row.Family=family;row.InterfaceLuid=luid;
            ULONG status=GetIpInterfaceEntry(&row);
            if(!required&&(status==ERROR_NOT_FOUND||status==ERROR_FILE_NOT_FOUND))return;
            check_status(status);
            row.UseAutomaticMetric=FALSE;
            row.Metric=9999;
            row.DisableDefaultRoutes=TRUE;
            row.AdvertiseDefaultRoute=FALSE;
            row.AdvertisingEnabled=FALSE;
            row.ForwardingEnabled=FALSE;
            row.WeakHostSend=FALSE;
            row.WeakHostReceive=FALSE;
            row.RouterDiscoveryBehavior=RouterDiscoveryDisabled;
            if(family==AF_INET6)row.NlMtu=1500;
            check_status(SetIpInterfaceEntry(&row));
            check_status(GetIpInterfaceEntry(&row));
            if(row.Metric!=9999||row.UseAutomaticMetric||!row.DisableDefaultRoutes||
                row.ForwardingEnabled||row.AdvertisingEnabled||row.WeakHostSend||row.WeakHostReceive)
                check_hresult(HRESULT_FROM_WIN32(ERROR_INVALID_STATE));
        }
        void verify(ADDRESS_FAMILY family,bool required) const {
            MIB_IPINTERFACE_ROW row{};
            InitializeIpInterfaceEntry(&row);row.Family=family;row.InterfaceLuid=luid;
            ULONG status=GetIpInterfaceEntry(&row);
            if(!required&&(status==ERROR_NOT_FOUND||status==ERROR_FILE_NOT_FOUND))return;
            check_status(status);
            if(row.Metric!=9999||row.UseAutomaticMetric||!row.DisableDefaultRoutes||
                row.AdvertiseDefaultRoute||row.ForwardingEnabled||row.AdvertisingEnabled||
                row.WeakHostSend||row.WeakHostReceive||row.RouterDiscoveryBehavior!=RouterDiscoveryDisabled||
                (family==AF_INET6&&row.NlMtu!=1500))
                check_hresult(HRESULT_FROM_WIN32(ERROR_INVALID_STATE));
        }
        void verify_routes() const {
            MIB_IPFORWARD_TABLE2* table=nullptr;
            check_status(GetIpForwardTable2(AF_UNSPEC,&table));
            bool valid=true;
            for(ULONG i=0;i<table->NumEntries;i++) {
                const auto& route=table->Table[i];
                if(route.InterfaceLuid.Value!=luid.Value)continue;
                const auto& prefix=route.DestinationPrefix;
                if(prefix.PrefixLength==0){valid=false;break;}
                if(prefix.Prefix.si_family==AF_INET6) {
                    const auto* bytes=reinterpret_cast<const BYTE*>(&prefix.Prefix.Ipv6.sin6_addr);
                    // Link-local unicast and multicast only. There must be
                    // no global IPv6 route via this temporary interface.
                    if(!((prefix.PrefixLength>=10&&bytes[0]==0xfe&&(bytes[1]&0xc0)==0x80)||
                        (prefix.PrefixLength>=8&&bytes[0]==0xff))){valid=false;break;}
                } else if(prefix.Prefix.si_family==AF_INET) {
                    const auto* bytes=reinterpret_cast<const BYTE*>(&prefix.Prefix.Ipv4.sin_addr);
                    if(!((prefix.PrefixLength>=16&&bytes[0]==169&&bytes[1]==254)||
                        (prefix.PrefixLength>=4&&(bytes[0]&0xf0)==0xe0)||
                        (prefix.PrefixLength==32&&bytes[0]==255&&bytes[1]==255&&bytes[2]==255&&bytes[3]==255))){
                        valid=false;break;
                    }
                } else {valid=false;break;}
            }
            FreeMibTable(table);
            if(!valid)check_hresult(HRESULT_FROM_WIN32(ERROR_INVALID_STATE));
        }

        void open(LPCWSTR dll,LPCWSTR alias,const GUID& id,const BYTE* ipv6) {
            // Creating a uniquely named adapter is the only adapter
            // management operation exposed here. Refuse an existing alias.
            NET_LUID previous{};
            if(ConvertInterfaceAliasToLuid(alias,&previous)==NO_ERROR)
                check_hresult(HRESULT_FROM_WIN32(ERROR_ALREADY_EXISTS));
            module=LoadLibraryExW(dll,nullptr,LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR|LOAD_LIBRARY_SEARCH_SYSTEM32);
            if(!module)check_hresult(HRESULT_FROM_WIN32(GetLastError()));
            const auto create=lookup<create_fn>(module,"WintunCreateAdapter");
            close=lookup<close_fn>(module,"WintunCloseAdapter");
            const auto get_luid=lookup<luid_fn>(module,"WintunGetAdapterLUID");
            const auto start=lookup<start_fn>(module,"WintunStartSession");
            end=lookup<end_fn>(module,"WintunEndSession");
            read_event=lookup<event_fn>(module,"WintunGetReadWaitEvent");
            receive=lookup<receive_fn>(module,"WintunReceivePacket");
            release=lookup<release_fn>(module,"WintunReleaseReceivePacket");
            allocate=lookup<allocate_fn>(module,"WintunAllocateSendPacket");
            send=lookup<send_fn>(module,"WintunSendPacket");
            adapter=create(alias,L"MultiTunnelDL AWDL",&id);
            if(!adapter)check_hresult(HRESULT_FROM_WIN32(GetLastError()));
            get_luid(adapter,&luid);
            check_status(ConvertInterfaceLuidToIndex(&luid,&index));
            NET_LUID actual{};
            check_status(ConvertInterfaceAliasToLuid(alias,&actual));
            if(actual.Value!=luid.Value||index==0)check_hresult(HRESULT_FROM_WIN32(ERROR_INVALID_STATE));
            // No gateway, DNS server, IPv4 address or forwarding is added.
            // Keep all default routes on the user's other interfaces.
            isolate(AF_INET6,true);
            isolate(AF_INET,false);
            ring=start(adapter,4*1024*1024);
            if(!ring)check_hresult(HRESULT_FROM_WIN32(GetLastError()));
            InitializeUnicastIpAddressEntry(&address);
            address.InterfaceLuid=luid;
            address.Address.Ipv6.sin6_family=AF_INET6;
            memcpy(&address.Address.Ipv6.sin6_addr,ipv6,16);
            address.Address.Ipv6.sin6_scope_id=index;
            address.PrefixOrigin=IpPrefixOriginManual;
            address.SuffixOrigin=IpSuffixOriginManual;
            address.ValidLifetime=0xffffffff;
            address.PreferredLifetime=0xffffffff;
            address.OnLinkPrefixLength=64;
            check_status(CreateUnicastIpAddressEntry(&address));
            address_added=true;
        }
    };
}

extern "C" __declspec(dllexport) HRESULT __stdcall AwdlTunOpen(wchar_t const* dll,wchar_t const* alias,
    GUID const* id,BYTE const* address,int address_length,void** output,UINT32* index) noexcept {
    if(!output||!index)return E_INVALIDARG;
    *output=nullptr;*index=0;
    if(!dll||!alias||!id||!address||address_length!=16||address[0]!=0xfe||address[1]!=0x80||
        wcsncmp(alias,L"awdl-mtdl-",10)!=0||wcsnlen_s(alias,40)>39||wcsnlen_s(dll,32768)>32767)return E_INVALIDARG;
    try{
        auto result=std::make_unique<awdl_tun::session>();
        result->open(dll,alias,*id,address);
        *index=result->index;*output=result.release();
        return S_OK;
    }catch(...){return to_hresult();}
}

extern "C" __declspec(dllexport) HRESULT __stdcall AwdlTunRead(void* handle,HANDLE cancelled,
    BYTE* output,int capacity,int* length) noexcept {
    if(!handle||!cancelled||!output||capacity<1500||!length)return E_INVALIDARG;
    *length=0;
    auto& value=*static_cast<awdl_tun::session*>(handle);
    HANDLE waits[2]={cancelled,value.read_event(value.ring)};
    if(!waits[1])return E_FAIL;
    while(WaitForSingleObject(cancelled,0)==WAIT_TIMEOUT) {
        DWORD size=0;auto packet=value.receive(value.ring,&size);
        if(packet) {
            if(size<=static_cast<DWORD>(capacity)&&size>0) {
                memcpy(output,packet,size);
                *length=static_cast<int>(size);
            }
            value.release(value.ring,packet);
            return *length?S_OK:S_FALSE;
        }
        DWORD error=GetLastError();
        if(error!=ERROR_NO_MORE_ITEMS)return HRESULT_FROM_WIN32(error);
        DWORD wait=WaitForMultipleObjects(2,waits,FALSE,250);
        if(wait==WAIT_OBJECT_0||wait==WAIT_TIMEOUT)return S_FALSE;
        if(wait!=WAIT_OBJECT_0+1)return HRESULT_FROM_WIN32(GetLastError());
    }
    return S_FALSE;
}
extern "C" __declspec(dllexport) HRESULT __stdcall AwdlTunStatus(void* handle,BOOL* preferred) noexcept {
    if(!handle||!preferred)return E_INVALIDARG;
    *preferred=FALSE;
    try{
        auto& value=*static_cast<awdl_tun::session*>(handle);
        value.verify(AF_INET6,true);value.verify(AF_INET,false);value.verify_routes();
        auto address=value.address;
        awdl_tun::check_status(GetUnicastIpAddressEntry(&address));
        if(address.DadState==IpDadStateDuplicate||address.DadState==IpDadStateInvalid)
            return HRESULT_FROM_WIN32(ERROR_DUP_NAME);
        *preferred=address.DadState==IpDadStatePreferred;
        return S_OK;
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall AwdlTunWrite(void* handle,BYTE const* data,int length) noexcept {
    if(!handle||!data||length<40||length>1500)return E_INVALIDARG;
    auto& value=*static_cast<awdl_tun::session*>(handle);
    auto packet=value.allocate(value.ring,static_cast<DWORD>(length));
    if(!packet) {
        DWORD error=GetLastError();
        return error==ERROR_BUFFER_OVERFLOW?S_FALSE:HRESULT_FROM_WIN32(error);
    }
    memcpy(packet,data,length);value.send(value.ring,packet);return S_OK;
}
extern "C" __declspec(dllexport) HRESULT __stdcall AwdlTunClose(void* handle) noexcept {
    if(!handle)return E_INVALIDARG;
    delete static_cast<awdl_tun::session*>(handle);
    return S_OK;
}
