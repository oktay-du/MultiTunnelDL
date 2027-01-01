using System.Security.Cryptography;
using System.Text;
using System.Net;

namespace MultiTunnelDL.Core;

internal sealed record AirPlayPairing(string ControllerId,string ControllerSeed,string DeviceId,string DevicePublicKey)
{
    public override string ToString()=>"Airplay coupling";
}

internal static class AirPlayHap
{
    internal const byte Method=0,Identifier=1,Salt=2,PublicKey=3,Proof=4,Encrypted=5,State=6,Error=7,Signature=10,Flags=19;
    internal static byte[] Encode(params (byte Type,byte[] Value)[] values)
    {
        using var bytes=new MemoryStream();
        foreach(var (type,value) in values)
        {
            if(value.Length==0){bytes.WriteByte(type);bytes.WriteByte(0);continue;}
            for(int offset=0;offset<value.Length;offset+=255)
            {
                int size=Math.Min(value.Length-offset,255);
                bytes.WriteByte(type);bytes.WriteByte((byte)size);bytes.Write(value,offset,size);
            }
        }
        return bytes.ToArray();
    }
    internal static Dictionary<byte,byte[]> Decode(byte[] bytes)
    {
        var fields=new Dictionary<byte,byte[]>();
        if(bytes.Length>16384)throw new IOException(I18n.Diagnostic("The AirPlay coupling response is too big.", "f6e00e9c688c"));
        int offset=0,previous=-1,previousSize=0;
        while(offset<bytes.Length)
        {
            if(bytes.Length-offset<2)throw new IOException(I18n.Diagnostic("Invalid AirPlay Coupling format.", "b2bbd65d3a09"));
            byte type=bytes[offset++];int size=bytes[offset++];
            if(size>bytes.Length-offset)throw new IOException(I18n.Diagnostic("Incomplete AirPlay Coupling Response.", "d03aab7509c6"));
            var part=bytes.AsSpan(offset,size).ToArray();offset+=size;
            if(fields.TryGetValue(type,out var existing))
            {
                if(previous!=type || previousSize!=255)throw new IOException(I18n.Diagnostic("Ambiguous AirPlay Coupling Response.", "855db9403a0d"));
                fields[type]=AirPlayHapCrypto.Join(existing,part);
            }
            else fields.Add(type,part);
            previous=type;previousSize=size;
        }
        return fields;
    }
    private static Dictionary<byte,byte[]> Response(byte[] bytes,byte state)
    {
        var fields=Decode(bytes);
        if(fields.TryGetValue(Error,out var code))
            throw new IOException(code is [2]?I18n.Diagnostic("The AirPlay PIN or device signature has been rejected.", "58bf2a298f75"):
                code is [3] or [5]?"The AirPlay device temporarily blocks further pairing attempts.":
                code is [4]?"The AirPlay device’s pairing memory is full.":
                code is [7]?"The AirPlay device is busy with a different pairing.":"AirPlay coupling was rejected.");
        if(!fields.TryGetValue(State,out var sequence) || sequence.Length!=1 || sequence[0]!=state)
            throw new IOException(I18n.Diagnostic("The AirPlay coupling reports an unexpected response.", "86dd71297744"));
        return fields;
    }
    internal static byte[] Field(Dictionary<byte,byte[]> fields,byte key,int minimum,int maximum)
    {
        if(!fields.TryGetValue(key,out var value) || value.Length<minimum || value.Length>maximum)
            throw new IOException(I18n.Diagnostic("The AirPlay Coupling response contains invalid key data.", "e64660e1c737"));
        return value;
    }
    internal static bool ValidPin(string? pin)=>pin is {Length:4} && pin.All(char.IsAsciiDigit) ||
        pin is {Length:10} && pin[3]=='-' && pin[6]=='-' && pin.Where((_,index)=>index is not (3 or 6)).All(char.IsAsciiDigit);

