#pragma once

// Shared between the WFP callout and the administrator's filter controller.
#define MTDL_IPV4_CALLOUT 0x92eff1d4,0x964f,0x4ba1,{0xb7,0xb0,0x03,0x68,0x02,0xc0,0x05,0xd1}
#define MTDL_IPV6_CALLOUT 0x331aaf65,0x5135,0x4ff1,{0x90,0xa9,0x3e,0x3d,0x03,0x67,0x50,0x2d}
#define MTDL_PROVIDER     0x9520eb85,0xfab5,0x4ef9,{0x9b,0x6d,0xc8,0x61,0xaf,0xb8,0x8e,0xfd}
#define MTDL_REDIRECT_MAGIC 0x4c44544d
#define MTDL_REDIRECT_VERSION 1

// WFP rawContext: low 32 bits hold the relay PID, then 16 bits for the
// listener port in host order. The upper 16 bits are reserved.
static inline unsigned long long MtdlPackRelay(unsigned int pid, unsigned short port)
{
    return ((unsigned long long)port << 32) | pid;
}

static inline int MtdlReadRelay(unsigned long long value, unsigned int *pid, unsigned short *port)
{
    *pid = (unsigned int)value;
    *port = (unsigned short)(value >> 32);
    return (value >> 48) == 0 && *pid != 0 && *port != 0;
}
