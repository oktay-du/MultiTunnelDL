#include <winsock2.h>
#include <windows.h>
#include <fwpmu.h>
#include <bcrypt.h>
#include <stdio.h>
#include <stdlib.h>
#include <stdint.h>
#include "Guard.h"

static const GUID GuardLayer = { 0xcdf9b064,0x4467,0x431d,{0x8c,0x88,0x13,0x9e,0x9c,0x16,0x6a,0xf2} };
static const GUID *const AuthLayers[] = { &FWPM_LAYER_ALE_AUTH_CONNECT_V4, &FWPM_LAYER_ALE_AUTH_CONNECT_V6 };

typedef enum _GUARD_KIND {
    BlockOutsideLoopback, BlockNonTcp, BlockOtherPort, BlockOtherAddress, GuardKindCount
} GUARD_KIND;
static const FWP_BYTE_ARRAY16 LoopbackV6 = {{0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1}};

static DWORD MakeAppKey(FWP_BYTE_BLOB *appId, GUID *key)
{
    unsigned char hash[32];
    NTSTATUS status = BCryptHash(BCRYPT_SHA256_ALG_HANDLE, NULL, 0,
        appId->data, appId->size, hash, sizeof(hash));
    if (status < 0) return ERROR_INVALID_DATA;
    memcpy(key, hash, sizeof(*key));
    return ERROR_SUCCESS;
}

static GUID FilterKey(GUID app, size_t family, GUARD_KIND kind)
{
    app.Data1 ^= GuardLayer.Data1;
    app.Data2 ^= GuardLayer.Data2;
    // Keep the original three per-family keys stable when adding conditions.
    const size_t slot = kind == BlockOtherAddress ? 6 + family : family * 3 + kind;
    app.Data3 ^= (unsigned short)(GuardLayer.Data3 + slot);
    for (size_t i = 0; i < ARRAYSIZE(app.Data4); ++i) app.Data4[i] ^= GuardLayer.Data4[i];
    return app;
}

static DWORD EnsureGuardLayer(HANDLE engine)
{
    FWPM_SUBLAYER0 sublayer = {0};
    sublayer.subLayerKey = GuardLayer;
    sublayer.displayData.name = L"MultiTunnelDL per-EXE test guard";
    sublayer.flags = FWPM_SUBLAYER_FLAG_PERSISTENT;
    sublayer.weight = UINT16_MAX;
    DWORD status = FwpmSubLayerAdd0(engine, &sublayer, NULL);
    return status == (DWORD)FWP_E_ALREADY_EXISTS ? ERROR_SUCCESS : status;
}

static DWORD AddBlock(HANDLE engine, GUID key, size_t family,
    FWP_BYTE_BLOB *app, GUARD_KIND kind, UINT16 relayPort)
{
    FWPM_FILTER_CONDITION0 conditions[2] = {0};
    FWP_BYTE_ARRAY16 loopback = LoopbackV6;
    conditions[0].fieldKey = FWPM_CONDITION_ALE_APP_ID;
    conditions[0].matchType = FWP_MATCH_EQUAL;
    conditions[0].conditionValue.type = FWP_BYTE_BLOB_TYPE;
    conditions[0].conditionValue.byteBlob = app;
    switch (kind)
    {
    case BlockOutsideLoopback:
        conditions[1].fieldKey = FWPM_CONDITION_FLAGS;
        conditions[1].matchType = FWP_MATCH_FLAGS_NONE_SET;
        conditions[1].conditionValue.type = FWP_UINT32;
        conditions[1].conditionValue.uint32 = FWP_CONDITION_FLAG_IS_LOOPBACK;
        break;
    case BlockNonTcp:
        conditions[1].fieldKey = FWPM_CONDITION_IP_PROTOCOL;
        conditions[1].matchType = FWP_MATCH_NOT_EQUAL;
        conditions[1].conditionValue.type = FWP_UINT8;
        conditions[1].conditionValue.uint8 = IPPROTO_TCP;
        break;
    case BlockOtherPort:
        conditions[1].fieldKey = FWPM_CONDITION_IP_REMOTE_PORT;
        conditions[1].matchType = FWP_MATCH_NOT_EQUAL;
        conditions[1].conditionValue.type = FWP_UINT16;
        conditions[1].conditionValue.uint16 = relayPort;
        break;
    case BlockOtherAddress:
        conditions[1].fieldKey = FWPM_CONDITION_IP_REMOTE_ADDRESS;
        conditions[1].matchType = FWP_MATCH_NOT_EQUAL;
        if (family == 0)
        {
            conditions[1].conditionValue.type = FWP_UINT32;
            conditions[1].conditionValue.uint32 = INADDR_LOOPBACK;
        }
        else
        {
            conditions[1].conditionValue.type = FWP_BYTE_ARRAY16_TYPE;
            conditions[1].conditionValue.byteArray16 = &loopback;
        }
        break;
    default:
        return ERROR_INVALID_PARAMETER;
    }

    FWPM_FILTER0 filter = {0};
    filter.filterKey = key;
    filter.displayData.name = L"MultiTunnelDL test EXE outbound block";
    filter.flags = FWPM_FILTER_FLAG_PERSISTENT;
    filter.layerKey = *AuthLayers[family];
    filter.subLayerKey = GuardLayer;
    filter.weight.type = FWP_EMPTY;
    filter.action.type = FWP_ACTION_BLOCK;
    filter.numFilterConditions = ARRAYSIZE(conditions);
    filter.filterCondition = conditions;
    return FwpmFilterAdd0(engine, &filter, NULL, NULL);
}