    internal sealed class Pending:IDisposable
    {
        private readonly AirPlayHapTransport connection;
        private readonly string session;
        private readonly byte[] salt,receiverPublic;
        private int used;
        private Pending(AirPlayHapTransport connection,string session,byte[] salt,byte[] receiverPublic)
        {this.connection=connection;this.session=session;this.salt=salt;this.receiverPublic=receiverPublic;}
        internal static async Task<Pending> Open(Uri address,string session,CancellationToken token,LocalTheaterBinding? binding=null)
        {
            var connection=await AirPlayHapTransport.Connect(address,token,binding:binding).ConfigureAwait(false);
            try
            {
                await connection.Request("POST","/pair-pin-start",session,token,pairing:true).ConfigureAwait(false);
                var answer=Response(await connection.Request("POST","/pair-setup",session,token,
                    Encode((Method,[0]),(State,[1])),pairing:true).ConfigureAwait(false),2);
                return new(connection,session,Field(answer,Salt,16,16),Field(answer,PublicKey,1,384));
            }
            catch{connection.Dispose();throw;}
        }
        internal async Task<AirPlayPairing> Complete(string pin,CancellationToken token)
        {
            if(!ValidPin(pin))throw new FormatException(I18n.Diagnostic("Enter the AirPlay PIN displayed in full.", "48a83ea49496"));
            if(Interlocked.Exchange(ref used,1)!=0)throw new IOException(I18n.Diagnostic("The AirPlay coupling has already been used.", "c3d102b60cb4"));
            var seed=RandomNumberGenerator.GetBytes(32);
            byte[]? encryptKey=null,controllerSignKey=null,deviceSignKey=null;
            try
            {
                using var srp=AirPlayHapCrypto.Srp(pin,salt,receiverPublic);
                var proof=Response(await connection.Request("POST","/pair-setup",session,token,
                    Encode((State,[3]),(PublicKey,srp.PublicKey),(Proof,srp.ClientProof)),pairing:true).ConfigureAwait(false),4);
                if(!CryptographicOperations.FixedTimeEquals(Field(proof,Proof,64,64),srp.ServerProof))
                    throw new CryptographicException(I18n.Diagnostic("The AirPlay receiver did not cryptographically confirm the PIN.", "f72fd50fe25e"));
                encryptKey=AirPlayHapCrypto.Derive(srp.Key,"Pair-Setup-Encrypt-Salt","Pair-Setup-Encrypt-Info");
                controllerSignKey=AirPlayHapCrypto.Derive(srp.Key,"Pair-Setup-Controller-Sign-Salt","Pair-Setup-Controller-Sign-Info");
                var controllerId=Encoding.ASCII.GetBytes(Guid.NewGuid().ToString("D"));
                var controllerKey=AirPlayHapCrypto.SigningPublic(seed);
                var signature=AirPlayHapCrypto.Sign(seed,AirPlayHapCrypto.Join(controllerSignKey,controllerId,controllerKey));
                var message=AirPlayHapCrypto.Encrypt(encryptKey,"PS-Msg05",
                    Encode((Identifier,controllerId),(PublicKey,controllerKey),(Signature,signature)));
                var result=Response(await connection.Request("POST","/pair-setup",session,token,
                    Encode((State,[5]),(Encrypted,message)),pairing:true).ConfigureAwait(false),6);
                var device=Decode(AirPlayHapCrypto.Decrypt(encryptKey,"PS-Msg06",Field(result,Encrypted,16,8192)));
                var deviceId=Field(device,Identifier,1,256);
                var deviceKey=Field(device,PublicKey,32,32);
                deviceSignKey=AirPlayHapCrypto.Derive(srp.Key,"Pair-Setup-Accessory-Sign-Salt","Pair-Setup-Accessory-Sign-Info");
                AirPlayHapCrypto.Verify(deviceKey,AirPlayHapCrypto.Join(deviceSignKey,deviceId,deviceKey),Field(device,Signature,64,64));
                return new(Convert.ToBase64String(controllerId),Convert.ToBase64String(seed),
                    Convert.ToBase64String(deviceId),Convert.ToBase64String(deviceKey));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(seed);
                if(encryptKey!=null)CryptographicOperations.ZeroMemory(encryptKey);
                if(controllerSignKey!=null)CryptographicOperations.ZeroMemory(controllerSignKey);
                if(deviceSignKey!=null)CryptographicOperations.ZeroMemory(deviceSignKey);
            }
        }
        public void Dispose()=>connection.Dispose();
    }

