namespace MultiTunnelDL.Core;

public static partial class HostVpn
{
    internal static void ApplyAppTunnelPolicy(Guid policy, Guid? adapterId, string executable)
    {
        RequireAdministrator();
        executable = Path.GetFullPath(executable);
        if (!File.Exists(executable) || !Path.GetExtension(executable).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("The app tunnel lock requires an existing EXE.", "8b22247be4c3"));
        ulong? adapter = adapterId is { } id ? InterfaceLuid(id) : null;
        using var engine = OpenEngine();
        var pinned = PinUserReadableDescriptor();
        try
        {
            Transaction(engine.Handle, () =>
            {
                RemovePolicy(engine.Handle, policy);
                var security = pinned.AddrOfPinnedObject();
                var sublayer = new Sublayer
                {
                    Key = policy, Display = new("MultiTunnelDL App-Tunnel", executable),
                    Flags = Persistent, Weight = ushort.MaxValue
                };
                Check(FwpmSubLayerAdd0(engine.Handle, ref sublayer, security));
                AddProgramFilters(engine.Handle, executable, adapter, NotEqual, security, policy);
            });
        }
        finally { pinned.Free(); }
    }

    internal static void RemoveAppTunnelPolicy(Guid policy)
    {
        RequireAdministrator();
        using var engine = OpenEngine();
        Transaction(engine.Handle, () => RemovePolicy(engine.Handle, policy));
    }
}
