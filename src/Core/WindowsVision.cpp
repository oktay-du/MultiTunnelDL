// Offline Windows Runtime bridge for MultiTunnelDL x64. No model files, URLs or shell.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <winsock2.h>
#include <windows.h>
#include <roapi.h>
#include <UserConsentVerifierInterop.h>
#include <systemmediatransportcontrolsinterop.h>
#include <shobjidl.h>
#include <dxgi.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <mferror.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Security.Credentials.UI.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Storage.h>
#include <winrt/Windows.ApplicationModel.DataTransfer.h>
#include <winrt/Windows.Storage.Streams.h>
#include <winrt/Windows.Data.Pdf.h>
#include <winrt/Windows.AI.MachineLearning.h>
#include <winrt/Windows.Graphics.Imaging.h>
#include <winrt/Windows.Media.Ocr.h>
#include <winrt/Windows.Media.SpeechSynthesis.h>
#include <mmeapi.h>
#include <winrt/Windows.Globalization.h>
#include <string>
#include <winrt/Windows.Media.Editing.h>
#include <winrt/Windows.Media.Core.h>
#include <winrt/Windows.Media.h>
#include <algorithm>
#include <array>
#include <cstring>
#include <cmath>
#include <deque>
#include <memory>
#include <mutex>
#include <cwchar>
#include <atomic>
#include <vector>

using namespace winrt;
using namespace winrt::Windows::Foundation;
using namespace winrt::Windows::Storage;
using namespace winrt::Windows::Storage::Streams;
using namespace winrt::Windows::AI::MachineLearning;
using namespace winrt::Windows::Graphics::Imaging;
using namespace winrt::Windows::Media::Editing;

namespace {
    struct apartment final {
        apartment() { check_hresult(RoInitialize(RO_INIT_MULTITHREADED)); }
        ~apartment(){ RoUninitialize(); }
        apartment(const apartment&) = delete;
    };
    bool dimensions(int w,int h) {
        return w>0 && h>0 && w<=4096 && h<=4096 && int64_t(w)*h<=2073600;
    }
    // Only inspect the device of the just-completed evaluation. Never enumerate
    // adapters or export names, LUIDs, driver versions or other identifiers.
    // 0 unknown, 1 CPU, 2 DXGI hardware adapter, 3 software, 4 remote.
    int adapter_kind(LearningModelSession const& session) noexcept {
        try {
            auto device = session.Device();
            auto d3d = device.Direct3D11Device();
            if (!d3d) return 0;
            auto access = d3d.as<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>();
            com_ptr<IDXGIDevice> dxgi;
            check_hresult(access->GetInterface(__uuidof(IDXGIDevice),dxgi.put_void()));
            com_ptr<IDXGIAdapter> adapter;
            check_hresult(dxgi->GetAdapter(adapter.put()));
            DXGI_ADAPTER_DESC1 desc{};
            check_hresult(adapter.as<IDXGIAdapter1>()->GetDesc1(&desc));
            auto id = device.AdapterId();
            if (desc.AdapterLuid.LowPart != id.LowPart || desc.AdapterLuid.HighPart != id.HighPart)
                return 0;
            if (desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) return 3;
            if (desc.Flags & DXGI_ADAPTER_FLAG_REMOTE) return 4;
            return 2;
        } catch (...) { return 0; }
    }
}

// One thread-affine session for a single preview. Hold no frames, bindings,
// output tensors or global GPU cache between calls. Destroy WinRT objects
// before balancing RoInitialize on the creating thread.
namespace {
    struct preview_session final {
        apartment scope;
        const DWORD owner=GetCurrentThreadId();
        const int w,h,device;
        LearningModel model{nullptr};
        LearningModelSession session{nullptr};
        preview_session(const uint8_t* data,int bytes,int width,int height,int backend)
            :w(width),h(height),device(backend) {
            InMemoryRandomAccessStream stream;
            DataWriter writer(stream);
            writer.WriteBytes(array_view<const uint8_t>(data,data+bytes));
            writer.StoreAsync().get();
            writer.DetachStream();
            stream.Seek(0);
            model=LearningModel::LoadFromStream(RandomAccessStreamReference::CreateFromStream(stream));
            LearningModelDevice gpu(static_cast<LearningModelDeviceKind>(device));
            session=LearningModelSession(model,gpu);
        }
        HRESULT evaluate(const float* pixels,int count,float* out,int capacity,int* adapter){
            if(owner!=GetCurrentThreadId())return RPC_E_WRONG_THREAD;
            if(!pixels || !out || count!=3*(w+2)*(h+2) || capacity!=12*w*h)return E_INVALIDARG;
            LearningModelBinding binding(session);
            auto input=TensorFloat::CreateFromArray({3,1,h+2,w+2},array_view<const float>(pixels,pixels+count));
            binding.Bind(L"x",input);
            auto result=session.Evaluate(binding,L"frame");
            if(!result.Succeeded())return FAILED(result.ErrorStatus()) ? result.ErrorStatus() : E_FAIL;
            auto values=result.Outputs().Lookup(L"y").as<TensorFloat>().GetAsVectorView();
            if(values.Size()!=static_cast<uint32_t>(capacity))return E_BOUNDS;
            if(values.GetMany(0,array_view<float>(out,out+capacity))!=values.Size())return E_BOUNDS;
            if(adapter)*adapter=device==1 ? 1 : adapter_kind(session);
            return S_OK;
        }
        ~preview_session() noexcept {
            try{if(session)session.Close();}catch(...){}
            try{if(model)model.Close();}catch(...){}
        }
    };
}