    internal static async Task<AirPlayHapTransport> Verify(Service service,string session,CancellationToken token,IPAddress? adapter=null,bool screenKey=false,bool audioKey=false)
    {
        var pairing=service.AirPlayPairing??throw new FormatException(I18n.Diagnostic("Pair AirPlay device first.", "623f467b28c1"));
        var seed=Convert.FromBase64String(pairing.ControllerSeed);
        var controllerId=Convert.FromBase64String(pairing.ControllerId);
        var deviceId=Convert.FromBase64String(pairing.DeviceId);
        var deviceKey=Convert.FromBase64String(pairing.DevicePublicKey);
        var secret=RandomNumberGenerator.GetBytes(32);
        byte[]? shared=null,verifyKey=null,output=null,input=null,eventOutput=null,eventInput=null;
        AirPlayHapTransport? connection=null;
        try
        {
            if(seed.Length!=32 || controllerId.Length is <1 or >256 || deviceId.Length is <1 or >256 || deviceKey.Length!=32)
                throw new CryptographicException(I18n.Diagnostic("The stored AirPlay coupling data is invalid.", "9686d68980aa"));
            var publicKey=AirPlayHapCrypto.EphemeralPublic(secret);
            connection=await AirPlayHapTransport.Connect(AirPlayRenderer.Address(service.Url),token,adapter,service.TheaterBinding).ConfigureAwait(false);
            var response=Response(await connection.Request("POST","/pair-verify",session,token,
                Encode((State,[1]),(PublicKey,publicKey)),pairing:true,pairMix:screenKey).ConfigureAwait(false),2);
            var peer=Field(response,PublicKey,32,32);
            shared=AirPlayHapCrypto.Shared(secret,peer);
            verifyKey=AirPlayHapCrypto.Derive(shared,"Pair-Verify-Encrypt-Salt","Pair-Verify-Encrypt-Info");
            var reply=Decode(AirPlayHapCrypto.Decrypt(verifyKey,"PV-Msg02",Field(response,Encrypted,16,8192)));
            if(!CryptographicOperations.FixedTimeEquals(deviceId,Field(reply,Identifier,1,256)))
                throw new CryptographicException(I18n.Diagnostic("The AirPlay device identifier has changed.", "515f0a08d602"));
            AirPlayHapCrypto.Verify(deviceKey,AirPlayHapCrypto.Join(peer,deviceId,publicKey),Field(reply,Signature,64,64));
            var signature=AirPlayHapCrypto.Sign(seed,AirPlayHapCrypto.Join(publicKey,controllerId,peer));
            var encrypted=AirPlayHapCrypto.Encrypt(verifyKey,"PV-Msg03",Encode((Identifier,controllerId),(Signature,signature)));
            Response(await connection.Request("POST","/pair-verify",session,token,Encode((State,[3]),(Encrypted,encrypted)),
                pairing:true,pairMix:screenKey).ConfigureAwait(false),4);
            output=AirPlayHapCrypto.Derive(shared,"Control-Salt","Control-Write-Encryption-Key");
            input=AirPlayHapCrypto.Derive(shared,"Control-Salt","Control-Read-Encryption-Key");
            connection.Secure(output,input);
            if(screenKey)connection.SetScreenSecret(shared,true);
            if(audioKey)connection.SetAudioSecret(shared);
            eventOutput=AirPlayHapCrypto.Derive(shared,"Events-Salt","Events-Read-Encryption-Key");
            eventInput=AirPlayHapCrypto.Derive(shared,"Events-Salt","Events-Write-Encryption-Key");
            connection.SetEventKeys(eventOutput,eventInput);
            var completed=connection;connection=null;return completed;
        }
        finally
        {
            connection?.Dispose();
            CryptographicOperations.ZeroMemory(seed);CryptographicOperations.ZeroMemory(secret);
            if(shared!=null)CryptographicOperations.ZeroMemory(shared);
            if(verifyKey!=null)CryptographicOperations.ZeroMemory(verifyKey);
            if(output!=null)CryptographicOperations.ZeroMemory(output);
            if(input!=null)CryptographicOperations.ZeroMemory(input);
            if(eventOutput!=null)CryptographicOperations.ZeroMemory(eventOutput);
            if(eventInput!=null)CryptographicOperations.ZeroMemory(eventInput);
        }
    }

