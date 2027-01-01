// SPDX-License-Identifier: GPL-3.0-or-later
#define MTDL_SCOPE_IMPLEMENTATION
#include "scope.h"
#include <string.h>

static struct in_addr local_ip,peer_ip;
static DWORD interface_value;
static int configured;

static int private_ip(struct in_addr value)
{
    unsigned long ip=ntohl(value.s_addr);
    return (ip>>24)==10 || (ip>>20)==0xac1 || (ip>>16)==0xc0a8;
}

int mtdl_scope_set(const char *local,const char *peer,unsigned int interface_index)
{
    if(!interface_index || InetPtonA(AF_INET,local,&local_ip)!=1 || InetPtonA(AF_INET,peer,&peer_ip)!=1 ||
       !private_ip(local_ip) || !private_ip(peer_ip) || local_ip.s_addr==peer_ip.s_addr)
        return 0;
    interface_value=htonl(interface_index);
    configured=1;
    return 1;
}

static int remote_allowed(const struct sockaddr *address,int length)
{
    if(!configured || !address || length<(int)sizeof(struct sockaddr_in) || address->sa_family!=AF_INET)
        return 0;
    return ((const struct sockaddr_in*)address)->sin_addr.s_addr==peer_ip.s_addr;
}

SOCKET mtdl_socket(int af,int type,int protocol)
{
    if(!configured || af!=AF_INET)
    {
        WSASetLastError(WSAEAFNOSUPPORT);
        return INVALID_SOCKET;
    }
    SOCKET result=socket(af,type,protocol);
    if(result!=INVALID_SOCKET && setsockopt(result,IPPROTO_IP,IP_UNICAST_IF,(const char*)&interface_value,sizeof(interface_value))!=0)
    {
        closesocket(result);return INVALID_SOCKET;
    }
    return result;
}

int mtdl_bind(SOCKET sock,const struct sockaddr *address,int length)
{
    if(!configured || !address || length<(int)sizeof(struct sockaddr_in) || address->sa_family!=AF_INET)
    {
        WSASetLastError(WSAEAFNOSUPPORT);return SOCKET_ERROR;
    }
    struct sockaddr_in selected=*(const struct sockaddr_in*)address;
    if(selected.sin_addr.s_addr!=INADDR_ANY && selected.sin_addr.s_addr!=local_ip.s_addr)
    {
        WSASetLastError(WSAEACCES);return SOCKET_ERROR;
    }
    selected.sin_addr=local_ip;
    BOOL disabled=FALSE,exclusive=TRUE;
    if(setsockopt(sock,SOL_SOCKET,SO_REUSEADDR,(const char*)&disabled,sizeof(disabled))!=0 ||
       setsockopt(sock,SOL_SOCKET,SO_EXCLUSIVEADDRUSE,(const char*)&exclusive,sizeof(exclusive))!=0)
        return SOCKET_ERROR;
    return bind(sock,(const struct sockaddr*)&selected,sizeof(selected));
}

int mtdl_connect(SOCKET sock,const struct sockaddr *address,int length)
{
    if(!remote_allowed(address,length)){WSASetLastError(WSAEACCES);return SOCKET_ERROR;}
    struct sockaddr_in current;
    int size=sizeof(current);
    if(getsockname(sock,(struct sockaddr*)&current,&size)!=0 || current.sin_addr.s_addr==INADDR_ANY)
    {
        memset(&current,0,sizeof(current));current.sin_family=AF_INET;current.sin_addr=local_ip;
        if(mtdl_bind(sock,(const struct sockaddr*)&current,sizeof(current))!=0)return SOCKET_ERROR;
    }
    else if(current.sin_addr.s_addr!=local_ip.s_addr){WSASetLastError(WSAEACCES);return SOCKET_ERROR;}
    return connect(sock,address,length);
}

SOCKET mtdl_accept(SOCKET sock,struct sockaddr *address,int *length)
{
    struct sockaddr_in actual;
    int count=sizeof(actual);
    SOCKET accepted=accept(sock,(struct sockaddr*)&actual,&count);
    if(accepted==INVALID_SOCKET)return accepted;
    if(!remote_allowed((const struct sockaddr*)&actual,count) || (address && (!length || *length<count)))
    {
        closesocket(accepted);WSASetLastError(WSAEACCES);return INVALID_SOCKET;
    }
    if(address){memcpy(address,&actual,count);*length=count;}
    return accepted;
}

int mtdl_sendto(SOCKET sock,const char *data,int length,int flags,const struct sockaddr *to,int tolen)
{
    if(!remote_allowed(to,tolen)){WSASetLastError(WSAEACCES);return SOCKET_ERROR;}
    return sendto(sock,data,length,flags,to,tolen);
}

int mtdl_recvfrom(SOCKET sock,char *data,int length,int flags,struct sockaddr *from,int *fromlen)
{
    struct sockaddr_in actual;
    int size=sizeof(actual);
    int received=recvfrom(sock,data,length,flags,(struct sockaddr*)&actual,&size);
    if(received==SOCKET_ERROR)return received;
    if(!remote_allowed((const struct sockaddr*)&actual,size) || (from && (!fromlen || *fromlen<size)))
    {
        WSASetLastError(WSAEWOULDBLOCK);return SOCKET_ERROR;
    }
    if(from){memcpy(from,&actual,size);*fromlen=size;}
    return received;
}

int mtdl_getaddrinfo(const char *node,const char *service,const struct addrinfo *hints,struct addrinfo **result)
{
    struct addrinfo safe;
    memset(&safe,0,sizeof(safe));
    if(hints)safe=*hints;
    safe.ai_family=AF_INET;
    safe.ai_flags|=AI_NUMERICHOST|AI_NUMERICSERV;
    if(node)
    {
        struct in_addr address;
        if(InetPtonA(AF_INET,node,&address)!=1 ||
           (address.s_addr!=peer_ip.s_addr && address.s_addr!=local_ip.s_addr))
            return EAI_NONAME;
    }
    return getaddrinfo(node,service,&safe,result);
}