extern "C" __declspec(dllexport) HRESULT __stdcall OpenPreviewSession(
    const uint8_t* data,int bytes,int w,int h,int device,preview_session** holder) noexcept
{
    if(!holder)return E_POINTER;
    *holder=nullptr;
    if(!data || !dimensions(w,h) || bytes<32 || bytes>65536 || (device!=1 && device!=3))return E_INVALIDARG;
    try{
        *holder=new preview_session(data,bytes,w,h,device);
        return S_OK;
    }catch(...){return to_hresult();}
}

extern "C" __declspec(dllexport) HRESULT __stdcall RunPreviewFrame(
    preview_session* holder,const float* pixels,int count,float* out,int capacity,int* adapter) noexcept
{
    if(adapter)*adapter=0;
    if(!holder)return E_POINTER;
    try{return holder->evaluate(pixels,count,out,capacity,adapter);}
    catch(...){return to_hresult();}
}

extern "C" __declspec(dllexport) HRESULT __stdcall ClosePreviewSession(preview_session* holder) noexcept
{
    if(holder && holder->owner!=GetCurrentThreadId())return RPC_E_WRONG_THREAD;
    delete holder;
    return S_OK;
}

extern "C" __declspec(dllexport) HRESULT __stdcall RunTileInfo(
    const uint8_t* data,int bytes,const float* pixels,int count,float* out,int capacity,int w,int h,int device,int* adapter) noexcept
{
    if(adapter)*adapter=0;
    if(!pixels || !out || !dimensions(w,h) || count!=3*(w+2)*(h+2) || capacity!=12*w*h)return E_INVALIDARG;
    preview_session* holder=nullptr;
    HRESULT hr=OpenPreviewSession(data,bytes,w,h,device,&holder);
    if(FAILED(hr))return hr;
    hr=RunPreviewFrame(holder,pixels,count,out,capacity,adapter);
    ClosePreviewSession(holder);
    return hr;
}

extern "C" __declspec(dllexport) HRESULT __stdcall RunTile(
    const uint8_t* data,int bytes,const float* pixels,int count,float* out,int capacity,int w,int h,int device) noexcept
{
    return RunTileInfo(data,bytes,pixels,count,out,capacity,w,h,device,nullptr);
}

extern "C" __declspec(dllexport) HRESULT __stdcall InstalledOcrLanguages(wchar_t* output,int capacity) noexcept
{
    if(!output || capacity<2 || capacity>32768)return E_INVALIDARG;
    try{
        apartment scope;
        std::wstring tags;
        for(auto const& lang:winrt::Windows::Media::Ocr::OcrEngine::AvailableRecognizerLanguages()){
            if(!tags.empty())tags.push_back(L'\n');
            tags.append(lang.LanguageTag().c_str());
        }
        if(tags.size()>=static_cast<size_t>(capacity))return HRESULT_FROM_WIN32(ERROR_INSUFFICIENT_BUFFER);
        std::memcpy(output,tags.c_str(),(tags.size()+1)*sizeof(wchar_t));
        return S_OK;
    }catch(...){return to_hresult();}
}

extern "C" __declspec(dllexport) HRESULT __stdcall ReadImageTextForLanguage(
    const uint8_t* bgra,int bytes,int w,int h,const wchar_t* tag,wchar_t* text,int capacity) noexcept
{
    if(!bgra || !text || !dimensions(w,h) || bytes!=4*w*h || capacity<2 || capacity>65536)return E_INVALIDARG;
    try {
        apartment scope;
        using winrt::Windows::Media::Ocr::OcrEngine;
        OcrEngine recognizer{nullptr};
        if(tag && *tag){
            for(auto const& lang:OcrEngine::AvailableRecognizerLanguages()){
                if(lang.LanguageTag()==tag){recognizer=OcrEngine::TryCreateFromLanguage(lang);break;}
            }
        }else{
            recognizer=OcrEngine::TryCreateFromUserProfileLanguages();
            if(!recognizer){
                for(auto const& lang:OcrEngine::AvailableRecognizerLanguages()){
                    recognizer=OcrEngine::TryCreateFromLanguage(lang);
                    if(recognizer)break;
                }
            }
        }
        if(!recognizer)return HRESULT_FROM_WIN32(ERROR_NOT_SUPPORTED);
        DataWriter writer;
        writer.WriteBytes(array_view<const uint8_t>(bgra,bgra+bytes));
        auto bmp=SoftwareBitmap::CreateCopyFromBuffer(writer.DetachBuffer(),BitmapPixelFormat::Bgra8,w,h,BitmapAlphaMode::Ignore);
        auto result=recognizer.RecognizeAsync(bmp).get();
        std::wstring s;
        for(auto const& line:result.Lines()){
            if(!s.empty())s.append(L"\r\n");
            s.append(line.Text().c_str());
        }
        if(s.size()>=static_cast<uint32_t>(capacity))return HRESULT_FROM_WIN32(ERROR_INSUFFICIENT_BUFFER);
        std::memcpy(text,s.c_str(),(s.size()+1)*sizeof(wchar_t));
        return S_OK;
    } catch(...) {return to_hresult();}
}

namespace {
    // Activate only when a local file was selected. Loading the bridge for OCR or ML must
    // also work on Windows editions where Media Foundation is absent.
    struct mfmodule {
        HMODULE handle;
        explicit mfmodule(const wchar_t* name) : handle(LoadLibraryExW(name,nullptr,LOAD_LIBRARY_SEARCH_SYSTEM32)){
            if(!handle)throw_last_error();
        }
        ~mfmodule(){ FreeLibrary(handle); }
        template<class T> T function(const char* name){
            auto fn=reinterpret_cast<T>(GetProcAddress(handle,name));
            if(!fn)throw_last_error();
            return fn;
        }
    };

