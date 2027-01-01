using System.Formats.Asn1;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

// The selected SMB server is contacted by LocalLink. Windows SSPI supplies
// the chosen authentication mechanism and the session key. Kerberos may
// contact its domain controller through Windows when explicitly enabled.
internal sealed class SmbAuthentication:IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Handle{internal nint Lower,Upper;}
    [StructLayout(LayoutKind.Sequential)]
    private struct Identity
    {
        internal nint User;internal uint UserLength;
        internal nint Domain;internal uint DomainLength;
        internal nint Password;internal uint PasswordLength;
        internal uint Flags;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityBuffer{internal uint Length,Type;internal nint Data;}
    [StructLayout(LayoutKind.Sequential)]
    private struct BufferDescriptor{internal uint Version,Count;internal nint Buffers;}
    [StructLayout(LayoutKind.Sequential)]
    private struct SessionKey{internal uint Length;internal nint Data;}
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeNames{internal nint Client,Server;}
    [DllImport("secur32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern int AcquireCredentialsHandleW(string? principal,string package,uint use,nint logonId,
        ref Identity authentication,nint getKey,nint keyArgument,out Handle credentials,out long expiry);
    [DllImport("secur32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,EntryPoint="AcquireCredentialsHandleW")]
    private static extern int AcquireCurrentCredentials(string? principal,string package,uint use,nint logonId,
        nint authentication,nint getKey,nint keyArgument,out Handle credentials,out long expiry);
    [DllImport("secur32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern int InitializeSecurityContextW(ref Handle credential,nint context,string target,uint flags,uint reserved,
        uint representation,nint input,uint reserved2,out Handle next,ref BufferDescriptor output,out uint attributes,out long expiry);
    [DllImport("secur32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,EntryPoint="InitializeSecurityContextW")]
    private static extern int ContinueSecurityContext(ref Handle credential,ref Handle context,string target,uint flags,uint reserved,
        uint representation,nint input,uint reserved2,out Handle next,ref BufferDescriptor output,out uint attributes,out long expiry);
    [DllImport("secur32.dll",ExactSpelling=true)]
    private static extern int AcceptSecurityContext(ref Handle credential,nint context,nint input,uint flags,
        uint representation,out Handle next,ref BufferDescriptor output,out uint attributes,out long expiry);
    [DllImport("secur32.dll",ExactSpelling=true,EntryPoint="AcceptSecurityContext")]
    private static extern int ContinueAcceptSecurityContext(ref Handle credential,ref Handle context,nint input,uint flags,
        uint representation,out Handle next,ref BufferDescriptor output,out uint attributes,out long expiry);
    [DllImport("secur32.dll",ExactSpelling=true)]
    private static extern int CompleteAuthToken(ref Handle context,ref BufferDescriptor token);
    [DllImport("secur32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern int QueryContextAttributesW(ref Handle context,uint attribute,out SessionKey key);
    [DllImport("secur32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,EntryPoint="QueryContextAttributesW")]
    private static extern int QueryNativeNames(ref Handle context,uint attribute,out NativeNames names);
    [DllImport("secur32.dll",ExactSpelling=true)]
    private static extern int DeleteSecurityContext(ref Handle context);
    [DllImport("secur32.dll",ExactSpelling=true)]
    private static extern int FreeCredentialsHandle(ref Handle credentials);
    [DllImport("secur32.dll",ExactSpelling=true)]
    private static extern int FreeContextBuffer(nint buffer);
    private const uint AllocateMemory=0x100,Connection=0x800,Integrity=0x10000,Confidentiality=0x10,ReplayDetect=4,SequenceDetect=8,MutualAuth=2;
    private const int ContinueNeeded=0x00090312,CompleteNeeded=0x00090313,CompleteAndContinue=0x00090314;
    private readonly string target;
    private readonly bool kerberos,server;
    private Handle credentials,context;
    private bool haveCredentials,haveContext,complete;
    internal bool Complete=>complete;
    internal SmbAuthentication()
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException(I18n.Diagnostic("SMB-Kerberos requires Windows SSPI.", "c5f8a1eb109c"));
        target="";kerberos=server=true;
        Check(AcquireCurrentCredentials(null,"Kerberos",1,0,0,0,0,out credentials,out _));
        haveCredentials=true;
    }
    internal SmbAuthentication(string user,string domain,string password,string target,string package="NTLM",bool currentCredentials=false)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException(I18n.Diagnostic("SMB authentication requires Windows SSPI.", "3a7cf6cf8247"));
        if(package is not ("NTLM" or "Kerberos")||currentCredentials&&package!="Kerberos")throw new FormatException(I18n.Diagnostic("Check SMB authentication.", "0e70fb385364"));
        this.target=target;
        kerberos=package=="Kerberos";
        if(currentCredentials)
        {
            Check(AcquireCurrentCredentials(null,package,2,0,0,0,0,out credentials,out _));
            haveCredentials=true;return;
        }
        Identity auth=new(){Flags=2}; // SEC_WINNT_AUTH_IDENTITY_UNICODE
        try
        {
            auth.User=Marshal.StringToHGlobalUni(user);auth.UserLength=(uint)user.Length;
            auth.Domain=Marshal.StringToHGlobalUni(domain);auth.DomainLength=(uint)domain.Length;
            auth.Password=Marshal.StringToHGlobalUni(password);auth.PasswordLength=(uint)password.Length;
            Check(AcquireCredentialsHandleW(null,package,2,0,ref auth,0,0,out credentials,out _));
            haveCredentials=true;
        }
        finally
        {
            if(auth.User!=0)Marshal.ZeroFreeGlobalAllocUnicode(auth.User);
            if(auth.Domain!=0)Marshal.ZeroFreeGlobalAllocUnicode(auth.Domain);
            if(auth.Password!=0)Marshal.ZeroFreeGlobalAllocUnicode(auth.Password);
        }
    }
    private static void Check(int status)
    {if(status!=0)throw new IOException(I18n.Diagnostic("Windows SMB authentication reports 0x", "5144d880b5a2")+unchecked((uint)status).ToString("X8")+".");}
    internal byte[] Step(byte[]? incoming=null)
    {
        if(complete || !haveCredentials)throw new InvalidOperationException(I18n.Diagnostic("SMB authentication is complete.", "7bde69eb4c40"));
        if(incoming?.Length>65536||server&&incoming is not {Length:>0})throw new IOException(I18n.Diagnostic("SMB authentication message is invalid.", "422fd74ca67c"));
        nint inputData=0,inputBuffer=0,inputDescriptor=0,outputBuffer=0;
        try
        {
            if(incoming!=null)
            {
                inputData=Marshal.AllocHGlobal(Math.Max(1,incoming.Length));Marshal.Copy(incoming,0,inputData,incoming.Length);
                inputBuffer=Marshal.AllocHGlobal(Marshal.SizeOf<SecurityBuffer>());
                Marshal.StructureToPtr(new SecurityBuffer{Length=(uint)incoming.Length,Type=2,Data=inputData},inputBuffer,false);
                inputDescriptor=Marshal.AllocHGlobal(Marshal.SizeOf<BufferDescriptor>());
                Marshal.StructureToPtr(new BufferDescriptor{Count=1,Buffers=inputBuffer},inputDescriptor,false);
            }
            outputBuffer=Marshal.AllocHGlobal(Marshal.SizeOf<SecurityBuffer>());
            Marshal.StructureToPtr(new SecurityBuffer{Type=2},outputBuffer,false);
            var output=new BufferDescriptor{Count=1,Buffers=outputBuffer};
            // The initiator and acceptor integrity flags differ in SSPI.
            uint flags=AllocateMemory|Connection|(server?0x20000U:Integrity)|Confidentiality|ReplayDetect|SequenceDetect|(kerberos?MutualAuth:0);
            uint attributes;
            Handle next;int status;
            if(server)
                status=haveContext?
                    ContinueAcceptSecurityContext(ref credentials,ref context,inputDescriptor,flags,0x10,out next,ref output,out attributes,out _):
                    AcceptSecurityContext(ref credentials,0,inputDescriptor,flags,0x10,out next,ref output,out attributes,out _);
            else
                status=haveContext?
                    ContinueSecurityContext(ref credentials,ref context,target,flags,0,0x10,inputDescriptor,0,out next,ref output,out attributes,out _):
                    InitializeSecurityContextW(ref credentials,0,target,flags,0,0x10,inputDescriptor,0,out next,ref output,out attributes,out _);
            if(status is 0 or ContinueNeeded or CompleteNeeded or CompleteAndContinue)
            {
                context=next;haveContext=true;
                if(status is CompleteNeeded or CompleteAndContinue)Check(CompleteAuthToken(ref context,ref output));
                complete=status is 0 or CompleteNeeded;
                if(complete&&kerberos&&(attributes&MutualAuth)==0)
                    throw new IOException(I18n.Diagnostic("Mutual Kerberos authentication is missing.", "b9181703dec0"));
            }
            else Check(status);
            var generated=Marshal.PtrToStructure<SecurityBuffer>(outputBuffer);
            if(generated.Length>65536||generated.Length>0&&generated.Data==0)throw new IOException(I18n.Diagnostic("Invalid SMB authentication message.", "c4e1a7bacb2f"));
            byte[] token=new byte[generated.Length];
            if(token.Length>0)Marshal.Copy(generated.Data,token,0,token.Length);
            return token;
        }
        finally
        {
            if(outputBuffer!=0)
            {
                var generated=Marshal.PtrToStructure<SecurityBuffer>(outputBuffer);
                if(generated.Data!=0)FreeContextBuffer(generated.Data);
                Marshal.FreeHGlobal(outputBuffer);
            }
            if(inputDescriptor!=0)Marshal.FreeHGlobal(inputDescriptor);
            if(inputBuffer!=0)Marshal.FreeHGlobal(inputBuffer);
            if(inputData!=0)Marshal.FreeHGlobal(inputData);
        }
    }
    internal byte[] Key()
    {
        if(!complete || !haveContext)throw new IOException(I18n.Diagnostic("SMB session keys will only become available after logging in.", "ec8551724a0c"));
        Check(QueryContextAttributesW(ref context,9,out var key));
        try
        {
            if(key.Length==0||key.Length>128||!kerberos&&key.Length!=16||key.Data==0)
                throw new IOException(I18n.Diagnostic("Invalid SMB session key.", "8d02d59c3293"));
            byte[] bytes=new byte[16];Marshal.Copy(key.Data,bytes,0,(int)Math.Min(key.Length,16U));return bytes;
        }
        finally{if(key.Data!=0)FreeContextBuffer(key.Data);}
    }
    internal void RequireIdentity(string client,string service)
    {
        if(!server||!complete||!haveContext)throw new IOException(I18n.Diagnostic("Kerberos application not yet completed.", "733225b7e5f2"));
        Check(QueryNativeNames(ref context,13,out var names));
        try
        {
            string? actualClient=Marshal.PtrToStringUni(names.Client),actualService=Marshal.PtrToStringUni(names.Server);
            if(!string.Equals(actualClient,client,StringComparison.OrdinalIgnoreCase)||
                !string.Equals(actualService,service,StringComparison.OrdinalIgnoreCase)&&
                !(actualService!=null&&service.IndexOf('@')<0&&actualService.StartsWith(service+"@",StringComparison.OrdinalIgnoreCase)))
                throw new IOException(I18n.Diagnostic("Kerberos service or user does not match the release.", "f80f45136588"));
        }
        finally
        {
            if(names.Client!=0)FreeContextBuffer(names.Client);
            if(names.Server!=0&&names.Server!=names.Client)FreeContextBuffer(names.Server);
        }
    }
    public void Dispose()
    {
        if(haveContext){DeleteSecurityContext(ref context);haveContext=false;}
        if(haveCredentials){FreeCredentialsHandle(ref credentials);haveCredentials=false;}
    }
}

internal static class SmbSpnego
{
    internal const string Ntlm="1.3.6.1.4.1.311.2.2.10",Kerberos="1.2.840.113554.1.2.2";
    private static Asn1Tag Context(int number)=>new(TagClass.ContextSpecific,number,true);
    internal static byte[] Initial(byte[] token,string mechanism=Ntlm)
    {
        var writer=new AsnWriter(AsnEncodingRules.DER);
        using(writer.PushSequence(new Asn1Tag(TagClass.Application,0,true)))
        {
            writer.WriteObjectIdentifier("1.3.6.1.5.5.2");
            using(writer.PushSequence(Context(0)))
            using(writer.PushSequence())
            {
                using(writer.PushSequence(Context(0)))
                using(writer.PushSequence())writer.WriteObjectIdentifier(mechanism);
                using(writer.PushSequence(Context(2)))writer.WriteOctetString(token);
            }
        }
        return writer.Encode();
    }
    internal static byte[] Response(byte[] token)
    {
        var writer=new AsnWriter(AsnEncodingRules.DER);
        using(writer.PushSequence(Context(1)))
        using(writer.PushSequence())
        using(writer.PushSequence(Context(2)))writer.WriteOctetString(token);
        return writer.Encode();
    }
    internal static byte[]? MechanismResponse(byte[] token,string expected,bool requireToken)
    {
        if(token.Length==0&&!requireToken)return null;
        if(expected==Ntlm&&token.AsSpan().StartsWith("NTLMSSP\0"u8))return token;
        var reader=new AsnReader(token,AsnEncodingRules.BER);
        var wrapper=reader.ReadSequence(Context(1));var sequence=wrapper.ReadSequence();
        byte[]? result=null;
        while(sequence.HasData)
        {
            var tag=sequence.PeekTag();
            if(tag==Context(0))
            {
                var state=sequence.ReadSequence(tag);
                var value=state.ReadEnumeratedValue<NegotiationState>();state.ThrowIfNotEmpty();
                if(value is NegotiationState.Rejected or NegotiationState.RequestMic)
                    throw new IOException(I18n.Diagnostic("SMB server requires another SPNEGO mechanism.", "9ae3c6fd8fb9"));
            }
            else if(tag==Context(1))
            {
                var mechanism=sequence.ReadSequence(tag);
                if(mechanism.ReadObjectIdentifier()!=expected)throw new IOException(I18n.Diagnostic("SMB server chose a different authentication mechanism.", "5120961d8da0"));
                mechanism.ThrowIfNotEmpty();
            }
            else if(tag==Context(2))
            {
                if(result!=null)throw new IOException(I18n.Diagnostic("Duplicate SMB authentication message.", "8e10a83250ea"));
                var response=sequence.ReadSequence(tag);result=response.ReadOctetString();response.ThrowIfNotEmpty();
            }
            else throw new IOException(I18n.Diagnostic("Unsupported SMB-SPNEGO attribute.", "f64dc14ab8dc"));
        }
        wrapper.ThrowIfNotEmpty();reader.ThrowIfNotEmpty();
        if(result==null&&requireToken||result!=null&&expected==Ntlm&&!result.AsSpan().StartsWith("NTLMSSP\0"u8))
            throw new IOException(I18n.Diagnostic("SMB server did not provide a suitable authentication message.", "b0cdb3714742"));
        return result;
    }
    internal static byte[] ServerOffer(string mechanism=Ntlm)
    {
        var writer=new AsnWriter(AsnEncodingRules.DER);
        using(writer.PushSequence(new Asn1Tag(TagClass.Application,0,true)))
        {
            writer.WriteObjectIdentifier("1.3.6.1.5.5.2");
            using(writer.PushSequence(Context(0)))
            using(writer.PushSequence())
            using(writer.PushSequence(Context(0)))
            using(writer.PushSequence())writer.WriteObjectIdentifier(mechanism);
        }
        return writer.Encode();
    }
    internal static byte[] ServerResponse(byte[]? token,bool complete,bool selectMechanism,string mechanism=Ntlm)
    {
        var writer=new AsnWriter(AsnEncodingRules.DER);
        using(writer.PushSequence(Context(1)))
        using(writer.PushSequence())
        {
            using(writer.PushSequence(Context(0)))writer.WriteEnumeratedValue(complete?NegotiationState.Completed:NegotiationState.Incomplete);
            if(selectMechanism)using(writer.PushSequence(Context(1)))writer.WriteObjectIdentifier(mechanism);
            if(token!=null)using(writer.PushSequence(Context(2)))writer.WriteOctetString(token);
        }
        return writer.Encode();
    }
    internal static byte[]? ClientToken(byte[] data,bool initial,out bool raw,string mechanism=Ntlm)
    {
        raw=data.AsSpan().StartsWith("NTLMSSP\0"u8);
        if(raw)
        {
            if(mechanism!=Ntlm)throw new IOException(I18n.Diagnostic("The release requires Kerberos.", "ccf631a5106d"));
            return data;
        }
        try
        {
            var reader=new AsnReader(data,AsnEncodingRules.BER);
            var application=new Asn1Tag(TagClass.Application,0,true);
            if(reader.PeekTag()==application)
            {
                var wrapper=reader.ReadSequence(application);reader.ThrowIfNotEmpty();reader=wrapper;
                if(reader.ReadObjectIdentifier()!="1.3.6.1.5.5.2")throw new IOException(I18n.Diagnostic("SMB requires SPNEGO.", "404fe9335f5a"));
            }
            if(!initial||reader.PeekTag()==Context(1))return MechanismResponse(reader.ReadEncodedValue().ToArray(),mechanism,true);
            var choice=reader.ReadSequence(Context(0));reader.ThrowIfNotEmpty();var sequence=choice.ReadSequence();choice.ThrowIfNotEmpty();
            var mechanisms=new List<string>();byte[]? token=null;
            while(sequence.HasData)
            {
                var tag=sequence.PeekTag();
                if(tag==Context(0))
                {
                    var list=sequence.ReadSequence(tag);var values=list.ReadSequence();list.ThrowIfNotEmpty();
                    while(values.HasData)
                    {
                        if(mechanisms.Count>=16)throw new IOException(I18n.Diagnostic("Too many SMB login mechanisms.", "dd98aca90ebe"));
                        mechanisms.Add(values.ReadObjectIdentifier());
                    }
                }
                else if(tag==Context(2))
                {
                    if(token!=null)throw new IOException(I18n.Diagnostic("Double SMB login token.", "6c8f32d032ca"));
                    var value=sequence.ReadSequence(tag);token=value.ReadOctetString();value.ThrowIfNotEmpty();
                }
                else if(tag==Context(1)||tag==Context(3))_=sequence.ReadEncodedValue();
                else throw new IOException(I18n.Diagnostic("Invalid SMB-SPNEGO token.", "c3c35343039f"));
            }
            if(!mechanisms.Contains(mechanism))throw new IOException("The SMB counterpart does not offer the configured registration.");
            return token!=null&&mechanisms.FirstOrDefault()==mechanism?token:null;
        }
        catch(AsnContentException error){throw new IOException(I18n.Diagnostic("Invalid SMB-SPNEGO application.", "8854ec763a5b"),error);}
    }
    private enum NegotiationState{Completed=0,Incomplete=1,Rejected=2,RequestMic=3}
}
