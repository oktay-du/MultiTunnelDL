using System.Runtime.InteropServices;

namespace MultiTunnelDL.Core;

internal static class AuthenticodeCheck
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfoNative
    {
        public uint Size;
        public nint Path,Handle,KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint Size;
        public nint Policy,Sip;
        public uint Ui,Revocation,Choice;
        public nint File;
        public uint Action;
        public nint State,Url;
        public uint Flags,Context;
        public nint SignatureSettings;
    }
    [DllImport("wintrust.dll",ExactSpelling=true),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WinVerifyTrust(nint parent,in Guid action,ref TrustData data);

    internal static string Result(int status)=>unchecked((uint)status) switch
    {
        0=>"trusted-local",
        0x800B0100=>"unsigned",
        0x80096010=>"bad-digest",
        0x800B010C or 0x800B0111=>"distrusted",
        0x800B0001 or 0x800B0003=>"unsupported",
        0x800B0101=>"expired",
        0x800B0109 or 0x800B010A=>"untrusted",
        _=>"error"
    };

    internal static string Verify(FileStream stream)
    {
        OfflineTestGuard.RequireLive("Windows Signature Check");
        if(!OperatingSystem.IsWindows())return "unavailable";
        Guid generic=new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
        nint path=0,info=0;
        try
        {
            path=Marshal.StringToHGlobalUni(stream.Name);
            var file=new FileInfoNative{Size=(uint)Marshal.SizeOf<FileInfoNative>(),Path=path,Handle=stream.SafeFileHandle.DangerousGetHandle()};
            info=Marshal.AllocHGlobal((int)file.Size);
            Marshal.StructureToPtr(file,info,false);
            // WTD_UI_NONE, FILE, STATEACTION_IGNORE. Use local trust only, no network retrieval.
            TrustData data=new(){Size=(uint)Marshal.SizeOf<TrustData>(),Ui=2,Choice=1,File=info,Flags=0x1000|0x10};
            return Result(WinVerifyTrust(-1,in generic,ref data));
        }
        catch(Exception e)when(e is EntryPointNotFoundException or DllNotFoundException){return "unavailable";}
        finally
        {
            GC.KeepAlive(stream);
            if(info!=0)Marshal.FreeHGlobal(info);
            if(path!=0)Marshal.FreeHGlobal(path);
        }
    }
}
