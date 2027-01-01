// SPDX-License-Identifier: GPL-3.0-or-later
#pragma once
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <winsock2.h>
#include <ws2tcpip.h>

#ifdef __cplusplus
extern "C" {
#endif
int mtdl_scope_set(const char *local,const char *peer,unsigned int interface_index);
SOCKET mtdl_socket(int af,int type,int protocol);
int mtdl_bind(SOCKET sock,const struct sockaddr *address,int length);
int mtdl_connect(SOCKET sock,const struct sockaddr *address,int length);
SOCKET mtdl_accept(SOCKET sock,struct sockaddr *address,int *length);
int mtdl_sendto(SOCKET sock,const char *data,int length,int flags,const struct sockaddr *to,int tolen);
int mtdl_recvfrom(SOCKET sock,char *data,int length,int flags,struct sockaddr *from,int *fromlen);
int mtdl_getaddrinfo(const char *node,const char *service,const struct addrinfo *hints,struct addrinfo **result);
#ifdef __cplusplus
}
#endif

#ifndef MTDL_SCOPE_IMPLEMENTATION
#define socket(...) mtdl_socket(__VA_ARGS__)
#define bind(...) mtdl_bind(__VA_ARGS__)
#define connect(...) mtdl_connect(__VA_ARGS__)
#define accept(...) mtdl_accept(__VA_ARGS__)
#define sendto(...) mtdl_sendto(__VA_ARGS__)
#define recvfrom(...) mtdl_recvfrom(__VA_ARGS__)
#define getaddrinfo(...) mtdl_getaddrinfo(__VA_ARGS__)
#endif
