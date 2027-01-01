using System.Buffers.Binary;
using System.Net;

namespace MultiTunnelDL.Core;

public sealed record WinMxPrimaryChoice(string Primary, ushort UdpPort, ushort AgeSeconds);
public sealed record WinMxCacheReply(int Received, int Unusable, int Duplicates, WinMxPrimaryChoice[] Nodes);

/// <summary>Read-only WinMX community peer cache. Never probes or logs into any returned primary.</summary>
internal static class WinMxPeerCache
{
    private const int Width=12, Header=1+16+Width, MaxRecords=20;

    internal static bool ValidName(string host)
    {
        if(host.Length is < 3 or > 253 || !host.All(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or '-') ||
            host.Split('.').Any(s=>s.Length is 0 or >63 || s[0]=='-' || s[^1]=='-') ||
            Uri.CheckHostName(host)!=UriHostNameType.Dns || IPAddress.TryParse(host,out _) ||
            !Uri.TryCreate("https://"+host,UriKind.Absolute,out var uri) || !Engine.PublicPluginUrl(uri)) return false;
        return host.Equals(uri.IdnHost,StringComparison.OrdinalIgnoreCase) && !host.EndsWith(".arpa",StringComparison.OrdinalIgnoreCase);
    }

    internal static async Task<WinMxCacheReply> Read(Stream stream,CancellationToken token)
    {
        byte[] wire=new byte[Header+Width*MaxRecords+1];
        int count=0;
        while(count<wire.Length)
        {
            token.ThrowIfCancellationRequested();
            int read=await stream.ReadAsync(wire.AsMemory(count),token).ConfigureAwait(false);
            if(read==0) break;
            count+=read;
        }
        return Parse(wire.AsSpan(0,count));
    }

    internal static WinMxCacheReply Parse(ReadOnlySpan<byte> wire)
    {
        if(wire.Length is < Header+Width or > Header+Width*MaxRecords || (wire.Length-Header)%Width!=0 ||
            wire[0] is < (byte)'0' or > (byte)'9' || !WinMxWpnCipher.IsCacheBlock(wire.Slice(1,16)))
            throw new InvalidDataException(I18n.Diagnostic("Incomplete or invalid WPN cache response.", "5dc889cd6233"));
        var records=Unchain(wire[17..]);
        var options=new Dictionary<string,WinMxPrimaryChoice>(StringComparer.Ordinal);
        int invalid=0,duplicate=0;
        for(int index=0;index<records.Length;index+=Width)
        {
            var row=records.AsSpan(index,Width);
            var ip=new IPAddress(row[..4]);
            var tcp=BinaryPrimitives.ReadUInt16LittleEndian(row[6..]);
            var udp=BinaryPrimitives.ReadUInt16LittleEndian(row[4..]);
            var age=BinaryPrimitives.ReadUInt16LittleEndian(row[10..]);
            if(!Gnutella.PublicPeer(ip,tcp)){invalid++;continue;}
            var address=new IPEndPoint(ip,tcp).ToString();
            if(options.TryGetValue(address,out var existing))
            {
                duplicate++;
                if(existing.AgeSeconds<=age) continue;
            }
            options[address]=new(address,udp,age);
        }
        return new(records.Length/Width,invalid,duplicate,options.Values.OrderBy(x=>x.AgeSeconds).ToArray());
    }

    internal static byte[] Unchain(ReadOnlySpan<byte> wire)
    {
        if(wire.Length is < Width*2 or > Width*(MaxRecords+1) || wire.Length%Width!=0)
            throw new InvalidDataException(I18n.Diagnostic("Invalid length of the WPN node list.", "e2561b9a0ad9"));
        var output=new byte[wire.Length-Width];
        for(int col=0;col<Width;col++)
        {
            byte key=wire[col];
            for(int offset=col;offset<output.Length;offset+=Width)
            {
                byte value=wire[Width+offset];
                output[offset]=col is 2 or 4 or 5 or 6 or 8 or 11
                    ? (byte)(value^key) : unchecked((byte)(value-key));
                key=Chain[value*Width+col];
            }
        }
        return output;
    }

