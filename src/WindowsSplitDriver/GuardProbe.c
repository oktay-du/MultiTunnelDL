#include <winsock2.h>
#include <ws2tcpip.h>
#include <stdio.h>
#include <stdlib.h>

static int Listen()
{
    WSADATA data;
    if (WSAStartup(MAKEWORD(2, 2), &data) != 0) return 3;
    SOCKET v4 = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    SOCKET v6 = socket(AF_INET6, SOCK_STREAM, IPPROTO_TCP);
    int result = SOCKET_ERROR;
    if (v4 != INVALID_SOCKET && v6 != INVALID_SOCKET)
    {
        SOCKADDR_IN address4 = {0};
        address4.sin_family = AF_INET;
        address4.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
        int length = sizeof(address4);
        if (bind(v4, (SOCKADDR *)&address4, length) == 0 &&
            getsockname(v4, (SOCKADDR *)&address4, &length) == 0)
        {
            SOCKADDR_IN6 address6 = {0};
            address6.sin6_family = AF_INET6;
            address6.sin6_addr.u.Byte[15] = 1;
            address6.sin6_port = address4.sin_port;
            if (bind(v6, (SOCKADDR *)&address6, sizeof(address6)) == 0 && listen(v4, 8) == 0 && listen(v6, 8) == 0)
            {
                wprintf(L"%u\n", (unsigned int)ntohs(address4.sin_port));
                fflush(stdout);
                Sleep(INFINITE);
            }
        }
    }
    int error = result == SOCKET_ERROR ? WSAGetLastError() : 0;
    if (v4 != INVALID_SOCKET) closesocket(v4);
    if (v6 != INVALID_SOCKET) closesocket(v6);
    WSACleanup();
    return error ? error : 1;
}

int wmain(int argc, wchar_t **argv)
{
    if (argc == 2 && wcscmp(argv[1], L"listen") == 0) return Listen();
    if (argc != 4) return 2;
    const BOOL kernelV4 = wcscmp(argv[1], L"v4-kernel") == 0;
    const BOOL kernelV6 = wcscmp(argv[1], L"v6-kernel") == 0;
    const BOOL kernel = kernelV4 || kernelV6;
    const BOOL useV6 = kernelV6 || wcscmp(argv[1], L"v6") == 0;
    const BOOL useAltV4 = wcscmp(argv[1], L"v4-alt") == 0;
    if (!kernelV4 && !useV6 && !useAltV4 && wcscmp(argv[1], L"v4") != 0) return 2;
    const BOOL tcp = wcscmp(argv[2], L"tcp") == 0;
    if (!tcp && (kernel || wcscmp(argv[2], L"udp") != 0)) return 2;
    wchar_t *tail;
    unsigned long port = wcstoul(argv[3], &tail, 10);
    if (!port || port > 65535 || *tail) return 2;

    WSADATA data;
    if (WSAStartup(MAKEWORD(2, 2), &data) != 0) return 3;
    SOCKADDR_STORAGE address = {0};
    int family = useV6 ? AF_INET6 : AF_INET;
    int length;
    if (useV6)
    {
        SOCKADDR_IN6 *v6 = (SOCKADDR_IN6 *)&address;
        v6->sin6_family = AF_INET6;
        InetPtonW(AF_INET6, kernel ? L"2001:db8::47" : L"::1", &v6->sin6_addr);
        v6->sin6_port = htons((u_short)port);
        length = sizeof(*v6);
    }
    else
    {
        SOCKADDR_IN *v4 = (SOCKADDR_IN *)&address;
        v4->sin_family = AF_INET;
        InetPtonW(AF_INET, kernel ? L"203.0.113.47" : useAltV4 ? L"127.0.0.2" : L"127.0.0.1", &v4->sin_addr);
        v4->sin_port = htons((u_short)port);
        length = sizeof(*v4);
    }
    SOCKET peer = socket(family, tcp ? SOCK_STREAM : SOCK_DGRAM, tcp ? IPPROTO_TCP : IPPROTO_UDP);
    int result = SOCKET_ERROR;
    if (peer != INVALID_SOCKET)
    {
        if (tcp)
        {
            if (connect(peer, (SOCKADDR *)&address, length) == 0)
            {
                result = send(peer, "MT", 2, 0);
                if (kernel && result == 2)
                {
                    DWORD timeout = 3000;
                    char reply[2];
                    setsockopt(peer, SOL_SOCKET, SO_RCVTIMEO, (const char *)&timeout, sizeof(timeout));
                    result = recv(peer, reply, sizeof(reply), MSG_WAITALL);
                    if (result != SOCKET_ERROR && (result != 2 || memcmp(reply, "MT", 2) != 0))
                    {
                        WSASetLastError(WSAECONNABORTED);
                        result = SOCKET_ERROR;
                    }
                }
            }
        }
        else result = sendto(peer, "MT", 2, 0, (SOCKADDR *)&address, length);
    }
    int error = result == SOCKET_ERROR ? WSAGetLastError() : 0;
    if (peer != INVALID_SOCKET) closesocket(peer);
    WSACleanup();
    if (error) wprintf(L"Winsock error %d\n", error);
    return error ? error : 0;
}
