using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

// WPNP TCP byte permutations and rolling state for secondary connections.
// Wire values documented by the WinPy and RoboMX interoperability implementations.
internal sealed class WinMxWpnCipher(uint key)
{
    private static readonly byte[] PlainToA = Convert.FromHexString(
        "887AC2D3A0C974E57D9DD8898B9FCA1A5BAE481371BCD0D53E98DB18905F8C75" +
        "24DE1B0F7B6B972192284781DF15414D2A3AFE536CFB4AFF1DDA013427B1B48E" +
        "32842D42E116080A65FC1F8F2566823646AB238762F6F98563B7AD806A8A7367" +
        "9577CE9A9139401EB20DBB43C8CFB9C0B078556E02E454BE11BAE62ED97CA9B3" +
        "5610F1D47F5AC3A69BBF4CA29314179EC533580729AA095EF52694E2F47EC7A5" +
        "E88DC186D73DC6E90C052259ED701903E0EC504F44044569EB1C38E32CA1A872" +
        "D1685C52E764964EACB6F05D990B0661BDF300CC60A3D6B8F7CDAF3FA4FDA7DC" +
        "3CF2D2C4203051F82BB5796FDDEFFA356D9C373B8357EA0E4B49CB12312F76EE");
    private static readonly byte[] PlainToB = Convert.FromHexString(
        "78B20F49B572654BCE5FF466AEB4CF22D7398047B3FDC84CDFE9BCAA37EDA02F" +
        "432B400BD4C9D36DAB17869D54BB465E219FF601580344F828AD7C0435F010D9" +
        "323A6FBF3B078FAC8EB764F1F234600908B61CDC57568CA2CD4FA797D6EACB3D" +
        "0C79A50690EBD1944E12A4841A2E029C2398EFE0774DE74A2D55EE26AFFCCC33" +
        "D570A999C06A25838A6C597631A8307A1E05DA6E1388C44516F336819129711D" +
        "1B68938D955A8967A3A13F6B500073C1BA859AFB188B52A62CB0BEFE7EEC92DD" +
        "9EC53EF76982C6D2875D63F92448F51FC2E26214411151E827B97B74FF2042E4" +
        "D0E17F61535B9BD875DE3C965CDBB1BD38CA0D190E7DE3B8C70AFAE5E6C32A15");
    private static readonly byte[] PlainToC = Convert.FromHexString(
        "DF9B75B8E6DE3223B0EB34625F4C2A81F0972646FC27B4804419C78E83FDD5BB" +
        "52407806790229113AC445ECCD3710FBA50CA724A8394A567ED131887DACF600" +
        "BAF1729243861BC50F412D42ED67D37158E8207BAA08AE33981CCA211822EE8C" +
        "49BF2CBC635BDDB3CC30B266536C746B6555358D155D9D9F84D4A399941E879C" +
        "C98528694DE589F53DAFC10EF7EAC8541A9AF3038F48DA8B76168238A9C0C2A1" +
        "D88AD2E7A69550F4D65EFA1FE10B6801DC0DB1F205C312F92B09EF70A2044F6D" +
        "FF7AE2F8D00A59B6C63BABFECBD793A4BD917CD9CEE414576E6077B57313CF9E" +
        "A0473C4B6F7F51ADB7E3613F6AB92F173EE0900725DBBE5A64362EE91D965C4E");
    private static readonly byte[] Feedback = Convert.FromHexString(
        "1624ED25A8555D1AE103684C4EFAFD6E3AEAF1F4F6219D7F44CF2D4D0D966313" +
        "8FDC07C9EB3E314AA4A67A72F004E36C0519B7483DAB14F3BAD6D9B50B6BD477" +
        "D78D582E87E6664034FC18F585DE27C61B7C2011C8908B6F289417A154E7EC12" +
        "E200F8A5D58EDAC322FB80B8D16A3951F27E5E06BF4B82988A61E9497D1CAF99" +
        "9A46C0830A15C1A01FEFA95CDB86B3AC1E4281693FDFD2B4269B5629626D09A2" +
        "E03C36CD8874659592C7B13076C23B2BD85F3510752C8C60AD0884D3E55AA7CB" +
        "0C2A33373223BE59C4CAB2BD7B974FB9A3AEB0C50E457371575BF9FE41EE9193" +
        "79B6AA4738890164BB2F1D9EDDD0785043E870E4CC520267F79CBCCE0F539FFF");
    private static readonly byte[] AToPlain = Invert(PlainToA);
    private static readonly byte[] BToPlain = Invert(PlainToB);
    private static readonly byte[] CToPlain = Invert(PlainToC);

