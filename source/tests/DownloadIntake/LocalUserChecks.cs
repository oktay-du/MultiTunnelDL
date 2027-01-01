using System.Text.Json;
using System.Security.Cryptography;
using MultiTunnelDL.Core;

internal static class LocalUserChecks
{
    private static void Need(bool ok,string name)
    {
        if(!ok)throw new Exception("User data · "+name);
    }
    private static void Bad<T>(Action run)where T:Exception
    {
        try{run();}
        catch(T){return;}
        throw new Exception("Invalid user data accepted");
    }
    internal static Task Run(string folder)
    {
        string data=Path.Combine(folder,"state.bin");
        string catalog=LocalUsers.Catalog;
        Need(Path.GetDirectoryName(catalog)==folder&&!File.Exists(catalog),"guest workspace");
        byte[]? before=File.Exists(data)?File.ReadAllBytes(data):null;
        try
        {
            Storage.Save(new State {Settings=new(){Parallel=7},Jobs=[new("example","https://example.invalid/unit","example.invalid")]});
            byte[] saved=File.ReadAllBytes(data);
            string pipe=Storage.Instance;
            LocalUsers.InitializeStandard();
            var standard=LocalUsers.Current();
            Need(standard.Default && LocalUsers.List().Length==1 && Storage.Root==folder,"original location");
            LocalUsers.InitializeStandard();
            Need(LocalUsers.Current().Id==standard.Id && LocalUsers.Rename("Offline A").Id==standard.Id,"stable ID");
            var other=LocalUsers.Create("Test B");
            var path=LocalUsers.Area(folder,other.Id);
            Need(!Directory.Exists(path)&&LocalUsers.Current().Id==standard.Id && Storage.Instance==pipe,"no implicit migration");
            Need(LocalUsers.PipeFor(path,"S-1-test")!=LocalUsers.PipeFor(folder,"S-1-test"),"separate IPC names");
            Need(Storage.Read().Settings.Parallel==7 && Storage.Read().Jobs.Single().Id=="example" &&
                saved.SequenceEqual(File.ReadAllBytes(data)),"no state writeback");
            Bad<InvalidOperationException>(()=>LocalUsers.Select(other.Id));
            Bad<FormatException>(()=>LocalUsers.Create(" test b "));
            Bad<FormatException>(()=>LocalUsers.Create("line\u202ebreak"));
            Bad<FormatException>(()=>LocalUsers.Area(folder,"../test"));
            Bad<FormatException>(()=>LocalUsers.CheckApiFile(Path.Combine(path,"api.bin")));
            var labels=JsonSerializer.Serialize(LocalUsers.Status());
            Need(!labels.Contains("Offline A")&&!labels.Contains("Test B"),"no labels in automation");
            byte[] original=File.ReadAllBytes(catalog);
            File.WriteAllBytes(catalog,[1,2,3]);
            Bad<IOException>(()=>LocalUsers.InitializeStandard());
            Need(File.ReadAllBytes(catalog).Length==3 && saved.SequenceEqual(File.ReadAllBytes(data)),"damaged catalog retained");
            File.WriteAllBytes(catalog,original);
            Need(LocalUsers.List().Length==2,"recover after read failure");
            var legacy=JsonSerializer.Deserialize<LocalSessionPolicy>("{}")!;
            Need(!legacy.BossMode && !legacy.BossKey && !legacy.NeedsLogin && legacy.BossBytesPerSecond==125000,"boss defaults");
            Need((legacy with{BossKey=true}).NeedsLogin && !(legacy with{BossMode=true}).NeedsLogin,"independent buttons");
            Need((legacy with{BossDownloadMbps=0}).BossBytesPerSecond==0 && (legacy with{BossDownloadMbps=0.25m}).BossBytesPerSecond==31250,"decimal limit");
            foreach(var value in new[]{-1m,0.001m,8000.01m})
                Bad<FormatException>(()=>(legacy with{BossDownloadMbps=value}).Save());
            Need(!DesktopStartupPause.Pending,"fresh launch");
            DesktopStartupPause.Pause();
            DesktopStartupPause.Pause();
            foreach(string[] args in new string[][]{["--startup"],["--local-user",standard.Id,"--startup"],["--open"],["example.nzb"],["--uri","example"]})
                Need(DesktopStartupPause.Suppress(args) && !DesktopStartupPause.ResumeAfterOpen(args),"indirect start");
            Need(!DesktopStartupPause.Suppress([]) && DesktopStartupPause.ResumeAfterOpen([]) &&
                !DesktopStartupPause.Suppress(["--startup"]) && !DesktopStartupPause.Pending &&
                original.SequenceEqual(File.ReadAllBytes(catalog)),"manual passwordless release");
            CheckKeys();
            Console.WriteLine("Local users: unchanged state bytes, separate IPC, rename, duplicate and invalid names, blocked in-process switch and catalog corruption passed.");
        }
        finally
        {
            if(File.Exists(catalog))File.Delete(catalog);
            if(before!=null)File.WriteAllBytes(data,before);
            else if(File.Exists(data))File.Delete(data);
        }
        return Task.CompletedTask;
    }

