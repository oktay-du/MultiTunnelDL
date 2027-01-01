using System.Buffers;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Principal;

namespace MultiTunnelDL.Core;

internal sealed record RpcGssOptions(string Security,string Server,string? User,string? Domain,string? Password,bool AllowWindowsAuthentication)
{
    public override string ToString()=>Security+" · "+Server;
    internal uint Service=>Security switch{"krb5"=>1U,"krb5i"=>2U,"krb5p"=>3U,_=>throw new FormatException(I18n.Diagnostic("Unknown NFS Kerberos protection mode.", "31b8d779c040"))};
    internal uint PseudoFlavor=>Service+390002;
    internal static bool IsKerberos(string? security)=>security is "krb5" or "krb5i" or "krb5p";
    internal static string ServerName(string? server)
    {
        string value=server?.Trim().TrimEnd('.')??"";
        if(value.Length is <1 or >253||Uri.CheckHostName(value)!=UriHostNameType.Dns||value.Any(char.IsControl)||
            value.Split('.').Any(part=>part.Length is <1 or >63||!part.All(character=>char.IsAsciiLetterOrDigit(character)||character=='-')))
            throw new FormatException(I18n.Diagnostic("Provide the NFS Kerberos server name of the service principle nfs/hostname.", "9b3abbf6cea6"));
        return value.ToLowerInvariant();
    }
}

