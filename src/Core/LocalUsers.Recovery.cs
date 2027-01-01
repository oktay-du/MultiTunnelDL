using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public static partial class LocalUsers
{
    // Available only via the desktop. Never include these values in a status, log or automation response.
    public static bool HasRecoveryCode=>selectedSlot?.Rescue!=null;

    internal static (UserKeySlot Slot,string Code) PrepareRecovery(UserKeySlot current,string id,byte[] data)
    {
        if(!current.Valid || !current.RequiresPassword || data.Length!=32)
            throw new CryptographicException(I18n.Diagnostic("No valid password profile.", "87123b2041a2"));
        var secret=RandomNumberGenerator.GetBytes(32);
        try
        {
            var alternate=UserKeySlot.Transform(secret,id,current.Version==3?"recovery-gate-v3":"recovery",data,true);
            var next=current with { Rescue=alternate };
            var code=Convert.ToHexString(secret);
            return (next,string.Join("-",Enumerable.Range(0,8).Select(i=>code.Substring(i*8,8))));
        }
        finally{CryptographicOperations.ZeroMemory(secret);}
    }

    internal static byte[] RecoverKey(UserKeySlot current,string id,string code)
    {
        if(!current.Valid || current.Rescue==null || code.Length>96)
            throw new UnauthorizedAccessException(I18n.Diagnostic("Restoration is not possible.", "7fcb341ad79d"));
        var digits=code.Replace("-","").Replace(" ","").Trim();
        if(digits.Length!=64 || !digits.All(Uri.IsHexDigit))
            throw new FormatException(I18n.Diagnostic("Enter the full recovery code.", "fb0fcf2195ca"));
        var secret=Convert.FromHexString(digits);
        try{return UserKeySlot.Transform(secret,id,current.Version==3?"recovery-gate-v3":"recovery",current.Rescue,false);}
        catch(CryptographicException){throw new UnauthorizedAccessException(I18n.Diagnostic("Invalid code or damaged key.", "dde8f9e8c8cc"));}
        finally{CryptographicOperations.ZeroMemory(secret);}
    }

    public static string IssueRecoveryCode(ReadOnlySpan<char> password,nint window=0)
        =>IssueWith(password,new WindowsProfileAuthenticator(window));

    internal static string IssueWith(ReadOnlySpan<char> password,IProfileAuthenticator auth)
    {
        lock(Sync)
        {
            if(!PasswordProfile || selectedId==null || dataKey==null)
                throw new UnauthorizedAccessException(I18n.Diagnostic("First open the password profile.", "587c79f92052"));
            var catalog=ReadCatalog();
            var slot=FreshSlot(catalog,selectedId);
            byte[] checkedKey=VerifiedGate(slot,selectedId,dataKey,password,auth);
            try
            {
                var (next,code)=PrepareRecovery(slot,selectedId,checkedKey);
                catalog.Keys[selectedId]=next;
                Storage.WriteProtected(Catalog,catalog);
                selectedSlot=next;
                return code;
            }
            finally{CryptographicOperations.ZeroMemory(checkedKey);}
        }
    }

    public static string ResetWithRecoveryCode(string code,ReadOnlySpan<char> newPassword,nint window=0)
        =>ResetWith(code,newPassword,new WindowsProfileAuthenticator(window));

    internal static string ResetWith(string code,ReadOnlySpan<char> newPassword,IProfileAuthenticator auth)
    {
        lock(Sync)
        {
            if(!Locked || selectedId==null || !HasRecoveryCode)
                throw new UnauthorizedAccessException(I18n.Diagnostic("No restoration is available for this profile.", "f7b41a8d4632"));
            // Login runs before TryOwn. Coordinate catalog writes with the same single-writer lock.
            using var owner=new FileStream(Path.Combine(Home,"engine.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            var catalog=ReadCatalog();
            var current=FreshSlot(catalog,selectedId);
            var key=RecoverKey(current,selectedId,code);
            try
            {
                if(current.Version==3)
                    CryptographicOperations.ZeroMemory(ProfileFido.Open(auth,selectedId,current.Keys,key));
                var updated=UserKeySlot.Wrap(selectedId,newPassword,key,bindings:current.Keys);
                var (next,fresh)=PrepareRecovery(updated,selectedId,key);
                catalog.Keys[selectedId]=next;
                Storage.WriteProtected(Catalog,catalog);
                selectedSlot=next;
                // Remain locked. The new password must work through the normal login path.
                return fresh;
            }
            finally{CryptographicOperations.ZeroMemory(key);}
        }
    }
}
