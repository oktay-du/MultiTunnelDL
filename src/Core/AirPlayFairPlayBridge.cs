using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal sealed class AirPlayFairPlayMediaKeys(byte[] raw,byte[] wrapped,byte[] iv):IDisposable
{
    internal byte[] Raw{get;}=raw;
    internal byte[] Wrapped{get;}=wrapped;
    internal byte[] Iv{get;}=iv;
    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(Raw);
        CryptographicOperations.ZeroMemory(Wrapped);
        CryptographicOperations.ZeroMemory(Iv);
    }
}

// The dedicated component keeps the local and remote SAP state across the
// two requests. No transport, discovery or capture code runs in this helper.
internal static class AirPlayFairPlayBridge
{
    internal const string ExecutableName="MultiTunnelDL.FairPlay.exe";
    internal static bool SupportsWrapping(AirPlaySapBinding? binding)=>binding!=null&&
        Path.GetFileName(binding.Executable).Equals(ExecutableName,StringComparison.OrdinalIgnoreCase);

    internal static async Task<AirPlayFairPlayMediaKeys> Authenticate(AirPlaySapBinding binding,
        AirPlayHapTransport control,string session,Func<bool> allowed,CancellationToken token)
    {
        if(!SupportsWrapping(binding)||!allowed()||!control.SecureChannel)
            throw new IOException(I18n.Diagnostic("The FairPlay key component requires a confirmed encrypted device connection.", "07b9a46b40c3"));
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var ct=deadline.Token;
        using var inputFile=LocalShareFiles.Open(binding.Executable,true);
        if(!Convert.ToHexString(SHA256.HashData(inputFile)).Equals(binding.Sha256,StringComparison.OrdinalIgnoreCase))
            throw new IOException(I18n.Diagnostic("The FairPlay component has been changed.", "e523304a24e5"));
        var start=new ProcessStartInfo(binding.Executable)
        {
            WorkingDirectory=Path.GetDirectoryName(binding.Executable)!,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true
        };
        start.ArgumentList.Add("session");
        using var job=ManagedHelperProcess.CreateJob();
        using var process=ManagedHelperProcess.Start(start,"FairPlay key component could not be started.",job);
        var diagnostics=Torrent.ReadBounded(process.StandardError.BaseStream,4096,ct);
        var input=process.StandardInput.BaseStream;
        var output=process.StandardOutput.BaseStream;
        byte[]? first=null,challenge=null,answer=null,ack=null,raw=null,wrapped=null,iv=null;
        try
        {
            first=await Read(output,1,16,ct).ConfigureAwait(false);
            AirPlayFairPlaySender.ValidateRecord(first,1,16);
            if(!allowed())throw new OperationCanceledException(I18n.Diagnostic("The AirPlay release has been revoked.", "3586bee9a036"));
            challenge=await control.FairPlay(first,session,ct).ConfigureAwait(false);
            AirPlayFairPlaySender.ValidateRecord(challenge,2,142);
            if(challenge[12]!=2||challenge[13]!=3)throw new IOException(I18n.Diagnostic("Unknown FairPlay Transmitter Mode.", "0f2f35ba8b40"));
            await Write(input,2,challenge,ct).ConfigureAwait(false);
            answer=await Read(output,3,164,ct).ConfigureAwait(false);
            AirPlayFairPlaySender.ValidateRecord(answer,3,164);
            if(answer[12]!=3||!allowed())throw new IOException(I18n.Diagnostic("FairPlay registration has been interrupted.", "cbd7590f870a"));
            ack=await control.FairPlay(answer,session,ct).ConfigureAwait(false);
            AirPlayFairPlaySender.ValidateRecord(ack,4,32);
            if(!CryptographicOperations.FixedTimeEquals(ack.AsSpan(12),answer.AsSpan(144)))
                throw new CryptographicException(I18n.Diagnostic("The FairPlay receiver did not confirm the sent response.", "76b8863f4658"));
            await Write(input,4,ack,ct).ConfigureAwait(false);
            raw=RandomNumberGenerator.GetBytes(16);
            iv=RandomNumberGenerator.GetBytes(16);
            await Write(input,5,raw,ct).ConfigureAwait(false);
            process.StandardInput.Close();
            wrapped=await Read(output,6,72,ct).ConfigureAwait(false);
            byte[] extra=new byte[1];
            if(await output.ReadAsync(extra,ct).ConfigureAwait(false)!=0)throw new IOException(I18n.Diagnostic("Unexpected data from the FairPlay component.", "9796ab12460e"));
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            _=await diagnostics.ConfigureAwait(false);
            if(process.ExitCode!=0||!allowed())throw new IOException(I18n.Diagnostic("The FairPlay key negotiation has not been completed.", "bb269aa6fe24"));
            var result=new AirPlayFairPlayMediaKeys(raw,wrapped,iv);
            raw=wrapped=iv=null;return result;
        }
        finally
        {
            job.Dispose();
            foreach(var bytes in new[]{first,challenge,answer,ack,raw,wrapped,iv})
                if(bytes!=null)CryptographicOperations.ZeroMemory(bytes);
            await ((Task)diagnostics).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
    internal static async Task<byte[]> Read(Stream input,byte kind,int length,CancellationToken token)
    {
        byte[] header=new byte[5];
        await input.ReadExactlyAsync(header,token).ConfigureAwait(false);
        if(header[0]!=kind||BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(1))!=(uint)length)
            throw new IOException(I18n.Diagnostic("Invalid message of the FairPlay component.", "30fc720fa7d7"));
        var body=new byte[length];
        await input.ReadExactlyAsync(body,token).ConfigureAwait(false);
        return body;
    }
    internal static async Task Write(Stream output,byte kind,byte[] bytes,CancellationToken token)
    {
        var header=new byte[5];header[0]=kind;
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(1),(uint)bytes.Length);
        await output.WriteAsync(header,token).ConfigureAwait(false);
        await output.WriteAsync(bytes,token).ConfigureAwait(false);
        await output.FlushAsync(token).ConfigureAwait(false);
    }
}
