#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include <fwpmu.h>
#include <iphlpapi.h>
#include <stdio.h>
#include <stdlib.h>
#include "RedirectPolicy.h"
#include "Guard.h"

static const GUID CalloutV4 = { MTDL_IPV4_CALLOUT };
static const GUID CalloutV6 = { MTDL_IPV6_CALLOUT };
static const GUID Sublayer = { 0x784bee1d,0xc3ac,0x459e,{0x8e,0x31,0xb5,0xbf,0xa0,0x22,0x66,0xbb} };

static DWORD AddRoute(HANDLE engine, const GUID *key, const GUID *layer,
    FWP_BYTE_BLOB *appId, UINT64 relay)
{
    FWPM_CALLOUT0 callout = {0};
    callout.calloutKey = *key;
    callout.displayData.name = L"MultiTunnelDL Split Driver test callout";
    callout.applicableLayer = *layer;
    DWORD status = FwpmCalloutAdd0(engine, &callout, NULL, NULL);
    if (status != ERROR_SUCCESS) return status;
    FWPM_CALLOUT0 *registered = NULL;
    status = FwpmCalloutGetByKey0(engine, key, &registered);
    if (status != ERROR_SUCCESS) return status;
    const BOOL active = (registered->flags & FWPM_CALLOUT_FLAG_REGISTERED) != 0;
    FwpmFreeMemory0((void **)&registered);
    if (!active) return ERROR_SERVICE_NOT_ACTIVE;

    FWPM_FILTER_CONDITION0 conditions[2] = {0};
    conditions[0].fieldKey = FWPM_CONDITION_ALE_APP_ID;
    conditions[0].matchType = FWP_MATCH_EQUAL;
    conditions[0].conditionValue.type = FWP_BYTE_BLOB_TYPE;
    conditions[0].conditionValue.byteBlob = appId;
    conditions[1].fieldKey = FWPM_CONDITION_IP_PROTOCOL;
    conditions[1].matchType = FWP_MATCH_EQUAL;
    conditions[1].conditionValue.type = FWP_UINT8;
    conditions[1].conditionValue.uint8 = IPPROTO_TCP;

    FWPM_FILTER0 filter = {0};
    filter.displayData.name = L"MultiTunnelDL Split Driver test route";
    filter.layerKey = *layer;
    filter.subLayerKey = Sublayer;
    filter.weight.type = FWP_EMPTY;
    filter.action.type = FWP_ACTION_CALLOUT_TERMINATING;
    filter.action.calloutKey = *key;
    filter.numFilterConditions = ARRAYSIZE(conditions);
    filter.filterCondition = conditions;
    filter.rawContext = relay;
    return FwpmFilterAdd0(engine, &filter, NULL, NULL);
}

static DWORD RegisterScope(HANDLE engine, FWP_BYTE_BLOB *appId, DWORD relayPid, UINT16 port)
{
    DWORD status = FwpmTransactionBegin0(engine, 0);
    if (status != ERROR_SUCCESS) return status;
    status = VerifyGuard(engine, appId, port);
    if (status != ERROR_SUCCESS)
    {
        FwpmTransactionAbort0(engine);
        fputws(L"Arm the persistent guard for this EXE and relay port first.\n", stderr);
        return status;
    }
    const UINT64 relay = MtdlPackRelay(relayPid, port);
    FWPM_SUBLAYER0 sublayer = {0};
    sublayer.subLayerKey = Sublayer;
    sublayer.displayData.name = L"MultiTunnelDL Split Driver isolated test";
    status = FwpmSubLayerAdd0(engine, &sublayer, NULL);
    if (status == ERROR_SUCCESS) status = AddRoute(engine, &CalloutV4, &FWPM_LAYER_ALE_CONNECT_REDIRECT_V4, appId, relay);
    if (status == ERROR_SUCCESS) status = AddRoute(engine, &CalloutV6, &FWPM_LAYER_ALE_CONNECT_REDIRECT_V6, appId, relay);
    if (status == ERROR_SUCCESS) status = FwpmTransactionCommit0(engine);
    if (status != ERROR_SUCCESS) FwpmTransactionAbort0(engine);
    return status;
}