    HRESULT videoSample(const wchar_t* filename,int ms,uint8_t* out,int capacity,int* w,int* h) noexcept {
        try {
            mfmodule platform(L"mfplat.dll"), readerModule(L"mfreadwrite.dll");
            auto shutdown=platform.function<decltype(&MFShutdown)>("MFShutdown");
            check_hresult(platform.function<decltype(&MFStartup)>("MFStartup")(MF_VERSION,MFSTARTUP_NOSOCKET));
            struct running { decltype(&MFShutdown) close; ~running(){ close(); } } session{shutdown};
            com_ptr<IMFByteStream> stream;
            check_hresult(platform.function<decltype(&MFCreateFile)>("MFCreateFile")(
                MF_ACCESSMODE_READ,MF_OPENMODE_FAIL_IF_NOT_EXIST,MF_FILEFLAGS_NONE,filename,stream.put()));
            com_ptr<IMFAttributes> options;
            check_hresult(platform.function<decltype(&MFCreateAttributes)>("MFCreateAttributes")(options.put(),3));
            check_hresult(options->SetUINT32(MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING,TRUE));
            check_hresult(options->SetUINT32(MF_SOURCE_READER_DISABLE_DXVA,TRUE));
            com_ptr<IMFSourceReader> reader;
            check_hresult(readerModule.function<decltype(&MFCreateSourceReaderFromByteStream)>("MFCreateSourceReaderFromByteStream")(
                stream.get(),options.get(),reader.put()));
            constexpr DWORD video=MF_SOURCE_READER_FIRST_VIDEO_STREAM;
            check_hresult(reader->SetStreamSelection(MF_SOURCE_READER_ALL_STREAMS,FALSE));
            check_hresult(reader->SetStreamSelection(video,TRUE));
            com_ptr<IMFMediaType> rgb;
            check_hresult(platform.function<decltype(&MFCreateMediaType)>("MFCreateMediaType")(rgb.put()));
            check_hresult(rgb->SetGUID(MF_MT_MAJOR_TYPE,MFMediaType_Video));
            check_hresult(rgb->SetGUID(MF_MT_SUBTYPE,MFVideoFormat_RGB32));
            check_hresult(reader->SetCurrentMediaType(video,nullptr,rgb.get()));
            PROPVARIANT target{};
            target.vt=VT_I8;
            target.hVal.QuadPart=int64_t(ms)*10000;
            if(ms>0)check_hresult(reader->SetCurrentPosition(GUID_NULL,target));
            com_ptr<IMFSample> sample;
            bool found=false;
            for(int i=0;i<512;i++){
                DWORD flags=0;
                LONGLONG time=0;
                sample=nullptr;
                check_hresult(reader->ReadSample(video,0,nullptr,&flags,&time,sample.put()));
                if(flags&(MF_SOURCE_READERF_ERROR|MF_SOURCE_READERF_ENDOFSTREAM))return MF_E_END_OF_STREAM;
                if(!sample)continue;
                LONGLONG duration=0;
                if(FAILED(sample->GetSampleDuration(&duration)) || duration<0 || duration>100000000)duration=0;
                if(time>target.hVal.QuadPart-duration || time==target.hVal.QuadPart){found=true;break;}
            }
            if(!found)return MF_E_INVALID_TIMESTAMP;
            com_ptr<IMFMediaType> actual;
            check_hresult(reader->GetCurrentMediaType(video,actual.put()));
            GUID subtype{};
            check_hresult(actual->GetGUID(MF_MT_SUBTYPE,&subtype));
            if(subtype!=MFVideoFormat_RGB32)return MF_E_INVALIDMEDIATYPE;
            UINT32 width=0,height=0;
            check_hresult(MFGetAttributeSize(actual.get(),MF_MT_FRAME_SIZE,&width,&height));
            if(!width || !height || width>8192 || height>8192)return E_BOUNDS;
            auto scale=std::min({1.0,1920.0/width,1080.0/height});
            *w=std::max(1,int(width*scale)); *h=std::max(1,int(height*scale));
            if(!dimensions(*w,*h) || capacity < 4*(*w)*(*h))return E_BOUNDS;
            com_ptr<IMFMediaBuffer> buf;
            check_hresult(sample->ConvertToContiguousBuffer(buf.put()));
            // Plain locked buffer in the media type's default stride. Negative means bottom up.
            UINT32 rawStride=0;
            LONG stride=SUCCEEDED(actual->GetUINT32(MF_MT_DEFAULT_STRIDE,&rawStride))?
                static_cast<LONG>(rawStride):-static_cast<LONG>(width*4);
            auto step=std::abs(int64_t(stride));
            BYTE* base=nullptr;
            DWORD bytes=0;
            check_hresult(buf->Lock(&base,nullptr,&bytes));
            if(base==nullptr || step<width*4 || (height-1)*step+width*4>bytes){buf->Unlock();return E_BOUNDS;}
            for(int y=0;y<*h;y++){
                auto row=unsigned(y)*height/(*h);
                auto src=base+(stride<0?height-1-row:row)*step;
                for(int x=0;x<*w;x++)std::memcpy(out+4*(y*(*w)+x),src+4*(unsigned(x)*width/(*w)),4);
            }
            return buf->Unlock();
        } catch(...) { return to_hresult(); }
    }
}

