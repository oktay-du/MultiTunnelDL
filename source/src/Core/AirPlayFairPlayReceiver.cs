using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace MultiTunnelDL.Core;

// Explicitly selected local receiver helper. One isolated process per
// authenticated controller connection, no listening sockets in the helper.
internal sealed class AirPlayFairPlayReceiver: IAsyncDisposable
{
    internal const string ExecutableName="MultiTunnelDL.FairPlayReceive.exe";
    private readonly Process process;
    private readonly SafeFileHandle job;
    private readonly Task diagnostics;
    private readonly CancellationTokenSource stop;
    private int phase;
    private bool disposed;
    internal bool Ready=>phase==2&&!disposed;
    internal static AirPlaySapBinding Review(string path)
    {
        string executable=LocalShareFiles.ValidateVolumePath(path.Trim());
        if(!Path.GetFileName(executable).Equals(ExecutableName,StringComparison.OrdinalIgnoreCase))
            throw new FormatException((I18n.Diagnostic("The local FairPlay receiver component", "5dbd10b3105d") + " ")+ExecutableName+(" " + I18n.Diagnostic("Selection.", "a08a364037a2")));
        using var file=LocalShareFiles.Open(executable,true);
        if(file.Length is <4096 or >128*1024*1024)throw new IOException(I18n.Diagnostic("Invalid FairPlay receiver component.", "de5e75395504"));
        return new(executable,Convert.ToHexStringLower(SHA256.HashData(file)));
    }
    internal AirPlayFairPlayReceiver(AirPlaySapBinding binding,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Local FairPlay mirror receiver");
        using var file=LocalShareFiles.Open(binding.Executable,true);
        if(!Convert.ToHexStringLower(SHA256.HashData(file)).Equals(binding.Sha256,StringComparison.OrdinalIgnoreCase))
            throw new IOException(I18n.Diagnostic("The confirmed FairPlay receiver component has been changed.", "70aa69730c2e"));
        var start=new ProcessStartInfo(binding.Executable)
        {
            WorkingDirectory=Path.GetDirectoryName(binding.Executable)!,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true
        };
        job=ManagedHelperProcess.CreateJob();
        try{process=ManagedHelperProcess.Start(start,"FairPlay receiver component could not be started.",job);}
        catch{job.Dispose();throw;}
        stop=CancellationTokenSource.CreateLinkedTokenSource(token);stop.CancelAfter(TimeSpan.FromSeconds(35));
        diagnostics=Torrent.ReadBounded(process.StandardError.BaseStream,4096,stop.Token);
    }
    internal async Task<byte[]> Exchange(byte[] request,CancellationToken token)
    {
        if(disposed||phase>=2)throw new FormatException(I18n.Diagnostic("FairPlay session already completed.", "dd0afb449f3f"));
        int kind=phase==0?1:3,inputLength=phase==0?16:164,outputLength=phase==0?142:32;
        AirPlayFairPlaySender.ValidateRecord(request,kind,inputLength);
        if(phase==0&&request[14]>3)throw new FormatException(I18n.Diagnostic("Invalid FairPlay mode.", "39d1707db3db"));
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(6));var ct=deadline.Token;
        await AirPlayFairPlayBridge.Write(process.StandardInput.BaseStream,(byte)kind,request,ct).ConfigureAwait(false);
        var response=await AirPlayFairPlayBridge.Read(process.StandardOutput.BaseStream,(byte)(kind+1),outputLength,ct).ConfigureAwait(false);
        try
        {
            AirPlayFairPlaySender.ValidateRecord(response,kind+1,outputLength);
            if(phase==1&&!CryptographicOperations.FixedTimeEquals(response.AsSpan(12),request.AsSpan(144)))
                throw new CryptographicException(I18n.Diagnostic("FairPlay receiver confirmation does not fit the current session.", "e973b472c4fe"));
            phase++;
            return response;
        }
        catch{CryptographicOperations.ZeroMemory(response);throw;}
    }
    internal async Task<byte[]> Unwrap(byte[] wrapped,CancellationToken token)
    {
        if(!Ready||wrapped.Length!=72)throw new FormatException(I18n.Diagnostic("FairPlay key does not fit the confirmed session.", "9d33ebe1064a"));
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(6));var ct=deadline.Token;
        await AirPlayFairPlayBridge.Write(process.StandardInput.BaseStream,5,wrapped,ct).ConfigureAwait(false);
        process.StandardInput.Close();byte[]? key=null;
        try
        {
            key=await AirPlayFairPlayBridge.Read(process.StandardOutput.BaseStream,6,16,ct).ConfigureAwait(false);
            byte[] extra=new byte[1];
            if(await process.StandardOutput.BaseStream.ReadAsync(extra,ct).ConfigureAwait(false)!=0)
                throw new IOException(I18n.Diagnostic("Unexpected data from the FairPlay receiver component.", "223324a5a34e"));
            await process.WaitForExitAsync(ct).ConfigureAwait(false);await diagnostics.ConfigureAwait(false);
            if(process.ExitCode!=0)throw new IOException(I18n.Diagnostic("The FairPlay receiver component has rejected the key.", "0a1da9614ca8"));
            phase=3;byte[] result=key;key=null;return result;
        }
        finally{if(key!=null)CryptographicOperations.ZeroMemory(key);}
    }
    public async ValueTask DisposeAsync()
    {
        if(disposed)return;disposed=true;
        try{await stop.CancelAsync().ConfigureAwait(false);}
        finally
        {
            job.Dispose();
            try{await diagnostics.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);}
            finally{process.Dispose();stop.Dispose();}
        }
    }
}
