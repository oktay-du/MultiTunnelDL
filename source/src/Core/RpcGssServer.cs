using System.Buffers;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Principal;

namespace MultiTunnelDL.Core;

public sealed record NfsKerberosAccess(string Security,string Server,string Principal,bool AllowWindowsAuthentication=false)
{
    internal uint Service=>Security switch{"krb5"=>1U,"krb5i"=>2U,"krb5p"=>3U,_=>throw new FormatException(I18n.Diagnostic("Unknown Kerberos protection mode.", "3b358a82770e"))};
    internal uint PseudoFlavor=>Service+390002;
    internal NfsKerberosAccess Validate()
    {
        string principal=(Principal??"").Trim();
        if(!AllowWindowsAuthentication||!RpcGssOptions.IsKerberos(Security)||principal.Length is <3 or >256||
            (principal.IndexOf('@')<1&&principal.IndexOf('\\')<1)||principal.Any(c=>char.IsControl(c)||char.IsWhiteSpace(c)))
            throw new FormatException(I18n.Diagnostic("Kerberos protection, allowed Windows domain identity and confirm Windows login.", "9bd7180a8687"));
        return new(Security,RpcGssOptions.ServerName(Server),principal,true);
    }
}

// RPCSEC_GSS v1 for a single approved NFS TCP connection. Every file
// operation is authenticated before the normal NFS dispatcher sees it.
internal sealed class RpcGssServer:IDisposable
{
    private const uint Flavor=6,Window=64,MaxSequence=0x80000000;
    private sealed record Credential(uint Operation,uint Sequence,uint Service,byte[] Handle);
    private sealed class Context(NegotiateAuthentication authentication):IDisposable
    {
        internal readonly NegotiateAuthentication Authentication=authentication;
        internal readonly byte[] Handle=RandomNumberGenerator.GetBytes(32);
        internal readonly HashSet<uint> Seen=[];
        internal uint High;
        internal int Rounds;
        internal bool Complete;
        internal long Last=Environment.TickCount64;
        internal bool Admit(uint value)
        {
            if(value==0||value>=MaxSequence||value<=High&&High-value>=Window||!Seen.Add(value))return false;
            High=Math.Max(High,value);
            Seen.RemoveWhere(number=>number<=High&&High-number>=Window);
            return true;
        }
        public void Dispose(){Authentication.Dispose();CryptographicOperations.ZeroMemory(Handle);Seen.Clear();}
    }
    private readonly NfsKerberosAccess options;
    private readonly uint version;
    private readonly RpcIdentity identity;
    private readonly Dictionary<string,Context> contexts=new(StringComparer.Ordinal);
    internal RpcGssServer(NfsKerberosAccess options,uint version,RpcIdentity identity)
    {this.options=options;this.version=version;this.identity=identity;}
    internal static bool IsGss(byte[] packet)=>packet.Length>=28&&System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(24))==Flavor;
    private static byte[] Mic(Context context,ReadOnlySpan<byte> data)
    {
        var output=new ArrayBufferWriter<byte>();
        context.Authentication.ComputeIntegrityCheck(data,output);
        if(output.WrittenCount is <1 or >400)throw new AuthenticationException(I18n.Diagnostic("Invalid RPCSEC_GSS integrity statement.", "3448f8c1a412"));
        return output.WrittenSpan.ToArray();
    }
    private static bool Verify(Context context,ReadOnlySpan<byte> data,byte[] verifier)
        =>verifier.Length is >0 and <=400&&context.Authentication.VerifyIntegrityCheck(data,verifier);
    private static byte[] Number(uint value)=>new XdrWriter().UInt(value).Bytes();
    private static XdrWriter Reply(uint xid,byte[]? verifier,uint status=0)=>
        new XdrWriter().UInt(xid).UInt(1).UInt(0).UInt(verifier==null?0U:Flavor).Opaque(verifier??[]).UInt(status);
    private void Prune()
    {
        long now=Environment.TickCount64;
        foreach(string key in contexts.Where(item=>now-item.Value.Last>(item.Value.Complete?300_000:30_000)).Select(item=>item.Key).ToArray())
        {contexts[key].Dispose();contexts.Remove(key);}
    }
    private byte[] Initialize(uint xid,Credential credential,XdrReader reader)
    {
        if(credential.Sequence!=0||credential.Service!=1)return OncRpcServer.Denied(xid,2);
        if(reader.UInt()!=0||reader.Opaque(400).Length!=0)return OncRpcServer.Denied(xid,3);
        byte[] token=reader.Opaque(512*1024);OncRpcServer.End(reader);
        Context? context=null;
        try
        {
            if(credential.Operation==1)
            {
                if(credential.Handle.Length!=0||contexts.Count>=4)return OncRpcServer.Denied(xid,2);
                context=new(new NegotiateAuthentication(new NegotiateAuthenticationServerOptions
                {
                    Package="Kerberos",Credential=CredentialCache.DefaultNetworkCredentials,
                    RequiredProtectionLevel=options.Service==3?ProtectionLevel.EncryptAndSign:ProtectionLevel.Sign,
                    RequiredImpersonationLevel=TokenImpersonationLevel.Identification
                }));
                contexts.Add(Convert.ToHexString(context.Handle),context);
            }
            else if(!contexts.TryGetValue(Convert.ToHexString(credential.Handle),out context)||context.Complete)
                return OncRpcServer.Denied(xid,2);
            if(++context.Rounds>8||token.Length==0)throw new AuthenticationException(I18n.Diagnostic("Too many Kerberos negotiating steps.", "25a3c8399de6"));
            byte[] outgoing=context.Authentication.GetOutgoingBlob(token,out var status)??[];
            try
            {
                if(status is not (NegotiateAuthenticationStatusCode.Completed or NegotiateAuthenticationStatusCode.ContinueNeeded)||
                    outgoing.Length>512*1024)throw new AuthenticationException(I18n.Diagnostic("Kerberos application was rejected.", "344a8ab21924"));
                context.Complete=status==NegotiateAuthenticationStatusCode.Completed;
                if(context.Complete)
                {
                    var auth=context.Authentication;
                    string target="nfs/"+options.Server;
                    if(!auth.IsAuthenticated||!auth.IsMutuallyAuthenticated||!auth.IsSigned||options.Service==3&&!auth.IsEncrypted||
                        !auth.Package.Equals("Kerberos",StringComparison.OrdinalIgnoreCase)||
                        !string.Equals(auth.RemoteIdentity.Name,options.Principal,StringComparison.OrdinalIgnoreCase)||
                        !(string.Equals(auth.TargetName,target,StringComparison.OrdinalIgnoreCase)||
                            auth.TargetName?.StartsWith(target+"@",StringComparison.OrdinalIgnoreCase)==true))
                        throw new AuthenticationException(I18n.Diagnostic("NFS Kerberos service or user does not match the release.", "e8bf2464bcd3"));
                }
                context.Last=Environment.TickCount64;
                return Reply(xid,context.Complete?Mic(context,Number(Window)):null)
                    .Opaque(context.Handle).UInt(context.Complete?0U:1U).UInt(0).UInt(Window).Opaque(outgoing).Bytes();
            }
            finally{CryptographicOperations.ZeroMemory(outgoing);}
        }
        catch(Exception error)when(error is AuthenticationException or IOException or InvalidOperationException or
            PlatformNotSupportedException or System.ComponentModel.Win32Exception)
        {
            if(context!=null){contexts.Remove(Convert.ToHexString(context.Handle));context.Dispose();}
            return Reply(xid,null).Opaque([]).UInt(13U<<16).UInt(0).UInt(0).Opaque([]).Bytes();
        }
        finally{CryptographicOperations.ZeroMemory(token);}
    }
    internal async Task<byte[]?> Handle(byte[] packet,Func<OncRpcServer.Call,Task<byte[]>> dispatch,CancellationToken token)
    {
        Prune();
        var reader=new XdrReader(packet);
        uint xid=reader.UInt();
        if(reader.UInt()!=0||reader.UInt()!=2)throw new IOException(I18n.Diagnostic("Invalid RPCSEC_GSS request.", "6ac3d439e072"));
        uint program=reader.UInt(),requestVersion=reader.UInt(),procedure=reader.UInt();
        if(program!=NfsShareProtocol.Nfs)return OncRpcServer.Error(xid,1);
        if(requestVersion!=version)return OncRpcServer.Error(xid,2,version,version);
        if(reader.UInt()!=Flavor)return OncRpcServer.Denied(xid,2);
        var cred=new XdrReader(reader.Opaque(400));
        if(cred.UInt()!=1)return OncRpcServer.Denied(xid,2);
        var credential=new Credential(cred.UInt(),cred.UInt(),cred.UInt(),cred.Opaque(380));
        OncRpcServer.End(cred);
        if(credential.Operation is 1 or 2)
            return procedure==0?Initialize(xid,credential,reader):OncRpcServer.Denied(xid,2);
        if(credential.Operation is not (0 or 3)||credential.Operation==3&&procedure!=0||
            (credential.Operation==0?credential.Service!=options.Service:credential.Service is <1 or >3)||
            !contexts.TryGetValue(Convert.ToHexString(credential.Handle),out var context)||!context.Complete)
            return OncRpcServer.Denied(xid,14);
        int headerLength=reader.Position;
        if(reader.UInt()!=Flavor||!Verify(context,packet.AsSpan(0,headerLength),reader.Opaque(400)))
            return OncRpcServer.Denied(xid,13);
        if(!context.Admit(credential.Sequence))return null;
        context.Last=Environment.TickCount64;
        token.ThrowIfCancellationRequested();
        byte[] arguments;
        try
        {
            arguments=ReadArguments(context,credential,reader);
        }
        catch(Exception error)when(error is IOException or AuthenticationException or CryptographicException)
        {return Reply(xid,Mic(context,Number(credential.Sequence)),4).Bytes();}
        try
        {
            if(credential.Operation==3)
            {
                if(arguments.Length!=0)return Reply(xid,Mic(context,Number(credential.Sequence)),4).Bytes();
                return Protect(context,credential,OncRpcServer.Accepted(xid,new()));
            }
            byte[] answer=await dispatch(new(xid,program,requestVersion,procedure,identity,new(arguments))).ConfigureAwait(false);
            return Protect(context,credential,answer);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(arguments);
            if(credential.Operation==3){contexts.Remove(Convert.ToHexString(context.Handle));context.Dispose();}
        }
    }
    private static byte[] ReadArguments(Context context,Credential credential,XdrReader reader)
    {
        if(credential.Operation==3&&reader.Remaining==0)return [];
        if(credential.Service==1)return reader.Fixed(reader.Remaining);
        byte[] body;
        if(credential.Service==2)
        {
            body=reader.Opaque(OncRpcServer.Maximum);
            if(!Verify(context,body,reader.Opaque(400)))
            {CryptographicOperations.ZeroMemory(body);throw new AuthenticationException(I18n.Diagnostic("RPCSEC_GSS data verification failed.", "72ba91f9e118"));}
        }
        else
        {
            var output=new ArrayBufferWriter<byte>();
            if(context.Authentication.Unwrap(reader.Opaque(OncRpcServer.Maximum),output,out bool encrypted)!=NegotiateAuthenticationStatusCode.Completed||!encrypted)
                throw new AuthenticationException(I18n.Diagnostic("RPCSEC_GSS data could not be decrypted.", "38d30c7bba24"));
            body=output.WrittenSpan.ToArray();
        }
        try
        {
            OncRpcServer.End(reader);var arguments=new XdrReader(body);
            if(arguments.UInt()!=credential.Sequence)throw new AuthenticationException(I18n.Diagnostic("RPCSEC_GSS sequence is not correct.", "4171bcbaba63"));
            return arguments.Fixed(arguments.Remaining);
        }
        finally{CryptographicOperations.ZeroMemory(body);}
    }
    private static byte[] Protect(Context context,Credential credential,byte[] answer)
    {
        var response=new XdrReader(answer);uint xid=response.UInt();
        if(response.UInt()!=1)throw new IOException(I18n.Diagnostic("Invalid NFS-RPC response.", "b2ff4beb8550"));
        if(response.UInt()!=0)return answer;
        if(response.UInt()!=0||response.Opaque(400).Length!=0)throw new IOException(I18n.Diagnostic("Invalid NFS-RPC response.", "b2ff4beb8550"));
        uint status=response.UInt();
        var result=Reply(xid,Mic(context,Number(credential.Sequence)),status);
        if(status!=0||credential.Service==1)return result.Raw(response.Fixed(response.Remaining)).Bytes();
        byte[] body=new XdrWriter().UInt(credential.Sequence).Raw(response.Fixed(response.Remaining)).Bytes();
        try
        {
            if(credential.Service==2)return result.Opaque(body).Opaque(Mic(context,body)).Bytes();
            var output=new ArrayBufferWriter<byte>();
            if(context.Authentication.Wrap(body,output,true,out bool encrypted)!=NegotiateAuthenticationStatusCode.Completed||!encrypted)
                throw new AuthenticationException(I18n.Diagnostic("NFS-RPC response could not be encrypted.", "468db084911f"));
            return result.Opaque(output.WrittenSpan).Bytes();
        }
        finally{CryptographicOperations.ZeroMemory(body);}
    }
    public void Dispose(){foreach(var context in contexts.Values)context.Dispose();contexts.Clear();}
}
