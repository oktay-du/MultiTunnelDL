// Scoped Bluetooth Classic transport shared by the file-sharing protocols.
#include <winrt/Windows.Devices.Bluetooth.Rfcomm.h>
#include <winrt/Windows.Networking.Sockets.h>

namespace {
    using namespace winrt::Windows::Devices::Bluetooth;
    using namespace winrt::Windows::Devices::Bluetooth::Rfcomm;
    using namespace winrt::Windows::Networking::Sockets;

    RfcommServiceId sharing_service(int kind) {
        if(kind==3)return RfcommServiceId::ObexObjectPush();
        if(kind==4)return RfcommServiceId::ObexFileTransfer();
        // The Connections service identifier is NearbySharing_RECONNECT.
        // Google's Bluetooth classic implementation derives its UUID with
        // the RFC 4122 MD5 name-based algorithm on that exact identifier.
        if(kind==5)return RfcommServiceId::FromUuid(winrt::guid(GUID{0x3582716c,0xa0e1,0x3c57,{0x88,0x09,0x2c,0x96,0xe1,0x26,0x00,0xc2}}));
        if(kind!=1 && kind!=2)throw hresult_invalid_argument();
        GUID parsed=kind==1?GUID{0xa82efa21,0xae5c,0x3dde,{0x9b,0xbc,0xf1,0x6d,0xa7,0xb1,0x6c,0x5a}}:
            GUID{0xc7f94713,0x891e,0x496a,{0xa0,0xe7,0x98,0x3a,0x09,0x46,0x12,0x6e}};
        return RfcommServiceId::FromUuid(winrt::guid(parsed));
    }
    SocketProtectionLevel sharing_protection(int authenticated) {
        return authenticated?SocketProtectionLevel::BluetoothEncryptionWithAuthentication:
            SocketProtectionLevel::BluetoothEncryptionAllowNullAuthentication;
    }
    template<class Operation>
    void sharing_wait(Operation const& operation,HANDLE cancel,DWORD milliseconds) {
        ULONGLONG until=GetTickCount64()+milliseconds;
        while(operation.Status()==winrt::Windows::Foundation::AsyncStatus::Started) {
            if(WaitForSingleObject(cancel,30)==WAIT_OBJECT_0) {
                try{operation.Cancel();}catch(...){}
                throw hresult_canceled();
            }
            if(GetTickCount64()>=until) {
                try{operation.Cancel();}catch(...){}
                throw hresult_error(HRESULT_FROM_WIN32(ERROR_TIMEOUT));
            }
        }
    }
    struct sharing_connection {
        StreamSocket socket{nullptr};
        BluetoothDevice device{nullptr};
        RfcommDeviceService service{nullptr};
        DataReader input{nullptr};
        DataWriter output{nullptr};
        std::mutex readGate,writeGate;
        sharing_connection(StreamSocket const& socket,BluetoothDevice const& device,RfcommDeviceService const& service)
            :socket(socket),device(device),service(service),input(socket.InputStream()),output(socket.OutputStream()) {
            input.InputStreamOptions(InputStreamOptions::Partial);
        }
        ~sharing_connection() {
            try{input.Close();}catch(...){}
            try{output.Close();}catch(...){}
            try{socket.Close();}catch(...){}
            try{if(service)service.Close();}catch(...){}
            try{if(device)device.Close();}catch(...){}
        }
    };
    struct sharing_listener {
        RfcommServiceProvider provider{nullptr};
        StreamSocketListener listener{nullptr};
        winrt::event_token received{};
        bool subscribed=false,advertising=false,closed=false;
        winrt::handle signal{CreateEventW(nullptr,TRUE,FALSE,nullptr)};
        std::mutex gate;
        std::deque<StreamSocket> incoming;
        uint64_t peer{};
        explicit sharing_listener(uint64_t peer):peer(peer) {
            if(!signal)throw_last_error();
        }
        void enqueue(StreamSocket const& socket) {
            std::lock_guard lock(gate);
            if(closed || incoming.size()>=4){try{socket.Close();}catch(...){}return;}
            incoming.push_back(socket);SetEvent(signal.get());
        }
        StreamSocket take() {
            std::lock_guard lock(gate);
            if(incoming.empty())return nullptr;
            auto socket=incoming.front();incoming.pop_front();
            if(incoming.empty())ResetEvent(signal.get());
            return socket;
        }
        ~sharing_listener() {
            {
                std::lock_guard lock(gate);closed=true;SetEvent(signal.get());
            }
            try{if(advertising)provider.StopAdvertising();}catch(...){}
            try{if(subscribed)listener.ConnectionReceived(received);}catch(...){}
            try{if(listener)listener.Close();}catch(...){}
            for(auto const& socket:incoming)try{socket.Close();}catch(...){}
        }
    };
    void sharing_sdp(RfcommServiceProvider const& provider,int kind) {
        // SDP data element strings keep the registered service identity
        // distinct from all other Bluetooth services on the system.
        std::string title=kind==5?"Nearby Sharing Reconnect":kind==1?"Nearby Sharing":kind==2?"CDP Proximal Transport":kind==4?"OBEX File Transfer":"OBEX Object Push";
        std::vector<uint8_t> label{0x25,static_cast<uint8_t>(title.size())};
        label.insert(label.end(),title.begin(),title.end());
        DataWriter labelWriter;labelWriter.WriteBytes(label);provider.SdpRawAttributes().Insert(0x0100,labelWriter.DetachBuffer());
        if(kind==3) {
            std::array<uint8_t,4> supported{0x35,0x02,0x08,0xff};
            DataWriter writer;writer.WriteBytes(supported);provider.SdpRawAttributes().Insert(0x0303,writer.DetachBuffer());
            std::array<uint8_t,10> profile{0x35,0x08,0x35,0x06,0x19,0x11,0x05,0x09,0x01,0x02};
            DataWriter descriptor;descriptor.WriteBytes(profile);provider.SdpRawAttributes().Insert(0x0009,descriptor.DetachBuffer());
        }
        if(kind==4) {
            std::array<uint8_t,10> profile{0x35,0x08,0x35,0x06,0x19,0x11,0x06,0x09,0x01,0x03};
            DataWriter descriptor;descriptor.WriteBytes(profile);provider.SdpRawAttributes().Insert(0x0009,descriptor.DetachBuffer());
        }
    }
}

