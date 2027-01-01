using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MultiTunnelDL.Core;

internal sealed class FixtureKey:IProfileAuthenticator,IDisposable
{
    internal readonly byte[] Id=RandomNumberGenerator.GetBytes(32);
    private readonly byte[] secret=RandomNumberGenerator.GetBytes(32);
    private readonly ECDsa signer=ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private static readonly byte[] rp=SHA256.HashData(Encoding.UTF8.GetBytes("multitunneldl.localhost"));
    internal string Fault="";
    internal int Calls;
    internal byte[] LastPrf=[];
    internal byte[] OldSignature=[];
    internal byte[] User=[];
    private readonly HashSet<string> seen=[];
    private void Check(byte[] client,string type)
    {
        using var doc=JsonDocument.Parse(client);
        var root=doc.RootElement;
        if(root.GetProperty("type").GetString()!=type || root.GetProperty("origin").GetString()!="https://multitunneldl.localhost" ||
           !seen.Add(root.GetProperty("challenge").GetString()!))throw new Exception("bad request");
    }
    public byte[] Register(string user,byte[] clientData,byte[][] exclude)
    {
        Check(clientData,"webauthn.create");
        User=Convert.FromHexString(user);
        var q=signer.ExportParameters(false).Q;
        byte[] raw=[..rp,0x45,0,0,0,0,..new byte[16],0,32,..Id,0xa5,1,2,3,0x26,0x20,1,0x21,0x58,32,..q.X!,0x22,0x58,32,..q.Y!];
        if(Fault=="cose")raw[87]=0xa4;
        if(Fault=="size")raw[53]=255;
        return raw;
    }
    public FidoAssertion Assert(byte[] client,byte[][] allow,byte[] salt)
    {
        Calls++;
        Check(client,"webauthn.get");
        if(Fault=="cancel" || !allow.Any(x=>x.SequenceEqual(Id)))throw new UnauthorizedAccessException("Cancelled");
        byte[] raw=[..rp,5,0,0,0,1];
        if(Fault=="rp")raw[0]^=1;
        if(Fault=="uv")raw[32]=1;
        if(Fault=="up")raw[32]=4;
        if(Fault=="backup")raw[32]=13;
        byte[] signed=[..raw,..SHA256.HashData(client)];
        var signature=signer.SignData(signed,HashAlgorithmName.SHA256,DSASignatureFormat.Rfc3279DerSequence);
        LastPrf=Fault switch {"empty"=>[], "zero"=>new byte[32],"prf"=>RandomNumberGenerator.GetBytes(32),_=>HMACSHA256.HashData(secret,salt)};
        if(Fault=="replay")signature=OldSignature;
        else OldSignature=signature;
        return new(Fault=="id"?[7]:Id,raw,signature,LastPrf,Fault=="user"?[2]:User);
    }
    public void Dispose(){signer.Dispose();CryptographicOperations.ZeroMemory(secret);}
}

internal static class ProfileFidoChecks
{
    private static void Need(bool ok,string reason){if(!ok)throw new Exception(reason);}
    private static void Bad(Action action)
    {
        try{action();}
        catch(Exception e)when(e is UnauthorizedAccessException or CryptographicException){return;}
        throw new Exception("unexpected access");
    }
    internal static Task Run(string folder)
    {
        string id=Guid.NewGuid().ToString("N");
        const string password="artificial-password-2049";
        var data=RandomNumberGenerator.GetBytes(32);
        var gate=RandomNumberGenerator.GetBytes(32);
        using var one=new FixtureKey();
        using var two=new FixtureKey();
        var a=ProfileFido.Add(one,id,[],gate,data);
        Need(one.Calls==2,"missing confirmation");
        var b=ProfileFido.Add(two,id,[a],gate,data);
        var slot=UserKeySlot.Wrap(id,password,gate,bindings:[a,b]);
        var (rescued,code)=LocalUsers.PrepareRecovery(slot,id,gate);
        var saved=JsonSerializer.Serialize(rescued,Storage.Json);
        var reopened=JsonSerializer.Deserialize<UserKeySlot>(saved,Storage.Json)!;
        Need(!saved.Contains(Convert.ToBase64String(data))&&!saved.Contains(Convert.ToBase64String(gate)),"raw material");
        Need(reopened.Valid && reopened.Version==3 && reopened.Keys.Length==2,"bad catalog");
        Bad(()=>reopened.Open(id,password));
        Bad(()=>reopened.OpenGate(id,password+"?"));
        Need(!(reopened with{Keys=[]}).Valid && !(reopened with{Keys=[a,a]}).Valid,"missing/duplicate key");
        Bad(()=>(reopened with{Version=2,Keys=[]}).Open(id,password));
        var recovered=LocalUsers.RecoverKey(reopened,id,code);
        Need(!recovered.SequenceEqual(data) && recovered.SequenceEqual(gate),"recovery bypass");
        var secret=reopened.OpenGate(id,password);
        foreach(var key in new[]{one,two})
        {
            Need(ProfileFido.Open(key,id,reopened.Keys,secret).SequenceEqual(data),"lost binding");
            Need(key.LastPrf.All(v=>v==0),"PRF retained");
        }
        Bad(()=>ProfileFido.Open(one,id,[b],secret));
        Bad(()=>ProfileFido.Open(two,id,[a,b],RandomNumberGenerator.GetBytes(32)));
        Bad(()=>ProfileFido.Add(one,id,[a,b],secret,data));
        foreach(var fault in new[]{"cancel","rp","up","uv","backup","user","id","empty","zero","prf","replay"})
        {
            one.Fault=fault;
            Bad(()=>ProfileFido.Open(one,id,[a,b],secret));
            Need(one.LastPrf.All(v=>v==0),"failed PRF retained");
        }
        foreach(var fault in new[]{"cose","size","prf","cancel"}){one.Fault=fault;Bad(()=>ProfileFido.Add(one,id,[],secret,data));}
        a.Sealed[14]^=1;
        one.Fault="";
        Bad(()=>ProfileFido.Open(one,id,[a],secret));
        Need(ProfileFido.Open(two,id,[b],secret).SequenceEqual(data),"spare");
        Console.WriteLine("FIDO: signed challenge, registration, PRF, backup, cancellation, downgrade, user, replay and tamper checks passed.");
        return Task.CompletedTask;
    }
}
