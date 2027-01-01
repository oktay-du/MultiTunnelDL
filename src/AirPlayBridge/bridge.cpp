// SPDX-License-Identifier: GPL-3.0-or-later
#define MTDL_SCOPE_IMPLEMENTATION
#include "scope.h"
#include <windows.h>
#include <io.h>
#include <atomic>
#include <chrono>
#include <condition_variable>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <mutex>
#include <string>
#include <thread>
#include <utility>
#include <vector>
#include "raop.h"
#include "dnssd.h"

namespace
{
constexpr size_t maximum_packet=16*1024*1024;
enum Message : unsigned char { Ready=1,Offer=2,Pin=3,VideoFormat=4,AudioFormat=5,Video=6,Audio=7,End=8,Error=9,Pause=10,Resume=11 };
struct Bridge
{
    HANDLE input=INVALID_HANDLE_VALUE,output=INVALID_HANDLE_VALUE;
    std::atomic<bool> stopping{false},approved{false},media_started{false};
    bool allow_hevc=false;
    std::mutex output_mutex,approval_mutex;
    std::condition_variable approval_changed;
    std::string approved_device,registered_key;
    int decision=0;
    bool waiting=false;

    void stop()
    {
        stopping=true;
        approval_changed.notify_all();
    }

    bool write_all(const unsigned char* data,size_t bytes)
    {
        while(bytes)
        {
            DWORD sent=0;
            DWORD chunk=static_cast<DWORD>(bytes>65536?65536:bytes);
            if(!WriteFile(output,data,chunk,&sent,nullptr) || sent==0){stop();return false;}
            data+=sent;bytes-=sent;
        }
        return true;
    }

    bool emit(Message kind,const void* data,size_t bytes,uint64_t time=0)
    {
        if(bytes>maximum_packet || (bytes && !data) || stopping)return false;
        unsigned char header[20]{'M','T','A','P',1,kind,0,0};
        for(int i=0;i<4;i++)header[8+i]=static_cast<unsigned char>((bytes>>(24-8*i))&255);
        for(int i=0;i<8;i++)header[12+i]=static_cast<unsigned char>((time>>(56-8*i))&255);
        std::lock_guard<std::mutex> lock(output_mutex);
        return write_all(header,sizeof(header)) &&
            (!bytes || write_all(static_cast<const unsigned char*>(data),bytes));
    }

