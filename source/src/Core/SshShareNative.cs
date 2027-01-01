using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace MultiTunnelDL.Core;

internal sealed class SshShareNative
{
    private static readonly string Folder=Path.Combine(AppContext.BaseDirectory,"Protocols","SshShare");
    private static readonly string Binary=Path.Combine(Folder,"MultiTunnelDL.SshShare.dll");
    private static readonly object instanceGate=new();
    private static SshShareNative? instance;
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern nint LoadLibraryExW(string file,nint reserved,uint flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int VersionCall();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate nint KeyCall([Out]byte[] hash);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate nint ImportKeyCall(byte[] pem,[Out]byte[] hash);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate void FreeCall(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate nint OpenCall(nuint socket,nint key,[MarshalAs(UnmanagedType.LPUTF8Str)]string password,
        byte[] peerKey,int length,int scp,int passwordAllowed);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int StepCall(nint handle,[Out]byte[] command,int capacity,out int authenticated);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int ReadCall(nint handle,[Out]byte[] bytes,int length);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int WriteCall(nint handle,byte[] bytes,int length);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate void FinishCall(nint handle,int status);
    private readonly KeyCall createKey;
    private readonly ImportKeyCall? importKey;
    private readonly FreeCall freeKey,close;
    private readonly OpenCall open;
    private readonly StepCall step;
    private readonly ReadCall read;
    private readonly WriteCall write;
    private readonly FinishCall finish;
    internal static SshShareNative Get(){lock(instanceGate)return instance??=new();}
    internal static bool Available()
    {
        if(!OperatingSystem.IsWindows()||!File.Exists(Binary))return false;
        try
        {
            string manifest=Path.Combine(Folder,"sshshare.runtime.json");
            if(!File.Exists(manifest)||new FileInfo(manifest).Length>32768||File.GetAttributes(manifest).HasFlag(FileAttributes.ReparsePoint))return false;
            using var document=JsonDocument.Parse(File.ReadAllBytes(manifest));var root=document.RootElement;
            if(!Version.TryParse(root.GetProperty("version").GetString(),out var version)||version<new Version(0,12,2)||
                root.GetProperty("architecture").GetString()!=RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant())return false;
            var files=root.GetProperty("files").EnumerateArray().ToArray();
            if(files.Length is <1 or >32)return false;bool bridge=false;var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var item in files)
            {
                string name=item.GetProperty("name").GetString()??"";
                if(name.Length is <1 or >128||Path.GetFileName(name)!=name||!name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)||
                    !names.Add(name))return false;
                string file=Path.Combine(Folder,name);
                if(!File.Exists(file)||File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)||new FileInfo(file).Length>67108864)return false;
                using var input=File.OpenRead(file);
                if(!Convert.ToHexStringLower(SHA256.HashData(input)).Equals(item.GetProperty("sha256").GetString(),StringComparison.OrdinalIgnoreCase))return false;
                bridge|=name.Equals(Path.GetFileName(Binary),StringComparison.OrdinalIgnoreCase);
            }
            return bridge;
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException){return false;}
    }
    private SshShareNative()
    {
        if(!Available())throw new IOException(I18n.Diagnostic("Set up SSH release time in the device releases.", "400faa31d38c"));
        nint library=LoadLibraryExW(Binary,0,0x900); // DLL directory and Windows system directory.
        if(library==0)throw new IOException(I18n.Diagnostic("The private SSH release time could not be loaded.", "ced609c8713c"));
        T Bind<T>(string name)where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library,name));
        try
        {
            var version=Bind<VersionCall>("mtdl_ssh_version");
            createKey=Bind<KeyCall>("mtdl_ssh_key");
            if(NativeLibrary.TryGetExport(library,"mtdl_ssh_key_import",out nint import))importKey=Marshal.GetDelegateForFunctionPointer<ImportKeyCall>(import);freeKey=Bind<FreeCall>("mtdl_ssh_key_free");open=Bind<OpenCall>("mtdl_ssh_open");
            step=Bind<StepCall>("mtdl_ssh_step");read=Bind<ReadCall>("mtdl_ssh_read");write=Bind<WriteCall>("mtdl_ssh_write");
            finish=Bind<FinishCall>("mtdl_ssh_finish");close=Bind<FreeCall>("mtdl_ssh_close");
            if(version()!=1)throw new IOException(I18n.Diagnostic("The SSH runtime requires a supported security version of libssh.", "8d7ec970d85a"));
        }
        catch{NativeLibrary.Free(library);throw;}
    }
    internal sealed class Key:SafeHandleZeroOrMinusOneIsInvalid
    {
        private readonly FreeCall free;
        internal string Fingerprint{get;}
        private Key(nint value,byte[] hash,FreeCall free):base(true)
        {SetHandle(value);Fingerprint=Convert.ToHexStringLower(hash);this.free=free;}
        internal static Key Create(SshShareNative api)
        {
            byte[] hash=new byte[32];nint key=api.createKey(hash);
            if(key==0)throw new IOException(I18n.Diagnostic("SSH host key could not be generated.", "709bf391e521"));
            return new(key,hash,api.freeKey);
        }
        internal static Key ImportRsa(SshShareNative api,byte[] pem)
        {
            if(api.importKey==null)throw new IOException(I18n.Diagnostic("Update the SSH release time for KDE Connect.", "7cae69c531c3"));
            byte[] hash=new byte[32];nint key=api.importKey(pem,hash);
            if(key==0)throw new IOException(I18n.Diagnostic("The KDE Connect device key could not be opened for SSH.", "c765b3cf1950"));
            return new(key,hash,api.freeKey);
        }
        protected override bool ReleaseHandle(){free(handle);return true;}
    }
    internal sealed class Channel:Stream
    {
        private sealed class SessionHandle:SafeHandleZeroOrMinusOneIsInvalid
        {
            private readonly FreeCall release;
            internal SessionHandle(nint value,FreeCall release):base(true){SetHandle(value);this.release=release;}
            protected override bool ReleaseHandle(){release(handle);return true;}
        }
        private readonly SshShareNative api;
        private readonly SessionHandle session;
        private int disposed;
        internal bool Authenticated{get;private set;}
        internal int Mode{get;private set;}
        internal string Command{get;private set;}="";
        internal Channel(SshShareNative api,Socket socket,Key key,string password,byte[] peerKey,bool scp,bool passwordAllowed)
        {
            this.api=api;bool socketRef=false,keyRef=false;
            try
            {
                socket.SafeHandle.DangerousAddRef(ref socketRef);key.DangerousAddRef(ref keyRef);
                nint handle=api.open((nuint)socket.SafeHandle.DangerousGetHandle(),key.DangerousGetHandle(),password,peerKey,peerKey.Length,scp?1:0,passwordAllowed?1:0);
                if(handle==0)throw new IOException(I18n.Diagnostic("SSH connection setup could not be prepared.", "c4d231c9b9b3"));
                session=new(handle,api.close);
            }
            finally{if(keyRef)key.DangerousRelease();if(socketRef)socket.SafeHandle.DangerousRelease();}
        }
        private nint Handle=>Volatile.Read(ref disposed)==0?session.DangerousGetHandle():throw new ObjectDisposedException(nameof(Channel));
        internal async Task Prepare(CancellationToken token)
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(35));
            var command=new byte[4096];
            while(true)
            {
                deadline.Token.ThrowIfCancellationRequested();
                int result=api.step(Handle,command,command.Length,out int authenticated);
                Authenticated=authenticated!=0;
                if(result<0)throw new IOException(I18n.Diagnostic("SSH application or subsystem was rejected.", "e3da17c17281"));
                if(result>0)
                {
                    Mode=result;
                    if(result==2)
                    {
                        int end=Array.IndexOf(command,(byte)0);if(end<=0)throw new IOException("Invalid SCP Requirement.");
                        Command=new UTF8Encoding(false,true).GetString(command,0,end);
                    }
                    return;
                }
                await Task.Delay(10,deadline.Token).ConfigureAwait(false);
            }
        }
        public override bool CanRead=>true;
        public override bool CanWrite=>true;
        public override bool CanSeek=>false;
        public override long Length=>throw new NotSupportedException();
        public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
        public override void Flush(){}
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
        public override int Read(byte[] buffer,int offset,int count)=>ReadAsync(buffer.AsMemory(offset,count)).AsTask().GetAwaiter().GetResult();
        public override void Write(byte[] buffer,int offset,int count)=>WriteAsync(buffer.AsMemory(offset,count)).AsTask().GetAwaiter().GetResult();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken token=default)
        {
            if(buffer.Length==0)return 0;
            var bytes=new byte[Math.Min(buffer.Length,262144)];
            while(true)
            {
                token.ThrowIfCancellationRequested();
                int count=api.read(Handle,bytes,bytes.Length);
                if(count==-2){await Task.Delay(5,token).ConfigureAwait(false);continue;}
                if(count<0||count>bytes.Length)throw new IOException(I18n.Diagnostic("SSH data channel was interrupted.", "0a93e5a33597"));
                bytes.AsMemory(0,count).CopyTo(buffer);return count;
            }
        }
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,CancellationToken token=default)
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(45));
            int offset=0;
            while(offset<buffer.Length)
            {
                deadline.Token.ThrowIfCancellationRequested();
                byte[] bytes=buffer.Slice(offset,Math.Min(32768,buffer.Length-offset)).ToArray();
                int count=api.write(Handle,bytes,bytes.Length);
                if(count==-2){await Task.Delay(5,deadline.Token).ConfigureAwait(false);continue;}
                if(count<=0||count>bytes.Length)throw new IOException(I18n.Diagnostic("SSH data channel was interrupted.", "0a93e5a33597"));
                offset+=count;deadline.CancelAfter(TimeSpan.FromSeconds(45));
            }
        }
        internal void Finish(bool success){if(Volatile.Read(ref disposed)==0)api.finish(Handle,success?0:1);}
        protected override void Dispose(bool disposing)
        {if(disposing&&Interlocked.Exchange(ref disposed,1)==0)session.Dispose();base.Dispose(disposing);}
    }
}
