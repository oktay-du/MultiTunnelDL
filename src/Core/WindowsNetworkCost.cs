using System.Runtime.InteropServices;

namespace MultiTunnelDL.Core;

internal static class WindowsNetworkCost
{
    [ComImport,Guid("DCB00008-570F-4A9B-8D69-199FDBA5723B"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface INetworkCostManager
    {
        [PreserveSig] int GetCost(out uint cost,IntPtr destination);
    }

    // Reads Windows' current default connection cost. No endpoint is resolved
    // or contacted, and no adapter or registration is changed.
    internal static bool? Unrestricted()
    {
        if(!OperatingSystem.IsWindows() || OfflineTestGuard.Active)return null;
        object? instance=null;
        try
        {
            var type=Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"));
            if(type==null)return null;
            instance=Activator.CreateInstance(type);
            if(instance is not INetworkCostManager manager || manager.GetCost(out uint cost,IntPtr.Zero)<0 || cost==0)
                return null;
            return cost==1;
        }
        catch(Exception e) when(e is COMException or InvalidCastException or PlatformNotSupportedException or UnauthorizedAccessException)
        {return null;}
        finally
        {
            if(instance!=null && Marshal.IsComObject(instance))Marshal.ReleaseComObject(instance);
        }
    }
}