extern "C" __declspec(dllexport) HRESULT __stdcall RfcommShareConnect(uint64_t address,int kind,int authenticated,HANDLE cancel,void** result) noexcept {
    if(!result || !cancel || address==0 || address>0xffffffffffffULL)return E_INVALIDARG;
    *result=nullptr;
    try {
        apartment scope;
        auto opening=BluetoothDevice::FromBluetoothAddressAsync(address);
        sharing_wait(opening,cancel,15000);auto device=opening.GetResults();
        if(!device || device.BluetoothAddress()!=address)return HRESULT_FROM_WIN32(ERROR_NOT_FOUND);
        if((kind==5||kind==1&&authenticated)&&(!authenticated||!device.DeviceInformation().Pairing().IsPaired()))
            return E_ACCESSDENIED;
        auto query=device.GetRfcommServicesForIdAsync(sharing_service(kind),BluetoothCacheMode::Uncached);
        sharing_wait(query,cancel,20000);auto found=query.GetResults();
        if(found.Error()!=BluetoothError::Success)return HRESULT_FROM_WIN32(ERROR_NOT_FOUND);
        auto services=found.Services();if(services.Size()!=1)return HRESULT_FROM_WIN32(ERROR_NOT_FOUND);
        auto service=services.GetAt(0);
        StreamSocket socket;
        try {
            auto openingSocket=socket.ConnectAsync(service.ConnectionHostName(),service.ConnectionServiceName(),sharing_protection(authenticated));
            sharing_wait(openingSocket,cancel,20000);openingSocket.GetResults();
            if(authenticated && socket.Information().ProtectionLevel()!=SocketProtectionLevel::BluetoothEncryptionWithAuthentication)
                throw hresult_error(E_ACCESSDENIED);
            *result=new sharing_connection(socket,device,service);return S_OK;
        }catch(...){try{socket.Close();}catch(...){}throw;}
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall RfcommShareListen(uint64_t peer,int kind,int authenticated,HANDLE cancel,void** result) noexcept {
    if(!result || !cancel || peer==0 || peer>0xffffffffffffULL)return E_INVALIDARG;
    *result=nullptr;
    try {
        apartment scope;
        if(kind==5||kind==1&&authenticated) {
            if(!authenticated)return E_ACCESSDENIED;
            auto opening=BluetoothDevice::FromBluetoothAddressAsync(peer);
            sharing_wait(opening,cancel,15000);auto device=opening.GetResults();
            if(!device||device.BluetoothAddress()!=peer||!device.DeviceInformation().Pairing().IsPaired())return E_ACCESSDENIED;
            device.Close();
        }
        auto state=std::make_shared<sharing_listener>(peer);
        auto creation=RfcommServiceProvider::CreateAsync(sharing_service(kind));sharing_wait(creation,cancel,15000);
        state->provider=creation.GetResults();state->listener=StreamSocketListener();
        std::weak_ptr<sharing_listener> weak=state;
        state->received=state->listener.ConnectionReceived([weak](auto const&,auto const& args){
            try {
                if(auto owner=weak.lock())owner->enqueue(args.Socket());else args.Socket().Close();
            }catch(...){}
        });state->subscribed=true;
        auto binding=state->listener.BindServiceNameAsync(state->provider.ServiceId().AsString(),sharing_protection(authenticated));
        sharing_wait(binding,cancel,15000);binding.GetResults();
        sharing_sdp(state->provider,kind);
        state->provider.StartAdvertising(state->listener,false);state->advertising=true;
        *result=new std::shared_ptr<sharing_listener>(std::move(state));return S_OK;
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall RfcommShareAccept(void* listener,int authenticated,HANDLE cancel,void** result) noexcept {
    if(!listener || !result || !cancel)return E_INVALIDARG;
    *result=nullptr;
    try {
        apartment scope;auto state=*static_cast<std::shared_ptr<sharing_listener>*>(listener);
        HANDLE waits[]{cancel,state->signal.get()};
        for(;;) {
            auto wait=WaitForMultipleObjects(2,waits,FALSE,INFINITE);
            if(wait==WAIT_OBJECT_0)return HRESULT_FROM_WIN32(ERROR_CANCELLED);
            if(wait!=WAIT_OBJECT_0+1)return E_FAIL;
            auto socket=state->take();if(!socket)continue;
            try {
                auto remote=BluetoothDevice::FromHostNameAsync(socket.Information().RemoteHostName());
                sharing_wait(remote,cancel,10000);auto device=remote.GetResults();
                if(!device || device.BluetoothAddress()!=state->peer ||
                    authenticated && socket.Information().ProtectionLevel()!=SocketProtectionLevel::BluetoothEncryptionWithAuthentication) {
                    socket.Close();continue;
                }
                *result=new sharing_connection(socket,device,nullptr);return S_OK;
            }catch(hresult_canceled const&){try{socket.Close();}catch(...){}throw;}
            catch(...){try{socket.Close();}catch(...){}}
        }
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall RfcommShareRead(void* session,uint8_t* data,int capacity,HANDLE cancel,int* count) noexcept {
    if(!session || !data || !count || !cancel || capacity<1 || capacity>65536)return E_INVALIDARG;
    *count=0;
    try {
        apartment scope;auto connection=static_cast<sharing_connection*>(session);std::lock_guard lock(connection->readGate);
        auto loading=connection->input.LoadAsync(static_cast<uint32_t>(capacity));sharing_wait(loading,cancel,120000);
        uint32_t size=loading.GetResults();if(size>static_cast<uint32_t>(capacity))return E_FAIL;
        if(size)connection->input.ReadBytes(winrt::array_view<uint8_t>{data,data+size});*count=static_cast<int>(size);return S_OK;
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall RfcommShareWrite(void* session,uint8_t const* data,int count,HANDLE cancel) noexcept {
    if(!session || !data || !cancel || count<1 || count>65536)return E_INVALIDARG;
    try {
        apartment scope;auto connection=static_cast<sharing_connection*>(session);std::lock_guard lock(connection->writeGate);
        connection->output.WriteBytes(winrt::array_view<uint8_t const>{data,data+count});
        auto writing=connection->output.StoreAsync();sharing_wait(writing,cancel,120000);
        if(writing.GetResults()!=static_cast<uint32_t>(count))return E_FAIL;
        return S_OK;
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall RfcommShareClose(void* session,int listener) noexcept {
    try {
        apartment scope;
        if(listener)delete static_cast<std::shared_ptr<sharing_listener>*>(session);
        else delete static_cast<sharing_connection*>(session);
        return S_OK;
    }catch(...){return to_hresult();}
}