// One frame from an explicitly selected local video. No playlist/URL or playback service.
extern "C" __declspec(dllexport) HRESULT __stdcall VideoStill(
    const wchar_t* filename,int ms,uint8_t* out,int capacity,int* w,int* h) noexcept
{
    if(!filename || !out || !w || !h || ms<0 || capacity<4 || wcslen(filename)<4 ||
        filename[1]!=L':' || filename[2]!=L'\\')return E_INVALIDARG;
    try {
        apartment scope;
        const auto first=videoSample(filename,ms,out,capacity,w,h);
        if(SUCCEEDED(first))return first;
        auto file=StorageFile::GetFileFromPathAsync(filename).get();
        auto clip=MediaClip::CreateFromFileAsync(file).get();
        MediaComposition film;
        film.Clips().Append(clip);
        const auto duration=film.Duration();
        if(duration.count()<1)return E_FAIL;
        auto position=TimeSpan(std::min<int64_t>(duration.count()-1,int64_t(ms)*10000));
        auto image=film.GetThumbnailAsync(position,0,0,VideoFramePrecision::NearestFrame).get();
        auto decoder=BitmapDecoder::CreateAsync(image).get();
        auto width=decoder.PixelWidth(),height=decoder.PixelHeight();
        if(!width || !height)return E_BOUNDS;
        auto scale=std::min({1.0,1920.0/width,1080.0/height});
        *w=std::max(1,int(width*scale));
        *h=std::max(1,int(height*scale));
        if(!dimensions(*w,*h) || capacity < 4*(*w)*(*h))return E_BOUNDS;
        BitmapTransform t;
        t.ScaledWidth(*w);
        t.ScaledHeight(*h);
        auto data=decoder.GetPixelDataAsync(BitmapPixelFormat::Bgra8,BitmapAlphaMode::Ignore,t,
            ExifOrientationMode::IgnoreExifOrientation,ColorManagementMode::DoNotColorManage).get().DetachPixelData();
        if(data.size()!=static_cast<uint32_t>(4*(*w)*(*h)))return E_BOUNDS;
        std::memcpy(out,data.data(),data.size());
        return S_OK;
    } catch(...) {return to_hresult();}
}

// Render one page of a local PDF with the Windows document renderer. All
// intermediate data stays in memory and the caller owns the bounded pixel buffer.
extern "C" __declspec(dllexport) HRESULT __stdcall LocalPdfPageCount(
    const wchar_t* filename,int* count) noexcept
{
    if(!filename || !count || wcslen(filename)<4 || filename[1]!=L':' || filename[2]!=L'\\')return E_INVALIDARG;
    *count=0;
    try {
        apartment scope;
        auto file=StorageFile::GetFileFromPathAsync(filename).get();
        auto document=winrt::Windows::Data::Pdf::PdfDocument::LoadFromFileAsync(file).get();
        auto pages=document.PageCount();
        if(!pages || pages>12000)return E_BOUNDS;
        *count=static_cast<int>(pages);
        return S_OK;
    } catch(...) {return to_hresult();}
}

extern "C" __declspec(dllexport) HRESULT __stdcall LocalPdfPage(
    const wchar_t* filename,int index,uint8_t* out,int capacity,int* w,int* h) noexcept
{
    if(!filename || !out || !w || !h || index<0 || capacity<4 || wcslen(filename)<4 ||
        filename[1]!=L':' || filename[2]!=L'\\')return E_INVALIDARG;
    *w=*h=0;
    try {
        apartment scope;
        using namespace winrt::Windows::Data::Pdf;
        auto file=StorageFile::GetFileFromPathAsync(filename).get();
        auto document=PdfDocument::LoadFromFileAsync(file).get();
        if(static_cast<uint32_t>(index)>=document.PageCount())return E_BOUNDS;
        auto page=document.GetPage(static_cast<uint32_t>(index));
        auto size=page.Size();
        double width=size.Width,height=size.Height;
        if(!std::isfinite(width) || !std::isfinite(height) || width<=0 || height<=0 ||
            width>100000 || height>100000)return E_BOUNDS;
        double scale=std::min(1920.0/std::max(width,height),std::sqrt(2073600.0/(width*height)));
        auto requestedWidth=std::max(1,int(width*scale));
        auto requestedHeight=std::max(1,int(height*scale));
        if(!dimensions(requestedWidth,requestedHeight))return E_BOUNDS;
        PdfPageRenderOptions options;
        options.DestinationWidth(static_cast<uint32_t>(requestedWidth));
        options.DestinationHeight(static_cast<uint32_t>(requestedHeight));
        options.BitmapEncoderId(BitmapEncoder::PngEncoderId());
        InMemoryRandomAccessStream encoded;
        page.RenderToStreamAsync(encoded,options).get();
        if(encoded.Size()==0 || encoded.Size()>32*1024*1024)return E_BOUNDS;
        encoded.Seek(0);
        auto decoder=BitmapDecoder::CreateAsync(encoded).get();
        *w=static_cast<int>(decoder.PixelWidth());
        *h=static_cast<int>(decoder.PixelHeight());
        if(!dimensions(*w,*h) || capacity<4*(*w)*(*h))return E_BOUNDS;
        BitmapTransform transform;
        auto pixels=decoder.GetPixelDataAsync(BitmapPixelFormat::Bgra8,BitmapAlphaMode::Ignore,transform,
            ExifOrientationMode::IgnoreExifOrientation,ColorManagementMode::DoNotColorManage).get().DetachPixelData();
        if(pixels.size()!=static_cast<uint32_t>(4*(*w)*(*h)))return E_BOUNDS;
        std::memcpy(out,pixels.data(),pixels.size());
        for(int i=3;i<4*(*w)*(*h);i+=4)out[i]=255;
        return S_OK;
    } catch(...) {return to_hresult();}
}