    void controller()
    {
        while(!stopping)
        {
            DWORD available=0;
            if(!PeekNamedPipe(input,nullptr,0,nullptr,&available,nullptr)){stop();break;}
            if(!available){std::this_thread::sleep_for(std::chrono::milliseconds(40));continue;}
            unsigned char command=0;DWORD read=0;
            if(!ReadFile(input,&command,1,&read,nullptr) || read!=1){stop();break;}
            if(command=='S'){stop();break;}
            if(command=='A' || command=='R')
            {
                std::lock_guard<std::mutex> lock(approval_mutex);
                if(waiting){decision=command=='A'?1:-1;approval_changed.notify_all();}
            }
        }
    }
};

void be16(std::vector<unsigned char>& bytes,unsigned value)
{
    bytes.push_back(static_cast<unsigned char>(value>>8));
    bytes.push_back(static_cast<unsigned char>(value));
}
void be32(std::vector<unsigned char>& bytes,uint32_t value)
{
    for(int shift=24;shift>=0;shift-=8)bytes.push_back(static_cast<unsigned char>(value>>shift));
}
void be64(std::vector<unsigned char>& bytes,uint64_t value)
{
    for(int shift=56;shift>=0;shift-=8)bytes.push_back(static_cast<unsigned char>(value>>shift));
}

void no_op(void*){}
void log_silent(void*,int,const char*){}
double volume(void*){return 0.0;}
const char* password(void*,int* length){*length=-2;return nullptr;}

void pair_pin(void* context,char* pin)
{
    auto& bridge=*static_cast<Bridge*>(context);
    if(!pin)return;
    size_t length=strnlen(pin,16);
    if(length==4)bridge.emit(Pin,pin,length);
}

void request_client(void* context,char* device,char*,char* name,bool* admit)
{
    auto& bridge=*static_cast<Bridge*>(context);
    *admit=false;
    if(!device || !*device || bridge.stopping)return;
    std::unique_lock<std::mutex> lock(bridge.approval_mutex);
    if(bridge.approved)
    {
        *admit=bridge.approved_device==device;
        return;
    }
    if(bridge.waiting)return;
    bridge.waiting=true;bridge.decision=0;
    std::string display=name?std::string(name,strnlen(name,240)):"AirPlay";
    if(bridge.emit(Offer,display.data(),display.size()))
    {
        bridge.approval_changed.wait_for(lock,std::chrono::seconds(60),[&]{return bridge.stopping || bridge.decision!=0;});
        if(!bridge.stopping && bridge.decision==1)
        {
            bridge.approved_device=device;bridge.approved=true;*admit=true;
        }
    }
    bridge.waiting=false;bridge.decision=0;
}

void remember_client(void* context,const char* device,const char* key,const char*)
{
    auto& bridge=*static_cast<Bridge*>(context);
    if(!device || !key)return;
    std::lock_guard<std::mutex> lock(bridge.approval_mutex);
    if(bridge.approved && bridge.approved_device==device)bridge.registered_key=key;
}

bool registered(void* context,const char* key)
{
    auto& bridge=*static_cast<Bridge*>(context);
    std::lock_guard<std::mutex> lock(bridge.approval_mutex);
    return key && !bridge.registered_key.empty() && bridge.registered_key==key;
}

int video_format(void* context,video_codec_t codec,unsigned short source_width,unsigned short source_height,
    unsigned short,unsigned short,unsigned short width,unsigned short height)
{
    auto& bridge=*static_cast<Bridge*>(context);
    if(!bridge.approved || (codec!=VIDEO_CODEC_H264 && (codec!=VIDEO_CODEC_H265 || !bridge.allow_hevc)))return -1;
    unsigned w=width?width:source_width,h=height?height:source_height;
    if(!w || !h || w>8192 || h>8192)return -1;
    std::vector<unsigned char> data;be16(data,w);be16(data,h);
    data.push_back(codec==VIDEO_CODEC_H265?2:1);
    return bridge.emit(VideoFormat,data.data(),data.size())?0:-1;
}

void audio_format(void* context,unsigned char* compression,unsigned short* frames,bool*,bool*,uint64_t* format)
{
    auto& bridge=*static_cast<Bridge*>(context);
    if(!bridge.approved || !compression || !frames || !format)return;
    std::vector<unsigned char> data{*compression};be16(data,*frames);be64(data,*format);
    bridge.emit(AudioFormat,data.data(),data.size());
}

void video_sample(void* context,raop_ntp_t*,video_decode_struct* frame)
{
    auto& bridge=*static_cast<Bridge*>(context);
    if(!bridge.approved || !frame || !frame->data || (frame->is_h265 && !bridge.allow_hevc) || frame->data_len<=0 ||
       static_cast<size_t>(frame->data_len)>maximum_packet)return;
    bridge.media_started=true;
    bridge.emit(Video,frame->data,static_cast<size_t>(frame->data_len),frame->ntp_time_remote);
}

void audio_sample(void* context,raop_ntp_t*,audio_decode_struct* frame)
{
    auto& bridge=*static_cast<Bridge*>(context);
    if(!bridge.approved || !frame || !frame->data || frame->data_len<=0 ||
       frame->data_len>65536 || !frame->ntp_time_remote)return;
    std::vector<unsigned char> data;data.reserve(static_cast<size_t>(frame->data_len)+4);
    bridge.media_started=true;
    be32(data,frame->rtp_time);
    data.insert(data.end(),frame->data,frame->data+frame->data_len);
    bridge.emit(Audio,data.data(),data.size(),frame->ntp_time_remote);
}

void end_media(Bridge& bridge)
{
    if(bridge.media_started.exchange(false))
    {
        bridge.emit(End,nullptr,0);bridge.stop();
    }
}
void reset(void* context,reset_type_t reason)
{
    if(reason==RESET_TYPE_RTP_SHUTDOWN || reason==RESET_TYPE_NOHOLD)end_media(*static_cast<Bridge*>(context));
}
void disconnected(void* context,int){end_media(*static_cast<Bridge*>(context));}
void paused(void* context){auto& b=*static_cast<Bridge*>(context);if(b.approved)b.emit(Pause,nullptr,0);}
void resumed(void* context){auto& b=*static_cast<Bridge*>(context);if(b.approved)b.emit(Resume,nullptr,0);}

bool parse_mac(const char* text,unsigned char (&address)[6])
{
    if(std::strlen(text)!=12)return false;
    for(int index=0;index<6;index++)
    {
        char part[3]{text[index*2],text[index*2+1],0};
        char* end=nullptr;unsigned long value=std::strtoul(part,&end,16);
        if(!end || *end || value>255)return false;
        address[index]=static_cast<unsigned char>(value);
    }
    return (address[0]&3)==2;
}
}

