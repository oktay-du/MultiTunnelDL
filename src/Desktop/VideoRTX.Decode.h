#pragma once
#if __has_include(<libavutil/hwcontext_d3d12va.h>)
#define MTDL_D3D12VA 1
extern "C" {
#include <libavcodec/avcodec.h>
#include <libavformat/avformat.h>
#include <libavutil/hwcontext_d3d12va.h>
}
#include <filesystem>

struct D3D12VideoDecoder {
    HMODULE util=nullptr, codec=nullptr, format=nullptr;
    HANDLE file=nullptr;
    AVIOContext* io=nullptr;
    AVFormatContext* demux=nullptr;
    AVCodecContext* decode=nullptr;
    AVBufferRef* deviceRef=nullptr;
    AVFrame* shown=nullptr;
    AVPacket* packet=nullptr;
    int stream=-1;
    bool draining=false;
    double timestamp=-1,origin=0;
    AVRational timeBase{};
    unsigned width=0,height=0;
    #define MTDL_AV(name) decltype(&::name) name=nullptr
    MTDL_AV(av_malloc); MTDL_AV(av_free);
    MTDL_AV(av_hwdevice_ctx_alloc); MTDL_AV(av_hwdevice_ctx_init);
    MTDL_AV(av_buffer_ref); MTDL_AV(av_buffer_unref);
    MTDL_AV(av_frame_alloc); MTDL_AV(av_frame_free); MTDL_AV(av_frame_unref);
    MTDL_AV(av_packet_alloc); MTDL_AV(av_packet_free); MTDL_AV(av_packet_unref);
    MTDL_AV(avio_alloc_context); MTDL_AV(avio_context_free);
    MTDL_AV(avformat_alloc_context); MTDL_AV(avformat_open_input);
    MTDL_AV(avformat_close_input); MTDL_AV(avformat_find_stream_info);
    MTDL_AV(av_find_input_format); MTDL_AV(av_read_frame); MTDL_AV(av_seek_frame);
    MTDL_AV(av_find_best_stream);
    MTDL_AV(avcodec_alloc_context3); MTDL_AV(avcodec_free_context);
    MTDL_AV(avcodec_parameters_to_context); MTDL_AV(avcodec_open2);
    MTDL_AV(avcodec_receive_frame); MTDL_AV(avcodec_send_packet); MTDL_AV(avcodec_flush_buffers);
    MTDL_AV(avutil_version); MTDL_AV(avcodec_version); MTDL_AV(avformat_version);
    #undef MTDL_AV

