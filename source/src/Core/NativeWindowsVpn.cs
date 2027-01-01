using System.Runtime.InteropServices;

namespace MultiTunnelDL.Core;

internal static class NativeWindowsVpn
{
    internal sealed record ActiveConnection(string Name, string Device, ulong InterfaceLuid);

    internal static ActiveConnection[] ActiveConnections()
    {
        OfflineTestGuard.RequireLive();
        if (!OperatingSystem.IsWindows()) return [];
        int size = Marshal.SizeOf<RasConnection>();
        uint bytes = (uint)size;
        for (int attempt = 0; attempt < 3 && bytes <= 1024 * 1024; attempt++)
        {
            uint capacity = bytes;
            var buffer = Marshal.AllocHGlobal((int)capacity);
            try
            {
                Marshal.WriteInt32(buffer, size);
                uint result = RasEnumConnections(buffer, ref bytes, out uint count);
                if (result == 603 && bytes > capacity) continue;
                if (result != 0 || count > capacity / size) return [];
                List<ActiveConnection> connections = [];
                for (int index = 0; index < count; index++)
                {
                    var connection = Marshal.PtrToStructure<RasConnection>(buffer + index * size);
                    if (string.Equals(connection.DeviceType, "vpn", StringComparison.OrdinalIgnoreCase))
                        connections.Add(new(connection.Name, connection.DeviceName, connection.Luid));
                }
                return [.. connections];
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        return [];
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RasConnection
    {
        internal uint Size;
        internal IntPtr Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)] internal string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 17)] internal string DeviceType;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 129)] internal string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string Phonebook;
        internal uint SubEntry;
        internal Guid Entry;
        internal uint Flags;
        internal ulong Luid;
        internal Guid Correlation;
    }

    [DllImport("rasapi32.dll", EntryPoint = "RasEnumConnectionsW")]
    private static extern uint RasEnumConnections(IntPtr connections, ref uint size, out uint count);
}
