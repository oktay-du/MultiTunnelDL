using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace MultiTunnelDL.Core;

internal interface IAwdlRadio:IDisposable
{
    int Channel{get;}
    int Width{get;}
    Task<AwdlRadioSample> Receive(CancellationToken token);
    Task Tune(byte channel,CancellationToken token);
    Task Transmit(byte[] bytes,CancellationToken token);
}
internal sealed record AwdlRadioSample(byte[] Frame,long CapturedUs);

// Radio backend protocol v3 (NekoDrop radiocommon/radio_link.h).
// This client is used only with a specifically reviewed local radio process.
internal sealed class AwdlRadioPipe:IAwdlRadio
{
    private const string PipeName="winawdl-radio";
    private const int MaximumFrame=16384;
    private readonly NamedPipeClientStream pipe;
    public int Channel{get;private set;}
    public int Width{get;private set;}
    private AwdlRadioPipe(NamedPipeClientStream pipe)=>this.pipe=pipe;

    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint processId);

    internal static async Task<AwdlRadioPipe> Connect(Process radio,AwdlMac address,byte[] channels,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("AWDL-Rohfunk");
        // Keep the process handle open so the reviewed process identity
        // cannot be confused with a recycled process ID.
        _=radio.SafeHandle;
        if(radio.HasExited)throw new IOException(I18n.Diagnostic("The selected radio process was terminated.", "d8be3fefacc4"));
        var stream=new NamedPipeClientStream(".",PipeName,PipeDirection.InOut,PipeOptions.Asynchronous,
            TokenImpersonationLevel.Identification);
        try
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(12));
            await stream.ConnectAsync(deadline.Token).ConfigureAwait(false);
            if(!GetNamedPipeServerProcessId(stream.SafePipeHandle,out uint server)||server!=(uint)radio.Id||
                radio.HasExited||!NativeAwdlProvider.TrustedOwner(stream.SafePipeHandle))
                throw new IOException(I18n.Diagnostic("The raw radio service is not part of the selected local process.", "97db8dc5ef68"));
            var result=new AwdlRadioPipe(stream);
            var hello=await result.Read(deadline.Token).ConfigureAwait(false);
            if(hello.Type!=1||hello.Bytes.Length!=8||BinaryPrimitives.ReadUInt32LittleEndian(hello.Bytes)!=3)
                throw new IOException(I18n.Diagnostic("The radio service uses a different raw radio protocol.", "3bd18a63b758"));
            result.Channel=hello.Bytes[4];result.Width=hello.Bytes[5];
            if(result.Width!=20||!channels.Contains((byte)result.Channel))
                throw new IOException(I18n.Diagnostic("Start the dedicated radio service in 20 MHz mode with a selected channel.", "016ec4feaf1e"));
            await result.Send(6,address.Bytes(),deadline.Token).ConfigureAwait(false);
            await result.Send(5,AwdlMac.Bssid.Bytes(),deadline.Token).ConfigureAwait(false);
            return result;
        }
        catch{stream.Dispose();throw;}
    }
    private async Task<(ushort Type,byte[] Bytes)> Read(CancellationToken token)
    {
        var header=new byte[8];
        await pipe.ReadExactlyAsync(header,token).ConfigureAwait(false);
        ushort type=BinaryPrimitives.ReadUInt16LittleEndian(header);
        uint size=BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
        if(header[2]!=0||header[3]!=0||size>MaximumFrame)
            throw new IOException(I18n.Diagnostic("Invalid framework from AWDL radio service.", "8eff617db652"));
        var bytes=new byte[(int)size];
        await pipe.ReadExactlyAsync(bytes,token).ConfigureAwait(false);
        return(type,bytes);
    }
    public async Task<AwdlRadioSample> Receive(CancellationToken token)
    {
        var packet=await Read(token).ConfigureAwait(false);
        if(packet.Type!=2||packet.Bytes.Length<32)throw new IOException(I18n.Diagnostic("Unexpected message from AWDL radio service.", "25c10c445fde"));
        return new(packet.Bytes,AwdlTime.Now());
    }
    // All writes are serialized by the session scheduler.
    private async Task Send(ushort type,byte[] bytes,CancellationToken token)
    {
        if(bytes.Length>MaximumFrame)throw new FormatException(I18n.Diagnostic("AWDL frame is too large.", "cd8e8a7785ce"));
        var message=new byte[8+bytes.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(message,type);
        BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(4),(uint)bytes.Length);
        bytes.CopyTo(message,8);
        await pipe.WriteAsync(message,token).ConfigureAwait(false);
    }
    public async Task Tune(byte channel,CancellationToken token)
    {
        if(channel==Channel)return;
        await Send(4,[channel],token).ConfigureAwait(false);Channel=channel;
    }
    public Task Transmit(byte[] bytes,CancellationToken token)=>Send(3,bytes,token);
    public void Dispose()=>pipe.Dispose();
}
