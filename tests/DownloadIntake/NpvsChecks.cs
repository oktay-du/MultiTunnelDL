using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MultiTunnelDL.Core;

internal static class NpvsChecks
{
    private const string Password = "fixture passphrase";
    private const string Config = """
        {"configs":[{"name":"Fixture","v2rayProfile":{"configType":5,"server":"example.org","serverPort":"443","password":"f47ac10b-58cc-4372-a567-0e02b2c3d4e5","method":"none"}}]}
        """;

    internal static async Task Run(string directory)
    {
        byte[] first = Fixture(v5: false);
        byte[] second = Fixture(v5: true);
        foreach (var file in new[] { first, second })
        {
            ExpectRejected(() => Npvs.Open(file, null));
            ExpectRejected(() => Npvs.Open(file, "wrong password"));
            var opened = Npvs.Open(file, Password);
            List<string> errors = [];
            var profiles = Profiles.Parse(opened, "fixture.npvs", errors);
            if (profiles is not [{ Type: "xray/vless", Name: "Fixture" }] || errors.Count != 0)
                throw new InvalidOperationException("A verified NPVS path must import its supported Xray profile.");
            var damaged = file.ToArray();
            damaged[^65] ^= 0x80;
            ExpectRejected(() => Npvs.Open(damaged, Password));
        }
        ExpectRejected(() => Npvs.Open(Fixture(v5: true, """{"policy":{"deviceIds":"bound"}}"""), Password));
        ExpectRejected(() => Npvs.Open(Fixture(v5: false, config: Config.Replace("\"name\":\"Fixture\"",
            "\"name\":\"Fixture\",\"lockConfig\":{\"expiryDate\":\"2025-01-01\"}", StringComparison.Ordinal)), Password));
        var path = Path.Combine(directory, "passphrase.npvs");
        await File.WriteAllBytesAsync(path, second);
        await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
        if ((await engine.ImportFiles([path])).Added != 0 ||
            (await engine.ImportFiles([path], npvPassword: Password)).Added != 1)
            throw new InvalidOperationException("The file picker and CLI share the authenticated import path.");
    }

    private static byte[] Fixture(bool v5, string metadata = """{"policy":{}}""", string config = Config)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var key = RandomNumberGenerator.GetBytes(32);
        byte[] wrappingKey = Rfc2898DeriveBytes.Pbkdf2(Password, salt, 500, HashAlgorithmName.SHA256, 32);
        var wrapNonce = RandomNumberGenerator.GetBytes(12);
        byte[] wrap = [.. wrapNonce, .. Seal(wrappingKey, wrapNonce, key, salt)];
        var nonce = RandomNumberGenerator.GetBytes(12);
        byte[] header, body;
        if (!v5)
        {
            header = JsonSerializer.SerializeToUtf8Bytes(new { v = 1, passphrase = new
            {
                kdf = "pbkdf2-hmac-sha256", iters = 500, salt = Convert.ToBase64String(salt), wrap = Convert.ToBase64String(wrap)
            } });
            body = Seal(key, nonce, Encoding.UTF8.GetBytes(config), header);
        }
        else
        {
            byte[] prefix = [1, .. RandomNumberGenerator.GetBytes(49), 1, 0, 0, .. Number(500), .. salt, .. wrap];
            var metaKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, key, 32, nonce, "NPVS-v5/metadata"u8.ToArray());
            var sealedMeta = Seal(metaKey, nonce, Encoding.UTF8.GetBytes(metadata), prefix);
            header = [.. prefix, .. Number(sealedMeta.Length), .. sealedMeta];
            var content = RandomNumberGenerator.GetBytes(32);
            const int propertyId = 90;
            string template = config.Replace("\"server\":\"example.org\"", "\"server\":90", StringComparison.Ordinal);
            body = [.. "NPF\u0001"u8, .. content, .. Short(2), .. Record(propertyId, "\"example.org\""), .. Record(65535, template)];

            byte[] Record(int id, string field)
            {
                var value = Encoding.UTF8.GetBytes(field);
                byte[] info = [.. "NPV-fields-v1/field/"u8, .. Short(id)];
                byte[] aad = [.. "NPV-fields-v1/record/"u8, .. content, .. Short(id), .. Number(value.Length)];
                var fieldKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, key, 32, content, info);
                var encrypted = Seal(fieldKey, new byte[12], value, aad);
                return [.. Short(id), 0, 0, .. Short(encrypted.Length), .. encrypted];
            }
        }
        return [.. "NPVS"u8, (byte)(v5 ? 5 : 1), .. Number(header.Length), .. header, .. nonce,
            .. Number(body.Length), .. body, .. new byte[64]];
    }

    private static byte[] Seal(byte[] key, byte[] nonce, byte[] clear, byte[] aad)
    {
        byte[] encrypted = new byte[clear.Length + 16];
        using var cipher = new ChaCha20Poly1305(key);
        cipher.Encrypt(nonce, clear, encrypted.AsSpan(0, clear.Length), encrypted.AsSpan(clear.Length), aad);
        return encrypted;
    }

    private static byte[] Number(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Short(int value) => [(byte)(value >> 8), (byte)value];

    private static void ExpectRejected(Action action)
    {
        try { action(); }
        catch (FormatException) { return; }
        throw new InvalidOperationException("The NPVS import accepted incorrect credentials, corrupt content, or an unsupported policy.");
    }
}
