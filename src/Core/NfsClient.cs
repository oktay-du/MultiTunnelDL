namespace MultiTunnelDL.Core;

internal sealed record NfsProfile(string Id,string Name,string Adapter,string AdapterId,string Peer,int MapperPort,int MountPort,int NfsPort,
    string Export,string Root,uint Uid,uint Gid,uint[] Groups,bool AllowWrite,string Version="3",string? TlsFingerprint=null,bool MutualTls=false,
    string Security="auth-sys",string? KerberosServer=null,string? KerberosUser=null,string? KerberosDomain=null,string? KerberosPassword=null,
    bool AllowWindowsAuthentication=false,NfsLayoutRoute[]? LayoutRoutes=null,bool LayoutWrites=false,string LayoutMode="auto",bool LayoutLoose=false)
{
    internal RpcIdentity Identity=>new(Uid,Gid,Groups);
    internal RpcGssOptions? Kerberos=>RpcGssOptions.IsKerberos(Security)?new(Security,KerberosServer??"",KerberosUser,KerberosDomain,KerberosPassword,AllowWindowsAuthentication):null;
    internal NfsProfileView View=>new(Id,Name,Adapter,AdapterId,Peer,MapperPort,MountPort,NfsPort,Export,Root,Uid,Gid,Groups,AllowWrite,Version??"3",TlsFingerprint,MutualTls,
        Security??"auth-sys",KerberosServer,KerberosUser,KerberosDomain,!string.IsNullOrEmpty(KerberosPassword),AllowWindowsAuthentication,LayoutRoutes??[],LayoutWrites,LayoutMode??"auto",LayoutLoose);
}
public sealed record NfsProfileView(string Id,string Name,string Adapter,string AdapterId,string Peer,int MapperPort,int MountPort,int NfsPort,
    string Export,string Root,uint Uid,uint Gid,uint[] Groups,bool AllowWrite,string Version="3",string? TlsFingerprint=null,bool MutualTls=false,
    string Security="auth-sys",string? KerberosServer=null,string? KerberosUser=null,string? KerberosDomain=null,bool HasKerberosPassword=false,
    bool AllowWindowsAuthentication=false,NfsLayoutRoute[]? LayoutRoutes=null,bool LayoutWrites=false,string LayoutMode="auto",bool LayoutLoose=false);
public sealed record NfsProfileRequest(string Name,string Adapter,string Peer,string Export,string Root="",int MapperPort=111,int MountPort=0,int NfsPort=2049,
    uint Uid=1000,uint Gid=1000,uint[]? Groups=null,bool AllowWrite=false,string? Id=null,string? AdapterId=null,bool Confirm=false,string Version="3",
    string? TlsFingerprint=null,bool MutualTls=false,string Security="auth-sys",string? KerberosServer=null,string? KerberosUser=null,
    string? KerberosDomain=null,string? KerberosPassword=null,bool AllowWindowsAuthentication=false,NfsLayoutRoute[]? LayoutRoutes=null,bool? LayoutWrites=null,string? LayoutMode=null,bool? LayoutLoose=null);
public sealed record NfsProbeRequest(string Adapter,string Peer,int MapperPort=111,string? AdapterId=null,bool Confirm=false,string Version="3",int NfsPort=2049,
    bool Tls=false,string? TlsFingerprint=null,bool MutualTls=false,uint Uid=1000,uint Gid=1000,uint[]? Groups=null,bool TransportOnly=false);
public sealed record NfsProbeResult(int MountPort,int NfsPort,string Version="3",string? TlsFingerprint=null,bool ProtocolVerified=false);
public sealed record NfsForget(string Id,bool Confirm=false);
public sealed record NfsListRequest(string Profile,string? Path=null,bool Confirm=false);
public sealed record NfsEntry(string Path,string Name,bool Directory,long Bytes,DateTimeOffset Modified,ulong FileId=0,ulong Change=0);
public sealed record NfsFileRequest(string Profile,string Path,string? Directory=null,string? Item=null,string? LocalPath=null,long? Bytes=null,
    DateTimeOffset? Modified=null,long MaximumBytes=1073741824,string? Revision=null,bool Confirm=false);
public sealed record NfsFileReview(string Revision,string Profile,string Peer,string Export,string Path,bool Upload,string Name,long? Bytes,
    DateTimeOffset? Modified,long MaximumBytes,string Version="3",bool Tls=false,bool MutualTls=false,string Security="auth-sys",bool LayoutWrites=false);
public sealed record NfsFileStatus(string? Id=null,string State="idle",string? Profile=null,string? Name=null,bool Upload=false,
    long Bytes=0,long? Total=null,string? Issue=null,string? Security=null,NfsLayoutStatus? Layout=null,bool Tree=false,
    int FilesCompleted=0,int TotalFiles=0,string? CurrentFile=null,string? Staging=null);
public sealed record NfsStop(string Id,bool Confirm=false);
public sealed record NfsReceipt(string Id,string Direction,string Peer,string Export,DateTimeOffset Started,DateTimeOffset Finished,
    string State,LocalSendFileResult? File,string? Issue=null,string? Security=null,NfsLayoutStatus? Layout=null,
    LocalSendFileResult[]? Files=null,string? TreeTarget=null,string? Staging=null);
public sealed record NfsLayoutRoute(string Adapter,string Peer,string TlsFingerprint,int Port=2049,string? AdapterId=null,string? KerberosServer=null);
public sealed record NfsLayoutIo(long Requests,long Completed,long Failed,long ReadBytes,long WrittenBytes,double BusyMilliseconds,double CompletionMilliseconds);
public sealed record NfsLayoutSource(string Adapter,string Peer,int Port,long Bytes,NfsLayoutIo? Io=null);
public sealed record NfsLayoutStatus(string State="metadata-server",NfsLayoutSource[]? Sources=null,string? Issue=null);
internal sealed record NfsLayoutOptions(NfsLayoutRoute[] Routes,RpcIdentity Identity,NfsTlsIdentity? TlsIdentity,RpcGssOptions? Kerberos,
    Action<NfsLayoutStatus>? Report,bool Write=false,string Mode="auto",bool Loose=false);

internal static class NfsClient
{
    internal static string Export(string value)
    {
        if(value=="/")return "/";
        if(string.IsNullOrEmpty(value)||!value.StartsWith('/')||value.StartsWith("//",StringComparison.Ordinal)||value.Contains('\\'))
            throw new FormatException(I18n.Diagnostic("Specify an absolute NFS export path.", "843f6e7cc1a2"));
        return "/"+LocalSendProtocol.RelativeName(value[1..].TrimEnd('/'));
    }
    internal static string Resource(NfsProfile profile,string? value)
    {
        string path=SmbClient.PathName(value),root=profile.Root;
        if(root.Length>0&&path!=root&&!path.StartsWith(root+"/",StringComparison.Ordinal))
            throw new FormatException(I18n.Diagnostic("NFS resource is outside the stored root folder.", "b3523843b3fb"));
        return path;
    }
}
