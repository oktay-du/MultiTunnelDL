using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public static partial class LocalUsers
{
    public static bool RequiresFido=>selectedSlot?.Version==3;
    public static int SecurityKeyCount=>selectedSlot?.Keys.Length??0;
    public static object SecurityPolicy()=>new
    {
        PasswordKdf="argon2id-1.3",MemoryMiB=64,Passes=3,Parallelism=1,
        LegacyKdf="pbkdf2-sha256",Migration="desktop-opt-in",
        SecondFactor="external-webauthn-prf-es256",MaximumKeys=4,UserVerification="required",
        RecoveryReplacesPasswordOnly=true,PasswordProfilesDesktopOnly=true,ProbesHardware=false
    };

    // A short identification label for the local desktop only. Never export the credential ID.
    public static string[] SecurityKeyLabels()
    {
        lock(Sync)
        {
            if(Locked || selectedSlot==null)return [];
            return selectedSlot.Keys.Select((key,i)=>$"{i+1} · {Convert.ToHexString(SHA256.HashData(key.Id))[..10]}").ToArray();
        }
    }

    private static byte[] OpenProfile(UserKeySlot slot,string id,ReadOnlySpan<char> password,IProfileAuthenticator auth)
    {
        if(slot.Version!=3)return slot.Open(id,password);
        var gate=slot.OpenGate(id,password);
        try{return ProfileFido.Open(auth,id,slot.Keys,gate);}
        finally{CryptographicOperations.ZeroMemory(gate);}
    }

    private static byte[] VerifiedGate(UserKeySlot slot,string id,byte[] expected,ReadOnlySpan<char> password,
        IProfileAuthenticator auth,FidoBinding[]? allowed=null)
    {
        var gate=slot.OpenGate(id,password);
        try
        {
            var proof=slot.Version==3?ProfileFido.Open(auth,id,allowed??slot.Keys,gate):gate;
            try
            {
                if(!CryptographicOperations.FixedTimeEquals(proof,expected))throw new CryptographicException(I18n.Diagnostic("Profile key invalid.", "6a27ad36756b"));
            }
            finally{if(proof!=gate)CryptographicOperations.ZeroMemory(proof);}
            return gate;
        }
        catch{CryptographicOperations.ZeroMemory(gate);throw;}
    }

    public static void AddSecurityKey(ReadOnlySpan<char> password,nint window,Action swap)
        =>EditFactors(password,new WindowsProfileAuthenticator(window),null,swap);
    public static void RemoveSecurityKey(ReadOnlySpan<char> password,nint window,int removeIndex)
        =>EditFactors(password,new WindowsProfileAuthenticator(window),removeIndex,null);

    internal static void EditFactors(ReadOnlySpan<char> password,IProfileAuthenticator auth,int? removeIndex,Action? swap)
    {
        lock(Sync)
        {
            if(!PasswordProfile || dataKey==null || selectedId==null)throw new UnauthorizedAccessException(I18n.Diagnostic("Open the password profile.", "a919701e765d"));
            var id=selectedId;
            var original=selectedSlot;
            var expected=dataKey;
            var catalog=ReadCatalog();
            var slot=FreshSlot(catalog,id);
            if(removeIndex is int r && (r<0 || r>=slot.Keys.Length))throw new FormatException(I18n.Diagnostic("Select the key.", "d24359518e3e"));
            if(removeIndex==null && slot.Keys.Length>=4)throw new FormatException(I18n.Diagnostic("A maximum of four keys per profile.", "83bf70702e9b"));
            var remaining=slot.Keys.Where((_,i)=>removeIndex!=i).ToArray();
            // To revoke a missing key, prove access with one that will remain available.
            var gate=VerifiedGate(slot,id,expected,password,auth,remaining.Length==0?slot.Keys:remaining);
            try
            {
                if(removeIndex==null)
                {
                    if(slot.Version==3)swap?.Invoke();
                    else RandomNumberGenerator.Fill(gate);
                    var added=ProfileFido.Add(auth,id,slot.Keys,gate,expected);
                    remaining=[..slot.Keys,added];
                }
                if(dataKey==null || !ReferenceEquals(expected,dataKey))throw new UnauthorizedAccessException(I18n.Diagnostic("Session closed.", "4c75853f395b"));
                var material=remaining.Length==0?expected:gate;
                // Invalidate recovery on every binding change. Never back up the unbound data key.
                var next=UserKeySlot.Wrap(id,password,material,bindings:remaining);
                var check=next.OpenGate(id,password);
                try{if(!CryptographicOperations.FixedTimeEquals(check,material))throw new CryptographicException();}
                finally{CryptographicOperations.ZeroMemory(check);}
                catalog=ReadCatalog();
                if(!ReferenceEquals(original,selectedSlot) || !ReferenceEquals(expected,dataKey))
                    throw new UnauthorizedAccessException(I18n.Diagnostic("Changed session or profile.", "55c3e894f43b"));
                _=FreshSlot(catalog,id);
                catalog.Keys[id]=next;
                Storage.WriteProtected(Catalog,catalog);
                selectedSlot=next;
            }
            finally{CryptographicOperations.ZeroMemory(gate);}
        }
    }
}
