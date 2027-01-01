namespace MultiTunnelDL.Core;

public sealed record ModelPart(string File,long Bytes,string Sha256);
public sealed record ModelEdition(string Id,string Name,string Template,string Repository,string Revision,ModelPart[] Parts)
{
    public long Bytes => Parts.Sum(x => x.Bytes);
    public string Publisher => Repository.Split('/')[0];
    public bool Modified => Id.Contains("uncensored") || Id.Contains("abliterated") || Id.Contains("heretic");
    public bool LocalConversion=>Id=="oguz-bilge-9b-heretic";
    // Language-specific models should never replace a user's automatic default.
    public bool Turkish => Template is "oguz-tr" or "dem-tr" or "kts-chat" or "kts-reasoning" or "sbc-tr";
    public bool Embedding => Template is "embed-mean" or "embed-last";
    internal bool Automatic => !Embedding && !Turkish && !Modified && Bytes<=8L*1024*1024*1024;
    public string Size => $"{Bytes/1073741824d:0.0} GiB";
}

public static partial class GgufModels
{
    // Immutable release revisions and exact LFS content digests. No repository
    // scripts, plugins, templates or executable assets are downloaded.
    internal static readonly ModelEdition[] Catalog =
    [
        new("oguz-bilge-9b-heretic","Oguz KTS-Bilge 9B · Heretic","oguz-tr",
            "sahapoguz/Oguz-KTS-Bilge-9B-Sohbet-heretic","1c1df4b7f10c6ad09d1a8199ae4a58228170bb0c",
            [new("Oguz-KTS-Bilge-9B-Sohbet-heretic-Q4_K_M.gguf",5531038656L,"4FB2C0B8BCAFE5085137E852D0A711175F71179B2A45DEAB8F2E8C8BB94B079D")]),
        new("sauerkraut-8b-abliterated-i1-q4-k-m","Sauerkraut 8B · i1-Q4_K_M (abliterated)","llama31",
            "mradermacher/Hermes-ClimateStorm-Sauerkraut-abliterated-i1-GGUF","620290dbed137fba35b22adc690575b5f7fed95e",
            [new("Hermes-ClimateStorm-Sauerkraut-abliterated.i1-Q4_K_M.gguf",4920735840L,"8E22AB7E349C0D63AC72CB1E822A670138CDF34125AAF647F2A92AD864345C60")]),
        new("sauerkraut-8b-abliterated-i1-iq4-xs","Sauerkraut 8B · i1-IQ4_XS (abliterated)","llama31",
            "mradermacher/Hermes-ClimateStorm-Sauerkraut-abliterated-i1-GGUF","620290dbed137fba35b22adc690575b5f7fed95e",
            [new("Hermes-ClimateStorm-Sauerkraut-abliterated.i1-IQ4_XS.gguf",4447664224L,"D4A8E1ADE783A4C4D3389041171B552A39A11ADFF3342EC2D8D35A888F418BA1")]),
        new("sauerkraut-8b-abliterated-i1-q5-k-m","Sauerkraut 8B · i1-Q5_K_M (abliterated)","llama31",
            "mradermacher/Hermes-ClimateStorm-Sauerkraut-abliterated-i1-GGUF","620290dbed137fba35b22adc690575b5f7fed95e",
            [new("Hermes-ClimateStorm-Sauerkraut-abliterated.i1-Q5_K_M.gguf",5732989024L,"C03750D0D926C5130711844573B12246F98911EB14754F23CE1CD878729952C3")]),
        new("sauerkraut-8b-abliterated-i1-q6-k","Sauerkraut 8B · i1-Q6_K (abliterated)","llama31",
            "mradermacher/Hermes-ClimateStorm-Sauerkraut-abliterated-i1-GGUF","620290dbed137fba35b22adc690575b5f7fed95e",
            [new("Hermes-ClimateStorm-Sauerkraut-abliterated.i1-Q6_K.gguf",6596008032L,"BD5808A37E90840393BBD1585092C56CE319AC1FFE4E53EBE8F3F5182F593799")]),
        new("sauerkraut-8b-abliterated","Sauerkraut 8B · Q4_K_M (abliterated)","llama31",
            "mradermacher/Hermes-ClimateStorm-Sauerkraut-abliterated-GGUF","e3ded29647ca33c897c8a36795af486d45387e50",
            [new("Hermes-ClimateStorm-Sauerkraut-abliterated.Q4_K_M.gguf",4920735584L,"95E83B901F5609DB1316AF003E1D9369B3B9EA4EE0CDCB4760C063AF844E99D5")]),
        new("llama-31-8b-heretic","Llama 3.1 8B Instruct · Heretic","llama31",
            "bartowski/p-e-w_Llama-3.1-8B-Instruct-heretic-GGUF","7657419b4563f0d6cf89a94860052945b60b78c1",
            [new("p-e-w_Llama-3.1-8B-Instruct-heretic-Q4_K_M.gguf",4920739808L,"C20EE9E64A904A551011F3BC2D0F63E7439A464441646A1F790AFF8B169A679E")]),
        new(TextModels.Bilge, "Dem-Bilge 9B · Türkçe", "dem-tr", "0smanturgut/Dem-Bilge-9B-Instruct-TR-GGUF",
            "5414a831fa200e5006560b39f0ed6a8d28caaaf6",
            [new("Dem-Bilge-9B-Instruct-TR-Q4_K_M.gguf",5531040608L,"59AFDE80A6E7BBE669C1E13781165D4CBFD3BCA88CF23165FC04357A41D90B32")]),
        new("kts-bilge-9b-sohbet","KTS-Bilge 9B · Sohbet","kts-chat","AlperKTS/KTS-Bilge-9B-Sohbet-GGUF",
            "fea3b6981b2c5f5458c557b8f022a3f29abe4d66",
            [new("KTS-Bilge-9B-Sohbet-Q4_K_M.gguf",5968798368L,"BE6360DD982A9F49F13E0277F5D47D4B93244BCC753C49EE23A267C1E76F4878")]),
        new("kts-bilge-9b-reasoning","KTS-Bilge 9B · Reasoning","kts-reasoning","AlperKTS/KTS-Bilge-9B-Reasoning-GGUF",
            "08052182bc74f9e29f17015dcac6d9b20525611a",
            [new("KTS-Bilge-9B-Reasoning-Q4_K_M.gguf",5531043264L,"6E87466E8740787852E6B1C6C55A7BB73355A61F7159097E8BBE3CE3085E8C12")]),
        new("sbc-bilge-9b-instruct","SBC-Bilge 9B · Instruct","sbc-tr","semihbceylan/SBC-Bilge-9B-Instruct-GGUF",
            "eaa3012dbcf3fa54b05b6098a9c3bdc33a20cad6",
            [new("SBC-Bilge-9B-Instruct-Q4_K_M.gguf",5531038784L,"D6A1048000E242206059BF663327772AD1866D5F716D9C7B9431F5A5EF713CBF")]),
        new("phi4-mini", "Phi-4 Mini Instruct", "phi4", "unsloth/Phi-4-mini-instruct-GGUF", "78eb92a46fc37e6b524df991ed9aca9bc6aa7b80",
            [new("Phi-4-mini-instruct-Q4_K_M.gguf", 2491874272L, "88C00229914083CD112853AAB84ED51B87BDF6B9CE42F532D8C85C7C63B1730A")]),
        new("phi4-mini-uncensored", "Phi-4 Mini · Uncensored", "phi4", "arzaan789/phi-4-mini-uncensored", "f6cfcf894e6cd6315324e976083f87405bbf7e58",
            [new("phi_4_mini_uncensored.Q4_K_M.gguf", 2493839584L, "8B31096B6BD4B699AA68ADBAFB3D0A3A339C354AD87274ED97AB2D465B0D6CE3")]),
        new("phi4-mini-abliterated", "Phi-4 Mini · Abliterated", "phi4", "mradermacher/Phi-4-mini-instruct-abliterated-GGUF", "352a82c3dbb28cff03d15c07757679ac56fdafa2",
            [new("Phi-4-mini-instruct-abliterated.Q4_K_M.gguf", 2491875424L, "E3B3983F0A84D2966AD6563578AFFAA89B6BA2543DFA77A99987CBD913906108")]),
        new("phi4-mini-small", "Phi-4 Mini Instruct · klein", "phi4", "unsloth/Phi-4-mini-instruct-GGUF", "78eb92a46fc37e6b524df991ed9aca9bc6aa7b80",
            [new("Phi-4-mini-instruct-Q3_K_M.gguf", 2117532640L, "8EB40B196CA664365BB0012EAC556E9700345FCF68B41CFC35E8BF4A47687653")]),
        new("phi4-mini-reasoning", "Phi-4 Mini Reasoning", "phi4", "bartowski/microsoft_Phi-4-mini-reasoning-GGUF", "519790c46093945c24bed49875702ad9126c721c",
            [new("microsoft_Phi-4-mini-reasoning-Q4_K_M.gguf", 2491874848L, "CE8BECD58F350D8AE0EC3BBB201AB36F750FFAB17AB6238F39292D12AB68EA06")]),
        new("phi4-mini-reasoning-abliterated", "Phi-4 Mini Reasoning · Abliterated", "phi4", "mradermacher/Phi-4-Mini-Reasoning-Abliterated-i1-GGUF", "bf19fceab73e0a957310f707620caf6bbb76e579",
            [new("Phi-4-Mini-Reasoning-Abliterated.i1-Q4_K_M.gguf", 2493841152L, "8D0554FB582A9CD8E301FFBB3C6BF599EE5C9005D63A737762574545DE18E591")]),
        new("phi4", "Phi-4 · 14B", "phi4large", "microsoft/phi-4-gguf", "6edc2ef6664b739a8e11e62f2672ff6afe0c15ac",
            [new("phi-4-Q4_K_S.gguf", 8440762560L, "8A8189132EF70CD737E136D38B706E8CB832F9CDF3C744547694769E9313550E")]),
        new("phi4-small", "Phi-4 · 14B · klein", "phi4large", "microsoft/phi-4-gguf", "6edc2ef6664b739a8e11e62f2672ff6afe0c15ac",
            [new("phi-4-Q3_K_S.gguf", 6504747200L, "DF1D679CF9C8F73471B661168310F736886A3DAD01EB4BE04A127B899F65A745")]),
        new("phi4-reasoning", "Phi-4 Reasoning · 14B", "phi4large", "bartowski/microsoft_Phi-4-reasoning-GGUF", "31acd2bdedae7114e095a73bd3d14a026f85bd71",
            [new("microsoft_Phi-4-reasoning-Q4_K_M.gguf", 9053116384L, "E02AEA7B191055B8D9A5CA7D58A99214A6DC87BE8759CF97089814163BDA5042")]),
        new("phi4-reasoning-plus", "Phi-4 Reasoning Plus · 14B", "phi4large", "bartowski/microsoft_Phi-4-reasoning-plus-GGUF", "96b602db19694b8323c8638ad771289fb5be0863",
            [new("microsoft_Phi-4-reasoning-plus-Q4_K_M.gguf", 9053116416L, "FCB2CDD14881E20613F56D37F49D0C73EC6C00F9BB4D0E4B161A1621D8517F47")]),
        new("phi3-gguf", "Phi-3 Mini · GGUF", "phi3", "microsoft/Phi-3-mini-4k-instruct-gguf", "a64113399c2f6b8ad3e11c394733a2ddadaa7f33",
            [new("Phi-3-mini-4k-instruct-q4.gguf", 2393231072L, "8A83C7FB9049A9B2E92266FA7AD04933BB53AA1E85136B7B30F1B8000FF2EDEF")]),
        new("phi35", "Phi-3.5 Mini", "phi3", "bartowski/Phi-3.5-mini-instruct-GGUF", "6d70da17e749a471ccb62ade694486011a75cda3",
            [new("Phi-3.5-mini-instruct-Q4_K_M.gguf", 2393232672L, "E4165E3A71AF97F1B4820DA61079826D8752A2088E313AF0C7D346796C38EFF5")]),
        new("qwen35-mini", "Qwen3.5 · 4B", "qwen", "unsloth/Qwen3.5-4B-GGUF", "e87f176479d0855a907a41277aca2f8ee7a09523",
            [new("Qwen3.5-4B-Q4_K_M.gguf", 2740937888L, "00FE7986FF5F6B463E62455821146049DB6F9313603938A70800D1FB69EF11A4")]),
        new("qwen35-abliterated", "Qwen3.5 · 4B · Abliterated", "qwen", "mradermacher/Huihui-Qwen3.5-4B-abliterated-GGUF", "9d3aebb998fcf084086a3d1c60c31035fcfbf8e1",
            [new("Huihui-Qwen3.5-4B-abliterated.Q4_K_M.gguf", 2707514688L, "423F10B6EC2D99C3378143D7CD3B80EB4887B3ED92103103AC59173B404F4F7C")]),
        new("qwen4", "Qwen4 · 35B A3B", "qwen", "unsloth/Qwen4-35B-A3B-GGUF", "3260a77d6f04ad2a5b227b1915b6a1d148140fad",
            [new("UD-IQ2_XS/Qwen4-35B-A3B-UD-IQ2_XS-00001-of-00002.gguf", 12954108000L, "790E2AA968BE66F52FD0A0C0D34D41F7F4C1695E63BDB6E72212027076A2B155"),
             new("UD-IQ2_XS/Qwen4-35B-A3B-UD-IQ2_XS-00002-of-00002.gguf", 11520258240L, "419B93856E79A6F2338160D98D3B6B75042C57786AF92C3010405B7B808DC4B4")]),
        new("qwen4-abliterated", "Qwen4 · 35B A3B · Abliterated", "qwen", "SC117/Qwen4-35B-A3B-abliterated-UD-GGUF", "f0341d188c5a9b7b1189705216afc071a94646c7",
            [new("UD-IQ2_XS/Qwen4-35B-A3B-abliterated-UD-IQ2_XS-00001-of-00002.gguf", 12954108000L, "E26FDEBDF2C17325C33A98760AABFA2F3F5E4EBCCA2097B8B9C89F03FF2E4839"),
             new("UD-IQ2_XS/Qwen4-35B-A3B-abliterated-UD-IQ2_XS-00002-of-00002.gguf", 11520258240L, "419B93856E79A6F2338160D98D3B6B75042C57786AF92C3010405B7B808DC4B4")]),
        new("qwen4-uncensored", "Qwen4 · 35B A3B · Uncensored", "qwen", "OpenUncensored/Qwen4-35B-A3B-Uncensored-GGUF", "81a0b3d826fcfb27cdc3a04ee91df94218a451d7",
            [new("Qwen4-35B-A3B-Uncensored-Q4_K_M.gguf", 36007915296L, "15DE1F950864FFA55AB2DCFE1DA06ADDB69CFF87E83538AFED2165024D329E05")])
    ];
    public static ModelEdition[] Editions()=>Catalog.Select(x=>x with {Parts=x.Parts.ToArray()}).ToArray();
    internal static ModelEdition Edition(string id)=>Catalog.SingleOrDefault(x=>x.Id==id)
        ??throw new FormatException(I18n.Diagnostic("Unknown model.", "735dec1f77be"));
}
