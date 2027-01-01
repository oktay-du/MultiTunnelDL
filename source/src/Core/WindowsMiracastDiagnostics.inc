// Read-only Native Wi-Fi driver capability and Windows Miracast status.
// No scan, BSS list, association, radio control or settings call is used.
#include <wlanapi.h>
#include <winrt/Windows.Media.Miracast.h>
#pragma comment(lib,"wlanapi.lib")

namespace {
    using namespace winrt::Windows::Media::Miracast;
    struct wifi_diagnostic_row {
        std::wstring id,name,phy;
        int connection=-1,type=-1,software=-1,hardware=-1;
        DWORD capabilityError=0,radioError=0;
    };
    struct wifi_diagnostics {
        int wifi=-1,listening=-1,maximum=-1,takeover=-1,authorization=-1,knownPrompts=-1;
        HRESULT miracastError=S_OK;
        DWORD wlanError=0;
        std::vector<wifi_diagnostic_row> rows;
    };
    struct wlan_session {
        HANDLE handle=nullptr;
        ~wlan_session(){if(handle)WlanCloseHandle(handle,nullptr);}
    };
    struct wlan_memory {
        void* value=nullptr;
        ~wlan_memory(){if(value)WlanFreeMemory(value);}
    };
    int radio_summary(WLAN_RADIO_STATE const& data,bool hardware) {
        bool on=false,off=false;
        for(DWORD i=0;i<std::min<DWORD>(data.dwNumberOfPhys,WLAN_MAX_PHY_INDEX);i++) {
            auto state=hardware?data.PhyRadioState[i].dot11HardwareRadioState:data.PhyRadioState[i].dot11SoftwareRadioState;
            if(state==dot11_radio_state_on)on=true;
            if(state==dot11_radio_state_off)off=true;
        }
        return on?(off?3:1):(off?2:0);
    }
    void read_wlan(wifi_diagnostics& result) {
        wlan_session client;DWORD version=0;
        result.wlanError=WlanOpenHandle(2,nullptr,&version,&client.handle);
        if(result.wlanError!=ERROR_SUCCESS)return;
        PWLAN_INTERFACE_INFO_LIST list=nullptr;
        result.wlanError=WlanEnumInterfaces(client.handle,nullptr,&list);
        wlan_memory listMemory{list};
        if(result.wlanError!=ERROR_SUCCESS||!list)return;
        for(DWORD i=0;i<std::min<DWORD>(list->dwNumberOfItems,128);i++) {
            auto const& item=list->InterfaceInfo[i];
            wifi_diagnostic_row row;
            row.id=std::wstring(to_hstring(winrt::guid(item.InterfaceGuid)));
            row.name=std::wstring(item.strInterfaceDescription,wcsnlen_s(item.strInterfaceDescription,WLAN_MAX_NAME_LENGTH));
            row.connection=static_cast<int>(item.isState);
            PWLAN_INTERFACE_CAPABILITY capability=nullptr;
            row.capabilityError=WlanGetInterfaceCapability(client.handle,&item.InterfaceGuid,nullptr,&capability);
            wlan_memory capabilityMemory{capability};
            if(row.capabilityError==ERROR_SUCCESS&&capability) {
                row.type=static_cast<int>(capability->interfaceType);
                for(DWORD phy=0;phy<std::min<DWORD>(capability->dwNumberOfSupportedPhys,WLAN_MAX_PHY_INDEX);phy++) {
                    if(!row.phy.empty())row.phy+=L",";
                    row.phy+=std::to_wstring(static_cast<uint32_t>(capability->dot11PhyTypes[phy]));
                }
            }
            DWORD length=0;void* radio=nullptr;
            row.radioError=WlanQueryInterface(client.handle,&item.InterfaceGuid,wlan_intf_opcode_radio_state,nullptr,&length,&radio,nullptr);
            wlan_memory radioMemory{radio};
            if(row.radioError==ERROR_SUCCESS&&radio&&length>=sizeof(WLAN_RADIO_STATE)) {
                auto const& states=*static_cast<WLAN_RADIO_STATE const*>(radio);
                row.hardware=radio_summary(states,true);row.software=radio_summary(states,false);
            }
            result.rows.push_back(std::move(row));
        }
    }
}
extern "C" __declspec(dllexport) HRESULT __stdcall WindowsMiracastDiagnostics(void** result,int* count,
    int* wifi,int* listening,int* maximum,int* takeover,int* authorization,int* knownPrompts,HRESULT* miracastError,DWORD* wlanError) noexcept {
    if(!result||!count||!wifi||!listening||!maximum||!takeover||!authorization||!knownPrompts||!miracastError||!wlanError)return E_INVALIDARG;
    *result=nullptr;*count=0;
    try {
        auto data=std::make_unique<wifi_diagnostics>();
        try {
            apartment scope;
            auto receiver=MiracastReceiver();
            auto status=receiver.GetStatus();
            data->wifi=static_cast<int>(status.WiFiStatus());
            data->listening=static_cast<int>(status.ListeningStatus());
            data->maximum=status.MaxSimultaneousConnections();data->takeover=status.IsConnectionTakeoverSupported()?1:0;
            auto settings=receiver.GetCurrentSettings();
            data->authorization=static_cast<int>(settings.AuthorizationMethod());
            data->knownPrompts=settings.RequireAuthorizationFromKnownTransmitters()?1:0;
        }catch(...){data->miracastError=to_hresult();}
        read_wlan(*data);
        *count=static_cast<int>(data->rows.size());*wifi=data->wifi;*listening=data->listening;*maximum=data->maximum;
        *takeover=data->takeover;*authorization=data->authorization;*knownPrompts=data->knownPrompts;
        *miracastError=data->miracastError;*wlanError=data->wlanError;*result=data.release();
        return S_OK;
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall WindowsMiracastDiagnosticsRow(void* handle,int index,wchar_t* id,int idCapacity,
    wchar_t* name,int nameCapacity,wchar_t* phy,int phyCapacity,int* connection,int* type,int* software,int* hardware,
    DWORD* capabilityError,DWORD* radioError) noexcept {
    if(!handle||index<0||!connection||!type||!software||!hardware||!capabilityError||!radioError)return E_INVALIDARG;
    try{
        auto const& rows=static_cast<wifi_diagnostics*>(handle)->rows;
        if(static_cast<size_t>(index)>=rows.size())return E_INVALIDARG;
        auto const& row=rows[index];
        nearby_copy(row.id,id,idCapacity);nearby_copy(row.name,name,nameCapacity);nearby_copy(row.phy,phy,phyCapacity);
        *connection=row.connection;*type=row.type;*software=row.software;*hardware=row.hardware;
        *capabilityError=row.capabilityError;*radioError=row.radioError;return S_OK;
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall WindowsMiracastDiagnosticsClose(void* handle) noexcept {
    if(!handle)return E_INVALIDARG;
    delete static_cast<wifi_diagnostics*>(handle);return S_OK;
}