extern "C" __declspec(dllexport) HRESULT __stdcall LocalDecodeImage(
    const uint8_t* bytes,int length,uint8_t* out,int capacity,int* w,int* h) noexcept
{
    if(!bytes || length<1 || length>24*1024*1024 || !out || !w || !h || capacity<4)return E_INVALIDARG;
    *w=*h=0;
    try {
        apartment scope;
        InMemoryRandomAccessStream encoded;
        DataWriter writer(encoded);
        writer.WriteBytes(array_view<const uint8_t>(bytes,bytes+length));
        writer.StoreAsync().get();
        writer.DetachStream();encoded.Seek(0);
        auto decoder=BitmapDecoder::CreateAsync(encoded).get();
        auto width=decoder.PixelWidth(),height=decoder.PixelHeight();
        if(!width || !height || width>16384 || height>16384 || uint64_t(width)*height>40000000)return E_BOUNDS;
        double scale=std::min({1.0,1920.0/std::max(width,height),std::sqrt(2073600.0/(double(width)*height))});
        *w=std::max(1,int(width*scale));*h=std::max(1,int(height*scale));
        if(!dimensions(*w,*h) || capacity<4*(*w)*(*h))return E_BOUNDS;
        BitmapTransform transform;
        transform.ScaledWidth(static_cast<uint32_t>(*w));transform.ScaledHeight(static_cast<uint32_t>(*h));
        auto pixels=decoder.GetPixelDataAsync(BitmapPixelFormat::Bgra8,BitmapAlphaMode::Ignore,transform,
            ExifOrientationMode::IgnoreExifOrientation,ColorManagementMode::DoNotColorManage).get().DetachPixelData();
        if(pixels.size()!=static_cast<uint32_t>(4*(*w)*(*h)))return E_BOUNDS;
        std::memcpy(out,pixels.data(),pixels.size());
        for(int i=3;i<4*(*w)*(*h);i+=4)out[i]=255;
        return S_OK;
    } catch(...) {return to_hresult();}
}


// Return names, never token paths. Only offer locally installed Microsoft system voices.
// Plain text is deliberate. No SSML, URIs, streams from files or OS-wide audio settings.
namespace {
    using namespace winrt::Windows::Media::SpeechSynthesis;
    std::wstring voiceName(VoiceInformation const& voice) {
        return std::wstring(voice.DisplayName().c_str()) + L" · " + voice.Language().c_str();
    }
}
extern "C" __declspec(dllexport) HRESULT __stdcall InstalledSpeechVoices(wchar_t* output,int capacity) noexcept
{
    if(!output || capacity<2 || capacity>32768)return E_INVALIDARG;
    try {
        apartment scope;
        std::wstring names;
        for(auto const& voice:SpeechSynthesizer::AllVoices()){
            auto name=voiceName(voice);
            if(name.size()>256 || name.find_first_of(L"\r\n")!=std::wstring::npos)continue;
            if(!names.empty())names.push_back(L'\n');
            names.append(name);
        }
        if(names.size()>=static_cast<size_t>(capacity))return HRESULT_FROM_WIN32(ERROR_INSUFFICIENT_BUFFER);
        std::memcpy(output,names.c_str(),(names.size()+1)*sizeof(wchar_t));
        return S_OK;
    } catch(...) {return to_hresult();}
}

using VoiceState=int (__stdcall*)(); // 0 run, 1 pause, 2 stop
extern "C" __declspec(dllexport) HRESULT __stdcall SpeakPlainText(
    const wchar_t* text,const wchar_t* selected,int percent,VoiceState state,
    uint8_t* wave,int capacity,int* written) noexcept
{
    if(!text || !*text || wcsnlen_s(text,401)>400 || !selected || !*selected || !state ||
        percent<75 || percent>150 || !wave || capacity<44 || capacity>8388608 || !written)return E_INVALIDARG;
    *written=0;
    try {
        apartment scope;
        VoiceInformation target{nullptr};
        for(auto const& voice:SpeechSynthesizer::AllVoices()){
            if(voiceName(voice)==selected){target=voice;break;}
        }
        if(!target)return HRESULT_FROM_WIN32(ERROR_NOT_FOUND);
        SpeechSynthesizer synth;
        synth.Voice(target);
        synth.Options().SpeakingRate(percent/100.0);
        auto operation=synth.SynthesizeTextToStreamAsync(text);
        // Do not retain pointers to caller buffers in the async operation.
        auto started=GetTickCount64();
        while(operation.Status()==winrt::Windows::Foundation::AsyncStatus::Started){
            if(state()==2 || GetTickCount64()-started>30000){
                operation.Cancel();
                return HRESULT_FROM_WIN32(ERROR_CANCELLED);
            }
            Sleep(20);
        }
        auto stream=operation.get();
        auto size=stream.Size();
        if(size<44 || size>static_cast<uint64_t>(capacity))return HRESULT_FROM_WIN32(ERROR_INSUFFICIENT_BUFFER);
        DataReader input(stream.GetInputStreamAt(0));
        if(input.LoadAsync(static_cast<uint32_t>(size)).get()!=size)return E_FAIL;
        input.ReadBytes(array_view<uint8_t>(wave,wave+size));
        *written=static_cast<int>(size);
        return S_OK;
    } catch(...) {return to_hresult();}
}

