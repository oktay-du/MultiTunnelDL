using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

// The two detached signatures are part of this build. They attest a reviewed set
// of bytes under our own release key. They do not establish Microsoft authorship.
internal static partial class ModelTrust
{
    internal static bool Verified(byte[] data,bool image)
    {
        using var verifier=ECDsa.Create();
        var key=Convert.FromBase64String(PublicKey);
        verifier.ImportSubjectPublicKeyInfo(key,out int length);
        return length==key.Length && verifier.VerifyData(data,
            Convert.FromBase64String(image?PictureSignature:TextSignature),HashAlgorithmName.SHA256);
    }
    internal static float[] VisionWeights()
    {
        var raw=Convert.FromBase64String(LearnedWeights);
        if(raw.Length!=144)throw new InvalidDataException(I18n.Diagnostic("Image model incomplete.", "7984e2057ba7"));
        var weights=new float[36];
        Buffer.BlockCopy(raw,0,weights,0,raw.Length);
        if(!Verified(LocalVisionModel.Graph(144,96,weights),true))
            throw new InvalidDataException(I18n.Diagnostic("The signature of the image model is invalid.", "962631a3d4e6"));
        return weights;
    }
    private static readonly Lazy<Dictionary<string,(long Size,string Sha)>> Approved=new(ReadManifest);
    private static Dictionary<string,(long Size,string Sha)> ReadManifest()
    {
        byte[] data=Convert.FromBase64String(PackageData);
        if(!Verified(data,false))throw new InvalidDataException(I18n.Diagnostic("Model signature invalid.", "74c9281679fe"));
        var entries=Encoding.UTF8.GetString(data).Split('\n');
        if(entries[0]!="MultiTunnelDL/Phi3/cpu/1")throw new InvalidDataException();
        var files=new Dictionary<string,(long,string)>(StringComparer.OrdinalIgnoreCase);
        foreach(var line in entries.Skip(1)){
            string[] fields=line.Split('|');
            if(fields.Length!=3 || !long.TryParse(fields[1],out long n) || n<=0 || fields[2].Length!=64 ||
                fields[0].Length==0 || fields[0][0]=='.' ||
                fields[0].Any(c=>!char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.')))throw new InvalidDataException();
            files.Add(fields[0],(n,fields[2]));
        }
        if(files.Count!=23 || !files.ContainsKey(Worker))throw new InvalidDataException();
        return files;
    }
    internal const string Worker="MultiTunnelDL.Phi3.exe";
    internal static string Folder=>Path.Combine(AppContext.BaseDirectory,"Models","Phi3");

    // This is deliberately a presence indicator, never an execution decision.
    internal static bool Present {
        get{
            try{return HasPackageDirectory() && File.Exists(Path.Combine(Folder,Worker));}
            catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or FormatException){return false;}
        }
    }
    internal static bool HasPackageDirectory()
    {
        // Check each ancestor in order, before even looking up the next component.
        var path=LocalShareFiles.ValidateVolumePath(Folder);
        var part=Path.GetPathRoot(path)!;
        foreach(string child in path[part.Length..].Split(Path.DirectorySeparatorChar)){
            part=Path.Combine(part,child);
            FileAttributes attrs;
            try{attrs=File.GetAttributes(part);}
            catch(Exception ex) when(ex is FileNotFoundException or DirectoryNotFoundException){return false;}
            if((attrs & (FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)
                throw new InvalidDataException(I18n.Diagnostic("Invalid local model path.", "24990734f5e2"));
        }
        return true;
    }
    internal static void CheckNames(string folder)
    {
        if(folder!=Folder || !HasPackageDirectory())throw new InvalidDataException(I18n.Diagnostic("Local model package is missing.", "258ab5186a57"));
        var names=Directory.GetFileSystemEntries(folder);
        if(names.Length!=Approved.Value.Count || names.Any(x=>!Approved.Value.ContainsKey(Path.GetFileName(x))))
            throw new InvalidDataException(I18n.Diagnostic("Unexpected files in the model folder.", "812df05a95c9"));
    }

    // Hold read-only handles through the entire run. Verify the graph, external
    // tensor, tokenizer, exact search settings, native helper and runtime together.
    internal sealed class Lease:IDisposable
    {
        private readonly List<FileStream> locked=[];
        public void Dispose(){foreach(var file in locked)file.Dispose();locked.Clear();}
        internal static Lease Verify(CancellationToken token)
        {
            AiPreferences.RequireLocal();
            token.ThrowIfCancellationRequested();
            CheckNames(Folder);
            var lease=new Lease();
            try{
                var buffer=new byte[1024*1024];
                foreach(var (name,expected) in Approved.Value.OrderBy(p=>p.Value.Size)){
                    token.ThrowIfCancellationRequested();
                    var file=LocalShareFiles.Open(Path.Combine(Folder,name));
                    lease.locked.Add(file);
                    if(file.Length!=expected.Size)throw new InvalidDataException();
                    using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    for(long remaining=expected.Size;remaining>0;){
                        token.ThrowIfCancellationRequested();
                        if((remaining & 0x3ffffff)<buffer.Length)AiPreferences.RequireLocal();
                        int count=(int)Math.Min(remaining,buffer.Length);
                        file.ReadExactly(buffer.AsSpan(0,count));
                        sha.AppendData(buffer,0,count);
                        remaining-=count;
                    }
                    if(!CryptographicOperations.FixedTimeEquals(sha.GetHashAndReset(),Convert.FromHexString(expected.Sha)))
                        throw new InvalidDataException(I18n.Diagnostic("The model package deviates from the signed status.", "43d9b16ff6a4"));
                }
                CheckNames(Folder);
                AiPreferences.RequireLocal();
                return lease;
            }catch{lease.Dispose();throw;}
        }
    }
}
