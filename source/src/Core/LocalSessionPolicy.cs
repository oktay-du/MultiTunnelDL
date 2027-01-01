using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace MultiTunnelDL.Core;

public enum IdleAction { Off, Settings, Lock, Exit }

public sealed record LocalSessionPolicy(bool EndOnLock=false,int IdleMinutes=0)
{
    // Older protected profiles stored only the exit delay. Preserve that explicit choice.
    public IdleAction? WhenIdle {get;init;}
    // Independent from the idle timer. Old profiles opt into neither button.
    public bool BossKey {get;init;}
    public bool BossMode {get;init;}
    public bool BossShortcut {get;init;}=true;
    public bool MinimizeBossLogin {get;init;}=true;
    public bool ConfirmBossExit {get;init;}=true;
    public decimal BossDownloadMbps {get;init;}=1m;
    [JsonIgnore] public int BossBytesPerSecond=>checked((int)(BossDownloadMbps*125000m));
    [JsonIgnore] public IdleAction Action=>WhenIdle??(IdleMinutes>0?IdleAction.Exit:IdleAction.Off);
    [JsonIgnore] public bool NeedsLogin=>BossKey || Action is IdleAction.Settings or IdleAction.Lock;
    private static string Location=>Path.Combine(Storage.Root,"sitzung.bin");
    public bool Due(long elapsedMilliseconds,bool locked)=>
        locked && EndOnLock || Action!=IdleAction.Off && IdleMinutes>0 && elapsedMilliseconds>=IdleMinutes*60_000L;

    public bool Warn(long elapsedMilliseconds,bool locked)=>
        Action is IdleAction.Lock or IdleAction.Exit && IdleMinutes>0 && !Due(elapsedMilliseconds,locked)
        && elapsedMilliseconds>=IdleMinutes*60_000L-30_000;

    private LocalSessionPolicy Validate()
    {
        if(BossDownloadMbps is <0m or >8000m || decimal.Round(BossDownloadMbps,2)!=BossDownloadMbps)
            throw new FormatException(I18n.Diagnostic("The boss key limit must be between 0 and 8,000 Mbit/s and can have up to two decimal places.", "3f41ace00f08"));
        if(!Enum.IsDefined(Action) || IdleMinutes is <0 or >1440 || (Action!=IdleAction.Off && IdleMinutes==0))
            throw new FormatException(I18n.Diagnostic("For the selected action, specify 1 to 1440 minutes.", "59162513c5f2"));
        return this;
    }

    public static LocalSessionPolicy Read()
    {
        if(LocalUsers.Locked)throw new UnauthorizedAccessException(I18n.Diagnostic("Unlock profile first.", "5022ca0cc637"));
        return (Storage.ReadProtected<LocalSessionPolicy>(Location)??new()).Validate();
    }

    public void Save()
    {
        if(LocalUsers.Locked || (!LocalUsers.PasswordProfile && EndOnLock))
            throw new UnauthorizedAccessException(I18n.Diagnostic("Quitting a Windows lock requires an open password profile.", "5c51cef0015c"));
        Storage.WriteProtected(Location,Validate());
    }
}

public static partial class LocalUsers
{
    // A UI recheck never replaces or discards the data key used by ongoing downloads.
    public static void Reauthenticate(ReadOnlySpan<char> password,nint window)
        =>ReauthenticateWith(password,new WindowsProfileAuthenticator(window));

    internal static void ReauthenticateWith(ReadOnlySpan<char> password,IProfileAuthenticator auth)
    {
        lock(Sync)
        {
            if(!PasswordProfile || selectedId==null || dataKey==null)
                throw new UnauthorizedAccessException(I18n.Diagnostic("No open password profile.", "182b8ee5b10b"));
            try
            {
                var slot=FreshSlot(ReadCatalog(),selectedId);
                var gate=VerifiedGate(slot,selectedId,dataKey,password,auth);
                CryptographicOperations.ZeroMemory(gate);
            }
            catch(CryptographicException)
            {
                throw new UnauthorizedAccessException(RequiresFido
                    ? "Password or security key was not confirmed."
                    : "The profile password is not correct.");
            }
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int WindowsVerification(nint owner);
    public static Task<bool> VerifyWindowsAsync(nint owner)
    {
        if(OfflineTestGuard.IsSealed || owner==0 || PasswordProfile)return Task.FromResult(false);
        return Task.Run(()=>
        {
            if(OfflineTestGuard.IsSealed || PasswordProfile)return false;
            return LocalVision.Function<WindowsVerification>("VerifyLocalUser")(owner)==0;
        });
    }
}
