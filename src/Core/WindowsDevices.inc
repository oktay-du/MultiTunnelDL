// Local device discovery, media casting and Wi-Fi Direct. This file is included
// by WindowsVision.cpp so the existing verified native bridge is reused.
#include <winrt/Windows.Devices.Enumeration.h>
#include <winrt/Windows.Devices.WiFiDirect.h>
#include <winrt/Windows.Networking.h>
#include <winrt/Windows.Networking.Connectivity.h>
#include <winrt/Windows.Media.Casting.h>
#include <winrt/Windows.Media.Playback.h>
#include <map>
#include <chrono>

namespace {
    using namespace winrt::Windows::Devices::Enumeration;
    using namespace winrt::Windows::Devices::WiFiDirect;
    using namespace winrt::Windows::Media::Casting;
    using namespace winrt::Windows::Media::Playback;
    using namespace winrt::Windows::Media::Core;

    bool nearby_text(wchar_t const* value,size_t maximum) noexcept {
        return value && wcsnlen_s(value,maximum+1)<=maximum;
    }
    void nearby_copy(std::wstring_view value,wchar_t* destination,int capacity) {
        if(!destination || capacity<1 || value.size()>=static_cast<size_t>(capacity))
            throw hresult_error(HRESULT_FROM_WIN32(ERROR_INSUFFICIENT_BUFFER));
        std::copy(value.begin(),value.end(),destination);
        destination[value.size()]=0;
    }
    template<typename T> T nearby_property(DeviceInformation const& device,hstring const& key,T otherwise) {
        try{return unbox_value_or<T>(device.Properties().TryLookup(key),otherwise);}
        catch(...){return otherwise;}
    }
    std::vector<uint8_t> nearby_bytes(IBuffer const& data,uint32_t maximum) {
        if(!data || data.Length()>maximum)return {};
        std::vector<uint8_t> result(data.Length());
        if(!result.empty())DataReader::FromBuffer(data).ReadBytes(result);
        return result;
    }
    IBuffer nearby_buffer(std::vector<uint8_t> const& bytes) {
        DataWriter writer;writer.WriteBytes(bytes);return writer.DetachBuffer();
    }
    std::wstring nearby_hex(std::vector<uint8_t> const& bytes) {
        constexpr wchar_t digits[]=L"0123456789abcdef";
        std::wstring result;result.reserve(bytes.size()*2);
        for(auto byte:bytes){result.push_back(digits[byte>>4]);result.push_back(digits[byte&15]);}
        return result;
    }
    struct nearby_row {
        std::wstring id,name,protocol,information;
        int flags=0,signal=-128;
    };
    struct nearby_inventory {
        std::mutex gate;
        std::map<std::wstring,DeviceInformation> devices;
        bool active=true;
        void add(DeviceInformation const& device) noexcept {
            try {
                auto id=std::wstring(device.Id());
                if(id.size()>2048)return;
                std::lock_guard lock(gate);
                if(active && (devices.size()<128 || devices.contains(id)))devices.insert_or_assign(id,device);
            } catch(...) {}
        }
        void update(DeviceInformationUpdate const& change) noexcept {
            try {
                std::lock_guard lock(gate);
                if(active)if(auto it=devices.find(std::wstring(change.Id()));it!=devices.end())it->second.Update(change);
            } catch(...) {}
        }
        void remove(DeviceInformationUpdate const& change) noexcept {
            try {std::lock_guard lock(gate);if(active)devices.erase(std::wstring(change.Id()));}catch(...) {}
        }
        std::vector<nearby_row> finish(int mode) {
            std::lock_guard lock(gate);
            active=false;
            std::vector<nearby_row> rows;
            for(auto const& [id,device]:devices) {
                try {
                    nearby_row row;row.id=id;row.name=std::wstring(device.Name());
                    if(row.name.empty())row.name=L"Gerät";
                    if(row.name.size()>512)row.name.resize(512);
                    bool paired=false,canPair=false;
                    try{paired=device.Pairing().IsPaired();canPair=device.Pairing().CanPair();}catch(...){}
                    bool present=nearby_property<bool>(device,L"System.Devices.Aep.IsPresent",!paired);
                    bool connected=nearby_property<bool>(device,L"System.Devices.Aep.IsConnected",false);
                    row.flags=(paired?1:0)|(present?2:0)|(connected?4:0)|(canPair?8:0);
                    row.signal=nearby_property<int32_t>(device,L"System.Devices.Aep.SignalStrength",-128);
                    auto value=device.Properties().TryLookup(L"System.Devices.Aep.ProtocolId");
                    if(auto protocol=value.try_as<IReference<guid>>())row.protocol=std::wstring(to_hstring(protocol.Value()));
                    if(mode==1) {
                        // Retain only public Wi-Fi Display subelements from the
                        // Wi-Fi Direct advertisement, never WPS credentials.
                        try {
                            std::vector<uint8_t> wfd;
                            for(auto const& element:WiFiDirectInformationElement::CreateFromDeviceInformation(device)) {
                                auto oui=nearby_bytes(element.Oui(),3);
                                if(oui!=std::vector<uint8_t>{0x50,0x6f,0x9a} || element.OuiType()!=0x0a)continue;
                                auto data=nearby_bytes(element.Value(),251);
                                if(wfd.size()+data.size()<=2048)wfd.insert(wfd.end(),data.begin(),data.end());
                            }
                            row.information=nearby_hex(wfd);
                        }catch(...) {}
                    }
                    if(mode==2 || mode==3) {
                        try{if(auto array=device.Properties().TryLookup(L"System.Devices.AepContainer.ProtocolIds").try_as<IPropertyValue>()) {
                            com_array<guid> protocols;array.GetGuidArray(protocols);
                            for(auto const& protocol:protocols) {
                                if(!row.protocol.empty())row.protocol+=L",";
                                row.protocol+=std::wstring(to_hstring(protocol));
                                if(row.protocol.size()>512){row.protocol.resize(512);break;}
                            }
                        }}catch(...){}
                    }
                    if(mode==4 || mode==5) {
                        auto address=nearby_property<hstring>(device,L"System.Devices.Aep.DeviceAddress",L"");
                        if(address.size()<=64)row.information=std::wstring(address);
                    }
                    rows.push_back(std::move(row));
                }catch(...) {}
            }
            devices.clear();return rows;
        }
    };
    DeviceWatcher nearby_watcher(int mode) {
        auto fields=single_threaded_vector<hstring>({L"System.Devices.Aep.IsPresent",L"System.Devices.Aep.IsConnected",
            L"System.Devices.Aep.SignalStrength",L"System.Devices.Aep.ProtocolId"});
        if(mode==1) {
            fields.Append(L"System.Devices.WiFiDirect.InformationElements");
            return DeviceInformation::CreateWatcher(WiFiDirectDevice::GetDeviceSelector(WiFiDirectDeviceSelectorType::AssociationEndpoint),fields);
        }
        if(mode==2 || mode==3) {
            fields.Append(L"System.Devices.AepContainer.ProtocolIds");
            return DeviceInformation::CreateWatcher(CastingDevice::GetDeviceSelector(
                mode==2?CastingPlaybackTypes::Video:CastingPlaybackTypes::Audio),fields);
        }
        auto selector=mode==4?L"System.Devices.Aep.ProtocolId:=\"{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}\"":
            L"System.Devices.Aep.ProtocolId:=\"{bb7bb05e-5972-42b5-94fc-76eaa7084d49}\"";
        fields.Append(L"System.Devices.Aep.DeviceAddress");
        return DeviceInformation::CreateWatcher(selector,fields,DeviceInformationKind::AssociationEndpoint);
    }
}