    ~D3D12VideoDecoder(){
        if(packet)av_packet_free(&packet);
        if(shown)av_frame_free(&shown);
        if(decode)avcodec_free_context(&decode);
        if(demux)avformat_close_input(&demux);
        if(io){av_free(io->buffer);io->buffer=nullptr;avio_context_free(&io);}
        if(deviceRef)av_buffer_unref(&deviceRef);
        if(file)CloseHandle(file);
        for(auto dll:{format,codec,util})if(dll)FreeLibrary(dll);
    }
    static void check(int result,const char* stage){
        if(result<0)throw Error{stage,unsigned(result)};
    }
    template<class T> static void bind(T& result,HMODULE module,const char* name){
        result=reinterpret_cast<T>(GetProcAddress(module,name));
        if(!result)throw Error{"decode-export",GetLastError()};
    }
    static int read(void* opaque,uint8_t* buffer,int length){
        auto& self=*static_cast<D3D12VideoDecoder*>(opaque);
        DWORD readBytes=0;
        if(!ReadFile(self.file,buffer,DWORD(length),&readBytes,nullptr))return AVERROR(EIO);
        return readBytes?int(readBytes):AVERROR_EOF;
    }
    static int64_t seek(void* opaque,int64_t offset,int flags){
        auto& self=*static_cast<D3D12VideoDecoder*>(opaque);
        LARGE_INTEGER value{},target{};
        if(flags&AVSEEK_SIZE)return GetFileSizeEx(self.file,&value)?value.QuadPart:AVERROR(EIO);
        flags&=~AVSEEK_FORCE;
        if(flags<0 || flags>2)return AVERROR(EINVAL);
        target.QuadPart=offset;
        return SetFilePointerEx(self.file,target,&value,flags)?value.QuadPart:AVERROR(EIO);
    }
    static AVPixelFormat pixelFormat(AVCodecContext*,const AVPixelFormat* choices){
        for(;*choices!=AV_PIX_FMT_NONE;choices++)if(*choices==AV_PIX_FMT_D3D12)return *choices;
        return AV_PIX_FMT_NONE;
    }
    static int rejectExternal(AVFormatContext*,AVIOContext**,const char*,int,AVDictionary**){
        return AVERROR(EACCES);
    }
    void open(const wchar_t* bin,HANDLE input,ID3D12Device* gpu,unsigned w,unsigned h){
        file=input;width=w;height=h;
        if(GetFileType(file)!=FILE_TYPE_DISK)throw Error{"decode-file",0};
        const std::filesystem::path root(bin);
        auto load=[&](const char* leaf){
            auto dll=LoadLibraryExW((root/leaf).c_str(),nullptr,
                LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR|LOAD_LIBRARY_SEARCH_SYSTEM32);
            if(!dll)throw Error{"decode-library",GetLastError()};
            return dll;
        };
        util=load("avutil-61.dll");codec=load("avcodec-63.dll");format=load("avformat-63.dll");
        #define A(name) bind(name,util,#name)
        A(av_malloc);A(av_free);A(av_hwdevice_ctx_alloc);A(av_hwdevice_ctx_init);
        A(av_buffer_ref);A(av_buffer_unref);A(av_frame_alloc);A(av_frame_free);A(av_frame_unref);A(avutil_version);
        #undef A
        #define A(name) bind(name,codec,#name)
        A(av_packet_alloc);A(av_packet_free);A(av_packet_unref);A(avcodec_alloc_context3);A(avcodec_free_context);
        A(avcodec_parameters_to_context);A(avcodec_open2);A(avcodec_receive_frame);A(avcodec_send_packet);
        A(avcodec_flush_buffers);A(avcodec_version);
        #undef A
        #define A(name) bind(name,format,#name)
        A(avio_alloc_context);A(avio_context_free);A(avformat_alloc_context);A(avformat_open_input);
        A(avformat_close_input);A(avformat_find_stream_info);A(av_find_input_format);A(av_read_frame);
        A(av_seek_frame);A(av_find_best_stream);A(avformat_version);
        #undef A
        if(avutil_version()>>16!=61 || avcodec_version()>>16!=63 || avformat_version()>>16!=63)
            throw Error{"decode-abi",0};
        deviceRef=av_hwdevice_ctx_alloc(AV_HWDEVICE_TYPE_D3D12VA);
        if(!deviceRef)throw Error{"decode-device",0};
        auto* context=reinterpret_cast<AVHWDeviceContext*>(deviceRef->data);
        auto* hardware=static_cast<AVD3D12VADeviceContext*>(context->hwctx);
        gpu->AddRef();
        hardware->device=gpu;
        check(av_hwdevice_ctx_init(deviceRef),"decode-device");
        auto buffer=static_cast<uint8_t*>(av_malloc(65536));
        if(!buffer)throw Error{"decode-buffer",0};
        io=avio_alloc_context(buffer,65536,0,this,read,nullptr,seek);
        if(!io){av_free(buffer);throw Error{"decode-io",0};}
        demux=avformat_alloc_context();
        if(!demux)throw Error{"decode-demux",0};
        demux->pb=io;demux->flags|=AVFMT_FLAG_CUSTOM_IO;
        demux->io_open=rejectExternal;
        auto mov=av_find_input_format("mov");
        if(!mov)throw Error{"decode-format",0};
        check(avformat_open_input(&demux,nullptr,mov,nullptr),"decode-open");
        const AVCodec* decoder=nullptr;
        stream=av_find_best_stream(demux,AVMEDIA_TYPE_VIDEO,-1,-1,&decoder,0);
        check(stream,"decode-stream");
        unsigned videoTracks=0;
        for(unsigned i=0;i<demux->nb_streams;i++)
            if(demux->streams[i]->codecpar->codec_type==AVMEDIA_TYPE_VIDEO)videoTracks++;
        if(videoTracks!=1)throw Error{"decode-track-choice",videoTracks};
        auto track=demux->streams[stream];
        if(track->codecpar->codec_id!=AV_CODEC_ID_H264 ||
           track->codecpar->width!=int(width) || track->codecpar->height!=int(height) ||
           timeBaseInvalid(track->time_base))throw Error{"decode-video-format",0};
        // Use the same video-track origin as mpv for MP4/MOV files starting at zero.
        timeBase=track->time_base;
        origin=demux->start_time==AV_NOPTS_VALUE?0:double(demux->start_time)/AV_TIME_BASE;
        if(std::abs(origin)>.25)throw Error{"decode-timeline",0};
        decode=avcodec_alloc_context3(decoder);
        if(!decode)throw Error{"decode-context",0};
        check(avcodec_parameters_to_context(decode,track->codecpar),"decode-parameters");
        decode->pkt_timebase=timeBase;
        decode->thread_count=1;
        decode->hw_device_ctx=av_buffer_ref(deviceRef);
        decode->get_format=pixelFormat;
        check(avcodec_open2(decode,decoder,nullptr),"decode-h264");
        shown=av_frame_alloc();packet=av_packet_alloc();
        if(!shown || !packet)throw Error{"decode-frame",0};
    }
    static bool timeBaseInvalid(AVRational scale){return scale.num<=0 || scale.den<=0;}
    AVD3D12VAFrame& at(double requested){
        if(!std::isfinite(requested) || requested<0 || requested>86400)throw Error{"decode-position",0};
        if(timestamp<0 || requested<timestamp-.09 || requested>timestamp+1){
            int64_t target=int64_t((requested+origin)*timeBase.den/timeBase.num);
            check(av_seek_frame(demux,stream,target,AVSEEK_FLAG_BACKWARD),"decode-seek");
            avcodec_flush_buffers(decode);
            av_frame_unref(shown);
            draining=false;
            timestamp=-1;
        }
        for(unsigned tries=0;timestamp<requested-.020 && tries<512;tries++){
            av_frame_unref(shown);
            int got=avcodec_receive_frame(decode,shown);
            if(got==AVERROR(EAGAIN)){
                if(draining)throw Error{"decode-eof",0};
                int readResult;
                do{
                    av_packet_unref(packet);
                    readResult=av_read_frame(demux,packet);
                }while(readResult>=0 && packet->stream_index!=stream);
                if(readResult==AVERROR_EOF){draining=true;check(avcodec_send_packet(decode,nullptr),"decode-drain");}
                else{
                    check(readResult,"decode-read");
                    check(avcodec_send_packet(decode,packet),"decode-submit");
                    av_packet_unref(packet);
                }
                continue;
            }
            check(got,"decode-receive");
            if(shown->format!=AV_PIX_FMT_D3D12 || shown->width!=int(width) ||
               shown->height!=int(height) || !shown->data[0] ||
               shown->best_effort_timestamp==AV_NOPTS_VALUE)
                throw Error{"decode-not-d3d12",0};
            timestamp=double(shown->best_effort_timestamp)*timeBase.num/timeBase.den-origin;
        }
        if(timestamp<requested-.025 || timestamp>requested+.10 || !shown->data[0])throw Error{"decode-frame-time",0};
        return *reinterpret_cast<AVD3D12VAFrame*>(shown->data[0]);
    }
};
#endif