    private static void CheckKeys()
    {
        // https://github.com/jedisct1/libsodium/tree/1.0.22-RELEASE/test/default/pwhash_argon2id.c
        Need(ArgonKey.CheckVector(Convert.FromHexString("a347ae92bce9f80f6f595a4480fc9c2fe7e7d7148d371e9487d75f5c23008ffae065577a928febd9b1973a5a95073acdbeb6a030cfc0d79caa2dc5cd011cef02c08da232d76d52dfbca38ca8dcbd665b17d1665f7cf5fe59772ec909733b24de97d6f58d220b20c60d7c07ec1fd93c52c31020300c6c1facd77937a597c7a6"),
            Convert.FromHexString("5541fbc995d5c197ba290346d2c559de"),
            Convert.FromHexString("18acec5d6507739f203d1f5d9f1d862f7c2cdac4f19d2bdff64487e60d969e3ced615337b9eec6ac4461c6ca07f0939741e57c24d0005c7ea171a0ee1e7348249d135b38f222e4dad7b9a033ed83f5ca27277393e316582033c74affe2566a2bea47f91f0fd9fe49ece7e1f79f3ad6e9b23e0277c8ecc4b313225748dd2a80f5679534a0700e246a79a49b3f74eb89ec6205fe1eeb941c73b1fcf1")),"upstream Argon2id vector");
        var off=LocalSessionPolicy.Read();
        Need(!off.Due(long.MaxValue,true),"automatic exit on by default");
        Bad<UnauthorizedAccessException>(()=>new LocalSessionPolicy(true,1).Save());
        Need(off.Action==IdleAction.Off && !off.NeedsLogin,"new session must be inactive");
        var oldIdleRule=JsonSerializer.Deserialize<LocalSessionPolicy>("""{"idleMinutes":5}""",Storage.Json)!;
        Need(oldIdleRule.Action==IdleAction.Exit && oldIdleRule.Warn(270000,false),"legacy exit delay preserved");
        foreach(var mode in Enum.GetValues<IdleAction>()){
            var idle=new LocalSessionPolicy(false,1){WhenIdle=mode};
            Need(!idle.Warn(29999,false) && idle.Warn(30000,false)==(mode is IdleAction.Lock or IdleAction.Exit)
                && !idle.Warn(60000,false) && idle.Due(60000,false)==(mode!=IdleAction.Off)
                && idle.NeedsLogin==(mode is IdleAction.Settings or IdleAction.Lock),"idle actions");
        }
        var policy=new LocalSessionPolicy(true,5);
        Need(!policy.Due(299999,false)&&policy.Due(300000,false)&&policy.Due(0,true),"session boundary");
        Need(!new LocalSessionPolicy(false,5).Due(0,true),"unexpected lock event");
        Need(!policy.Warn(269999,false) && policy.Warn(270000,false) && policy.Warn(299999,false) &&
            !policy.Warn(300000,false) && !policy.Warn(270000,true) && !off.Warn(long.MaxValue,false),"idle notice boundary");
        const string example="fixture-only sample 12345";
        Bad<FormatException>(()=>LocalUsers.Create("Too short","tiny"));
        Need(LocalUsers.List().Length==2,"invalid password changed catalog");
        var person=LocalUsers.Create("With password",example);
        var index=Storage.ReadProtected<LocalUserIndex>(LocalUsers.Catalog)!;
        var slot=index.Keys[person.Id];
        Need(slot.RequiresPassword && slot.Valid && slot.Material.Length==60 &&
            !System.Text.Encoding.UTF8.GetString(Storage.PlatformProtect(File.ReadAllBytes(LocalUsers.Catalog),false)).Contains(example),
            "plaintext password or second unwrapped key");
        Need(slot.Version==2,"new protected users must use Argon2id");
        var raw=slot.Open(person.Id,example);
        var oldSalt=new byte[16];
        byte[] compatKey=Rfc2898DeriveBytes.Pbkdf2(example,oldSalt,1_000_000,HashAlgorithmName.SHA256,32);
        var legacy=new UserKeySlot{Version=1,Salt=oldSalt,Material=UserKeySlot.Transform(compatKey,person.Id,"wrap",raw,true)};
        Need(legacy.Open(person.Id,example).SequenceEqual(raw),"legacy PBKDF2 unlock");
        var altered=new UserKeySlot{Version=1,Salt=slot.Salt,Material=slot.Material};
        Bad<CryptographicException>(()=>altered.Open(person.Id,example));
        Need(!new UserKeySlot{Version=99,Salt=slot.Salt,Material=slot.Material}.Valid,"untrusted KDF version");
        CryptographicOperations.ZeroMemory(compatKey);
        var changed=UserKeySlot.Wrap(person.Id,example+"-new",raw);
        var (first,code)=LocalUsers.PrepareRecovery(slot,person.Id,raw);
        var (reset,fresh)=LocalUsers.PrepareRecovery(changed,person.Id,raw);
        Need(code!=fresh && !JsonSerializer.Serialize(first).Contains(code),"stored recovery text");
        Need(LocalUsers.RecoverKey(first,person.Id,code.ToLowerInvariant()).SequenceEqual(raw),"first recovery");
        Need(LocalUsers.RecoverKey(reset,person.Id,fresh).SequenceEqual(raw),"replacement code");
        Bad<UnauthorizedAccessException>(()=>LocalUsers.RecoverKey(first,"other",code));
        Bad<UnauthorizedAccessException>(()=>LocalUsers.RecoverKey(reset,person.Id,code));
        Bad<UnauthorizedAccessException>(()=>LocalUsers.RecoverKey(changed,person.Id,code));
        Bad<FormatException>(()=>LocalUsers.RecoverKey(reset,person.Id,"----"));
        first.Rescue![21]^=1;
        Bad<UnauthorizedAccessException>(()=>LocalUsers.RecoverKey(first,person.Id,code));
        Bad<CryptographicException>(()=>changed.Open(person.Id,example));
        Need(changed.Open(person.Id,example+"-new").SequenceEqual(raw),"rewrap broke original data");
        Bad<FormatException>(()=>UserKeySlot.Wrap(person.Id,"",raw));
        Bad<CryptographicException>(()=>slot.Open(person.Id,example+"x"));
        Bad<CryptographicException>(()=>slot.Open("other",example));
        slot.Material[20]^=1;
        Bad<CryptographicException>(()=>slot.Open(person.Id,example));
        byte[] sample=[1,2,3,4,5];
        var sealedData=UserKeySlot.Transform(raw,person.Id,"state",sample,true);
        Need(!sealedData.SequenceEqual(UserKeySlot.Transform(raw,person.Id,"state",sample,true)),"nonce reuse");
        Need(sample.SequenceEqual(UserKeySlot.Transform(raw,person.Id,"state",sealedData,false)),"round trip");
        Bad<CryptographicException>(()=>UserKeySlot.Transform(raw,person.Id,"link",sealedData,false));
        Bad<CryptographicException>(()=>UserKeySlot.Transform(raw,"other","state",sealedData,false));
        Bad<CryptographicException>(()=>UserKeySlot.Transform(raw,person.Id,"state",sealedData[..20],false));
        sealedData[^1]^=1;
        Bad<CryptographicException>(()=>UserKeySlot.Transform(raw,person.Id,"state",sealedData,false));
        CryptographicOperations.ZeroMemory(raw);
        Console.WriteLine("Profile keys: password wrapping, distinct nonces, wrong credential, wrong user, data substitution and tampering passed.");
    }
}