// RFC 2203 RPCSEC_GSS version 1. The Kerberos mechanism is supplied by
// the operating system; this class owns the RPC credentials, verifier,
// per-call sequence and the integrity/privacy payload framing.
internal sealed class RpcGssClient:IDisposable
{
    private const uint Flavor=6,Init=1,ContinueInit=2,Data=0,DestroyProc=3,MaxSequence=0x80000000;
    private readonly NegotiateAuthentication authentication;
    private readonly uint program,version,service;
    private byte[] handle=[];
    private uint sequence;
    private RpcGssClient(NegotiateAuthentication authentication,uint program,uint version,uint service)
    {this.authentication=authentication;this.program=program;this.version=version;this.service=service;}
    private byte[] Credential(uint operation,uint number,uint protection)=>new XdrWriter().UInt(1).UInt(operation).UInt(number).UInt(protection).Opaque(handle).Bytes();
    private byte[] Mic(ReadOnlySpan<byte> data)
    {
        var output=new ArrayBufferWriter<byte>();
        authentication.ComputeIntegrityCheck(data,output);
        if(output.WrittenCount is <1 or >400)throw new IOException(I18n.Diagnostic("Invalid RPCSEC_GSS integrity statement.", "3448f8c1a412"));
        return output.WrittenSpan.ToArray();
    }
    private void Verify(ReadOnlySpan<byte> data,byte[] signature)
    {
        if(signature.Length is <1 or >400||!authentication.VerifyIntegrityCheck(data,signature))
            throw new IOException(I18n.Diagnostic("The RPCSEC_GSS integrity statement is not correct.", "da8ac8082791"));
    }
    private static byte[] Number(uint number)=>new XdrWriter().UInt(number).Bytes();
    internal static async Task<RpcGssClient> Establish(RpcGssOptions options,uint program,uint version,Func<uint> nextId,
        Func<uint,byte[],CancellationToken,Task<OncRpc.Reply>> exchange,Func<bool> allowed,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("NFS-Kerberos application");
        if(!options.AllowWindowsAuthentication||!allowed())throw new IOException(I18n.Diagnostic("The Windows Kerberos login was not released.", "209493cc9cc9"));
        string server=RpcGssOptions.ServerName(options.Server);
        NetworkCredential credential=string.IsNullOrWhiteSpace(options.User)?CredentialCache.DefaultNetworkCredentials:
            new NetworkCredential(options.User,options.Password??"",options.Domain??"");
        var authentication=new NegotiateAuthentication(new NegotiateAuthenticationClientOptions
        {
            Package="Kerberos",TargetName="nfs/"+server,Credential=credential,RequireMutualAuthentication=true,
            RequiredProtectionLevel=options.Service==3?ProtectionLevel.EncryptAndSign:ProtectionLevel.Sign,
            AllowedImpersonationLevel=TokenImpersonationLevel.Identification
        });
        var context=new RpcGssClient(authentication,program,version,options.Service);
        byte[] outgoing=[];
        try
        {
            outgoing=authentication.GetOutgoingBlob(ReadOnlySpan<byte>.Empty,out var clientStatus)??[];
            for(int step=0;step<8;step++)
            {
                token.ThrowIfCancellationRequested();if(!allowed())throw new IOException(I18n.Diagnostic("The Kerberos application was revoked.", "6cdc2c98d812"));
                if(clientStatus is not (NegotiateAuthenticationStatusCode.Completed or NegotiateAuthenticationStatusCode.ContinueNeeded)||
                    outgoing.Length is <1 or >512*1024)throw new AuthenticationException(I18n.Diagnostic("Kerberos was unable to authenticate the NCCR service principle.", "42f6023ab773"));
                uint id=nextId();
                var packet=OncRpc.Header(id,program,version,0).UInt(Flavor).Opaque(context.Credential(step==0?Init:ContinueInit,0,1))
                    .UInt(0).Opaque([]).Opaque(outgoing).Bytes();
                var reply=await exchange(id,packet,token).ConfigureAwait(false);
                CryptographicOperations.ZeroMemory(outgoing);outgoing=[];
                if(reply.Status!=0)throw new IOException(I18n.Diagnostic("RPCSEC_GSS context structure was rejected.", "c54c1691527b"));
                var body=reply.Body;byte[] handle=body.Opaque(380);uint major=body.UInt();_=body.UInt();
                uint window=body.UInt();byte[] incoming=body.Opaque(512*1024);
                try
                {
                    if(body.Remaining!=0||major is not (0U or 1U)||handle.Length==0||
                        context.handle.Length>0&&!context.handle.AsSpan().SequenceEqual(handle))
                        throw new AuthenticationException(I18n.Diagnostic("NFS counterpart has not confirmed a valid Kerberos context.", "00971207226a"));
                    context.handle=handle;
                    if(clientStatus==NegotiateAuthenticationStatusCode.ContinueNeeded)
                        outgoing=authentication.GetOutgoingBlob(incoming,out clientStatus)??[];
                    else if(incoming.Length!=0)throw new AuthenticationException(I18n.Diagnostic("Unexpected Kerberos negotiation step.", "3addf3410451"));
                    if(major==1)
                    {
                        if(reply.Flavor!=0||reply.Verifier.Length!=0||outgoing.Length==0)
                            throw new AuthenticationException(I18n.Diagnostic("Invalid continued RPCSEC_GSS contextual structure.", "6b9ba1a3c31f"));
                        continue;
                    }
                    if(reply.Flavor!=Flavor||window==0||clientStatus!=NegotiateAuthenticationStatusCode.Completed||
                        outgoing.Length!=0||!authentication.IsAuthenticated||!authentication.IsMutuallyAuthenticated||
                        !authentication.Package.Equals("Kerberos",StringComparison.OrdinalIgnoreCase)||
                        !authentication.IsSigned||options.Service==3&&!authentication.IsEncrypted)
                        throw new AuthenticationException(I18n.Diagnostic("NFS-Kerberos protection and mutual registration could not be negotiated.", "6117bcd363fe"));
                    context.Verify(Number(window),reply.Verifier);
                    return context;
                }
                finally{CryptographicOperations.ZeroMemory(incoming);}
            }
            throw new AuthenticationException(I18n.Diagnostic("RPCSEC_GSS negotiation requires too many steps.", "478291b1b8c7"));
        }
        catch{context.Dispose();throw;}
        finally{CryptographicOperations.ZeroMemory(outgoing);}
    }
    internal Task<XdrReader> Call(uint id,uint program,uint version,uint procedure,XdrWriter args,
        Func<uint,byte[],CancellationToken,Task<OncRpc.Reply>> exchange,CancellationToken token)
    {
        if(program!=this.program||version!=this.version)throw new IOException(I18n.Diagnostic("RPCSEC_GSS context belongs to another service.", "206cb5a050f9"));
        return Invoke(id,program,version,procedure,Data,args.Bytes(),exchange,token);
    }
    private async Task<XdrReader> Invoke(uint id,uint program,uint version,uint procedure,uint operation,byte[] args,
        Func<uint,byte[],CancellationToken,Task<OncRpc.Reply>> exchange,CancellationToken token)
    {
        if(sequence>=MaxSequence-1)throw new IOException(I18n.Diagnostic("RPCSEC_GSS sequence is exhausted; reopen the connection.", "82ebfb03f3d1"));
        uint number=++sequence;
        var message=OncRpc.Header(id,program,version,procedure).UInt(Flavor).Opaque(Credential(operation,number,service));
        byte[] verifier=Mic(message.Bytes());
        message.UInt(Flavor).Opaque(verifier);
        if(service==1)message.Raw(args);
        else
        {
            byte[] body=new XdrWriter().UInt(number).Raw(args).Bytes();
            try
            {
                if(service==2)message.Opaque(body).Opaque(Mic(body));
                else
                {
                    var wrapped=new ArrayBufferWriter<byte>();
                    if(authentication.Wrap(body,wrapped,true,out bool encrypted)!=NegotiateAuthenticationStatusCode.Completed||!encrypted)
                        throw new IOException(I18n.Diagnostic("RPCSEC_GSS could not encrypt the NFS request.", "aeac26d1ae8d"));
                    message.Opaque(wrapped.WrittenSpan);
                }
            }
            finally{CryptographicOperations.ZeroMemory(body);}
        }
        var reply=await exchange(id,message.Bytes(),token).ConfigureAwait(false);
        if(reply.Flavor!=Flavor)throw new IOException(I18n.Diagnostic("RPCSEC_GSS response does not contain a Kerberos detection.", "9e1182a5c2ac"));
        Verify(Number(number),reply.Verifier);
        if(reply.Status!=0)throw new OncRpcStatusException(reply.Status);
        if(service==1)return reply.Body;
        byte[] decoded;
        if(service==2)
        {
            decoded=reply.Body.Opaque(OncRpc.Maximum);
            Verify(decoded,reply.Body.Opaque(400));
        }
        else
        {
            var output=new ArrayBufferWriter<byte>();
            if(authentication.Unwrap(reply.Body.Opaque(OncRpc.Maximum),output,out bool encrypted)!=NegotiateAuthenticationStatusCode.Completed||!encrypted)
                throw new IOException(I18n.Diagnostic("RPCSEC_GSS could not decrypt the NFS response.", "0857934aad2f"));
            decoded=output.WrittenSpan.ToArray();
        }
        if(reply.Body.Remaining!=0)throw new IOException(I18n.Diagnostic("RPCSEC_GSS response contains additional data.", "8b3aa0dc4c93"));
        var content=new XdrReader(decoded);
        if(content.UInt()!=number)throw new IOException(I18n.Diagnostic("RPCSEC_GSS response sequence is not correct.", "301958b33786"));
        return content;
    }
    internal async Task Destroy(uint id,Func<uint,byte[],CancellationToken,Task<OncRpc.Reply>> exchange,CancellationToken token)
    {
        var result=await Invoke(id,program,version,0,DestroyProc,[],exchange,token).ConfigureAwait(false);
        if(result.Remaining!=0)throw new IOException(I18n.Diagnostic("Invalid RPCSEC_GSS log-out.", "15ec301d27f1"));
    }
    public void Dispose(){authentication.Dispose();CryptographicOperations.ZeroMemory(handle);}
}
