using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

// Native Windows WebAuthn API v6. All input pointers are owned by a single synchronous call.
// Outputs belong to webauthn.dll and must be returned to the corresponding native free function.
internal sealed class WindowsProfileAuthenticator(nint owner):IProfileAuthenticator
{
    [StructLayout(LayoutKind.Sequential)] private struct ListOf { public uint Count;public nint Values; }
    [StructLayout(LayoutKind.Sequential)] private struct Rp { public uint Version;public nint Id,Name,Icon; }
    [StructLayout(LayoutKind.Sequential)] private struct User { public uint Version,Size;public nint Id,Name,Icon,Display; }
    [StructLayout(LayoutKind.Sequential)] private struct Client { public uint Version,Size;public nint Data,Hash; }
    [StructLayout(LayoutKind.Sequential)] private struct Param { public uint Version;public nint Type;public int Algorithm; }
    [StructLayout(LayoutKind.Sequential)] private struct Credential { public uint Version,Size;public nint Id,Type; }
    [StructLayout(LayoutKind.Sequential)] private struct Salt { public uint Size;public nint Data;public uint Size2;public nint Data2; }
    [StructLayout(LayoutKind.Sequential)] private struct Values { public nint Global;public uint Count;public nint PerCredential; }
    [StructLayout(LayoutKind.Sequential)] private struct Make
    {
        public uint Version,Timeout;public ListOf Excluded,Extensions;
        public uint Attachment,Resident,Verification,Attestation,Flags;
        public nint Cancel,ExcludeList;public uint Enterprise,Blob,PreferResident,Private,EnablePrf;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Get
    {
        public uint Version,Timeout;public ListOf Allowed,Extensions;
        public uint Attachment,Verification,Flags;
        public nint AppId,AppUsed,Cancel,AllowList;public uint BlobOp,BlobLength;
        public nint Blob,Salts;public uint Private;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Attested
    {
        public uint Version;public nint Format;public uint Size;public nint Data;public uint Length;
        public nint Attestation;public uint DecodeType;public nint Decoded;public uint ObjectLength;public nint Object;
        public uint IdLength;public nint CredentialId;public ListOf Extensions;
        public uint Transport,Enterprise,LargeBlob,Resident,Prf;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Signed
    {
        public uint Version,Size;public nint Data;public uint SigSize;public nint Signature;
        public Credential Credential;public uint UserLength;public nint User;public ListOf Extensions;
        public uint BlobSize;public nint Blob;public uint BlobStatus;public nint Prf;
    }
    private sealed class Inputs:IDisposable
    {
        private readonly List<nint> pointers=[];
        private nint Keep(nint p){pointers.Add(p);return p;}
        public nint Text(string s)=>Keep(Marshal.StringToHGlobalUni(s));
        public nint Bytes(byte[] b)
        {
            var p=Keep(Marshal.AllocHGlobal(b.Length));Marshal.Copy(b,0,p,b.Length);return p;
        }
        public nint Value<T>(T obj) where T:unmanaged
        {
            var p=Keep(Marshal.AllocHGlobal(Marshal.SizeOf<T>()));Marshal.StructureToPtr(obj,p,false);return p;
        }
        public Client Request(byte[] b)=>new(){Version=1,Size=(uint)b.Length,Data=Bytes(b),Hash=Text("SHA-256")};
        public ListOf Credentials(byte[][] ids)
        {
            if(ids.Length==0)return default;
            var size=Marshal.SizeOf<Credential>();
            var p=Keep(Marshal.AllocHGlobal(checked(ids.Length*size)));
            for(int i=0;i<ids.Length;i++)
                Marshal.StructureToPtr(new Credential{Version=1,Size=(uint)ids[i].Length,Id=Bytes(ids[i]),Type=Text("public-key")},p+i*size,false);
            return new(){Count=(uint)ids.Length,Values=p};
        }
        public void Dispose(){foreach(var p in pointers)Marshal.FreeHGlobal(p);}
    }
    private static byte[] Copy(nint p,uint n,int max)
    {
        if(p==0 || n==0 || n>max)throw new CryptographicException(I18n.Diagnostic("Invalid WebAuthn data.", "158012bbc692"));
        var b=new byte[n];Marshal.Copy(p,b,0,b.Length);return b;
    }
    private static UnauthorizedAccessException Unsupported()=>new("Windows WebAuthn from API 6 and an external FIDO2 key with PRF, ES256 and PIN or biometrics are required.");
    private void Check()
    {
        OfflineTestGuard.RequireLive("WebAuthn");
        if(owner==0 || !OperatingSystem.IsWindows() || IntPtr.Size!=8)throw Unsupported();
        try{if(WebAuthNGetApiVersionNumber()<6)throw Unsupported();}
        catch(Exception e)when(e is DllNotFoundException or EntryPointNotFoundException){throw Unsupported();}
    }
    private static void CheckResult(int hr,nint ptr,int version)
    {
        if(hr<0)throw new UnauthorizedAccessException($"{I18n.Diagnostic("FIDO2 cancelled or failed (0x)", "1d7b79ee94af")}{hr:X8}{I18n.Diagnostic("Check PIN, share and key.", "a5b7aa973c6f")}");
        if(ptr==0 || Marshal.ReadInt32(ptr)<version)throw Unsupported();
    }

    public byte[] Register(string user,byte[] clientData,byte[][] exclude)
    {
        Check();
        using var b=new Inputs();
        Rp rp=new(){Version=1,Id=b.Text(ProfileFido.Domain),Name=b.Text("MultiTunnelDL")};
        User account=new(){Version=1,Size=16,Id=b.Bytes(Convert.FromHexString(user)),Name=b.Text(user),Display=b.Text("MultiTunnelDL · "+user[..8])};
        ListOf algorithms=new(){Count=1,Values=b.Value(new Param{Version=1,Type=b.Text("public-key"),Algorithm=-7})};
        var client=b.Request(clientData);
        Make options=new(){Version=6,Timeout=90000,Excluded=b.Credentials(exclude),Attachment=2,Verification=1,Attestation=1,EnablePrf=1};
        nint result=0;
        try
        {
            int hr=WebAuthNAuthenticatorMakeCredential(owner,in rp,in account,in algorithms,in client,in options,out result);
            CheckResult(hr,result,5);
            var output=Marshal.PtrToStructure<Attested>(result);
            if(output.Prf==0)throw Unsupported();
            return Copy(output.Data,output.Size,65536);
        }
        finally{if(result!=0)WebAuthNFreeCredentialAttestation(result);}
    }

    public FidoAssertion Assert(byte[] clientData,byte[][] allow,byte[] salt)
    {
        Check();
        using var b=new Inputs();
        var client=b.Request(clientData);
        var salts=new Values{Global=b.Value(new Salt{Size=(uint)salt.Length,Data=b.Bytes(salt)})};
        Get options=new(){Version=6,Timeout=90000,Allowed=b.Credentials(allow),Attachment=2,Verification=1,Salts=b.Value(salts)};
        nint result=0;
        try
        {
            int hr=WebAuthNAuthenticatorGetAssertion(owner,b.Text(ProfileFido.Domain),in client,in options,out result);
            CheckResult(hr,result,3);
            var output=Marshal.PtrToStructure<Signed>(result);
            if(output.Prf==0)throw Unsupported();
            var prf=Marshal.PtrToStructure<Salt>(output.Prf);
            if(prf.Size!=32 || prf.Data==0)throw Unsupported();
            var user=output.UserLength==0?[]:Copy(output.User,output.UserLength,64);
            var id=Copy(output.Credential.Id,output.Credential.Size,1023);
            var data=Copy(output.Data,output.Size,65536);
            var signature=Copy(output.Signature,output.SigSize,128);
            return new(id,data,signature,Copy(prf.Data,32,32),user);
        }
        finally{if(result!=0)WebAuthNFreeAssertion(result);}
    }

    private const string Lib="webauthn.dll";
    [DllImport(Lib,ExactSpelling=true),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WebAuthNGetApiVersionNumber();
    [DllImport(Lib,ExactSpelling=true),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WebAuthNAuthenticatorMakeCredential(nint hwnd,in Rp rp,in User user,in ListOf algorithms,in Client client,in Make options,out nint result);
    [DllImport(Lib,ExactSpelling=true),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WebAuthNAuthenticatorGetAssertion(nint hwnd,nint rp,in Client client,in Get options,out nint result);
    [DllImport(Lib,ExactSpelling=true),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void WebAuthNFreeCredentialAttestation(nint p);
    [DllImport(Lib,ExactSpelling=true),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void WebAuthNFreeAssertion(nint p);
}
