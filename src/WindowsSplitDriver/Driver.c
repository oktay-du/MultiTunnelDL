#include <ntddk.h>
#include <ws2def.h>
#include <ws2ipdef.h>
#include <ndis/nbl.h>
#include <fwpsk.h>
#include "RedirectPolicy.h"

static const GUID CalloutV4 = { MTDL_IPV4_CALLOUT };
static const GUID CalloutV6 = { MTDL_IPV6_CALLOUT };
static const GUID Provider = { MTDL_PROVIDER };
static PDEVICE_OBJECT Device;
static HANDLE RedirectHandle;
static UINT32 RuntimeV4, RuntimeV6;

typedef struct _MTDL_REDIRECT_CONTEXT {
    UINT32 magic;
    UINT32 version;
    SOCKADDR_STORAGE destination;
} MTDL_REDIRECT_CONTEXT;
C_ASSERT(sizeof(MTDL_REDIRECT_CONTEXT) == 136);
C_ASSERT(FIELD_OFFSET(MTDL_REDIRECT_CONTEXT, destination) == 8);

DRIVER_INITIALIZE DriverEntry;
static DRIVER_UNLOAD Unload;

static void NTAPI Classify(const FWPS_INCOMING_VALUES0 *values,
    const FWPS_INCOMING_METADATA_VALUES0 *metadata, void *layerData,
    const void *classifyContext, const FWPS_FILTER1 *filter, UINT64 flowContext,
    FWPS_CLASSIFY_OUT0 *result)
{
    UNREFERENCED_PARAMETER(layerData);
    UNREFERENCED_PARAMETER(flowContext);
    if (!(result->rights & FWPS_RIGHT_ACTION_WRITE)) return;

    result->actionType = FWP_ACTION_BLOCK;
    if (!classifyContext) goto Block;

    const BOOLEAN v4 = values->layerId == FWPS_LAYER_ALE_CONNECT_REDIRECT_V4;
    if (!v4 && values->layerId != FWPS_LAYER_ALE_CONNECT_REDIRECT_V6) goto Block;
    const UINT16 protocolField = v4 ? FWPS_FIELD_ALE_CONNECT_REDIRECT_V4_IP_PROTOCOL :
        FWPS_FIELD_ALE_CONNECT_REDIRECT_V6_IP_PROTOCOL;
    if (values->incomingValue[protocolField].value.uint8 != IPPROTO_TCP) goto Block;

    unsigned int pid;
    unsigned short port;
    if (!MtdlReadRelay(filter->context, &pid, &port)) goto Block;

    if (FWPS_IS_METADATA_FIELD_PRESENT(metadata, FWPS_METADATA_FIELD_REDIRECT_RECORD_HANDLE))
    {
        const FWPS_CONNECTION_REDIRECT_STATE state =
            FwpsQueryConnectionRedirectState0(metadata->redirectRecords, RedirectHandle, NULL);
        if (state == FWPS_CONNECTION_REDIRECTED_BY_SELF)
        {
            result->actionType = FWP_ACTION_PERMIT;
            return;
        }
        if (state != FWPS_CONNECTION_NOT_REDIRECTED) goto Block;
    }

    UINT64 handle;
    if (!NT_SUCCESS(FwpsAcquireClassifyHandle0((void *)classifyContext, 0, &handle))) goto Block;
    MTDL_REDIRECT_CONTEXT *original = ExAllocatePool2(POOL_FLAG_NON_PAGED, sizeof(*original), 'rDTM');
    if (!original)
    {
        FwpsReleaseClassifyHandle0(handle);
        goto Block;
    }

    const UINT32 rights = result->rights;
    FWPS_CONNECT_REQUEST0 *request;
    NTSTATUS status = FwpsAcquireWritableLayerDataPointer0(handle, filter->filterId, 0, (void **)&request, result);
    if (!NT_SUCCESS(status))
    {
        ExFreePoolWithTag(original, 'rDTM');
        FwpsReleaseClassifyHandle0(handle);
        goto Block;
    }

    original->magic = MTDL_REDIRECT_MAGIC;
    original->version = MTDL_REDIRECT_VERSION;
    original->destination = request->remoteAddressAndPort;
    const ADDRESS_FAMILY expected = v4 ? AF_INET : AF_INET6;
    if (original->destination.ss_family != expected)
    {
        ExFreePoolWithTag(original, 'rDTM');
        FwpsApplyModifiedLayerData0(handle, request, 0);
        FwpsReleaseClassifyHandle0(handle);
        goto Block;
    }

    RtlZeroMemory(&request->remoteAddressAndPort, sizeof(request->remoteAddressAndPort));
    if (v4)
    {
        SOCKADDR_IN *address = (SOCKADDR_IN *)&request->remoteAddressAndPort;
        address->sin_family = AF_INET;
        address->sin_port = RtlUshortByteSwap(port);
        address->sin_addr.s_addr = RtlUlongByteSwap(0x7f000001);
    }
    else
    {
        SOCKADDR_IN6 *address = (SOCKADDR_IN6 *)&request->remoteAddressAndPort;
        address->sin6_family = AF_INET6;
        address->sin6_port = RtlUshortByteSwap(port);
        address->sin6_addr.u.Byte[15] = 1;
    }
    request->localRedirectTargetPID = pid;
    request->localRedirectHandle = RedirectHandle;
    request->localRedirectContext = original;
    request->localRedirectContextSize = sizeof(*original);
    FwpsApplyModifiedLayerData0(handle, request, 0);
    FwpsReleaseClassifyHandle0(handle);
    result->rights = rights;
    result->actionType = FWP_ACTION_PERMIT;
    return;

Block:
    result->actionType = FWP_ACTION_BLOCK;
    result->rights &= ~FWPS_RIGHT_ACTION_WRITE;
}