static DWORD ApplyGuard(HANDLE engine, FWP_BYTE_BLOB *app, GUID appKey, UINT16 port)
{
    DWORD status = FwpmTransactionBegin0(engine, 0);
    if (status != ERROR_SUCCESS) return status;
    if (port) status = EnsureGuardLayer(engine);
    for (size_t family = 0; status == ERROR_SUCCESS && family < ARRAYSIZE(AuthLayers); ++family)
    {
        for (GUARD_KIND kind = BlockOutsideLoopback; status == ERROR_SUCCESS && kind < GuardKindCount; ++kind)
        {
            GUID key = FilterKey(appKey, family, kind);
            status = FwpmFilterDeleteByKey0(engine, &key);
            if (status == (DWORD)FWP_E_FILTER_NOT_FOUND) status = ERROR_SUCCESS;
            if (status == ERROR_SUCCESS && port) status = AddBlock(engine, key, family, app, kind, port);
        }
    }
    if (status == ERROR_SUCCESS && port) status = VerifyGuard(engine, app, port);
    if (status == ERROR_SUCCESS) status = FwpmTransactionCommit0(engine);
    if (status != ERROR_SUCCESS) FwpmTransactionAbort0(engine);
    return status;
}

static BOOL GuardConditionMatches(const FWPM_FILTER_CONDITION0 *condition, size_t family, GUARD_KIND kind, UINT16 port)
{
    switch (kind)
    {
    case BlockOutsideLoopback:
        return IsEqualGUID(&condition->fieldKey, &FWPM_CONDITION_FLAGS) &&
            condition->matchType == FWP_MATCH_FLAGS_NONE_SET && condition->conditionValue.type == FWP_UINT32 &&
            condition->conditionValue.uint32 == FWP_CONDITION_FLAG_IS_LOOPBACK;
    case BlockNonTcp:
        return IsEqualGUID(&condition->fieldKey, &FWPM_CONDITION_IP_PROTOCOL) &&
            condition->matchType == FWP_MATCH_NOT_EQUAL && condition->conditionValue.type == FWP_UINT8 &&
            condition->conditionValue.uint8 == IPPROTO_TCP;
    case BlockOtherPort:
        return IsEqualGUID(&condition->fieldKey, &FWPM_CONDITION_IP_REMOTE_PORT) &&
            condition->matchType == FWP_MATCH_NOT_EQUAL && condition->conditionValue.type == FWP_UINT16 &&
            condition->conditionValue.uint16 == port;
    case BlockOtherAddress:
        return IsEqualGUID(&condition->fieldKey, &FWPM_CONDITION_IP_REMOTE_ADDRESS) &&
            condition->matchType == FWP_MATCH_NOT_EQUAL &&
            (family == 0
                ? condition->conditionValue.type == FWP_UINT32 && condition->conditionValue.uint32 == INADDR_LOOPBACK
                : condition->conditionValue.type == FWP_BYTE_ARRAY16_TYPE && condition->conditionValue.byteArray16 &&
                    memcmp(condition->conditionValue.byteArray16, &LoopbackV6, sizeof(LoopbackV6)) == 0);
    default:
        return FALSE;
    }
}

static BOOL AppConditionMatches(const FWPM_FILTER_CONDITION0 *condition, const FWP_BYTE_BLOB *app)
{
    return IsEqualGUID(&condition->fieldKey, &FWPM_CONDITION_ALE_APP_ID) && condition->matchType == FWP_MATCH_EQUAL &&
        condition->conditionValue.type == FWP_BYTE_BLOB_TYPE && condition->conditionValue.byteBlob &&
        condition->conditionValue.byteBlob->size == app->size &&
        memcmp(condition->conditionValue.byteBlob->data, app->data, app->size) == 0;
}

