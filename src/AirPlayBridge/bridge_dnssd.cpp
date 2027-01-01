// SPDX-License-Identifier: GPL-3.0-or-later
// DNS-SD data provider for the protocol library. MultiTunnelDL publishes
// these records through its own explicitly selected local interface.
#include "dnssd.h"
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <initializer_list>
#include <string>
#include <vector>

namespace
{
struct TxtRecords
{
    std::vector<char> airplay,raop;
};

void append(std::vector<char>& target,const std::string& value)
{
    if(value.empty() || value.size()>255)return;
    target.push_back(static_cast<char>(value.size()));
    target.insert(target.end(),value.begin(),value.end());
}

void refresh(dnssd_t* service)
{
    auto& txt=*static_cast<TxtRecords*>(service->dnssd_private);
    txt.airplay.clear();txt.raop.clear();
    char device[18]{},features[32]{};
    const auto* address=reinterpret_cast<const unsigned char*>(service->hw_addr);
    std::snprintf(device,sizeof(device),"%02X:%02X:%02X:%02X:%02X:%02X",
        address[0],address[1],address[2],address[3],address[4],address[5]);
    std::snprintf(features,sizeof(features),"0x%X,0x%X",service->features1,service->features2);
    std::string key=service->pk?service->pk:"";
    append(txt.airplay,"deviceid="+std::string(device));
    append(txt.airplay,"features="+std::string(features));
    append(txt.airplay,"pw=true");append(txt.airplay,"flags=0x4");
    append(txt.airplay,"model=AppleTV3,2");append(txt.airplay,"srcvers=220.68");append(txt.airplay,"vv=2");
    append(txt.airplay,"pk="+key);
    append(txt.raop,"ft="+std::string(features));
    for(const char* item:{"txtvers=1","ch=2","cn=0,1,2,3","da=true","et=0,3,5","vv=2",
        "am=AppleTV3,2","rhd=5.6.0.0","pw=false","sf=0x208","sr=44100","ss=16","sv=false",
        "tp=UDP","vs=220.68","vn=65537"})append(txt.raop,item);
    append(txt.raop,"pk="+key);
}
}

extern "C" {
dnssd_t* dnssd_init(const char* name,int name_len,const char* hw_addr,int hw_addr_len,unsigned char pin_pw,int* error)
{
    if(error)*error=DNSSD_ERROR_NOERROR;
    if(!name || name_len<1 || name_len>48 || static_cast<int>(std::strlen(name))!=name_len || hw_addr_len!=6 || !hw_addr)
    {if(error)*error=DNSSD_ERROR_BADNAME;return nullptr;}
    auto* service=static_cast<dnssd_t*>(std::calloc(1,sizeof(dnssd_t)));
    if(!service){if(error)*error=DNSSD_ERROR_OUTOFMEM;return nullptr;}
    service->name=static_cast<char*>(std::malloc(name_len+1));
    service->hw_addr=static_cast<char*>(std::malloc(6));
    if(!service->name || !service->hw_addr)
    {dnssd_destroy(service);if(error)*error=DNSSD_ERROR_OUTOFMEM;return nullptr;}
    std::memcpy(service->name,name,name_len+1);service->name_len=name_len;
    std::memcpy(service->hw_addr,hw_addr,6);service->hw_addr_len=6;service->pin_pw=pin_pw;
    // Screen mirroring, audio, the protocol's pairing and authentication
    // capabilities. HLS, photos and protected-video playback are disabled.
    service->features1=0x5A7FFEE6u & ~((1u<<0)|(1u<<1)|(1u<<2)|(1u<<4)|(1u<<5)|(1u<<13));
    service->features2=0;
    try{service->dnssd_private=new TxtRecords();refresh(service);}
    catch(...){dnssd_destroy(service);if(error)*error=DNSSD_ERROR_OUTOFMEM;return nullptr;}
    return service;
}

void dnssd_destroy(dnssd_t* service)
{
    if(!service)return;
    delete static_cast<TxtRecords*>(service->dnssd_private);
    std::free(service->name);std::free(service->hw_addr);std::free(service->pk);std::free(service);
}

const char* dnssd_get_raop_txt(dnssd_t* service,int* length)
{
    const auto& data=static_cast<TxtRecords*>(service->dnssd_private)->raop;
    *length=static_cast<int>(data.size());return data.data();
}

const char* dnssd_get_airplay_txt(dnssd_t* service,int* length)
{
    const auto& data=static_cast<TxtRecords*>(service->dnssd_private)->airplay;
    *length=static_cast<int>(data.size());return data.data();
}

const char* dnssd_get_name(dnssd_t* service,int* length){*length=service->name_len;return service->name;}
const char* dnssd_get_hw_addr(dnssd_t* service,int* length){*length=service->hw_addr_len;return service->hw_addr;}
uint64_t dnssd_get_airplay_features(dnssd_t* service)
{return (static_cast<uint64_t>(service->features2)<<32)|service->features1;}
void dnssd_set_airplay_features(dnssd_t* service,int bit,int value)
{
    if(bit<0 || bit>=64)return;
    auto& field=bit<32?service->features1:service->features2;
    const uint32_t mask=1u<<(bit%32);
    if(value)field|=mask;else field&=~mask;
    refresh(service);
}
void dnssd_set_pk(dnssd_t* service,char* key)
{
    std::free(service->pk);service->pk=key?_strdup(key):nullptr;refresh(service);
}
// Registration is intentionally owned by the parent over its scoped mDNS
// socket. These entry points never register services with Windows.
int dnssd_register_raop(dnssd_t*,unsigned short){return 0;}
int dnssd_register_airplay(dnssd_t*,unsigned short){return 0;}
void dnssd_unregister_raop(dnssd_t*){}
void dnssd_unregister_airplay(dnssd_t*){}
void dnssd_unregister(dnssd_t*){}
int dnssd_get_service_fd(dnssd_t*,int){return -1;}
int dnssd_process_service(dnssd_t*,int){return 0;}
}