    // WPN cache protocol constants, 256 rows of 12 bytes, wpnp at 2f616857939943d2b3b736c90198ba62943ab3d3.
    // https://github.com/M0Rf30/wpnp/blob/2f616857939943d2b3b736c90198ba62943ab3d3/crates/wpnp-cipher/data/cache-chain-table.hex
    // MIT License
    // 
    // Copyright (c) 2026 Gianluca Boiano
    // 
    // Permission is hereby granted, free of charge, to any person obtaining a copy
    // of this software and associated documentation files (the "Software"), to deal
    // in the Software without restriction, including without limitation the rights
    // to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
    // copies of the Software, and to permit persons to whom the Software is
    // furnished to do so, subject to the following conditions:
    // 
    // The above copyright notice and this permission notice shall be included in all
    // copies or substantial portions of the Software.
    // 
    // THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
    // IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
    // FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
    // AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
    // LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
    // OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
    // SOFTWARE.
    private static readonly byte[] Chain=Convert.FromHexString(
        "ca484dc85d5c29b6300e5a70cb09d7f2a031102f5d4f94e6cfa2f1e820b047725777ec4e7d4e191e431f6b057c2efed1"+
        "afe70e13717148312ff24f3128bbc090221e1e4645f5cc374fdc5e4c306937c26599d8e92bdd8b7adf38694ec2fbc8a3"+
        "79f22e66e82caee180e8fc1b9ccaf88d9d280534ccb3a12e72f880633c9a7561b5b8b191323e207589c1fab1aa17f9c9"+
        "f0dfd56bdece84a9fd81d42859cb9194527b4d52b4b684794524164a9a155263ac423673fa0433888035ab9291524a62"+
        "b692ac2893d8706c50442b32fe3cfb52dca631489e7195b0b00a8e7d0825e9e6103b19969773903c65f2d6e7a6c37ac0"+
        "66187e04058b68ac4733b86f35e22f715ca4c8fa6d964d1d82e15f5bcb1133a54861b0242a981dd237b2460681866917"+
        "6d1561255ee44c3a066b87973e5d9e8e2756e496281403f73f9c4c3434000acd53dc55c20c6842675f70c43690a32880"+
        "d64b21bb9e845d4200e2f5267f94df0b6b270d238739c0bdbc1a6caafe3ba06dce80f13fe6439629a38da60ef52bbe8c"+
        "33f9921669a29a9e25d3816343c523720664e1a643c0963040e4bb23473a95ed29079333ed46bd0cb9c22f98b30d15ae"+
        "d02c69470bd0e0fb70e7c3ce4afe813a07fff279929b0a11dc9fef1cd47cb0df0862b2b76937364558cdbf5a0127a358"+
        "7b0c1c6e38ee0b8205381f770d4cca9bc48042f3ebad63ac176639ddbec6f955a82f0ca16e166fcdbbd173ca7b4cf29f"+
        "29bec1656461b6350c60007f2c9be155ae932485d520f4cb346266aef2be8191d85bde098f234ea8e596d3170d8fc7d2"+
        "5b7aa8fe98abf06a8a952116f9b99396afd4dc7fd9b4a5adfc7102de1887c0d3b059fa02b2cced80141df102bb7cb54a"+
        "81116242ecc0f3394e4aefa88b88bfc24c8a19b0c6495f4bc8f02afa74bc831fdbf1759b8d2d7883e2d763a45a92c5d5"+
        "9e5759e4480ebb703f46495549f3db22332bd4874a6f1efc160f9bd9d0219fa3550c6b0f2f2044bcd122eace71258e7a"+
        "4b6b24a24be82a5d2c746e8dce7401ec7909e7f7f8e956c3b4d229263b855f9d1d88702008551bef4117117b9783655a"+
        "56ba6da9bce28850e20a54b283a7ab918c5244262203c65e9136b7acfff039935918aba5ae58fa8c29edfe4d64d7b666"+
        "1bbfec38bf14bdd967c2378b6017186821b7ceefdd265d3e057fd220ab916a1840a76cf2d3e0cf69394e6e2acfca2f2c"+
        "be399a3eac8c917aa241df255253f41556de1a20899fd3296a28372fd7d617fe8e1acd459d76eb543f86926fe8ff7201"+
        "d26d1095f1a18af13caf66a6e4026a1968fea807d6fdfbca78673ec43e66ee0c962d976cc0d19f9da1304bcb8f321164"+
        "2534bc616e59b84ba121519a8a1ffd8b10f6ed1c38562d4911abf5fcfdc86cc036827e3acd5bb4d5a5d90cfd887bddbc"+
        "5549708a59292effc3a2ffe2a9130bb6a907761411b989c59b47156a1af8325f939db40cc465c71b4f9285ad02aa6293"+
        "7c01273fb5bb071352c842f837bc304d7548dd59aea638ccb1b7477cc9673801f70058c7674fa2bf2bd2ecc342e57818"+
        "c71286b4287d169be6f30d74303012f0e1ec02ddcd3a90e151ffd4707df3878f4998c483132b79c511b9b245356e995c"+
        "a72199737b1901b81e3f1a579f7dfcd00f4955f2377a181ce014e5cc7c2494e8e904da6509a4a96c266c030a82cc88d9"+
        "64039c2b0ea99d4020cbe63c70d8857f9946f767a4baf3f971913c5aaa74dbcfd778525f4e9dae03a75104122ae36140"+
        "857b3de9ef6fff607435760d873dcd5ef737e884753791ed62f7842a45a761781bcde0dea3d0b81a903953b38d8e9b5d"+
        "0231c9878e557d51bcdbaf07c664575d545f35d427d186c8e53a3a12834c6d57dfc6224118b5c332b63497c16ca5e768"+
        "24de9dcaf8e12c73e0726fb8ee193f5c8f62d03395ea1cddf37e40d4043eb5281611ba380e8273bea67f822b1ff6e953"+
        "3970ffb50ddd0647c8d0d0cfdd857ffb5703e3aae4de2ee073b446eee940d51e07fe13beccb2d9a3c09f20d0afc1ca39"+
        "d79300e3f36d43a1f38d2535c58b3b3b02339877ece073362d727cd1f69e145cbdcfeed3b78da78fca8e1cb77e1c350a"+
        "7e56586d9be7492e1ae6b77d42c42281e60571e5a0575bc66cad094f84655a6624a4f72ae2c21ac61b10e29cb6fceda0"+
        "57d6e0065a20df7db2bca0ea76354bea869c34217af47bd06beadca5cdc94af869a1bdb6c1776e17d6c709ba23973a52"+
        "a8d7adf33a2f584aa5df0edb079011c9f4453f37fe0bd6f503e6fe33b79d7a1d39c7832dd8b8da4850f4ba9a54083e06"+
        "eaf10fd67ab650199b02596a982e06b309763a5bf979d151d9332b1d874a79de134de8f48ec055e19789120dee586d90"+
        "abaaf93d537725a7d0bead4c0ba6d8074a0ff5fc9412121a90b05abd168faa16ad5060eee81d9778c72e7c9f9addf8ba"+
        "ece87679fa1ac28d4dd906b5152574f6734b77dcdc0f297c53a1d09e8143c1c7ca9ccf21f8d5d3022e12624903d468fb"+
        "f161e8ff60e0a938da3031bf504198cf17add9e9c510a4e5bb5c54ad9faf27a23d4b8b05dbcd875761cfcf2c5f3d5e89"+
        "2183dd41dbfc99ab17bb454da6fcb5e0e75d67b2981be1ef46fb4aab3dcb8cc6b789f044d4e98940fb082ba8193e674f"+
        "bf60729ca279acdb0b3cc98e3a81c214766ecbf683ee77125c0043f9bada3c1ab8ab39889532c80d6616fb564fe41d7b"+
        "adfa4f4ed9c4b48a41b16a1f1fe332b89568b9bcc0730842b50ea1e68553af0361134b9dd1d9f7f8eb321f0b14c5d523"+
        "6159e2da0ca030746fb2e33d9a9a25891390d132fa6c9eb9934da6f4eefd285815b024fd997cd6a7b844514c9f064619"+
        "ffc183b2e3364ee3c9057f951ea08c7e255a9e8ee1a08014c95ea35015b508eef4ece246da6975fd94aa4f906af74c15"+
        "fded07bafc95ca22bf473248c322b608917836a01287aa87ded4c605927e96c44cbd8a9ea205ee6012f5a53dde758cb1"+
        "3cafd1c355a5f662515464d60a5050e7b30445977291051e541b26c0236054532ef08da4f29eaa98365722dad3235c13"+
        "928460df3202ef689de1020480a31e51ed2d74007d2c9c82e1ee3153c6990febe76a3cff1c6fcee249c5860f5c6633c1"+
        "101c2de54e72bc75468cdb721aa5956f78f1cc3ca9f9b33b44860d09cfefa28c2664cefa88f5cced7fb3f876791e0734"+
        "aa4af05fc84765f4ba4e578af5eb8d2ece881b04e584c1a248dbbaa61d943e1b1c707d94b8fdb184722ab7af5e1de4f0"+
        "e38f0a01ddba419999283de3ba6cb35819faf4d1ff5afd7658c677a4e0f9c989b9940b7e04ce8a3135bdda30d1012085"+
        "6fa852ce62ea895e73299f675e0df282e4e68f7ec4aea2da77e5f662d89b5b86a348c29c232a5d49630b7e43f06d41cd"+
        "84545356b0131583fbb5102ba46ec536b25bfc546e31266e4c797d770050ad107769746127d3082cb1bf93cc6b55d784"+
        "758e7bd71e7aebf084858f810138031f4d979029b15d85e714f45b115ba33b41569e2c6919ef6ba09c5ea33ee3d240bb"+
        "b3b688b777b48d3fabbf176d635a1335c2d364d8682404fe5f75f3006acc6fe044f85027a16ac410f04f802d5bebbc2f"+
        "265f9444da54c5888c7f9850a010142d1f184081182abb005d0749cb030157273e1f8254f41e2899310a9bb5664592d4"+
        "3678b218cce3e511f6c97cf1b98ca49296583d6ecb6501d7a5bdeaf7bd1ca7c9319009df68f6e997d38300b9edb7ea6b"+
        "65c904241ce9d7d60ea99db43106a57b6ddcdeea3b22a8eb0026be9f46db72bb63ac538f1d4271f52fca7b64d2cedc92"+
        "96a96830423c189576672ab35a87179a70235e080940d9992e8a0c866fa8216b86934475069664d86773b3e40a8ba65b"+
        "eb63b076c563d8ae9cedb9f3df3fde85f5b126256076e5aa3d802cb92a41788b78d8acecf7896327513d5ce2215c4843"+
        "e7c73543d5eb6024be191ba97ac3a0b0240dcdc8c134a74722da487488f77fd5f25f340847978f372cb8e64ffc8a43ab"+
        "ac95e659441bc3b485fabf03c2b3e7f101262d712b094e9874accb0e8bac8e09041671e83808560f8a42b1d2eaef47dc"+
        "3b3bafb10a751dec0f5314c494440521c36bfdc58bd5300b2045384bf94dc76562a83ff6f652340aea8123f54b361659"+
        "12515cebb4c39c943a7ef6228cb151c76c0c567c2d7dd2af0fc8e4af8dd513f9c71527e441cf65dc82aea1bdf1439a60"+
        "bd29e3d37edf663b34d623714dae41c1c182d280ef5e798689ec1f93a86ac644a7daa90efb4082dba4e50ebe5851aed8"+
        "e927b9462d988b6933c40f56860b7a64d2fba415d4683b78d52f6739ad0659bf3263eb10ef9945a1403fbed77f9acba7");
}