    private byte first = (byte)key;
    private byte second = (byte)(key >> 8);
    private byte third = (byte)(key >> 16);
    private byte fourth = (byte)(key >> 24);

    internal void Encode(Span<byte> bytes)
    {
        for (int index = 0; index < bytes.Length; index++)
        {
            byte plain = bytes[index];
            byte encoded = (third & 3) switch
            {
                0 => (byte)(second ^ PlainToA[plain]),
                1 => (byte)(second ^ PlainToB[plain]),
                2 => PlainToC[first ^ plain],
                _ => PlainToB[fourth ^ plain]
            };
            bytes[index] = encoded;
            Advance(encoded);
        }
    }

    internal void Decode(Span<byte> bytes)
    {
        for (int index = 0; index < bytes.Length; index++)
        {
            byte encoded = bytes[index];
            bytes[index] = (third & 3) switch
            {
                0 => AToPlain[second ^ encoded],
                1 => BToPlain[second ^ encoded],
                2 => (byte)(first ^ CToPlain[encoded]),
                _ => (byte)(fourth ^ BToPlain[encoded])
            };
            Advance(encoded);
        }
    }

    private void Advance(byte encoded)
    {
        unchecked
        {
            first += second;
            second = (byte)((second ^ fourth) + 1);
            third += Feedback[encoded];
            fourth = (byte)((fourth ^ third) + 1);
            third++;
        }
    }

    private static byte[] Invert(byte[] permutation)
    {
        var inverse = new byte[permutation.Length];
        for (int index = 0; index < permutation.Length; index++) inverse[permutation[index]] = (byte)index;
        return inverse;
    }

    internal static byte[] KeyBlock(byte type)
    {
        var block = RandomNumberGenerator.GetBytes(16);
        WriteKeyBlock(block, type);
        return block;
    }

    internal static void WriteKeyBlock(Span<byte> block, byte type)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(block.Length, 16);
        block[4] = KeyParity(block);
        block[9] = unchecked((byte)(TypeMask(block) + type));
        block[11] = unchecked((byte)(TypeParity(block) + (type >> 7)));
        for (int round = 0; round < 105; round++) Mix(block, round, reverse: false);
    }

    internal static bool ReadSecondaryServerKeys(ReadOnlySpan<byte> block, out uint sending, out uint receiving)
    {
        sending = receiving = 0;
        if (!HasRole(block, 0x53)) return false;
        sending = AssembleState(unchecked((byte)(block[2] + 0x55)), block[8], block[13], block[6]);
        receiving = AssembleState(unchecked((byte)(block[7] + 0x54)), block[3], block[9], block[5]);
        return true;
    }

    internal static bool ReadChatServerKeys(ReadOnlySpan<byte> block, out uint sending, out uint receiving)
    {
        sending = receiving = 0;
        if (!HasRole(block, 0x58)) return false;
        sending = AssembleState(unchecked((byte)(block[2] + 0x7a)), block[8], block[13], block[6]);
        receiving = AssembleState(unchecked((byte)(block[7] - 0x22)), block[3], block[9], block[5]);
        return true;
    }

    internal static bool IsCacheBlock(ReadOnlySpan<byte> block) => HasRole(block,0x54);

    private static bool HasRole(ReadOnlySpan<byte> block, byte expected)
    {
        if (block.Length != 16) return false;
        Span<byte> decoded = stackalloc byte[16];
        block.CopyTo(decoded);
        for (int round = 104; round >= 0; round--) Mix(decoded, round, reverse: true);
        byte role = unchecked((byte)(decoded[9] - TypeMask(decoded)));
        return role == expected && decoded[4] == KeyParity(decoded) && decoded[11] == TypeParity(decoded);
    }

    private static void Mix(Span<byte> block, int round, bool reverse)
    {
        int slot = round % block.Length;
        int previous = round == 0 ? 0x57 : block[(round - 1) % block.Length];
        block[slot] = unchecked((byte)(round % 5 == 0 ? block[slot] ^ previous :
            reverse ? block[slot] - previous : block[slot] + previous));
    }

    private static byte KeyParity(ReadOnlySpan<byte> block) => (byte)(block[2] ^ block[5] ^ block[13] ^ block[15]);
    private static byte TypeMask(ReadOnlySpan<byte> block) => (byte)(block[1] ^ block[8] ^ block[14]);
    private static byte TypeParity(ReadOnlySpan<byte> block) => (byte)(block[0] ^ block[3] ^ block[6] ^ block[7] ^ block[10] ^ block[12]);
    private static uint AssembleState(byte low, byte mid, byte high, byte top) =>
        low | ((uint)mid << 8) | ((uint)high << 16) | ((uint)top << 24);
}
