using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

// Fixed KDF profile. The local index never controls resource limits or the path to native code.
internal static class ArgonKey
{
    internal const string Digest="64A1F143868309069F0A0A3C8141C0853C4F17243DDF734E92B11C5411739771";
    private const int Argon2id13=2;
    private static readonly Lazy<PasswordHash> Hash=new(()=>SodiumLibrary.Export<PasswordHash>("crypto_pwhash"));

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int PasswordHash([Out]byte[] output,ulong length,[In]byte[] password,ulong bytes,
        [In]byte[] salt,ulong operations,nuint memory,int algorithm);

    internal static void Derive(ReadOnlySpan<char> password,byte[] salt,Span<byte> destination)
    {
        if(salt.Length!=16 || destination.Length!=32)throw new CryptographicException(I18n.Diagnostic("Invalid Argon2id profile.", "c9a91a1e344e"));
        var utf8=new UTF8Encoding(false,true);
        var clear=new byte[utf8.GetByteCount(password)];
        var output=new byte[32];
        try
        {
            utf8.GetBytes(password,clear);
            if(Hash.Value(output,32,clear,(ulong)clear.Length,salt,3,64*1024*1024,Argon2id13)!=0)
                throw new IOException(I18n.Diagnostic("Argon2id requires 64 MiB of free memory.", "0ec641df611b"));
            output.CopyTo(destination);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
            CryptographicOperations.ZeroMemory(output);
        }
    }

    // Upstream pwhash_argon2id test case #1, the KDF uses the first 16 salt bytes.
    internal static bool CheckVector(byte[] password,byte[] salt,byte[] expected)
    {
        if(password.Length!=127 || salt.Length!=16 || expected.Length!=155)
            throw new ArgumentException("Invalid test vector dimensions.");
        var result=new byte[155];
        return Hash.Value(result,155,password,127,salt,5,7256678,Argon2id13)==0 &&
            CryptographicOperations.FixedTimeEquals(result,expected);
    }
}