// Private wave handle per utterance. This neither stops the media player nor changes
// device volume. The caller owns pinned samples until the driver has released them.
extern "C" __declspec(dllexport) HRESULT __stdcall PlaySpeechPcm(
    uint8_t* data,int bytes,int rate,VoiceState state) noexcept
{
    if(!data || !state || bytes<2 || bytes>8388608 || (bytes&1) || rate<8000 || rate>96000)return E_INVALIDARG;
    try {
        mfmodule winmm(L"winmm.dll");
        auto open=winmm.function<decltype(&waveOutOpen)>("waveOutOpen");
        auto close=winmm.function<decltype(&waveOutClose)>("waveOutClose");
        auto prepare=winmm.function<decltype(&waveOutPrepareHeader)>("waveOutPrepareHeader");
        auto unprepare=winmm.function<decltype(&waveOutUnprepareHeader)>("waveOutUnprepareHeader");
        auto play=winmm.function<decltype(&waveOutWrite)>("waveOutWrite");
        auto pause=winmm.function<decltype(&waveOutPause)>("waveOutPause");
        auto restart=winmm.function<decltype(&waveOutRestart)>("waveOutRestart");
        auto reset=winmm.function<decltype(&waveOutReset)>("waveOutReset");
        WAVEFORMATEX fmt{WAVE_FORMAT_PCM,1,static_cast<DWORD>(rate),static_cast<DWORD>(rate*2),2,16,0};
        WAVEHDR hdr{};
        hdr.lpData=reinterpret_cast<char*>(data);
        hdr.dwBufferLength=static_cast<DWORD>(bytes);
        HWAVEOUT device{};
        winrt::handle done(CreateEventW(nullptr,FALSE,FALSE,nullptr));
        if(!done || open(&device,WAVE_MAPPER,&fmt,reinterpret_cast<DWORD_PTR>(done.get()),0,CALLBACK_EVENT))
            return HRESULT_FROM_WIN32(ERROR_NOT_READY);
        HRESULT result=E_FAIL;
        if(prepare(device,&hdr,sizeof hdr)==MMSYSERR_NOERROR){
            ResetEvent(done.get());
            if(state()==2)result=HRESULT_FROM_WIN32(ERROR_CANCELLED);
            else if(play(device,&hdr,sizeof hdr)==MMSYSERR_NOERROR){
                bool paused=false;
                ULONGLONG remaining=10000ULL+500ULL*bytes/rate;
                for(;;){
                    auto before=GetTickCount64();
                    auto signal=WaitForSingleObject(done.get(),35);
                    if(signal==WAIT_OBJECT_0 && (hdr.dwFlags&WHDR_DONE)){result=S_OK;break;}
                    if(signal==WAIT_FAILED)break;
                    if(!paused){
                        auto elapsed=GetTickCount64()-before;
                        if(elapsed>=remaining)break;
                        remaining-=elapsed;
                    }
                    int control=state();
                    if(control==2){result=HRESULT_FROM_WIN32(ERROR_CANCELLED);break;}
                    if(paused!=(control==1)){
                        paused=!paused;
                        if((paused?pause:restart)(device)!=MMSYSERR_NOERROR)break;
                    }
                }
                if(FAILED(result))reset(device);
            }
            while(unprepare(device,&hdr,sizeof hdr)==WAVERR_STILLPLAYING){reset(device);Sleep(10);}
        }
        close(device);
        return result;
    } catch(...) {return to_hresult();}
}

// A local, explicit verification for profiles without their own password. Never
// enroll a user or collect credentials. Only a completed Verified result succeeds.
extern "C" __declspec(dllexport) HRESULT __stdcall VerifyLocalUser(HWND owner) noexcept {
    try {
        DWORD pid=0;
        if(!owner || !GetWindowThreadProcessId(owner,&pid) || pid!=GetCurrentProcessId())return E_INVALIDARG;
        apartment mta;
        using namespace winrt::Windows::Security::Credentials::UI;
        if(UserConsentVerifier::CheckAvailabilityAsync().get()!=UserConsentVerifierAvailability::Available)
            return S_FALSE;
        auto verifier=get_activation_factory<UserConsentVerifier,::IUserConsentVerifierInterop>();
        IAsyncOperation<UserConsentVerificationResult> op{nullptr};
        hstring message=L"Unlock MultiTunnelDL and confirm access to the app";
        check_hresult(verifier->RequestVerificationForWindowAsync(owner,static_cast<HSTRING>(get_abi(message)),
            guid_of<decltype(op)>(),put_abi(op)));
        return op.get()==UserConsentVerificationResult::Verified?S_OK:S_FALSE;
    } catch(...) {return to_hresult();}
}

