using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal static class SodiumLibrary
{
    private static readonly Lazy<nint> Module=new(Load);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Init();

    internal static T Export<T>(string name) where T:Delegate
    {
        try{return Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(Module.Value,name));}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or DllNotFoundException or
            BadImageFormatException or EntryPointNotFoundException or PlatformNotSupportedException)
        {throw new IOException(I18n.Diagnostic("The verified libsodium.dll cryptography library is not available. Check the dependencies of the app.", "8efb63288253"),e);}
    }
    private static nint Load()
    {
        // The sealed Linux harness exercises the real library with disposable fixtures only.
        if(OfflineTestGuard.IsSealed && OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture==Architecture.X64)
        {
            var systemLibrary=NativeLibrary.Load("/usr/lib/x86_64-linux-gnu/libsodium.so.23");
            try{
                var init=Marshal.GetDelegateForFunctionPointer<Init>(NativeLibrary.GetExport(systemLibrary,"sodium_init"));
                if(init()<0)throw new IOException(I18n.Diagnostic("Initialization failed.", "e5eb51f361ba"));
                return systemLibrary;
            }
            catch{NativeLibrary.Free(systemLibrary);throw;}
        }
        if(!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture!=Architecture.X64)
            throw new PlatformNotSupportedException();
        var path=Path.Combine(AppContext.BaseDirectory,"libsodium.dll");
        using var runtime=new FileStream(Path.Combine(AppContext.BaseDirectory,"vcruntime140.dll"),FileMode.Open,FileAccess.Read,FileShare.Read);
        if(Convert.ToHexString(SHA256.HashData(runtime))!="EB1EE979BF02324712346E5BDBFC59C785388BC50D18CC2688AAE4B0734915A0")
            throw new IOException(I18n.Diagnostic("The checksum of vcruntime140.dll is not correct.", "67f0f578e1ab"));
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(Convert.ToHexString(SHA256.HashData(input))!=ArgonKey.Digest)
            throw new IOException(I18n.Diagnostic("The checksum of libsodium.dll is not correct.", "58d69fa80f66"));
        var module=NativeLibrary.Load(path,typeof(SodiumLibrary).Assembly,DllImportSearchPath.System32|DllImportSearchPath.UseDllDirectoryForDependencies);
        try
        {
            var initialize=Marshal.GetDelegateForFunctionPointer<Init>(NativeLibrary.GetExport(module,"sodium_init"));
            if(initialize()<0)throw new IOException(I18n.Diagnostic("Initialization failed.", "e5eb51f361ba"));
            return module;
        }
        catch{NativeLibrary.Free(module);throw;}
    }
}
