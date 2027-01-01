using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record KdeSignal(string Id,string Network,int Strength);
public sealed record KdeConnectivityStatus(DateTimeOffset Observed,KdeSignal[] Signals);
public sealed record KdeConnectivityRequest(string Session,bool Confirm=false);

internal sealed partial class KdeConnectSession
{
    private bool connectivityRequested;
    private void ClearConnectivity()
    {
        lock(gate){connectivityRequested=false;status=status with{Connectivity=null};}
    }
    private async Task RefreshConnectivity(CancellationToken token)
    {
        bool request;
        lock(gate)
        {
            request=!connectivityRequested&&remoteIncoming.Contains(KdeConnectWire.ConnectivityRequest,StringComparer.Ordinal);
            if(request)connectivityRequested=true;
        }
        if(request)await Write(KdeConnectWire.ConnectivityRequest,new{},token).ConfigureAwait(false);
    }
    internal async Task<bool> RequestConnectivity(KdeConnectivityRequest request,CancellationToken token)
    {
        RequireCapability(request.Session,KdeConnectWire.ConnectivityRequest);
        if(!review.ReceiveConnectivity||!request.Confirm)throw new FormatException(I18n.Diagnostic("confirm mobile radio signal interrogation of the remote station.", "8ed37f15ceb2"));
        await Write(KdeConnectWire.ConnectivityRequest,new{},token).ConfigureAwait(false);return true;
    }
    private void ReceiveConnectivity(KdePacket packet)
    {
        if(packet.Size.HasValue||!packet.Body.TryGetProperty("signalStrengths",out var signals)||signals.ValueKind!=JsonValueKind.Object)return;
        var result=new List<KdeSignal>();
        foreach(var item in signals.EnumerateObject().Take(16))
        {
            if(item.Name.Length is <1 or >64||item.Name.Any(char.IsControl)||item.Value.ValueKind!=JsonValueKind.Object)continue;
            string network=String(item.Value,"networkType");
            if(network is not ("GSM" or "CDMA" or "iDEN" or "UMTS" or "CDMA2000" or "EDGE" or "GPRS" or "HSPA" or "HSPA+" or "LTE" or "2G" or "3G" or "4G" or "5G" or "Unknown"))
                network="Unknown";
            int strength=Integer(item.Value,"signalStrength");
            if(strength is <0 or >4)continue;
            result.Add(new(item.Name,network,strength));
        }
        lock(gate)if(status.Paired)
            status=status with{Connectivity=new(DateTimeOffset.UtcNow,result.OrderBy(item=>item.Id,StringComparer.Ordinal).ToArray())};
    }
}
