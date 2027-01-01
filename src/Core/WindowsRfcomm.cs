using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MultiTunnelDL.Core;

internal interface IPrivatePeerListener:IAsyncDisposable
{
    int Port{get;}
    bool Available{get;}
    Task<Stream> Accept(CancellationToken token);
}

internal sealed class PrivateTcpPeerListener:IPrivatePeerListener
{
    private readonly Socket socket;
    private readonly LocalLink link;
    private readonly IPAddress peer;
    internal PrivateTcpPeerListener(LocalLink link,IPAddress peer,int port)
    {
        OfflineTestGuard.RequireLive("Private equipment connection");
        link.RequireAvailable();this.link=link;this.peer=link.Peer(peer.ToString());
        socket=link.NewSocket(SocketType.Stream,ProtocolType.Tcp);
        try{socket.ExclusiveAddressUse=true;socket.Bind(new IPEndPoint(link.Address,port));socket.Listen(4);}
        catch{socket.Dispose();throw;}
        Port=((IPEndPoint)socket.LocalEndPoint!).Port;
    }
    public int Port{get;}
    public bool Available=>link.Available();
    public async Task<Stream> Accept(CancellationToken token)
        =>new NetworkStream(await AcceptSocket(token).ConfigureAwait(false),true);
    internal async Task<Socket> AcceptSocket(CancellationToken token)
    {
        while(true)
        {
            var connection=await socket.AcceptAsync(token).ConfigureAwait(false);
            if(!link.Available())
            {connection.Dispose();throw new IOException(I18n.Diagnostic("The confirmed receiving adapter was separated.", "8806f6d764ff"));}
            if(connection.LocalEndPoint is IPEndPoint local&&
                local.Address.GetAddressBytes().AsSpan().SequenceEqual(link.Address.GetAddressBytes())&&
                connection.RemoteEndPoint is IPEndPoint endpoint && link.IsPeer(endpoint.Address,peer))
                return connection;
            connection.Dispose();
        }
    }
    public ValueTask DisposeAsync(){socket.Dispose();return ValueTask.CompletedTask;}
}

internal enum RfcommProtocol{QuickShare=1,Cdp=2,Obex=3,ObexFtp=4,QuickShareReconnect=5}
internal sealed class RfcommTransportException(int status):
    IOException($"{I18n.Diagnostic("The selected Bluetooth RFCOMM connection is currently not available (0x)", "cfd300f035ce")}{status:X8})."){}