    // Transient HAP is the receiver-advertised, single-session pairing
    // mode for AirPlay playback. It never stores a long-term credential.
    internal static async Task<AirPlayHapTransport> Transient(Service service,string session,CancellationToken token,IPAddress adapter)
    {
        if(service.AirPlayPairing!=null)throw new FormatException(I18n.Diagnostic("Use the existing fixed AirPlay coupling.", "d7cd60864dd9"));
        AirPlayHapTransport? connection=null;
        byte[]? output=null,input=null,eventOutput=null,eventInput=null;
        try
        {
            connection=await AirPlayHapTransport.Connect(AirPlayRenderer.Address(service.Url),token,adapter,service.TheaterBinding).ConfigureAwait(false);
            byte[] info=await connection.Request("GET","/server-info",session,token,allowUnavailable:true).ConfigureAwait(false);
            if(info.Length==0)info=await connection.Rtsp("GET","/info",session,token,allowUnavailable:true).ConfigureAwait(false);
            if((AirPlayRenderer.ReportedFeatures(info)&((1UL<<43)|(1UL<<48)))==0)
                throw new IOException(I18n.Diagnostic("The selected receiver does not offer temporary AirPlay coupling.", "91082d2d0e7c"));
            await connection.Request("POST","/pair-pin-start",session,token,pairing:true,pairingVersion:4).ConfigureAwait(false);
            var response=Response(await connection.Request("POST","/pair-setup",session,token,
                Encode((Method,[0]),(State,[1]),(Flags,[0x10])),pairing:true,pairingVersion:4).ConfigureAwait(false),2);
            if(response.TryGetValue(Flags,out var flags)&&
                (flags.Length is <1 or >4||flags.Count(value=>value==0x10)!=1||flags.Any(value=>value is not (0 or 0x10))))
                throw new IOException(I18n.Diagnostic("The receiver does not accept the temporary AirPlay session.", "caea0ba50a38"));
            using var srp=AirPlayHapCrypto.Srp("3939",Field(response,Salt,16,16),Field(response,PublicKey,1,384));
            var proof=Response(await connection.Request("POST","/pair-setup",session,token,
                Encode((State,[3]),(PublicKey,srp.PublicKey),(Proof,srp.ClientProof)),pairing:true,pairingVersion:4).ConfigureAwait(false),4);
            if(!CryptographicOperations.FixedTimeEquals(Field(proof,Proof,64,64),srp.ServerProof))
                throw new CryptographicException(I18n.Diagnostic("The temporary AirPlay session was not confirmed by the recipient.", "16b9e7c5c635"));
            output=AirPlayHapCrypto.Derive(srp.Key,"Control-Salt","Control-Write-Encryption-Key");
            input=AirPlayHapCrypto.Derive(srp.Key,"Control-Salt","Control-Read-Encryption-Key");
            eventOutput=AirPlayHapCrypto.Derive(srp.Key,"Events-Salt","Events-Read-Encryption-Key");
            eventInput=AirPlayHapCrypto.Derive(srp.Key,"Events-Salt","Events-Write-Encryption-Key");
            connection.Secure(output,input);connection.SetEventKeys(eventOutput,eventInput);
            var result=connection;connection=null;return result;
        }
        finally
        {
            connection?.Dispose();
            foreach(var key in new[]{output,input,eventOutput,eventInput})if(key!=null)CryptographicOperations.ZeroMemory(key);
        }
    }
}
