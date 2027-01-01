using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal static class ProtectedProfile
{
    internal const string Prefix = "MTDL1:";
    private const int Salt = 16;
    private const int Nonce = 12;
    private const int Tag = 16;
    private const int Header = Salt + Nonce + Tag;
    private const int Iterations = 600000;

    internal static string Encrypt(ProfileExport profile, string password)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(profile, Storage.Json);
        if (plain.Length > Profiles.MaxBytes) throw new FormatException(I18n.Diagnostic("Profile is too large for the protected export.", "811d7b49b7f2"));
        var payload = new byte[Header + plain.Length];
        RandomNumberGenerator.Fill(payload.AsSpan(0, Salt + Nonce));
        var key = Derive(password, payload.AsSpan(0, Salt));
        try
        {
            using var aes = new AesGcm(key, Tag);
            aes.Encrypt(payload.AsSpan(Salt, Nonce), plain, payload.AsSpan(Header), payload.AsSpan(Salt + Nonce, Tag), "MTDL1"u8);
            return Prefix + Convert.ToBase64String(payload);
        }
        finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(plain); }
    }

    internal static ProfileExport Decrypt(string text, string password)
    {
        text = text.Trim().TrimStart('\uFEFF');
        if (!text.StartsWith(Prefix, StringComparison.Ordinal) || text.Length > ((Profiles.MaxBytes + Header + 2) / 3 * 4 + Prefix.Length))
            throw new FormatException(I18n.Diagnostic("Unknown or too large format for a protected profile file.", "92971817087c"));
        var payload = Convert.FromBase64String(text[Prefix.Length..]);
        if (payload.Length <= Header || payload.Length > Header + Profiles.MaxBytes)
            throw new FormatException(I18n.Diagnostic("Protected profile file is incomplete.", "f19e262ce19e"));
        var plain = new byte[payload.Length - Header];
        var key = Derive(password, payload.AsSpan(0, Salt));
        try
        {
            using var aes = new AesGcm(key, Tag);
            aes.Decrypt(payload.AsSpan(Salt, Nonce), payload.AsSpan(Header), payload.AsSpan(Salt + Nonce, Tag), plain, "MTDL1"u8);
            return JsonSerializer.Deserialize<ProfileExport>(plain, Storage.Json) ?? throw new FormatException(I18n.Diagnostic("The profile file does not contain a profile.", "55766c698e40"));
        }
        catch (CryptographicException) { throw new FormatException(I18n.Diagnostic("The password is not correct or the protected export has been changed.", "b6db8e8098ff")); }
        finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(plain); }
    }

    private static byte[] Derive(string password, ReadOnlySpan<byte> salt)
    {
        if (password.Length is < 10 or > 512) throw new FormatException(I18n.Diagnostic("Enter a password with 10 to 512 characters.", "27ec3e14e852"));
        return Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
    }
}
