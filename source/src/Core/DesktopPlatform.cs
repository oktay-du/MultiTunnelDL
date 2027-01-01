using System.Runtime.InteropServices;

namespace MultiTunnelDL.Core;

// One desktop assembly for Windows and Linux/Wine. Wine reports Windows to .NET,
// but cannot enforce Windows Filtering Platform rules on the Linux host.
public static class DesktopPlatform
{
    public static bool Wine { get; } = DetectWine();
    public static bool NativeWindows => OperatingSystem.IsWindows() && !Wine;
    public static string Name => NativeWindows ? "windows" : "linux";
    public static string Label => Wine ? "Linux x64 · Wine" : NativeWindows ? "Windows x64" : "Linux";
    public static string Downloads
    {
        get
        {
            if (Wine && Environment.GetEnvironmentVariable("MULTITUNNELDL_LINUX_DOWNLOADS") is { } directory
                && directory.StartsWith(@"Z:\", StringComparison.OrdinalIgnoreCase) && Path.IsPathFullyQualified(directory))
                return Path.Combine(directory, "MultiTunnelDL");
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "MultiTunnelDL");
        }
    }
    private static bool DetectWine()
    {
        if (!OperatingSystem.IsWindows()) return false;
        if (!NativeLibrary.TryLoad("ntdll.dll", out var handle)) return false;
        try { return NativeLibrary.TryGetExport(handle, "wine_get_version", out _); }
        finally { NativeLibrary.Free(handle); }
    }
}
