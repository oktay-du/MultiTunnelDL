using System.IO.Pipes;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace MultiTunnelDL.Core;

public sealed record AwdlProviderStatus(string Provider,string State,string? Radio=null,string? Mode=null,
    bool? Changing=null,int? Channel=null,string? HardwareId=null);

// NekoDrop's Windows radio service provides a real IPv6 AWDL interface (awdl0).
// Use its public local status stream and the existing-session activity marker.
// AirDrop data
// itself remains in our own protocol stack and is bound to the existing interface.
internal static class NativeAwdlProvider
{
    private const int MaximumSnapshot=1024*1024;
    private const uint OwnerSecurityInformation=1;
    private const int KernelObject=6;

    internal static bool IsLink(LocalLinkAdapter adapter)
    {
        if(!IPAddress.TryParse(adapter.Address,out var address) || !address.IsIPv6LinkLocal ||
            address.ScopeId!=adapter.InterfaceIndex || adapter.InterfaceIndex<=0)return false;
        return adapter.Name.Equals("awdl0",StringComparison.OrdinalIgnoreCase) ||
            adapter.Name.StartsWith("awdl ",StringComparison.OrdinalIgnoreCase) ||
            adapter.Name.StartsWith("awdl-",StringComparison.OrdinalIgnoreCase) ||
            adapter.Name.Equals("awdl",StringComparison.OrdinalIgnoreCase) ||
            adapter.Description.Contains("AWDL",StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("advapi32.dll",ExactSpelling=true)]
    private static extern uint GetSecurityInfo(SafePipeHandle handle,int objectType,uint information,
        out nint owner,out nint group,out nint dacl,out nint sacl,out nint descriptor);
    [DllImport("kernel32.dll",ExactSpelling=true)]
    private static extern nint LocalFree(nint memory);

    internal static bool TrustedOwner(SafePipeHandle handle)
    {
        if (!OperatingSystem.IsWindows()) return false;
        uint error=GetSecurityInfo(handle,KernelObject,OwnerSecurityInformation,
            out nint owner,out _,out _,out _,out nint descriptor);
        try
        {
            if(error!=0 || owner==0)return false;
            var sid=new SecurityIdentifier(owner);
            return sid.IsWellKnown(WellKnownSidType.LocalSystemSid) ||
                sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid);
        }
        finally{if(descriptor!=0)LocalFree(descriptor);}
    }

    private static string? Field(JsonElement snapshot,string name,int limit)
    {
        if(!snapshot.TryGetProperty(name,out var item) || item.ValueKind!=JsonValueKind.String)return null;
        string value=item.GetString()??"";
        return value.Length<=limit && !value.Any(char.IsControl)?value:null;
    }

    internal static AwdlProviderStatus Parse(ReadOnlyMemory<byte> bytes)
    {
        if(bytes.Length==0 || bytes.Length>MaximumSnapshot)throw new FormatException(I18n.Diagnostic("Invalid AWDL provider status.", "fe306692088a"));
        using var json=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=24});
        var root=json.RootElement;
        if(root.ValueKind!=JsonValueKind.Object || Field(root,"event",16)!="state")
            throw new FormatException(I18n.Diagnostic("Invalid AWDL provider event.", "e78ea5127017"));
        string? radio=Field(root,"radio",16);
        string? mode=Field(root,"effectiveMode",32);
        bool? changing=root.TryGetProperty("modeChanging",out var change) &&
            change.ValueKind is JsonValueKind.True or JsonValueKind.False?change.GetBoolean():null;
        int? channel=root.TryGetProperty("channel",out var number) && number.ValueKind==JsonValueKind.Number &&
            number.TryGetInt32(out int channelNumber) && channelNumber is >=1 and <=233?channelNumber:null;
        string state=radio switch
        {
            "on" when changing!=true=>"radio-on",
            "on" or "starting"=>"starting",
            "off"=>"radio-off",
            "error"=>"radio-error",
            _=>"unknown"
        };
        // Do not return the service's SSID, network inventory, credentials, or logs.
        return new("NekoDrop",state,radio,mode,changing,channel,Field(root,"hardwareId",128));
    }

    internal static async Task<AwdlProviderStatus> ReadStatus(CancellationToken token)
    {
        if(!OperatingSystem.IsWindows())return new("NekoDrop","unsupported");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            OfflineTestGuard.RequireLive();
            using var pipe=new NamedPipeClientStream(".","nekodrop",PipeDirection.In,PipeOptions.Asynchronous,
                TokenImpersonationLevel.Identification);
            await pipe.ConnectAsync(deadline.Token).ConfigureAwait(false);
            if(!TrustedOwner(pipe.SafePipeHandle))return new("NekoDrop","untrusted");
            return await Snapshot(pipe,deadline.Token).ConfigureAwait(false);
        }
        catch(OperationCanceledException)when(!token.IsCancellationRequested){return new("NekoDrop","unavailable");}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException or FormatException or ArgumentException)
        {return new("NekoDrop","unavailable");}
    }
    private static async Task<AwdlProviderStatus> Snapshot(Stream pipe,CancellationToken token)
    {
        using var message=new MemoryStream();byte[] buffer=new byte[4096];
        while(message.Length<MaximumSnapshot)
        {
            int count=await pipe.ReadAsync(buffer,token).ConfigureAwait(false);
            if(count==0)break;
            int newline=Array.IndexOf(buffer,(byte)'\n',0,count);
            int length=newline<0?count:newline;
            if(message.Length+length>MaximumSnapshot)break;
            message.Write(buffer,0,length);
            if(newline>=0)return Parse(message.ToArray());
        }
        return new("NekoDrop","invalid-status");
    }
    internal static async Task KeepActive(LocalLink link,Func<bool> allowed,CancellationToken token)
    {
        if(!IsLink(link.View)||!OperatingSystem.IsWindows())return;
        if(link.View.Name.StartsWith("awdl-mtdl-",StringComparison.OrdinalIgnoreCase))return;
        OfflineTestGuard.RequireLive("Existing AWDL connection");
        try
        {
            while(!token.IsCancellationRequested&&allowed()&&link.Available())
            {
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                OfflineTestGuard.RequireLive();
                using var pipe=new NamedPipeClientStream(".","nekodrop",PipeDirection.InOut,PipeOptions.Asynchronous,
                    TokenImpersonationLevel.Identification);
                await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
                if(!TrustedOwner(pipe.SafePipeHandle))return;
                var status=await Snapshot(pipe,timeout.Token).ConfigureAwait(false);
                if(status.State!="radio-on"||status.Mode is not ("ondemand" or "concurrent")||!link.Available()||!allowed())return;
                // The provider's touch command refreshes only its last-use
                // timestamp. It cannot start a radio or change radio mode.
                await pipe.WriteAsync("{\"do\":\"touch\"}\n"u8.ToArray(),timeout.Token).ConfigureAwait(false);
                await pipe.FlushAsync(timeout.Token).ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromSeconds(5),token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException){}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException or FormatException or ArgumentException){}
    }
}