DWORD VerifyGuard(HANDLE engine, FWP_BYTE_BLOB *app, UINT16 relayPort)
{
    GUID appKey = {0};
    DWORD status = MakeAppKey(app, &appKey);
    if (status != ERROR_SUCCESS) return status;
    for (size_t family = 0; family < ARRAYSIZE(AuthLayers); ++family)
    {
        for (GUARD_KIND kind = BlockOutsideLoopback; kind < GuardKindCount; ++kind)
        {
            GUID key = FilterKey(appKey, family, kind);
            FWPM_FILTER0 *filter = NULL;
            status = FwpmFilterGetByKey0(engine, &key, &filter);
            if (status != ERROR_SUCCESS) return status;
            const FWPM_FILTER_CONDITION0 *first = filter->filterCondition;
            const BOOL match = filter->action.type == FWP_ACTION_BLOCK &&
                (filter->flags & FWPM_FILTER_FLAG_PERSISTENT) && !(filter->flags & FWPM_FILTER_FLAG_DISABLED) &&
                IsEqualGUID(&filter->layerKey, AuthLayers[family]) && IsEqualGUID(&filter->subLayerKey, &GuardLayer) &&
                filter->numFilterConditions == 2 && first &&
                ((AppConditionMatches(first, app) && GuardConditionMatches(first + 1, family, kind, relayPort)) ||
                (AppConditionMatches(first + 1, app) && GuardConditionMatches(first, family, kind, relayPort)));
            FwpmFreeMemory0((void **)&filter);
            if (!match) return ERROR_INVALID_STATE;
        }
    }
    return ERROR_SUCCESS;
}

static DWORD PrintGuard(HANDLE engine, GUID appKey)
{
    for (size_t family = 0; family < ARRAYSIZE(AuthLayers); ++family)
    {
        unsigned int count = 0;
        unsigned int port = 0;
        for (GUARD_KIND kind = BlockOutsideLoopback; kind < GuardKindCount; ++kind)
        {
            FWPM_FILTER0 *filter = NULL;
            GUID key = FilterKey(appKey, family, kind);
            DWORD status = FwpmFilterGetByKey0(engine, &key, &filter);
            if (status == (DWORD)FWP_E_FILTER_NOT_FOUND) continue;
            if (status != ERROR_SUCCESS) return status;
            if (filter->action.type == FWP_ACTION_BLOCK && (filter->flags & FWPM_FILTER_FLAG_PERSISTENT))
            {
                ++count;
                if (kind == BlockOtherPort && filter->numFilterConditions == 2 &&
                    filter->filterCondition[1].conditionValue.type == FWP_UINT16)
                    port = filter->filterCondition[1].conditionValue.uint16;
            }
            FwpmFreeMemory0((void **)&filter);
        }
        wprintf(L"IPv%d: %u/%d persistent blocks, relay port %u\n", family == 0 ? 4 : 6, count, GuardKindCount, port);
    }
    return ERROR_SUCCESS;
}

int RunGuard(int argc, wchar_t **argv)
{
    if (argc < 4) return 2;
    const BOOL enable = wcscmp(argv[2], L"on") == 0;
    const BOOL disable = wcscmp(argv[2], L"off") == 0;
    const BOOL statusOnly = wcscmp(argv[2], L"status") == 0;
    const BOOL check = wcscmp(argv[2], L"check") == 0;
    if (!(enable || disable || statusOnly || check) || argc != ((enable || check) ? 5 : 4)) return 2;
    const wchar_t *extension = wcsrchr(argv[3], L'.');
    if (!extension || _wcsicmp(extension, L".exe") != 0) return 2;
    UINT16 port = 0;
    if (enable || check)
    {
        wchar_t *end;
        unsigned long parsed = wcstoul(argv[4], &end, 10);
        if (parsed < 1024 || parsed > 65535 || *end) return 2;
        port = (UINT16)parsed;
    }

    FWP_BYTE_BLOB *app = NULL;
    HANDLE engine = NULL;
    GUID key = {0};
    DWORD result = FwpmGetAppIdFromFileName0(argv[3], &app);
    if (result == ERROR_SUCCESS) result = MakeAppKey(app, &key);
    if (result == ERROR_SUCCESS) result = FwpmEngineOpen0(NULL, RPC_C_AUTHN_WINNT, NULL, NULL, &engine);
    if (result == ERROR_SUCCESS && (enable || disable)) result = ApplyGuard(engine, app, key, port);
    if (result == ERROR_SUCCESS && check) result = VerifyGuard(engine, app, port);
    if (result == ERROR_SUCCESS) result = PrintGuard(engine, key);
    if (result != ERROR_SUCCESS) fwprintf(stderr, L"WFP guard failed (0x%08lX).\n", result);
    if (engine) FwpmEngineClose0(engine);
    if (app) FwpmFreeMemory0((void **)&app);
    return result == ERROR_SUCCESS ? 0 : 1;
}