extern "C" __declspec(dllexport) HRESULT __stdcall NearbyDevicesFind(int mode,int seconds,HANDLE cancel,void** result,int* count) noexcept {
    if(!result || !count || mode<1 || mode>5 || seconds<1 || seconds>20 || !cancel)return E_INVALIDARG;
    *result=nullptr;*count=0;
    try {
        apartment scope;
        auto inventory=std::make_shared<nearby_inventory>();
        auto watcher=nearby_watcher(mode);
        auto added=watcher.Added(auto_revoke,[inventory](auto const&,auto const& value){inventory->add(value);});
        auto updated=watcher.Updated(auto_revoke,[inventory](auto const&,auto const& value){inventory->update(value);});
        auto removed=watcher.Removed(auto_revoke,[inventory](auto const&,auto const& value){inventory->remove(value);});
        watcher.Start();
        DWORD outcome=WaitForSingleObject(cancel,static_cast<DWORD>(seconds)*1000);
        auto state=watcher.Status();
        if(state==DeviceWatcherStatus::Started || state==DeviceWatcherStatus::EnumerationCompleted)watcher.Stop();
        auto rows=inventory->finish(mode);
        if(outcome==WAIT_OBJECT_0)return HRESULT_FROM_WIN32(ERROR_CANCELLED);
        if(outcome!=WAIT_TIMEOUT)return HRESULT_FROM_WIN32(GetLastError());
        if(state==DeviceWatcherStatus::Aborted)return E_FAIL;
        *count=static_cast<int>(rows.size());*result=new std::vector<nearby_row>(std::move(rows));
        return S_OK;
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall NearbyDevicesRow(void* result,int index,wchar_t* id,int idCapacity,
    wchar_t* name,int nameCapacity,wchar_t* protocol,int protocolCapacity,wchar_t* information,int informationCapacity,
    int* flags,int* signal) noexcept {
    if(!result || !flags || !signal || index<0)return E_INVALIDARG;
    try {
        auto const& rows=*static_cast<std::vector<nearby_row>*>(result);
        if(static_cast<size_t>(index)>=rows.size())return E_INVALIDARG;
        auto const& row=rows[index];nearby_copy(row.id,id,idCapacity);nearby_copy(row.name,name,nameCapacity);
        nearby_copy(row.protocol,protocol,protocolCapacity);nearby_copy(row.information,information,informationCapacity);
        *flags=row.flags;*signal=row.signal;return S_OK;
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall NearbyDevicesClose(void* result) noexcept {
    delete static_cast<std::vector<nearby_row>*>(result);return S_OK;
}

namespace {
    struct windows_cast_state final {
        std::atomic<bool> active{true},ended{false};
        std::atomic<int> state{4},error{0};
        std::atomic<HRESULT> failure{S_OK};
        winrt::Windows::Foundation::IAsyncInfo operation{nullptr};
        MediaPlayer player{nullptr};
        CastingConnection connection{nullptr};
        event_token castChanged{},castFailed{},mediaFailed{},mediaEnded{};
        bool changedBound=false,failedBound=false,mediaFailedBound=false,endedBound=false;
        void unsubscribe() noexcept {
            try{if(changedBound)connection.StateChanged(castChanged);}catch(...){}
            try{if(failedBound)connection.ErrorOccurred(castFailed);}catch(...){}
            try{if(mediaFailedBound)player.MediaFailed(mediaFailed);}catch(...){}
            try{if(endedBound)player.MediaEnded(mediaEnded);}catch(...){}
            changedBound=failedBound=mediaFailedBound=endedBound=false;
        }
        void report(HRESULT hr) noexcept {failure.store(hr);state.store(0);}
    };
    fire_and_forget start_windows_cast(std::shared_ptr<windows_cast_state> value,hstring id,hstring path) {
        try {
            auto openDevice=CastingDevice::FromIdAsync(id);value->operation=openDevice;
            auto device=co_await openDevice;value->operation=nullptr;
            if(!value->active)co_return;
            if(!device || device.Id()!=id)throw hresult_error(E_ACCESSDENIED);
            auto openFile=StorageFile::GetFileFromPathAsync(path);value->operation=openFile;
            auto file=co_await openFile;value->operation=nullptr;
            if(!value->active)co_return;
            value->player=MediaPlayer();
            value->player.AutoPlay(false);
            value->player.CommandManager().IsEnabled(false);
            value->mediaFailed=value->player.MediaFailed([value](auto const&,auto const& args) noexcept {
                try{if(value->active)value->report(args.ExtendedErrorCode().value);}catch(...){}
            });value->mediaFailedBound=true;
            value->mediaEnded=value->player.MediaEnded([value](auto const&,auto const&) noexcept {
                if(value->active)value->ended=true;
            });value->endedBound=true;
            value->player.Source(MediaSource::CreateFromStorageFile(file));
            value->connection=device.CreateCastingConnection();
            value->castChanged=value->connection.StateChanged([value](auto const& connection,auto const&) noexcept {
                try{if(value->active)value->state.store(static_cast<int>(connection.State()));}catch(...){}
            });value->changedBound=true;
            value->castFailed=value->connection.ErrorOccurred([value](auto const&,auto const& args) noexcept {
                try{if(value->active)value->error.store(static_cast<int>(args.ErrorStatus()));}catch(...){}
            });value->failedBound=true;
            auto casting=value->connection.RequestStartCastingAsync(value->player.GetAsCastingSource());
            value->operation=casting;
            auto result=co_await casting;value->operation=nullptr;
            if(!value->active)co_return;
            if(result!=CastingConnectionErrorStatus::Succeeded){value->error.store(static_cast<int>(result));value->state.store(0);co_return;}
            value->state.store(static_cast<int>(value->connection.State()));
            value->player.Play();
        }catch(...){if(value->active)value->report(to_hresult());}
    }
    fire_and_forget close_windows_cast(std::shared_ptr<windows_cast_state> value) {
        value->active=false;
        try{if(value->operation)value->operation.Cancel();}catch(...){}
        value->unsubscribe();
        try{if(value->player)value->player.Pause();}catch(...){}
        try{if(value->connection)co_await value->connection.DisconnectAsync();}catch(...){}
        try{if(value->player){value->player.Source(nullptr);value->player.Close();}}catch(...){}
        value->connection=nullptr;value->player=nullptr;
    }
    struct windows_cast_session final {
        media_sta apartment;
        const DWORD owner=GetCurrentThreadId();
        std::shared_ptr<windows_cast_state> value=std::make_shared<windows_cast_state>();
        windows_cast_session(HWND window,hstring id,hstring path) {
            DWORD pid=0;
            if(!window || GetAncestor(window,GA_ROOT)!=window ||
                GetWindowThreadProcessId(window,&pid)!=owner || pid!=GetCurrentProcessId())throw hresult_error(E_INVALIDARG);
            start_windows_cast(value,std::move(id),std::move(path));
        }
        ~windows_cast_session(){close_windows_cast(value);}
    };
}
extern "C" __declspec(dllexport) HRESULT __stdcall WindowsCastOpen(HWND owner,wchar_t const* device,wchar_t const* path,
    void** result) noexcept {
    if(!result || !nearby_text(device,2048) || !nearby_text(path,2048) || !*device || !*path)return E_INVALIDARG;
    *result=nullptr;
    try{*result=new windows_cast_session(owner,hstring(device),hstring(path));return S_OK;}
    catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall WindowsCastPoll(void* session,int* state,int* error,HRESULT* failure,
    int* ended,int* paused,int* seekable,int64_t* position,int64_t* duration,int* volume) noexcept {
    if(!session || !state || !error || !failure || !ended || !paused || !seekable || !position || !duration || !volume)return E_INVALIDARG;
    auto handle=static_cast<windows_cast_session*>(session);
    if(handle->owner!=GetCurrentThreadId())return RPC_E_WRONG_THREAD;
    auto value=handle->value;
    try {
        *state=value->state.load();*error=value->error.load();*failure=value->failure.load();*ended=value->ended.load()?1:0;
        *paused=0;*seekable=0;*position=0;*duration=0;*volume=100;
        if(value->player) {
            auto playback=value->player.PlaybackSession();
            *position=playback.Position().count()/10000;*duration=playback.NaturalDuration().count()/10000;
            *paused=playback.PlaybackState()==MediaPlaybackState::Paused?1:0;*seekable=playback.CanSeek()?1:0;
            *volume=static_cast<int>(value->player.Volume()*100);
        }
        return S_OK;
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall WindowsCastControl(void* session,int action,int64_t amount) noexcept {
    if(!session || action<1 || action>4)return E_INVALIDARG;
    auto handle=static_cast<windows_cast_session*>(session);
    if(handle->owner!=GetCurrentThreadId())return RPC_E_WRONG_THREAD;
    auto value=handle->value;
    try {
        if(!value->active || !value->player || value->state.load()==0)return E_ILLEGAL_METHOD_CALL;
        if(action==1){value->ended=false;value->player.Play();}
        else if(action==2)value->player.Pause();
        else if(action==3) {
            auto playback=value->player.PlaybackSession();
            if(!playback.CanSeek() || amount<0 || amount>playback.NaturalDuration().count()/10000)return E_INVALIDARG;
            playback.Position(TimeSpan{amount*10000});value->ended=false;
        }
        else if(action==4) {
            if(amount<0 || amount>100)return E_INVALIDARG;
            value->player.Volume(amount/100.0);
        }
        return S_OK;
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall WindowsCastClose(void* session) noexcept {
    if(!session)return E_INVALIDARG;
    auto value=static_cast<windows_cast_session*>(session);
    if(value->owner!=GetCurrentThreadId())return RPC_E_WRONG_THREAD;
    delete value;return S_OK;
}

namespace {
    struct direct_profile {
        int purpose=0; // 0 generic, 1 Wi-Fi Display sink, 2 Wi-Fi Display source
        int intent=-1; // default from the selected role
        int method=-1; // -1 automatic, 0 provide PIN, 1 display PIN, 2 push button
        int procedure=-1;
        bool valid() const noexcept {
            return purpose>=0&&purpose<=2&&intent>=-1&&intent<=14&&method>=-1&&method<=2&&procedure>=-1&&procedure<=1;
        }
        std::vector<WiFiDirectConfigurationMethod> methods() const {
            if(method>=0)return {static_cast<WiFiDirectConfigurationMethod>(method)};
            return {WiFiDirectConfigurationMethod::PushButton,WiFiDirectConfigurationMethod::ProvidePin,WiFiDirectConfigurationMethod::DisplayPin};
        }
    };
    struct direct_pairing_prompt {
        DevicePairingRequestedEventArgs args{nullptr};
        Deferral deferral{nullptr};
        uint32_t serial=0;
    };
    struct direct_state final {
        std::mutex gate;
        std::atomic<bool> active{true};
        std::atomic<int> phase{0},error{0},pairResult{-1};
        std::atomic<HRESULT> failure{S_OK};
        std::atomic<int> publication{0},publicationError{0};
        winrt::Windows::Foundation::IAsyncInfo operation{nullptr};
        WiFiDirectDevice connected{nullptr};
        event_token changed{};
        bool changedBound=false;
        direct_pairing_prompt prompt;
        uint32_t nextPrompt=0,nextOffer=0;
        WiFiDirectConnectionRequest incoming{nullptr};
        uint32_t offer=0;
        hstring remoteId,remoteName;
        direct_profile profile;
        void require() {
            if(!active)throw hresult_error(E_ABORT);
        }
        void fail(HRESULT hr) noexcept {failure=hr;phase=7;}
        void pairing(DevicePairingRequestedEventArgs const& args) noexcept {
            try {
                auto deferral=args.GetDeferral();
                bool keep=false;
                {
                    std::lock_guard lock(gate);
                    if(active && !prompt.args) {
                        prompt={args,deferral,++nextPrompt};keep=true;phase=3;
                    }
                }
                if(!keep)deferral.Complete();
            }catch(...){}
        }
        bool answer(uint32_t serial,bool accept,hstring const& pin) {
            direct_pairing_prompt selected;
            {
                std::lock_guard lock(gate);
                if(!prompt.args || prompt.serial!=serial)return false;
                selected=prompt;prompt={};phase=2;
            }
            try {
                if(accept && active) {
                    auto kind=selected.args.PairingKind();
                    if(kind==DevicePairingKinds::ProvidePin)selected.args.Accept(pin);
                    else if(kind==DevicePairingKinds::ConfirmOnly || kind==DevicePairingKinds::DisplayPin ||
                        kind==DevicePairingKinds::ConfirmPinMatch)selected.args.Accept();
                }
                selected.deferral.Complete();return true;
            }catch(...){try{selected.deferral.Complete();}catch(...){}throw;}
        }
        void cancel_prompt() noexcept {
            direct_pairing_prompt selected;
            {std::lock_guard lock(gate);selected=prompt;prompt={};}
            try{if(selected.deferral)selected.deferral.Complete();}catch(...){}
        }
        void close_link() noexcept {
            try{if(changedBound && connected)connected.ConnectionStatusChanged(changed);}catch(...){}
            changedBound=false;
            try{if(connected)connected.Close();}catch(...){}
            connected=nullptr;
        }
    };
    fire_and_forget connect_direct(std::shared_ptr<direct_state> value,hstring id,bool allowPair,
        WiFiDirectConnectionRequest incoming=nullptr) {
        try {
            value->phase=2;
            DeviceInformation device{nullptr};
            if(incoming)device=incoming.DeviceInformation();
            else {
                auto identify=DeviceInformation::CreateFromIdAsync(id,single_threaded_vector<hstring>(),DeviceInformationKind::AssociationEndpoint);
                value->operation=identify;device=co_await identify;value->operation=nullptr;
            }
            value->require();
            if(!device || device.Id()!=id)throw hresult_error(E_ACCESSDENIED);
            // Never pair a device based on a name. The association endpoint ID
            // comes from a user-reviewed discovery or a particular request.
            WiFiDirectConnectionParameters parameters;
            auto profile=value->profile;
            parameters.GroupOwnerIntent(static_cast<int16_t>(profile.intent>=0?profile.intent:profile.purpose!=0?7:incoming?14:0));
            for(auto method:profile.methods())parameters.PreferenceOrderedConfigurationMethods().Append(method);
            if(profile.procedure>=0)parameters.PreferredPairingProcedure(static_cast<WiFiDirectPairingProcedure>(profile.procedure));
            if(!device.Pairing().IsPaired()) {
                if(!allowPair || !device.Pairing().CanPair())throw hresult_error(E_ACCESSDENIED);
                auto custom=device.Pairing().Custom();
                auto pairing=custom.PairingRequested(auto_revoke,[value](auto const&,auto const& args){value->pairing(args);});
                auto kinds=DevicePairingKinds::ConfirmOnly|DevicePairingKinds::DisplayPin|
                    DevicePairingKinds::ProvidePin|DevicePairingKinds::ConfirmPinMatch;
                if(profile.method>=0)kinds=WiFiDirectConnectionParameters::GetDevicePairingKinds(static_cast<WiFiDirectConfigurationMethod>(profile.method));
                if(kinds==DevicePairingKinds::None)throw hresult_error(E_ACCESSDENIED);
                auto pair=custom.PairAsync(kinds,DevicePairingProtectionLevel::Encryption,parameters);
                value->operation=pair;
                auto paired=co_await pair;value->operation=nullptr;value->cancel_prompt();value->require();
                auto status=paired.Status();value->pairResult=static_cast<int>(status);
                if(status!=DevicePairingResultStatus::Paired && status!=DevicePairingResultStatus::AlreadyPaired)
                    throw hresult_error(E_ACCESSDENIED);
            }
            value->phase=4;
            auto open=WiFiDirectDevice::FromIdAsync(id,parameters);value->operation=open;
            auto connected=co_await open;value->operation=nullptr;
            if(!value->active) {if(connected)connected.Close();if(incoming)incoming.Close();co_return;}
            if(!connected)throw hresult_error(E_FAIL);
            value->connected=connected;
            value->changed=connected.ConnectionStatusChanged([value](auto const& device,auto const&) noexcept {
                try{
                    if(value->active && device.ConnectionStatus()==WiFiDirectConnectionStatus::Disconnected)
                        value->phase=6;
                }catch(...){}
            });value->changedBound=true;
            value->phase=connected.ConnectionStatus()==WiFiDirectConnectionStatus::Connected?5:4;
        }catch(...){value->cancel_prompt();if(value->active)value->fail(to_hresult());}
        try{if(incoming)incoming.Close();}catch(...){}
    }
    struct direct_session final {
        media_sta apartment;
        const DWORD owner=GetCurrentThreadId();
        std::shared_ptr<direct_state> value=std::make_shared<direct_state>();
        WiFiDirectAdvertisementPublisher publisher{nullptr};
        WiFiDirectConnectionListener listener{nullptr};
        event_token published{},requested{};
        bool publishedBound=false,requestedBound=false;
        direct_session(hstring id,bool allowPair,direct_profile profile={}) {
            value->profile=profile;value->remoteId=id;connect_direct(value,std::move(id),allowPair);
        }
        explicit direct_session(bool listen,direct_profile profile={}) {
            if(!listen)throw hresult_error(E_INVALIDARG);
            value->profile=profile;
            value->phase=1;
            try {
                publisher=WiFiDirectAdvertisementPublisher();
                auto advert=publisher.Advertisement();
                advert.IsAutonomousGroupOwnerEnabled(false);
                advert.LegacySettings().IsEnabled(false);
                advert.ListenStateDiscoverability(WiFiDirectAdvertisementListenStateDiscoverability::Normal);
                if(profile.method>=0) {
                    auto methods=advert.SupportedConfigurationMethods();methods.Clear();
                    for(auto method:profile.methods())methods.Append(method);
                }
                if(profile.purpose!=0) {
                    // WFA Wi-Fi Display vendor IE; the driver may decline
                    // the reserved WFD OUI. Surface that result to the user.
                    // Only the basic R1 role is advertised, with no HDCP,
                    // TDLS or optional UIBC claim.
                    WiFiDirectInformationElement display;
                    display.Oui(nearby_buffer({0x50,0x6f,0x9a}));display.OuiType(0x0a);
                    uint8_t flags=profile.purpose==1?0x11:0x10;
                    display.Value(nearby_buffer({0,0,6,0,flags,0x1c,0x44,0,0x32}));
                    advert.InformationElements().Append(display);
                }
                published=publisher.StatusChanged([value=value](auto const&,auto const& args) noexcept {
                    try{
                        value->publication=static_cast<int>(args.Status());
                        value->publicationError=static_cast<int>(args.Error());
                    }catch(...){}
                });publishedBound=true;
                listener=WiFiDirectConnectionListener();
                requested=listener.ConnectionRequested([value=value](auto const&,auto const& args) noexcept {
                    try {
                        auto incoming=args.GetConnectionRequest();
                        auto device=incoming.DeviceInformation();
                        bool keep=false;
                        {
                            std::lock_guard lock(value->gate);
                            if(value->active && value->phase.load()==1 && !value->incoming &&
                                device && device.Id().size()<=2048 && device.Name().size()<=512) {
                                value->incoming=incoming;value->remoteId=device.Id();value->remoteName=device.Name();
                                value->offer=++value->nextOffer;keep=true;
                            }
                        }
                        if(!keep)incoming.Close();
                    }catch(...){}
                });requestedBound=true;
                publisher.Start();
            }catch(...){close();throw;}
        }
        void end_publication() noexcept {
            try{if(requestedBound)listener.ConnectionRequested(requested);}catch(...){}
            try{if(publishedBound)publisher.StatusChanged(published);}catch(...){}
            try{if(publisher)publisher.Stop();}catch(...){}
            requestedBound=publishedBound=false;listener=nullptr;publisher=nullptr;
        }
        void close() noexcept {
            value->active=false;end_publication();value->cancel_prompt();
            try{if(value->operation)value->operation.Cancel();}catch(...){}
            WiFiDirectConnectionRequest pending{nullptr};
            {std::lock_guard lock(value->gate);pending=value->incoming;value->incoming=nullptr;value->offer=0;}
            try{if(pending)pending.Close();}catch(...){}
            value->close_link();
        }
        ~direct_session(){close();}
    };
}
extern "C" __declspec(dllexport) HRESULT __stdcall WifiDirectOpen(wchar_t const* id,int allowPair,void** result) noexcept {
    if(!result || !nearby_text(id,2048) || !*id || allowPair<0 || allowPair>1)return E_INVALIDARG;
    *result=nullptr;
    try{*result=new direct_session(hstring(id),allowPair!=0);return S_OK;}
    catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall WifiDirectListen(void** result) noexcept {
    if(!result)return E_INVALIDARG;*result=nullptr;
    try{*result=new direct_session(true);return S_OK;}catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall WifiDirectOpenProfile(wchar_t const* id,int allowPair,
    int purpose,int intent,int method,int procedure,void** result) noexcept {
    direct_profile profile{purpose,intent,method,procedure};
    if(!result||!nearby_text(id,2048)||!*id||allowPair<0||allowPair>1||!profile.valid())return E_INVALIDARG;
    *result=nullptr;
    try{*result=new direct_session(hstring(id),allowPair!=0,profile);return S_OK;}
    catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall WifiDirectListenProfile(int purpose,int intent,int method,int procedure,void** result) noexcept {
    direct_profile profile{purpose,intent,method,procedure};
    if(!result||!profile.valid())return E_INVALIDARG;
    *result=nullptr;
    try{*result=new direct_session(true,profile);return S_OK;}
    catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall WifiDirectPoll(void* session,int* state,int* pairResult,HRESULT* failure,
    int* publication,int* publicationError,uint32_t* offer,uint32_t* prompt,int* kind,
    wchar_t* id,int idCapacity,wchar_t* name,int nameCapacity,wchar_t* pin,int pinCapacity,int* pairs) noexcept {
    if(!session || !state || !pairResult || !failure || !publication || !publicationError || !offer || !prompt || !kind || !pairs)
        return E_INVALIDARG;
    auto handle=static_cast<direct_session*>(session);
    if(handle->owner!=GetCurrentThreadId())return RPC_E_WRONG_THREAD;
    auto value=handle->value;
    try {
        *state=value->phase.load();*pairResult=value->pairResult.load();*failure=value->failure.load();
        *publication=value->publication.load();*publicationError=value->publicationError.load();*pairs=0;
        {
            std::lock_guard lock(value->gate);
            *offer=value->offer;*prompt=value->prompt.serial;*kind=0;
            nearby_copy(value->remoteId,id,idCapacity);nearby_copy(value->remoteName,name,nameCapacity);
            hstring code;
            if(value->prompt.args) {
                *kind=static_cast<int>(value->prompt.args.PairingKind());
                if(*kind==2 || *kind==8)code=value->prompt.args.Pin();
            }
            nearby_copy(code,pin,pinCapacity);
        }
        if(value->connected && value->connected.ConnectionStatus()==WiFiDirectConnectionStatus::Connected) {
            *state=5;value->phase=5;*pairs=std::min(16,static_cast<int>(value->connected.GetConnectionEndpointPairs().Size()));
        }
        return S_OK;
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall WifiDirectOffer(void* session,uint32_t offer,int accept,int allowPair) noexcept {
    if(!session || offer==0 || accept<0 || accept>1 || allowPair<0 || allowPair>1)return E_INVALIDARG;
    auto handle=static_cast<direct_session*>(session);
    if(handle->owner!=GetCurrentThreadId())return RPC_E_WRONG_THREAD;
    auto value=handle->value;
    try {
        WiFiDirectConnectionRequest incoming{nullptr};hstring id;
        {
            std::lock_guard lock(value->gate);
            if(!value->active || !value->incoming || value->offer!=offer)return E_ACCESSDENIED;
            incoming=value->incoming;id=value->remoteId;value->incoming=nullptr;value->offer=0;
            if(accept)value->phase=2;
        }
        if(accept){handle->end_publication();connect_direct(value,id,allowPair!=0,incoming);}
        else incoming.Close();
        return S_OK;
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall WifiDirectPair(void* session,uint32_t prompt,int accept,wchar_t const* pin) noexcept {
    if(!session || prompt==0 || accept<0 || accept>1 || !nearby_text(pin,16))return E_INVALIDARG;
    auto handle=static_cast<direct_session*>(session);
    if(handle->owner!=GetCurrentThreadId())return RPC_E_WRONG_THREAD;
    try{return handle->value->answer(prompt,accept!=0,hstring(pin))?S_OK:E_ACCESSDENIED;}
    catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall WifiDirectEndpoint(void* session,int index,wchar_t* local,int localCapacity,
    wchar_t* remote,int remoteCapacity,wchar_t* adapter,int adapterCapacity) noexcept {
    if(!session || index<0 || index>=16)return E_INVALIDARG;
    auto handle=static_cast<direct_session*>(session);
    if(handle->owner!=GetCurrentThreadId())return RPC_E_WRONG_THREAD;
    try {
        auto device=handle->value->connected;
        if(!device || device.ConnectionStatus()!=WiFiDirectConnectionStatus::Connected)return E_ACCESSDENIED;
        auto pairs=device.GetConnectionEndpointPairs();
        if(static_cast<uint32_t>(index)>=pairs.Size())return E_INVALIDARG;
        auto pair=pairs.GetAt(index);
        nearby_copy(pair.LocalHostName().CanonicalName(),local,localCapacity);
        nearby_copy(pair.RemoteHostName().CanonicalName(),remote,remoteCapacity);
        hstring id;
        try {
            auto info=pair.LocalHostName().IPInformation();
            if(info && info.NetworkAdapter())id=to_hstring(info.NetworkAdapter().NetworkAdapterId());
        }catch(...){}
        nearby_copy(id,adapter,adapterCapacity);return S_OK;
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall WifiDirectClose(void* session) noexcept {
    if(!session)return E_INVALIDARG;
    auto value=static_cast<direct_session*>(session);
    if(value->owner!=GetCurrentThreadId())return RPC_E_WRONG_THREAD;
    delete value;return S_OK;
}

// Temporary Wi-Fi Direct group owner for legacy clients. There is no
// Internet-sharing API, persistent WLAN profile or route modification here.
#include <ws2ipdef.h>
#include <iphlpapi.h>
#include <winrt/Windows.Security.Credentials.h>
#pragma comment(lib,"iphlpapi.lib")
namespace {
    struct legacy_group_state final {
        std::mutex gate;
        std::atomic<bool> active{true},armed{false};
        std::atomic<int> publication{0},error{0},phase{0};
        winrt::Windows::Foundation::IAsyncInfo operation{nullptr};
        WiFiDirectDevice connected{nullptr};
        void fail(HRESULT code) noexcept {error=code;phase=3;}
    };
    fire_and_forget legacy_group_connect(std::shared_ptr<legacy_group_state> state,WiFiDirectConnectionRequest incoming) {
        try {
            auto info=incoming.DeviceInformation();
            if(!info||info.Id().size()>2048)throw hresult_error(E_INVALIDARG);
            auto work=WiFiDirectDevice::FromIdAsync(info.Id());
            {
                std::lock_guard lock(state->gate);
                if(!state->active){work.Cancel();incoming.Close();co_return;}
                state->operation=work;
            }
            auto device=co_await work;
            {
                std::lock_guard lock(state->gate);state->operation=nullptr;
                if(!state->active){if(device)device.Close();incoming.Close();co_return;}
                if(!device)throw hresult_error(E_FAIL);
                state->connected=device;state->phase=2;
            }
        }catch(...){if(state->active)state->fail(to_hresult());}
        try{incoming.Close();}catch(...){}
    }
    struct legacy_group_session final {
        apartment runtime;
        const DWORD owner=GetCurrentThreadId();
        std::shared_ptr<legacy_group_state> state=std::make_shared<legacy_group_state>();
        WiFiDirectAdvertisementPublisher publisher{nullptr};
        WiFiDirectConnectionListener listener{nullptr};
        event_token changed{},requested{};
        bool changedBound=false,requestedBound=false;
        legacy_group_session(hstring const& ssid,hstring const& password) {
            try {
                publisher=WiFiDirectAdvertisementPublisher();
                auto advert=publisher.Advertisement();
                advert.IsAutonomousGroupOwnerEnabled(true);
                advert.ListenStateDiscoverability(WiFiDirectAdvertisementListenStateDiscoverability::Normal);
                auto legacy=advert.LegacySettings();legacy.IsEnabled(true);legacy.Ssid(ssid);
                winrt::Windows::Security::Credentials::PasswordCredential credential;
                credential.Password(password);legacy.Passphrase(credential);
                changed=publisher.StatusChanged([value=state](auto const&,auto const& args) noexcept {
                    try{value->publication=static_cast<int>(args.Status());value->error=static_cast<int>(args.Error());}catch(...){}
                });changedBound=true;
                listener=WiFiDirectConnectionListener();
                requested=listener.ConnectionRequested([value=state](auto const&,auto const& args) noexcept {
                    try {
                        auto request=args.GetConnectionRequest();
                        int expected=0;
                        if(!value->active||!value->armed||!value->phase.compare_exchange_strong(expected,1)){request.Close();return;}
                        legacy_group_connect(value,request);
                    }catch(...){if(value->active)value->fail(to_hresult());}
                });requestedBound=true;
                publisher.Start();
                state->publication=static_cast<int>(publisher.Status());
            }catch(...){close();throw;}
        }
        void close() noexcept {
            state->active=false;state->armed=false;
            try{if(requestedBound)listener.ConnectionRequested(requested);}catch(...){}
            try{if(changedBound)publisher.StatusChanged(changed);}catch(...){}
            try{if(publisher)publisher.Stop();}catch(...){}
            requestedBound=changedBound=false;listener=nullptr;publisher=nullptr;
            winrt::Windows::Foundation::IAsyncInfo pending{nullptr};WiFiDirectDevice device{nullptr};
            {std::lock_guard lock(state->gate);pending=state->operation;state->operation=nullptr;device=state->connected;state->connected=nullptr;}
            try{if(pending)pending.Cancel();}catch(...){}
            try{if(device)device.Close();}catch(...){}
        }
        ~legacy_group_session(){close();}
    };
}
extern "C" __declspec(dllexport) HRESULT __stdcall WifiDirectLegacyGroupOpen(wchar_t const* ssid,wchar_t const* password,void** result) noexcept {
    if(!result||!nearby_text(ssid,32)||!nearby_text(password,63)||wcsnlen_s(ssid,33)<8||wcsnlen_s(password,64)<8)return E_INVALIDARG;
    *result=nullptr;
    try{*result=new legacy_group_session(hstring(ssid),hstring(password));return S_OK;}catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall WifiDirectLegacyGroupArm(void* session) noexcept {
    if(!session)return E_INVALIDARG;
    auto value=static_cast<legacy_group_session*>(session);
    if(value->owner!=GetCurrentThreadId())return RPC_E_WRONG_THREAD;
    if(!value->state->active||value->state->publication.load()!=1)return HRESULT_FROM_WIN32(ERROR_INVALID_STATE);
    value->state->armed=true;return S_OK;
}
extern "C" __declspec(dllexport) HRESULT __stdcall WifiDirectLegacyGroupPoll(void* session,int* publication,int* phase,int* error,
    wchar_t* local,int localCapacity,wchar_t* remote,int remoteCapacity,wchar_t* adapter,int adapterCapacity) noexcept {
    if(!session||!publication||!phase||!error)return E_INVALIDARG;
    auto value=static_cast<legacy_group_session*>(session);
    if(value->owner!=GetCurrentThreadId())return RPC_E_WRONG_THREAD;
    try {
        *publication=static_cast<int>(value->publisher.Status());value->state->publication=*publication;
        *phase=value->state->phase.load();*error=value->state->error.load();
        nearby_copy(L"",local,localCapacity);nearby_copy(L"",remote,remoteCapacity);nearby_copy(L"",adapter,adapterCapacity);
        WiFiDirectDevice device{nullptr};{std::lock_guard lock(value->state->gate);device=value->state->connected;}
        if(device) {
            if(device.ConnectionStatus()==WiFiDirectConnectionStatus::Disconnected){*phase=3;return S_OK;}
            auto pairs=device.GetConnectionEndpointPairs();
            for(auto const& pair:pairs) {
                auto left=pair.LocalHostName(),right=pair.RemoteHostName();
                if(left.Type()!=winrt::Windows::Networking::HostNameType::Ipv4||
                    right.Type()!=winrt::Windows::Networking::HostNameType::Ipv4)continue;
                auto info=left.IPInformation();
                if(!info||!info.NetworkAdapter())continue;
                nearby_copy(left.CanonicalName(),local,localCapacity);nearby_copy(right.CanonicalName(),remote,remoteCapacity);
                nearby_copy(to_hstring(info.NetworkAdapter().NetworkAdapterId()),adapter,adapterCapacity);
                break;
            }
        }
        return S_OK;
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall WifiDirectLegacyGroupClose(void* session) noexcept {
    if(!session)return E_INVALIDARG;
    auto value=static_cast<legacy_group_session*>(session);
    if(value->owner!=GetCurrentThreadId())return RPC_E_WRONG_THREAD;
    delete value;return S_OK;
}
// Inspect the route table only. It is never changed by this function.
extern "C" __declspec(dllexport) HRESULT __stdcall WifiDirectLegacyRoutesSafe(uint32_t index,int* safe) noexcept {
    if(!index||!safe)return E_INVALIDARG;*safe=0;
    NET_LUID luid{};DWORD result=ConvertInterfaceIndexToLuid(index,&luid);
    if(result!=NO_ERROR)return HRESULT_FROM_WIN32(result);
    MIB_IPFORWARD_TABLE2* table=nullptr;result=GetIpForwardTable2(AF_UNSPEC,&table);
    if(result!=NO_ERROR)return HRESULT_FROM_WIN32(result);
    bool valid=true;
    for(ULONG i=0;i<table->NumEntries&&valid;i++) {
        const auto& route=table->Table[i];if(route.InterfaceLuid.Value!=luid.Value)continue;
        const auto& prefix=route.DestinationPrefix;
        if(prefix.PrefixLength==0){valid=false;break;}
        if(prefix.Prefix.si_family==AF_INET) {
            const auto* bytes=reinterpret_cast<const BYTE*>(&prefix.Prefix.Ipv4.sin_addr);
            bool local=(prefix.PrefixLength>=8&&bytes[0]==10)||(prefix.PrefixLength>=12&&bytes[0]==172&&bytes[1]>=16&&bytes[1]<=31)||
                (prefix.PrefixLength>=16&&bytes[0]==192&&bytes[1]==168)||(prefix.PrefixLength>=16&&bytes[0]==169&&bytes[1]==254)||
                (prefix.PrefixLength>=4&&(bytes[0]&0xf0)==0xe0)||prefix.Prefix.Ipv4.sin_addr.S_un.S_addr==INADDR_BROADCAST;
            valid=local&&route.NextHop.Ipv4.sin_addr.S_un.S_addr==INADDR_ANY;
        } else if(prefix.Prefix.si_family==AF_INET6) {
            const auto* bytes=reinterpret_cast<const BYTE*>(&prefix.Prefix.Ipv6.sin6_addr);
            valid=((prefix.PrefixLength>=10&&bytes[0]==0xfe&&(bytes[1]&0xc0)==0x80)||(prefix.PrefixLength>=8&&bytes[0]==0xff))&&
                IN6_IS_ADDR_UNSPECIFIED(&route.NextHop.Ipv6.sin6_addr);
        } else valid=false;
    }
    FreeMibTable(table);
    if(valid) {
        for(ADDRESS_FAMILY family : {static_cast<ADDRESS_FAMILY>(AF_INET),static_cast<ADDRESS_FAMILY>(AF_INET6)}) {
            MIB_IPINTERFACE_ROW row{};InitializeIpInterfaceEntry(&row);row.Family=family;row.InterfaceLuid=luid;
            result=GetIpInterfaceEntry(&row);
            if(result==ERROR_NOT_FOUND&&family==AF_INET6)continue;
            if(result!=NO_ERROR||row.ForwardingEnabled||row.AdvertisingEnabled){valid=false;break;}
        }
    }
    *safe=valid?1:0;return S_OK;
}