internal static class WindowsRfcomm
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Open(ulong address,int kind,int authenticated,SafeWaitHandle cancel,out nint result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int AcceptCall(RadioHandle session,int authenticated,SafeWaitHandle cancel,out nint result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ReadCall(RadioHandle session,[Out]byte[] data,int capacity,SafeWaitHandle cancel,out int count);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int WriteCall(RadioHandle session,[In]byte[] data,int count,SafeWaitHandle cancel);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CloseCall(nint session,int listener);
    private sealed class RadioHandle:SafeHandleZeroOrMinusOneIsInvalid
    {
        private readonly bool listener;
        internal RadioHandle(nint value,bool listener):base(true){this.listener=listener;SetHandle(value);}
        protected override bool ReleaseHandle()
        {
            try{return LocalVision.Function<CloseCall>("RfcommShareClose")(handle,listener?1:0)>=0;}
            catch{return false;}
        }
    }
    internal static ulong Address(string? value)
    {
        string compact=(value??"").Replace(":","",StringComparison.Ordinal).Replace("-","",StringComparison.Ordinal);
        if(compact.Length!=12 || !ulong.TryParse(compact,NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out ulong address) ||
            address is 0 or 0xffffffffffffUL)throw new FormatException(I18n.Diagnostic("Provide a unique Bluetooth Classic device address.", "bd42af29a047"));
        return address;
    }
    internal static string Format(ulong address)=>string.Join(':',Enumerable.Range(0,6)
        .Select(index=>((address>>((5-index)*8))&255).ToString("X2",CultureInfo.InvariantCulture)));
    private static void Check(int status,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(status<0)throw new RfcommTransportException(status);
    }
    private static RadioHandle Start(ulong address,RfcommProtocol protocol,bool authenticated,bool listen,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Bluetooth-Classic file connection");
        token.ThrowIfCancellationRequested();nint result=0;
        try
        {
            int status=LocalVision.Function<Open>(listen?"RfcommShareListen":"RfcommShareConnect")(address,(int)protocol,authenticated?1:0,
                token.WaitHandle.SafeWaitHandle,out result);
            Check(status,token);if(result==0)throw new IOException(I18n.Diagnostic("Bluetooth RFCOMM session is missing.", "a49a45c24284"));
            var handle=new RadioHandle(result,listen);result=0;return handle;
        }
        finally
        {
            if(result!=0)LocalVision.Function<CloseCall>("RfcommShareClose")(result,listen?1:0);
        }
    }
    internal static async Task<Stream> Connect(ulong peer,RfcommProtocol protocol,bool authenticated,CancellationToken token)=>
        new RadioStream(await Task.Run(()=>Start(peer,protocol,authenticated,false,token),token).ConfigureAwait(false));
    internal static async Task<IPrivatePeerListener> Listen(ulong peer,RfcommProtocol protocol,bool authenticated,CancellationToken token)=>
        new RadioListener(await Task.Run(()=>Start(peer,protocol,authenticated,true,token),token).ConfigureAwait(false),authenticated);
    private sealed class RadioListener(RadioHandle handle,bool authenticated):IPrivatePeerListener
    {
        private readonly CancellationTokenSource lifetime=new();
        private int disposed;
        public int Port=>0;
        public bool Available=>Volatile.Read(ref disposed)==0 && !handle.IsClosed;
        public async Task<Stream> Accept(CancellationToken token)
        {
            using var operation=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
            var ct=operation.Token;
            return await Task.Run<Stream>(()=>
            {
                nint result=0;
                try
                {
                    int status=LocalVision.Function<AcceptCall>("RfcommShareAccept")(handle,authenticated?1:0,ct.WaitHandle.SafeWaitHandle,out result);
                    Check(status,ct);if(result==0)throw new IOException(I18n.Diagnostic("Bluetooth RFCOMM connection is missing.", "ca1486864224"));
                    var session=new RadioHandle(result,false);result=0;return new RadioStream(session);
                }
                finally{if(result!=0)LocalVision.Function<CloseCall>("RfcommShareClose")(result,0);}
            },ct).ConfigureAwait(false);
        }
        public ValueTask DisposeAsync()
        {
            if(Interlocked.Exchange(ref disposed,1)==0){lifetime.Cancel();handle.Dispose();lifetime.Dispose();}
            return ValueTask.CompletedTask;
        }
    }
    private sealed class RadioStream(RadioHandle handle):Stream
    {
        private readonly CancellationTokenSource lifetime=new();
        private int disposed;
        public override bool CanRead=>Volatile.Read(ref disposed)==0;
        public override bool CanWrite=>CanRead;
        public override bool CanSeek=>false;
        public override long Length=>throw new NotSupportedException();
        public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
        public override void Flush(){}
        public override Task FlushAsync(CancellationToken token){token.ThrowIfCancellationRequested();return Task.CompletedTask;}
        public override int Read(byte[] buffer,int offset,int count)=>ReadAsync(buffer.AsMemory(offset,count)).AsTask().GetAwaiter().GetResult();
        public override void Write(byte[] buffer,int offset,int count)=>WriteAsync(buffer.AsMemory(offset,count)).AsTask().GetAwaiter().GetResult();
        public override Task<int> ReadAsync(byte[] buffer,int offset,int count,CancellationToken token)=>
            ReadAsync(buffer.AsMemory(offset,count),token).AsTask();
        public override Task WriteAsync(byte[] buffer,int offset,int count,CancellationToken token)=>
            WriteAsync(buffer.AsMemory(offset,count),token).AsTask();
        public override async ValueTask<int> ReadAsync(Memory<byte> destination,CancellationToken token=default)
        {
            ObjectDisposedException.ThrowIf(!CanRead,this);if(destination.IsEmpty)return 0;
            using var operation=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);var ct=operation.Token;
            byte[] buffer=new byte[Math.Min(destination.Length,65536)];
            int count=await Task.Run(()=>
            {
                int status=LocalVision.Function<ReadCall>("RfcommShareRead")(handle,buffer,buffer.Length,ct.WaitHandle.SafeWaitHandle,out int bytes);
                Check(status,ct);if(bytes<0 || bytes>buffer.Length)throw new IOException(I18n.Diagnostic("Invalid RFCOMM data length.", "ea3f6d439fb9"));return bytes;
            },ct).ConfigureAwait(false);
            buffer.AsMemory(0,count).CopyTo(destination);return count;
        }
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> source,CancellationToken token=default)
        {
            ObjectDisposedException.ThrowIf(!CanWrite,this);
            using var operation=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);var ct=operation.Token;
            while(!source.IsEmpty)
            {
                byte[] buffer=source[..Math.Min(source.Length,65536)].ToArray();
                await Task.Run(()=>
                {
                    int status=LocalVision.Function<WriteCall>("RfcommShareWrite")(handle,buffer,buffer.Length,ct.WaitHandle.SafeWaitHandle);
                    Check(status,ct);
                },ct).ConfigureAwait(false);
                source=source[buffer.Length..];
            }
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing && Interlocked.Exchange(ref disposed,1)==0){lifetime.Cancel();handle.Dispose();lifetime.Dispose();}
            base.Dispose(disposing);
        }
    }
}