static int run(int argc,char** argv)
{
    // Input is supplied exclusively by the parent: local IP, exact remote IP,
    // Windows interface index, preferred control port, receiver name, MAC.
    if(argc!=7 && argc!=8)return 2;
    bool hevc=argc==8 && std::strcmp(argv[7],"hevc")==0;
    if(argc==8 && !hevc)return 2;
    unsigned char mac[6]{};
    char* end=nullptr;unsigned long index=std::strtoul(argv[3],&end,10);
    if(!end || *end || !index || index>0x7fffffff || !parse_mac(argv[6],mac))return 2;
    unsigned long requested_port=std::strtoul(argv[4],&end,10);
    if(!end || *end || requested_port>65535 || !*argv[5] || std::strlen(argv[5])>48)return 2;
    WSADATA winsock;
    if(WSAStartup(MAKEWORD(2,2),&winsock)!=0)return 2;
    if(!mtdl_scope_set(argv[1],argv[2],static_cast<unsigned int>(index))){WSACleanup();return 2;}
    Bridge bridge;bridge.allow_hevc=hevc;bridge.input=GetStdHandle(STD_INPUT_HANDLE);
    if(!DuplicateHandle(GetCurrentProcess(),GetStdHandle(STD_OUTPUT_HANDLE),GetCurrentProcess(),&bridge.output,0,FALSE,DUPLICATE_SAME_ACCESS))
    {WSACleanup();return 2;}
    // Keep protocol frames isolated from diagnostic printf calls in dependencies.
    _dup2(_fileno(stderr),_fileno(stdout));
    std::thread controller([&]{bridge.controller();});
    int result=1,error=0;
    std::string mac_string;
    for(int i=0;i<6;i++){char byte[4];std::snprintf(byte,sizeof(byte),"%02X",mac[i]);if(i)mac_string+=':';mac_string+=byte;}
    dnssd_t* service=dnssd_init(argv[5],static_cast<int>(std::strlen(argv[5])),reinterpret_cast<const char*>(mac),6,1,&error);
    if(service)dnssd_set_airplay_features(service,42,hevc?1:0);
    raop_callbacks_t callbacks{};
    callbacks.cls=&bridge;callbacks.audio_process=audio_sample;callbacks.video_process=video_sample;
    callbacks.video_pause=paused;callbacks.video_resume=resumed;callbacks.conn_feedback=no_op;callbacks.conn_reset=disconnected;
    callbacks.video_reset=reset;callbacks.video_set_codec_and_size=video_format;callbacks.conn_init=no_op;
    callbacks.conn_destroy=no_op;callbacks.audio_flush=no_op;callbacks.video_flush=no_op;callbacks.audio_set_client_volume=volume;
    callbacks.audio_get_format=audio_format;callbacks.report_client_request=request_client;callbacks.display_pin=pair_pin;
    callbacks.register_client=remember_client;callbacks.check_register=registered;callbacks.passwd=password;
    raop_t* server=service?raop_init(&callbacks):nullptr;
    if(server)
    {
        raop_set_log_callback(server,log_silent,nullptr);
        // NUL causes the library to generate a random ephemeral key. It
        // never writes the private key into the user's profile or derives
        // it from the public device identifier.
        if(raop_init2(server,0,mac_string.c_str(),"NUL")==0)
        {
            raop_set_plist(server,"pin",0);raop_set_plist(server,"hls",0);
            raop_set_plist(server,"maxFPS",60);
            if(hevc){raop_set_plist(server,"width",3840);raop_set_plist(server,"height",2160);}
            raop_set_dnssd(server,service);
            unsigned short port=static_cast<unsigned short>(requested_port);
            ntp_global_init();
            if(raop_start_httpd(server,&port)>0 && port)
            {
                raop_set_port(server,port);
                int air_length=0,raop_length=0;
                const char* air=dnssd_get_airplay_txt(service,&air_length);
                const char* audio=dnssd_get_raop_txt(service,&raop_length);
                if(air_length>0 && air_length<4096 && raop_length>0 && raop_length<4096)
                {
                    std::vector<unsigned char> ready;be16(ready,port);ready.insert(ready.end(),mac,mac+6);
                    be16(ready,air_length);ready.insert(ready.end(),air,air+air_length);
                    be16(ready,raop_length);ready.insert(ready.end(),audio,audio+raop_length);
                    if(bridge.emit(Ready,ready.data(),ready.size()))
                    {
                        while(!bridge.stopping && raop_is_running(server))std::this_thread::sleep_for(std::chrono::milliseconds(60));
                        result=0;
                    }
                }
            }
            raop_destroy(server);
        }
        else std::free(server);
    }
    if(result && !bridge.stopping)
    {
        const char* message="AirPlay-compatibility receiver could not start";
        bridge.emit(Error,message,std::strlen(message));
    }
    bridge.stop();controller.join();
    dnssd_destroy(service);CloseHandle(bridge.output);WSACleanup();return result;
}

int wmain(int argc,wchar_t** wide)
{
    std::vector<std::string> arguments;arguments.reserve(argc);
    for(int i=0;i<argc;i++)
    {
        int bytes=WideCharToMultiByte(CP_UTF8,WC_ERR_INVALID_CHARS,wide[i],-1,nullptr,0,nullptr,nullptr);
        if(bytes<=0 || bytes>4096)return 2;
        std::string converted(static_cast<size_t>(bytes),'\0');
        if(!WideCharToMultiByte(CP_UTF8,WC_ERR_INVALID_CHARS,wide[i],-1,converted.data(),bytes,nullptr,nullptr))return 2;
        converted.pop_back();arguments.push_back(std::move(converted));
    }
    std::vector<char*> argv;argv.reserve(argc);
    for(auto& argument:arguments)argv.push_back(argument.data());
    return run(argc,argv.data());
}