static BOOL OwnsLoopbackListener(DWORD pid, UINT16 port, ULONG family)
{
    DWORD length = 0;
    if (GetExtendedTcpTable(NULL, &length, FALSE, family, TCP_TABLE_OWNER_PID_LISTENER, 0) != ERROR_INSUFFICIENT_BUFFER)
        return FALSE;
    void *buffer = malloc(length);
    if (!buffer) return FALSE;
    BOOL found = FALSE;
    DWORD result = GetExtendedTcpTable(buffer, &length, FALSE, family, TCP_TABLE_OWNER_PID_LISTENER, 0);
    if (result == NO_ERROR && family == AF_INET)
    {
        const MIB_TCPTABLE_OWNER_PID *table = buffer;
        for (DWORD i = 0; i < table->dwNumEntries; ++i)
        {
            const MIB_TCPROW_OWNER_PID *row = &table->table[i];
            if (row->dwOwningPid == pid && row->dwLocalAddr == htonl(INADDR_LOOPBACK) &&
                ntohs((u_short)row->dwLocalPort) == port) { found = TRUE; break; }
        }
    }
    else if (result == NO_ERROR && family == AF_INET6)
    {
        const MIB_TCP6TABLE_OWNER_PID *table = buffer;
        const unsigned char loopback[16] = { [15] = 1 };
        for (DWORD i = 0; i < table->dwNumEntries; ++i)
        {
            const MIB_TCP6ROW_OWNER_PID *row = &table->table[i];
            if (row->dwOwningPid == pid && ntohs((u_short)row->dwLocalPort) == port &&
                memcmp(row->ucLocalAddr, loopback, sizeof(loopback)) == 0) { found = TRUE; break; }
        }
    }
    free(buffer);
    return found;
}

int wmain(int argc, wchar_t **argv)
{
    if (argc > 1 && wcscmp(argv[1], L"guard") == 0) return RunGuard(argc, argv);
    const BOOL verifyOnly = argc == 5 && wcscmp(argv[1], L"verify-relay") == 0;
    const BOOL controlled = argc == 5 && wcscmp(argv[1], L"run") == 0;
    if (verifyOnly || controlled) { --argc; ++argv; }
    if (argc != 4)
    {
        fputws(L"Usage: MultiTunnelDL-SplitScope.exe <test-app.exe> <relay-PID> <loopback-port>\n", stderr);
        fputws(L"       MultiTunnelDL-SplitScope.exe guard on|check <test-app.exe> <loopback-port>\n"
            L"       MultiTunnelDL-SplitScope.exe guard status|off <test-app.exe>\n", stderr);
        fputws(L"       MultiTunnelDL-SplitScope.exe verify-relay <test-app.exe> <relay-PID> <loopback-port>\n", stderr);
        fputws(L"       MultiTunnelDL-SplitScope.exe run <test-app.exe> <relay-PID> <loopback-port>\n", stderr);
        return 2;
    }
    DWORD consoleMode;
    if (!verifyOnly && !controlled && !GetConsoleMode(GetStdHandle(STD_INPUT_HANDLE), &consoleMode))
    {
        fputws(L"An interactive console is required for this test.\n", stderr);
        return 2;
    }

    wchar_t *tail;
    const unsigned long pid = wcstoul(argv[2], &tail, 10);
    if (!pid || *tail) return 2;
    const unsigned long port = wcstoul(argv[3], &tail, 10);
    if (!port || port > 65535 || *tail) return 2;
    HANDLE relay = OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);
    if (!relay)
    {
        fwprintf(stderr, L"Relay process could not be opened (%lu).\n", GetLastError());
        return 1;
    }
    if (WaitForSingleObject(relay, 0) != WAIT_TIMEOUT || !OwnsLoopbackListener(pid, (UINT16)port, AF_INET) ||
        !OwnsLoopbackListener(pid, (UINT16)port, AF_INET6))
    {
        fputws(L"The relay PID must own both IPv4 and IPv6 loopback listeners at that port.\n", stderr);
        CloseHandle(relay);
        return 1;
    }

    FWP_BYTE_BLOB *appId = NULL;
    HANDLE engine = NULL;
    DWORD status = FwpmGetAppIdFromFileName0(argv[1], &appId);
    if (status == ERROR_SUCCESS)
    {
        FWPM_SESSION0 session = {0};
        session.displayData.name = L"MultiTunnelDL Split Driver isolated test";
        if (!verifyOnly) session.flags = FWPM_SESSION_FLAG_DYNAMIC;
        status = FwpmEngineOpen0(NULL, RPC_C_AUTHN_WINNT, NULL, &session, &engine);
    }
    if (status == ERROR_SUCCESS)
        status = verifyOnly ? VerifyGuard(engine, appId, (UINT16)port) : RegisterScope(engine, appId, pid, (UINT16)port);
    if (status == ERROR_SUCCESS)
    {
        if (verifyOnly) fputws(L"Both loopback listeners and the persistent guard match.\n", stdout);
        else
        {
            fputws(controlled ? L"ready\n" :
                L"Test route installed for the specified EXE. Enter removes the route; the persistent guard stays on.\n", stdout);
            fflush(stdout);
            (void)getwchar();
        }
    }
    else fwprintf(stderr, L"WFP registration failed (0x%08lX).\n", status);
    if (engine) FwpmEngineClose0(engine);
    if (appId) FwpmFreeMemory0((void **)&appId);
    CloseHandle(relay);
    return status == ERROR_SUCCESS ? 0 : 1;
}