static NTSTATUS NTAPI Notify(FWPS_CALLOUT_NOTIFY_TYPE type, const GUID *key, FWPS_FILTER1 *filter)
{
    UNREFERENCED_PARAMETER(type);
    UNREFERENCED_PARAMETER(key);
    UNREFERENCED_PARAMETER(filter);
    return STATUS_SUCCESS;
}

static void Unload(PDRIVER_OBJECT driver)
{
    UNREFERENCED_PARAMETER(driver);
    if (RuntimeV6) FwpsCalloutUnregisterById0(RuntimeV6);
    if (RuntimeV4) FwpsCalloutUnregisterById0(RuntimeV4);
    if (RedirectHandle) FwpsRedirectHandleDestroy0(RedirectHandle);
    if (Device) IoDeleteDevice(Device);
}

NTSTATUS DriverEntry(PDRIVER_OBJECT driver, PUNICODE_STRING registryPath)
{
    UNREFERENCED_PARAMETER(registryPath);
    NTSTATUS status = IoCreateDevice(driver, 0, NULL, FILE_DEVICE_NETWORK, 0, FALSE, &Device);
    if (!NT_SUCCESS(status)) return status;

    status = FwpsRedirectHandleCreate0(&Provider, 0, &RedirectHandle);
    FWPS_CALLOUT1 callout = {0};
    callout.classifyFn = Classify;
    callout.notifyFn = Notify;
    if (NT_SUCCESS(status))
    {
        callout.calloutKey = CalloutV4;
        status = FwpsCalloutRegister1(Device, &callout, &RuntimeV4);
    }
    if (NT_SUCCESS(status))
    {
        callout.calloutKey = CalloutV6;
        status = FwpsCalloutRegister1(Device, &callout, &RuntimeV6);
    }
    if (!NT_SUCCESS(status))
    {
        Unload(driver);
        return status;
    }
    driver->DriverUnload = Unload;
    Device->Flags &= ~DO_DEVICE_INITIALIZING;
    return STATUS_SUCCESS;
}
