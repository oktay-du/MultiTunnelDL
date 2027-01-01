using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record AirPlaySapBinding(string Executable,string Sha256);
public sealed record AirPlaySapRequest(string Name,string? Executable=null,bool Disable=false,string? Revision=null,bool Confirm=false);
public sealed record AirPlaySapReview(string Name,string Endpoint,bool Enabled,string? Executable,string? Sha256,string Revision);

// FairPlay SAP authenticates the paired sender to an AirPlay receiver.
// It is a separate exchange from HAP and from the media encryption keys.
// Protocol reference: objevovat/fairplay-sap-core-airplay2-sender-authentication-handshake,
// docs/03-the-handshake.md and docs/12-pairing.md. Use the local fpsap CLI as a
// separately installable implementation of the mode-3 sender computation.
internal static class AirPlayFairPlaySender
{
    internal static AirPlaySapBinding Review(string path)
    {
        string executable=LocalShareFiles.ValidateVolumePath(path.Trim());
        if(executable.Length==0||!Path.GetFileName(executable).Equals("fpsap.exe",StringComparison.OrdinalIgnoreCase)&&!Path.GetFileName(executable).Equals(AirPlayFairPlayBridge.ExecutableName,StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Select the local FairPlay transmitter component fpsap.exe or MultiTunnelDL.FairPlay.exe.", "e226623f240d"));
        using var file=LocalShareFiles.Open(executable,true);
        if(file.Length is <4096 or >128*1024*1024)throw new IOException(I18n.Diagnostic("The FairPlay component is not valid file size.", "9966e3e7173b"));
        return new(executable,Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant());
    }

    internal static async Task<bool> Authenticate(Service service,AirPlayHapTransport control,string session,
        Func<bool> allowed,CancellationToken token,byte[]? info=null)
    {
        if(service.AirPlaySap is not {} binding)return false;
        if(!allowed()||!control.SecureChannel)throw new IOException(I18n.Diagnostic("The confirmed, encrypted AirPlay coupling is required.", "ce5413b2f25c"));
        info??=await control.Rtsp("GET","/info",session,token).ConfigureAwait(false);
        if((AirPlayRenderer.ReportedFeatures(info)&(1UL<<14))==0)
            throw new IOException(I18n.Diagnostic("This AirPlay device does not offer FairPlay transmitter registration.", "05e0887599c7"));
        if(AirPlayFairPlayBridge.SupportsWrapping(binding))
        {
            using var keys=await AirPlayFairPlayBridge.Authenticate(binding,control,session,allowed,token).ConfigureAwait(false);
            return true;
        }
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        var ct=deadline.Token;
        byte[] first=Convert.FromHexString("46504c590301010000000004020003bb");
        byte[]? challenge=null,response=null,ack=null;
        try
        {
            if(Review(binding.Executable)!=binding)throw new IOException(I18n.Diagnostic("The FairPlay component has been changed.", "9392c8c88f65"));
            challenge=await control.FairPlay(first,session,ct).ConfigureAwait(false);
            ValidateRecord(challenge,2,142);
            if(challenge[12]!=2||challenge[13]!=3)
                throw new IOException(I18n.Diagnostic("The recipient requests a FairPlay version that does not support this component.", "c47eb6b4f33c"));
            if(!allowed())throw new OperationCanceledException(I18n.Diagnostic("The AirPlay release has been revoked.", "3586bee9a036"));
            response=await Answer(binding,challenge,ct).ConfigureAwait(false);
            ValidateRecord(response,3,164);
            if(response[12]!=3)throw new IOException(I18n.Diagnostic("The FairPlay component provided a different sign-in mode.", "eea87cd559c5"));
            if(!allowed())throw new OperationCanceledException(I18n.Diagnostic("The AirPlay release has been revoked.", "3586bee9a036"));
            ack=await control.FairPlay(response,session,ct).ConfigureAwait(false);
            ValidateRecord(ack,4,32);
            if(!CryptographicOperations.FixedTimeEquals(ack.AsSpan(12),response.AsSpan(144)))
                throw new CryptographicException(I18n.Diagnostic("The FairPlay receiver did not confirm the sent response.", "76b8863f4658"));
            return true;
        }
        catch(AirPlayResponseException error)when(error.Status is 404 or 466 or 501)
        {
            throw new IOException(I18n.Diagnostic("The AirPlay receiver does not accept this FairPlay transmitter registration.", "b95dd8b54d8c"),error);
        }
        finally
        {
            foreach(var bytes in new[]{first,challenge,response,ack})if(bytes!=null)CryptographicOperations.ZeroMemory(bytes);
        }
    }

    internal static void ValidateRecord(byte[] bytes,int type,int length)
    {
        if(bytes.Length!=length||!bytes.AsSpan(0,4).SequenceEqual("FPLY"u8)||bytes[4]!=3||
            bytes[5]!=1||bytes[6]!=type||bytes[7]!=0||
            BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(8,4))!=(uint)(length-12))
            throw new IOException(I18n.Diagnostic("AirPlay reports an invalid FairPlay login frame.", "bf1c441ef5cc"));
    }
    private static async Task<byte[]> Answer(AirPlaySapBinding binding,byte[] challenge,CancellationToken token)
    {
        // Keep the reviewed executable open without write/delete sharing
        // over process creation. Session-aware m3 creates a fresh local SAP.
        using var executable=LocalShareFiles.Open(binding.Executable,true);
        if(!Convert.ToHexString(SHA256.HashData(executable)).Equals(binding.Sha256,StringComparison.OrdinalIgnoreCase))
            throw new IOException(I18n.Diagnostic("The FairPlay component does not match the set up file.", "e180f39c5000"));
        var start=new ProcessStartInfo(binding.Executable)
        {
            WorkingDirectory=Path.GetDirectoryName(binding.Executable)!,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=Encoding.ASCII
        };
        start.ArgumentList.Add("m3");
        // The helper only receives the current peer's binary challenge in
        // hex on stdin, never the HAP secret, media key or file contents.
        using var job=ManagedHelperProcess.CreateJob();
        using var process=ManagedHelperProcess.Start(start,"FairPlay transmitter component could not be started.",job);
        var output=Torrent.ReadBounded(process.StandardOutput.BaseStream,1024,token);
        var diagnostic=Torrent.ReadBounded(process.StandardError.BaseStream,4096,token);
        try
        {
            await process.StandardInput.WriteLineAsync(Convert.ToHexString(challenge).AsMemory(),token).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            var answer=await output.ConfigureAwait(false);
            _=await diagnostic.ConfigureAwait(false);
            if(process.ExitCode!=0)throw new IOException(I18n.Diagnostic("The FairPlay transmitter component has refused to sign up.", "313af1d5050a"));
            string hex=Encoding.ASCII.GetString(answer).Trim();
            if(hex.Length!=328||!hex.All(Uri.IsHexDigit))throw new IOException(I18n.Diagnostic("The FairPlay transmitter component did not provide a valid response.", "4cba496aab67"));
            return Convert.FromHexString(hex);
        }
        finally
        {
            job.Dispose();
            await Task.WhenAll((Task)output,(Task)diagnostic).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}
