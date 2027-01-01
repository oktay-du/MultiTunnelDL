// Only public nearby protocol markers are retained by BLE discovery. Apple
// contact hashes, CDP device hashes and opaque Nearby identities stay in the
// advertising packet and are never exported or logged.
#include <winrt/Windows.Devices.Bluetooth.h>
#include <winrt/Windows.Devices.Bluetooth.Advertisement.h>
#include <winrt/Windows.Devices.Bluetooth.GenericAttributeProfile.h>
#include <winrt/Windows.Devices.Radios.h>

namespace {
    using namespace winrt::Windows::Devices::Bluetooth;
    using namespace winrt::Windows::Devices::Bluetooth::Advertisement;
    using namespace winrt::Windows::Devices::Bluetooth::GenericAttributeProfile;
    using namespace winrt::Windows::Devices::Radios;
    struct ble_nearby_row {
        uint64_t address=0;
        int type=2,signal=-128,flags=0,seen=0;
        std::wstring name;
    };
    const guid googleFast{0x0000fe2c,0x0000,0x1000,{0x80,0x00,0x00,0x80,0x5f,0x9b,0x34,0xfb}};
    const guid googleNearby{0x0000fef3,0x0000,0x1000,{0x80,0x00,0x00,0x80,0x5f,0x9b,0x34,0xfb}};
    const guid mtaAdvertisement{0x00003331,0x0000,0x1000,{0x80,0x00,0x00,0x81,0x23,0x45,0x67,0x89}};
    const guid mtaService{0x00009955,0x0000,0x1000,{0x80,0x00,0x00,0x80,0x5f,0x9b,0x34,0xfb}};
    const guid mtaStatus{0x00009954,0x0000,0x1000,{0x80,0x00,0x00,0x80,0x5f,0x9b,0x34,0xfb}};
    const guid mtaP2p{0x00009953,0x0000,0x1000,{0x80,0x00,0x00,0x80,0x5f,0x9b,0x34,0xfb}};
    int ble_markers(BluetoothLEAdvertisement const& advertisement) {
        int flags=0;
        for(auto const& manufacturer:advertisement.ManufacturerData()) {
            auto bytes=nearby_bytes(manufacturer.Data(),255);
            if(manufacturer.CompanyId()==0x004c) {
                size_t offset=0;
                while(offset+2<=bytes.size()) {
                    int type=bytes[offset++];size_t length=bytes[offset++];
                    if(length>bytes.size()-offset)break;
                    if(type==5 && length==18 && (bytes[offset+8]==1 || bytes[offset+8]==3))flags|=1;
                    offset+=length;
                }
            }
            if(manufacturer.CompanyId()==0x0006 && bytes.size()>=27 && bytes[0]==1 &&
                (bytes[1]>>5)==1 && (bytes[2]>>5)==1) {
                if((bytes[3]&8)!=0 && (bytes[2]&31)==1)flags|=8;
                else if((bytes[3]&4)!=0)flags|=16;
                else flags|=32;
            }
        }
        for(auto const& section:advertisement.DataSections()) {
            if(section.DataType()!=0x16)continue;
            auto bytes=nearby_bytes(section.Data(),255);
            if(bytes.size()<2)continue;
            uint16_t uuid=static_cast<uint16_t>(bytes[0]|bytes[1]<<8);
            if(uuid==0xfe2c && bytes.size()>=7 && bytes[2]==0xfc && bytes[3]==0x12 && bytes[4]==0x8e)flags|=2;
            else if(uuid==0xfef3)flags|=4;
        }
        for(auto const& uuid:advertisement.ServiceUuids()) {
            if(uuid==googleNearby)flags|=4;
            if(uuid==mtaAdvertisement || uuid==mtaService)flags|=128;
        }
        return flags;
    }
    struct ble_nearby_scan {
        std::mutex gate;
        std::map<std::pair<uint64_t,int>,ble_nearby_row> devices;
        bool active=true,includeOther=false;
        int threshold=-95;
        void observe(BluetoothLEAdvertisementReceivedEventArgs const& args) noexcept {
            try {
                int signal=args.RawSignalStrengthInDBm();
                if(signal<threshold || signal>20)return;
                auto advertisement=args.Advertisement();
                int flags=ble_markers(advertisement);
                ble_nearby_row row;row.address=args.BluetoothAddress();row.signal=signal;row.flags=flags;
                if(!row.address || row.address>0xffffffffffffULL)return;
                try{row.type=static_cast<int>(args.BluetoothAddressType());if(args.IsConnectable())row.flags|=64;}catch(...){}
                if(!flags && !includeOther) {
                    std::lock_guard lock(gate);
                    auto prior=devices.find(std::make_pair(row.address,row.type));
                    if(prior==devices.end())return;
                    flags=prior->second.flags;row.flags|=flags;
                }
                row.name=std::wstring(advertisement.LocalName());
                if(row.name.empty() && (flags&128)!=0) {
                    for(auto const& section:advertisement.DataSections()) {
                        if(section.DataType()!=0x16)continue;
                        auto bytes=nearby_bytes(section.Data(),255);
                        if(bytes.size()<29 || bytes[0]!=0xff || bytes[1]!=0xff)continue;
                        size_t size=0;
                        while(size<16 && bytes[12+size]!=0 && bytes[12+size]!=9)++size;
                        if(size)row.name=std::wstring(to_hstring(std::string(reinterpret_cast<char const*>(bytes.data()+12),size)));
                        break;
                    }
                }
                if(row.name.size()>160)row.name.resize(160);
                std::lock_guard lock(gate);
                if(!active)return;
                auto key=std::make_pair(row.address,row.type);auto existing=devices.find(key);
                if(existing==devices.end()) {
                    if(devices.size()>=128)return;
                    row.seen=1;devices.emplace(key,std::move(row));
                } else {
                    existing->second.flags|=row.flags;
                    existing->second.signal=row.signal;
                    if(!row.name.empty())existing->second.name=std::move(row.name);
                    existing->second.seen=std::min(existing->second.seen+1,100000);
                }
            }catch(...){}
        }
        std::vector<ble_nearby_row> finish() {
            std::lock_guard lock(gate);active=false;
            std::vector<ble_nearby_row> rows;
            for(auto& [key,value]:devices)rows.push_back(std::move(value));
            devices.clear();return rows;
        }
    };
    template<typename T> auto ble_wait(T const& operation,HANDLE cancel,DWORD milliseconds) {
        ULONGLONG until=GetTickCount64()+milliseconds;
        while(operation.Status()==winrt::Windows::Foundation::AsyncStatus::Started) {
            if(WaitForSingleObject(cancel,50)==WAIT_OBJECT_0 || GetTickCount64()>=until) {
                operation.Cancel();throw hresult_error(HRESULT_FROM_WIN32(ERROR_CANCELLED));
            }
        }
        return operation.GetResults();
    }
}