// Desktop-window system media controls. The WinRT event thread only queues
// bounded numeric commands. No managed callback, file path or URL is passed
// to Windows, and all display updates and disposal stay on the owning STA.
namespace {
    using namespace winrt::Windows::Media;
    struct media_sta final {
        media_sta(){check_hresult(RoInitialize(RO_INIT_SINGLETHREADED));}
        ~media_sta(){RoUninitialize();}
        media_sta(const media_sta&)=delete;
    };
    struct media_command {int action;int64_t position;};
    struct media_command_queue final {
        std::mutex gate;
        std::deque<media_command> commands;
        bool enabled=false;
        void push(int action,int64_t position) noexcept {
            try {
                std::lock_guard lock(gate);
                if(!enabled)return;
                if(commands.size()>=32)return;
                commands.push_back({action,position});
            } catch(...) {}
        }
        void set_enabled(bool value) noexcept {
            std::lock_guard lock(gate);
            enabled=value;
            if(!value)commands.clear();
        }
        bool pop(media_command& out) noexcept {
            std::lock_guard lock(gate);
            if(commands.empty())return false;
            out=commands.front();commands.pop_front();return true;
        }
    };
    struct media_controls_session final {
        media_sta apartment;
        const DWORD owner=GetCurrentThreadId();
        std::shared_ptr<media_command_queue> queue=std::make_shared<media_command_queue>();
        SystemMediaTransportControls controls{nullptr};
        event_token buttons{},positions{};
        bool subscribedButtons=false,subscribedPositions=false,active=false;
        std::wstring title,artist,album;
        bool video=false;
        media_controls_session(HWND window) {
            DWORD pid=0;
            if(!window || GetAncestor(window,GA_ROOT)!=window ||
                !GetWindowThreadProcessId(window,&pid) || pid!=GetCurrentProcessId())
                throw hresult_error(E_INVALIDARG);
            auto factory=get_activation_factory<SystemMediaTransportControls,::ISystemMediaTransportControlsInterop>();
            check_hresult(factory->GetForWindow(window,guid_of<SystemMediaTransportControls>(),put_abi(controls)));
            controls.IsEnabled(false);
            try {
                buttons=controls.ButtonPressed([commands=queue](auto const&,SystemMediaTransportControlsButtonPressedEventArgs const& args) noexcept {
                    try {
                        auto button=args.Button();
                        if(button==SystemMediaTransportControlsButton::Record ||
                            button==SystemMediaTransportControlsButton::ChannelUp ||
                            button==SystemMediaTransportControlsButton::ChannelDown)return;
                        commands->push(static_cast<int>(button)+1,0);
                    } catch(...) {}
                });
                subscribedButtons=true;
                positions=controls.PlaybackPositionChangeRequested([commands=queue](auto const&,PlaybackPositionChangeRequestedEventArgs const& args) noexcept {
                    try {
                        int64_t position=args.RequestedPlaybackPosition().count()/10000;
                        if(position>=0 && position<=604800000)commands->push(20,position);
                    } catch(...) {}
                });
                subscribedPositions=true;
            } catch(...) {unsubscribe();throw;}
        }
        void unsubscribe() noexcept {
            queue->set_enabled(false);
            try {if(subscribedButtons)controls.ButtonPressed(buttons);} catch(...) {}
            try {if(subscribedPositions)controls.PlaybackPositionChangeRequested(positions);} catch(...) {}
            subscribedButtons=subscribedPositions=false;
        }
        void clear() {
            queue->set_enabled(false);
            controls.IsEnabled(false);
            controls.PlaybackStatus(MediaPlaybackStatus::Closed);
            auto display=controls.DisplayUpdater();
            display.ClearAll();
            display.Update();
            active=false;title.clear();artist.clear();album.clear();
        }
        ~media_controls_session() {
            unsubscribe();
            try {clear();} catch(...) {}
        }
        void update(int state,int flags,bool isVideo,std::wstring const& newTitle,std::wstring const& newArtist,
            std::wstring const& newAlbum,int64_t position,int64_t duration) {
            if(state==0){if(active)clear();return;}
            bool seek=(flags&4)!=0 && duration>0;
            controls.IsPlayEnabled(true);
            controls.IsPauseEnabled(true);
            controls.IsStopEnabled(true);
            controls.IsNextEnabled((flags&1)!=0);
            controls.IsPreviousEnabled((flags&2)!=0);
            controls.IsFastForwardEnabled(seek);
            controls.IsRewindEnabled(seek);
            controls.IsRecordEnabled(false);
            controls.IsChannelUpEnabled(false);
            controls.IsChannelDownEnabled(false);
            if(!active || title!=newTitle || artist!=newArtist || album!=newAlbum || video!=isVideo) {
                auto display=controls.DisplayUpdater();
                display.ClearAll();
                display.Type(isVideo?MediaPlaybackType::Video:MediaPlaybackType::Music);
                if(isVideo)display.VideoProperties().Title(hstring(newTitle));
                else {
                    auto music=display.MusicProperties();
                    music.Title(hstring(newTitle));music.Artist(hstring(newArtist));music.AlbumTitle(hstring(newAlbum));
                }
                display.Update();
                title=newTitle;artist=newArtist;album=newAlbum;video=isVideo;
            }
            if(duration>0) {
                SystemMediaTransportControlsTimelineProperties timeline;
                timeline.StartTime(TimeSpan{0});timeline.MinSeekTime(TimeSpan{0});
                timeline.EndTime(TimeSpan{duration*10000});
                timeline.MaxSeekTime(TimeSpan{seek?duration*10000:0});
                timeline.Position(TimeSpan{std::clamp(position,int64_t{0},duration)*10000});
                controls.UpdateTimelineProperties(timeline);
            }
            controls.PlaybackStatus(state==1?MediaPlaybackStatus::Playing:state==2?MediaPlaybackStatus::Paused:MediaPlaybackStatus::Stopped);
            controls.IsEnabled(true);queue->set_enabled(true);active=true;
        }
    };
    bool media_text(wchar_t const* value) noexcept {return value && wcsnlen_s(value,257)<=256;}
}