namespace {
    BluetoothLEDevice mta_device(uint64_t address,int type,HANDLE cancel) {
        if(!address || address>0xffffffffffffULL || type<0 || type>1)throw hresult_error(E_INVALIDARG);
        auto value=ble_wait(BluetoothLEDevice::FromBluetoothAddressAsync(address,
            static_cast<BluetoothAddressType>(type)),cancel,10000);
        if(!value || value.BluetoothAddress()!=address || static_cast<int>(value.BluetoothAddressType())!=type)
            throw hresult_error(E_ACCESSDENIED);
        return value;
    }
    GattCharacteristic mta_characteristic(GattDeviceService const& service,guid const& uuid,HANDLE cancel) {
        auto values=ble_wait(service.GetCharacteristicsForUuidAsync(uuid,BluetoothCacheMode::Uncached),cancel,10000);
        if(values.Status()!=GattCommunicationStatus::Success || values.Characteristics().Size()!=1)
            throw hresult_error(E_FAIL);
        return values.Characteristics().GetAt(0);
    }
    GattDeviceService mta_service(BluetoothLEDevice const& device,HANDLE cancel) {
        auto services=ble_wait(device.GetGattServicesForUuidAsync(mtaService,BluetoothCacheMode::Uncached),cancel,10000);
        if(services.Status()!=GattCommunicationStatus::Success || services.Services().Size()!=1)throw hresult_error(E_FAIL);
        return services.Services().GetAt(0);
    }
    std::vector<uint8_t> mta_read(GattDeviceService const& service,HANDLE cancel) {
        auto characteristic=mta_characteristic(service,mtaStatus,cancel);
        auto read=ble_wait(characteristic.ReadValueAsync(BluetoothCacheMode::Uncached),cancel,10000);
        if(read.Status()!=GattCommunicationStatus::Success)throw hresult_error(E_FAIL);
        auto bytes=nearby_bytes(read.Value(),4096);
        if(bytes.empty())throw hresult_error(E_FAIL);
        return bytes;
    }
    struct mta_offer_state {
        std::mutex gate;
        bool active=true,received=false;
        std::vector<uint8_t> offer;
        hstring peerId;
        HANDLE ready=CreateEventW(nullptr,TRUE,FALSE,nullptr);
        ~mta_offer_state(){if(ready)CloseHandle(ready);}
    };
    fire_and_forget mta_write_received(std::shared_ptr<mta_offer_state> state,GattWriteRequestedEventArgs args) {
        try {
            auto defer=args.GetDeferral();
            try {
            auto request=co_await args.GetRequestAsync();
            if(request) {
                bool accepted=false;
                if(args.Session().DeviceId().Id()==state->peerId && request.Offset()==0) {
                    auto bytes=nearby_bytes(request.Value(),4096);
                    std::lock_guard lock(state->gate);
                    if(state->active && !state->received && !bytes.empty()) {
                        state->offer=std::move(bytes);state->received=true;accepted=true;
                    }
                }
                if(request.Option()==GattWriteOption::WriteWithResponse) {
                    if(accepted)request.Respond();else request.RespondWithProtocolError(0x03);
                }
                if(accepted)SetEvent(state->ready);
            }
            }catch(...){}
            defer.Complete();
        }catch(...){}
    }
}
extern "C" __declspec(dllexport) HRESULT __stdcall MtaGattStatus(uint64_t address,int type,HANDLE cancel,uint8_t* result,int capacity,int* length) noexcept {
    if(!cancel || !result || !length || capacity<4096)return E_INVALIDARG;*length=0;
    try {
        apartment scope;auto device=mta_device(address,type,cancel);auto service=mta_service(device,cancel);
        auto bytes=mta_read(service,cancel);
        if(bytes.size()>static_cast<size_t>(capacity))return E_INVALIDARG;
        std::copy(bytes.begin(),bytes.end(),result);*length=static_cast<int>(bytes.size());
        return S_OK;
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall MtaGattWrite(uint64_t address,int type,uint8_t const* expected,int expectedLength,
    uint8_t const* offer,int offerLength,HANDLE cancel) noexcept {
    if(!cancel || !expected || !offer || expectedLength<1 || expectedLength>4096 || offerLength<1 || offerLength>4096)return E_INVALIDARG;
    try {
        apartment scope;auto device=mta_device(address,type,cancel);auto service=mta_service(device,cancel);
        auto status=mta_read(service,cancel);
        if(status.size()!=static_cast<size_t>(expectedLength) || !std::equal(status.begin(),status.end(),expected))return E_ACCESSDENIED;
        auto characteristic=mta_characteristic(service,mtaP2p,cancel);
        auto data=nearby_buffer(std::vector<uint8_t>(offer,offer+offerLength));
        auto result=ble_wait(characteristic.WriteValueAsync(data,GattWriteOption::WriteWithResponse),cancel,15000);
        return result==GattCommunicationStatus::Success?S_OK:E_FAIL;
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall MtaGattReceive(uint64_t address,int type,uint8_t const* status,int statusLength,
    int seconds,HANDLE cancel,uint8_t* result,int capacity,int* length,int* advertising) noexcept {
    if(!cancel || !status || statusLength<1 || statusLength>4096 || !result || capacity<4096 || !length || !advertising ||
        seconds<1 || seconds>600)return E_INVALIDARG;
    *length=0;*advertising=0;
    try {
        apartment scope;
        auto selected=mta_device(address,type,cancel);
        auto state=std::make_shared<mta_offer_state>();
        if(!state->ready)return HRESULT_FROM_WIN32(GetLastError());
        state->peerId=selected.BluetoothDeviceId().Id();
        auto created=ble_wait(GattServiceProvider::CreateAsync(mtaService),cancel,10000);
        if(created.Error()!=BluetoothError::Success)return E_FAIL;
        auto service=created.ServiceProvider();
        GattLocalCharacteristicParameters readParameters;
        readParameters.CharacteristicProperties(GattCharacteristicProperties::Read);
        readParameters.ReadProtectionLevel(GattProtectionLevel::Plain);
        readParameters.StaticValue(nearby_buffer(std::vector<uint8_t>(status,status+statusLength)));
        auto readable=ble_wait(service.Service().CreateCharacteristicAsync(mtaStatus,readParameters),cancel,10000);
        if(readable.Error()!=BluetoothError::Success)return E_FAIL;
        GattLocalCharacteristicParameters writeParameters;
        writeParameters.CharacteristicProperties(GattCharacteristicProperties::Write|GattCharacteristicProperties::WriteWithoutResponse);
        writeParameters.WriteProtectionLevel(GattProtectionLevel::Plain);
        auto writable=ble_wait(service.Service().CreateCharacteristicAsync(mtaP2p,writeParameters),cancel,10000);
        if(writable.Error()!=BluetoothError::Success)return E_FAIL;
        auto write=writable.Characteristic().WriteRequested(auto_revoke,[state](auto const&,auto const& args){mta_write_received(state,args);});
        GattServiceProviderAdvertisingParameters parameters;
        parameters.IsConnectable(true);parameters.IsDiscoverable(true);
        GattServiceProvider marker{nullptr};
        auto markerResult=ble_wait(GattServiceProvider::CreateAsync(mtaAdvertisement),cancel,10000);
        if(markerResult.Error()==BluetoothError::Success)marker=markerResult.ServiceProvider();
        service.StartAdvertising(parameters);
        if(marker) {
            try{marker.StartAdvertising(parameters);}catch(...){marker=nullptr;}
        }
        HANDLE waits[]={cancel,state->ready};
        ULONGLONG until=GetTickCount64()+static_cast<ULONGLONG>(seconds)*1000;
        while(GetTickCount64()<until) {
            auto current=service.AdvertisementStatus();
            if(current==GattServiceProviderAdvertisementStatus::Aborted)break;
            if(current==GattServiceProviderAdvertisementStatus::Started || current==GattServiceProviderAdvertisementStatus::StartedWithoutAllAdvertisementData)
                *advertising=1;
            if(marker && marker.AdvertisementStatus()==GattServiceProviderAdvertisementStatus::Started && *advertising==1)*advertising=2;
            DWORD wait=WaitForMultipleObjects(2,waits,FALSE,100);
            if(wait!=WAIT_TIMEOUT)break;
        }
        {
            std::lock_guard lock(state->gate);state->active=false;
            if(state->received) {
                std::copy(state->offer.begin(),state->offer.end(),result);
                *length=static_cast<int>(state->offer.size());
                std::fill(state->offer.begin(),state->offer.end(),0);
            }
        }
        try{if(marker)marker.StopAdvertising();}catch(...){}
        service.StopAdvertising();
        if(WaitForSingleObject(cancel,0)==WAIT_OBJECT_0)return HRESULT_FROM_WIN32(ERROR_CANCELLED);
        if(*length==0)return HRESULT_FROM_WIN32(ERROR_TIMEOUT);
        return S_OK;
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall BluetoothNearbyCapabilities(HANDLE cancel,int* flags,int* state) noexcept {
    if(!cancel || !flags || !state)return E_INVALIDARG;*flags=0;*state=0;
    try {
        apartment scope;
        auto adapter=ble_wait(BluetoothAdapter::GetDefaultAsync(),cancel,5000);
        if(!adapter)return S_FALSE;
        *flags=1|(adapter.IsClassicSupported()?2:0)|(adapter.IsLowEnergySupported()?4:0)|
            (adapter.IsCentralRoleSupported()?8:0)|(adapter.IsPeripheralRoleSupported()?16:0);
        try{if(adapter.IsExtendedAdvertisingSupported())*flags|=32;}catch(...){}
        try{auto radio=ble_wait(adapter.GetRadioAsync(),cancel,3000);if(radio)*state=static_cast<int>(radio.State());}catch(...){}
        return S_OK;
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall BluetoothNearbyScan(int seconds,int active,int other,int threshold,
    HANDLE cancel,void** result,int* count) noexcept {
    if(!cancel || !result || !count || seconds<1 || seconds>30 || active<0 || active>1 || other<0 || other>1 ||
        threshold< -127 || threshold> -20)return E_INVALIDARG;
    *result=nullptr;*count=0;
    try {
        apartment scope;
        auto scan=std::make_shared<ble_nearby_scan>();scan->includeOther=other!=0;scan->threshold=threshold;
        BluetoothLEAdvertisementWatcher watcher;
        watcher.ScanningMode(active?BluetoothLEScanningMode::Active:BluetoothLEScanningMode::Passive);
        auto received=watcher.Received(auto_revoke,[scan](auto const&,auto const& args){scan->observe(args);});
        watcher.Start();
        ULONGLONG until=GetTickCount64()+static_cast<ULONGLONG>(seconds)*1000;
        DWORD outcome=WAIT_TIMEOUT;
        while(GetTickCount64()<until && watcher.Status()!=BluetoothLEAdvertisementWatcherStatus::Aborted) {
            outcome=WaitForSingleObject(cancel,100);
            if(outcome!=WAIT_TIMEOUT)break;
        }
        auto status=watcher.Status();if(status==BluetoothLEAdvertisementWatcherStatus::Started)watcher.Stop();
        auto rows=scan->finish();
        if(outcome==WAIT_OBJECT_0)return HRESULT_FROM_WIN32(ERROR_CANCELLED);
        if(outcome!=WAIT_TIMEOUT || status==BluetoothLEAdvertisementWatcherStatus::Aborted ||
            status==BluetoothLEAdvertisementWatcherStatus::Created)return E_FAIL;
        *count=static_cast<int>(rows.size());*result=new std::vector<ble_nearby_row>(std::move(rows));return S_OK;
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall BluetoothNearbyRow(void* result,int index,uint64_t* address,int* type,
    int* signal,int* flags,int* seen,wchar_t* name,int capacity) noexcept {
    if(!result || index<0 || !address || !type || !signal || !flags || !seen)return E_INVALIDARG;
    try {
        auto const& rows=*static_cast<std::vector<ble_nearby_row>*>(result);
        if(static_cast<size_t>(index)>=rows.size())return E_INVALIDARG;
        auto const& row=rows[index];*address=row.address;*type=row.type;*signal=row.signal;*flags=row.flags;*seen=row.seen;
        nearby_copy(row.name,name,capacity);return S_OK;
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall BluetoothNearbyClose(void* result) noexcept {
    delete static_cast<std::vector<ble_nearby_row>*>(result);return S_OK;
}
extern "C" __declspec(dllexport) HRESULT __stdcall BluetoothNearbyWake(int mode,uint8_t const* payload,int length,int seconds,
    HANDLE cancel,int* started,int* error) noexcept {
    if(!cancel || !payload || !started || !error || seconds<1 || seconds>20 || mode<1 || mode>2)return E_INVALIDARG;
    *started=0;*error=0;
    try {
        apartment scope;std::vector<uint8_t> data;
        if(mode==1) {
            if(length!=20 || payload[0]!=5 || payload[1]!=18 || payload[2]!=0x40 || payload[10]!=3)return E_INVALIDARG;
            for(int i=11;i<20;i++)if(payload[i]!=0)return E_INVALIDARG; // no contact identity data
            data.assign(payload,payload+length);
            BluetoothLEAdvertisementPublisher publisher;
            BluetoothLEManufacturerData marker(0x004c,nearby_buffer(data));
            publisher.Advertisement().ManufacturerData().Append(marker);
            auto lastError=std::make_shared<std::atomic<int>>(0);
            auto changed=publisher.StatusChanged(auto_revoke,[lastError](auto const&,auto const& args) noexcept {
                try{lastError->store(static_cast<int>(args.Error()));}catch(...){}
            });
            publisher.Start();
            ULONGLONG until=GetTickCount64()+static_cast<ULONGLONG>(seconds)*1000;
            while(GetTickCount64()<until) {
                auto state=publisher.Status();
                if(state==BluetoothLEAdvertisementPublisherStatus::Started)*started=1;
                if(state==BluetoothLEAdvertisementPublisherStatus::Aborted){*error=lastError->load();break;}
                if(WaitForSingleObject(cancel,100)!=WAIT_TIMEOUT)break;
            }
            publisher.Stop();return S_OK;
        }
        // The generic Windows publisher reserves Service Data (0x16). The GATT
        // service API is the documented alternative, with explicit partial-data
        // status when the controller cannot include all of the service payload.
        if(length!=5 || payload[0]!=0xfc || payload[1]!=0x12 || payload[2]!=0x8e || payload[3]!=0 || payload[4]!=0x42)
            return E_INVALIDARG;
        data.assign(payload,payload+length);
        auto created=ble_wait(GattServiceProvider::CreateAsync(googleFast),cancel,5000);
        if(created.Error()!=BluetoothError::Success){*error=static_cast<int>(created.Error());return S_OK;}
        auto provider=created.ServiceProvider();
        GattServiceProviderAdvertisingParameters parameters;
        parameters.IsDiscoverable(true);parameters.IsConnectable(false);parameters.ServiceData(nearby_buffer(data));
        provider.StartAdvertising(parameters);
        ULONGLONG until=GetTickCount64()+static_cast<ULONGLONG>(seconds)*1000;
        while(GetTickCount64()<until) {
            auto state=provider.AdvertisementStatus();
            if(state==GattServiceProviderAdvertisementStatus::Started)*started=1;
            if(state==GattServiceProviderAdvertisementStatus::StartedWithoutAllAdvertisementData && *started==0)*started=2;
            if(state==GattServiceProviderAdvertisementStatus::Aborted){*error=1;break;}
            if(WaitForSingleObject(cancel,100)!=WAIT_TIMEOUT)break;
        }
        provider.StopAdvertising();return S_OK;
    }catch(...){return to_hresult();}
}