extern "C" __declspec(dllexport) HRESULT __stdcall MediaControlsOpen(HWND owner,void** result) noexcept {
    if(!result)return E_INVALIDARG;*result=nullptr;
    try {*result=new media_controls_session(owner);return S_OK;}
    catch(...) {return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall MediaControlsUpdate(void* session,int state,int flags,int video,
    wchar_t const* title,wchar_t const* artist,wchar_t const* album,int64_t position,int64_t duration) noexcept {
    if(!session || state<0 || state>3 || flags<0 || flags>7 || video<0 || video>1 ||
        !media_text(title) || !media_text(artist) || !media_text(album) ||
        position<0 || position>604800000 || duration<0 || duration>604800000)return E_INVALIDARG;
    auto value=static_cast<media_controls_session*>(session);
    if(value->owner!=GetCurrentThreadId())return RPC_E_WRONG_THREAD;
    try {value->update(state,flags,video!=0,title,artist,album,position,duration);return S_OK;}
    catch(...) {return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall MediaControlsPoll(void* session,int* action,int64_t* position) noexcept {
    if(!session || !action || !position)return E_INVALIDARG;
    auto value=static_cast<media_controls_session*>(session);
    if(value->owner!=GetCurrentThreadId())return RPC_E_WRONG_THREAD;
    media_command command{};
    if(!value->queue->pop(command)){*action=0;*position=0;return S_FALSE;}
    *action=command.action;*position=command.position;return S_OK;
}
extern "C" __declspec(dllexport) HRESULT __stdcall MediaControlsClose(void* session) noexcept {
    if(!session)return E_INVALIDARG;
    auto value=static_cast<media_controls_session*>(session);
    if(value->owner!=GetCurrentThreadId())return RPC_E_WRONG_THREAD;
    delete value;return S_OK;
}

namespace {
    using namespace winrt::Windows::ApplicationModel::DataTransfer;
    struct share_payload {
        std::vector<hstring> paths;
        hstring text;
        std::atomic<bool> active{true};
        std::atomic<bool> chosen{false};
        // 0 picker open, 1 package handed to Windows, 2 Windows chose a target, 3 failed.
        std::atomic<int> status{0};
    };
    fire_and_forget provide_share(std::shared_ptr<share_payload> payload,DataRequest request) {
        DataRequestDeferral deferral{nullptr};
        try {
            deferral=request.GetDeferral();
            if(!payload->active)throw hresult_error(E_ABORT);
            auto items=single_threaded_vector<IStorageItem>();
            for(auto const& path:payload->paths) {
                auto file=co_await StorageFile::GetFileFromPathAsync(path);
                if(!payload->active)throw hresult_error(E_ABORT);
                items.Append(file);
            }
            if(!payload->active)throw hresult_error(E_ABORT);
            auto package=request.Data();
            package.Properties().Title(L"MultiTunnelDL");
            package.RequestedOperation(DataPackageOperation::Copy);
            if(items.Size())package.SetStorageItems(items,true);
            if(!payload->text.empty())package.SetText(payload->text);
            int waiting=0;
            payload->status.compare_exchange_strong(waiting,1);
            if(payload->chosen) {
                int ready=1;payload->status.compare_exchange_strong(ready,2);
            }
        } catch(...) {
            payload->status.store(3);
            try {request.FailWithDisplayText(L"The selected data is no longer available.");} catch(...) {}
        }
        try {if(deferral)deferral.Complete();} catch(...) {}
    }
    struct share_session final {
        media_sta apartment;
        const DWORD owner=GetCurrentThreadId();
        std::shared_ptr<share_payload> payload=std::make_shared<share_payload>();
        DataTransferManager manager{nullptr};
        event_token data{},target{};
        bool dataBound=false,targetBound=false;
        explicit share_session(HWND window,std::vector<hstring> paths,hstring text) {
            DWORD pid=0;
            if(!window || GetAncestor(window,GA_ROOT)!=window ||
                GetWindowThreadProcessId(window,&pid)!=owner || pid!=GetCurrentProcessId())
                throw hresult_error(E_INVALIDARG);
            payload->paths=std::move(paths);payload->text=std::move(text);
            auto interop=get_activation_factory<DataTransferManager,::IDataTransferManagerInterop>();
            check_hresult(interop->GetForWindow(window,guid_of<DataTransferManager>(),put_abi(manager)));
            try {
                data=manager.DataRequested([state=payload](auto const&,DataRequestedEventArgs const& args) {
                    provide_share(state,args.Request());
                });
                dataBound=true;
                try {
                    target=manager.TargetApplicationChosen([state=payload](auto const&,auto const&) {
                        if(!state->active)return;
                        state->chosen=true;
                        int ready=1;state->status.compare_exchange_strong(ready,2);
                    });
                    targetBound=true;
                } catch(...) {}
                check_hresult(interop->ShowShareUIForWindow(window));
            } catch(...) {close();throw;}
        }
        void close() noexcept {
            payload->active=false;
            try {if(dataBound)manager.DataRequested(data);} catch(...) {}
            try {if(targetBound)manager.TargetApplicationChosen(target);} catch(...) {}
            dataBound=targetBound=false;
        }
        ~share_session(){close();}
    };
}

extern "C" __declspec(dllexport) HRESULT __stdcall WindowsShareOpen(HWND owner,wchar_t const* paths,int chars,
    wchar_t const* message,void** result) noexcept {
    if(!result)return E_INVALIDARG;*result=nullptr;
    if(!paths || chars<0 || chars>65536 || !message || wcsnlen_s(message,8193)>8192)return E_INVALIDARG;
    try {
        std::vector<hstring> files;
        int start=0;
        for(int i=0;i<chars;i++) {
            if(paths[i]!=0)continue;
            if(i==start || i-start>2048 || files.size()>=32)return E_INVALIDARG;
            files.emplace_back(std::wstring_view(paths+start,i-start));start=i+1;
        }
        if(start!=chars || (files.empty() && !*message))return E_INVALIDARG;
        *result=new share_session(owner,std::move(files),hstring(message));return S_OK;
    } catch(...) {return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT __stdcall WindowsShareStatus(void* session,int* status) noexcept {
    if(!session || !status)return E_INVALIDARG;
    auto value=static_cast<share_session*>(session);
    if(value->owner!=GetCurrentThreadId())return RPC_E_WRONG_THREAD;
    *status=value->payload->status.load();return S_OK;
}
extern "C" __declspec(dllexport) HRESULT __stdcall WindowsShareClose(void* session) noexcept {
    if(!session)return E_INVALIDARG;
    auto value=static_cast<share_session*>(session);
    if(value->owner!=GetCurrentThreadId())return RPC_E_WRONG_THREAD;
    delete value;return S_OK;
}

#include "WindowsDevices.inc"
#include "WindowsBluetooth.inc"
#include "WindowsRfcomm.inc"
#include "NativeAwdlTun.inc"
#include "WindowsMiracastDiagnostics.inc"
