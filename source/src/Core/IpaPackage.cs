using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;
using Org.BouncyCastle.Cms;

namespace MultiTunnelDL.Core;

public sealed record IpaInspectRequest(string? Path=null,string? Job=null,bool Confirm=false);
public sealed record IpaProvisioning(string? Name,DateTimeOffset? Expires,int? DeviceCount,bool? AllDevices,
    bool? Development,string? ApplicationIdentifier,bool? BundleMatches,bool CmsSignatureValid,string[] Entitlements);
public sealed record IpaExecutable(string[] Architectures,bool? HasCodeSignature,bool? Encrypted);
public sealed record IpaBundle(string ArchivePath,string Identifier,string Name,string Version,string Build,string MinimumOS,
    string[] Platforms,string[] Devices,string[] Capabilities,IpaExecutable? Executable,bool ResourceSeal,IpaProvisioning? Provisioning,
    string[] Notes);
public sealed record IpaPackageInfo(string Path,string FileName,long Bytes,string Sha256,long ExpandedBytes,int Entries,IpaBundle[] Bundles,
    string[] Notes);
public sealed record IpaDownloadRequest(string Url,string? Sha256=null,bool Confirm=false);
public sealed record IpaExportRequest(string Path,string Sha256,string Directory,bool Confirm=false);
public sealed record IpaExportResult(string Path,long Bytes,string Sha256);

internal static class IpaPackage
{
    private const int MetadataLimit=256*1024;
    internal static Dictionary<string,object?> Plist(byte[] bytes,int maximum=MetadataLimit)
    {
        if(bytes.Length>maximum)throw new IOException(I18n.Diagnostic("The Apple Property list is too big.", "64ebfc937b58"));
        if(bytes.AsSpan().StartsWith("bplist00"u8))return AirPlayPlist.ReadObject(bytes);
        using var stream=new MemoryStream(bytes,false);
        using var reader=XmlReader.Create(stream,new XmlReaderSettings{DtdProcessing=DtdProcessing.Ignore,XmlResolver=null,
            MaxCharactersInDocument=maximum,MaxCharactersFromEntities=0});
        var root=XDocument.Load(reader).Root;
        if(root?.Name!="plist"||root.Elements().SingleOrDefault() is not {} value||value.Name!="dict")
            throw new FormatException(I18n.Diagnostic("Invalid Apple Property List.", "93071567e037"));
        int nodes=8192;
        return (Dictionary<string,object?>)Read(value,0)!;
        object? Read(XElement entry,int depth)
        {
            if(depth>16||--nodes<0)throw new FormatException(I18n.Diagnostic("The Apple Property list is too complex.", "ba01e9fec74a"));
            switch(entry.Name.LocalName)
            {
                case "dict":
                    var children=entry.Elements().ToArray();
                    if(children.Length%2!=0||children.Length>2048)throw new FormatException(I18n.Diagnostic("Invalid property list dictionary.", "534fdee2f7b7"));
                    var map=new Dictionary<string,object?>(StringComparer.Ordinal);
                    for(int i=0;i<children.Length;i+=2)
                    {
                        if(children[i].Name!="key"||children[i].Value.Length is <1 or >256||
                            children[i].Value.Any(char.IsControl)||!map.TryAdd(children[i].Value,Read(children[i+1],depth+1)))
                            throw new FormatException(I18n.Diagnostic("Invalid or duplicate property list property.", "462932c736a0"));
                    }
                    return map;
                case "array":return entry.Elements().Select(item=>Read(item,depth+1)).ToArray();
                case "string":return entry.Value;
                case "integer":return long.Parse(entry.Value,NumberStyles.Integer,CultureInfo.InvariantCulture);
                case "real":return double.Parse(entry.Value,NumberStyles.Float,CultureInfo.InvariantCulture);
                case "true":return true;
                case "false":return false;
                case "date":return DateTimeOffset.Parse(entry.Value,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal);
                case "data":return Convert.FromBase64String(entry.Value);
                default:throw new FormatException(I18n.Diagnostic("Unknown property list property.", "3f77bc87fd24"));
            }
        }
    }
    private static object? Value(Dictionary<string,object?> map,string key)=>map.TryGetValue(key,out var result)?result:null;
    private static string Text(Dictionary<string,object?> map,string key,int limit=160)=>TvLibrary.Title(Value(map,key) as string,limit);
    private static string[] Strings(object? value)=>value is object?[] list?
        list.OfType<string>().Select(x=>TvLibrary.Title(x,128)).Where(x=>x.Length>0).Distinct(StringComparer.Ordinal).Take(128).ToArray():[];
    private static string[] DeviceFamilies(object? value)=>value is object?[] list?
        list.OfType<long>().Select(id=>id switch{1=>"iPhone / iPod touch",2=>"iPad",3=>"Apple TV",4=>"Apple Watch",6=>"Mac",7=>"Apple Vision",
            _=>"Equipment family "+id.ToString(CultureInfo.InvariantCulture)}).Distinct().ToArray():[];
    private static string[] RequiredCapabilities(object? value)=>value is Dictionary<string,object?> map?
        map.Where(x=>x.Value is bool).Select(x=>x.Key+((bool)x.Value!?"":" (not available)")).Take(128).ToArray():Strings(value);
    private static async Task<byte[]> Metadata(ZipArchiveEntry entry,CancellationToken token)
    {
        if(entry.Length is <1 or >MetadataLimit)throw new IOException(I18n.Diagnostic("The metadata of the app package is too large.", "ce32be0bb55f"));
        await using var stream=entry.Open();
        byte[] bytes=await Torrent.ReadBounded(stream,MetadataLimit,token).ConfigureAwait(false);
        if(bytes.LongLength!=entry.Length)throw new IOException(I18n.Diagnostic("The app metadata is incomplete.", "3e18531a1b79"));
        return bytes;
    }
    private static DateTimeOffset? Date(object? value)
    {
        if(value is DateTimeOffset actual)return actual;
        if(value is double seconds&&double.IsFinite(seconds)&&seconds is >-63000000000 and <252000000000)
            return new DateTimeOffset(2001,1,1,0,0,0,TimeSpan.Zero).AddSeconds(seconds);
        return null;
    }
    private static bool? MatchBundle(string identifier,string application)
    {
        if(identifier.Length==0||application.Length==0)return null;
        int dot=application.IndexOf('.');
        if(dot<1)return false;
        string pattern=application[(dot+1)..];
        return pattern=="*"||pattern.EndsWith(".*",StringComparison.Ordinal)&&identifier.StartsWith(pattern[..^1],StringComparison.Ordinal)||
            identifier.Equals(pattern,StringComparison.Ordinal);
    }
    private static IpaProvisioning ReadProvisioning(byte[] bytes,string identifier)
    {
        var cms=new CmsSignedData(bytes);
        var signers=cms.GetSignerInfos().GetSigners().ToArray();
        if(cms.SignedContent==null||signers.Length is <1 or >8)throw new FormatException(I18n.Diagnostic("No valid CMS profile content.", "336950eb3466"));
        bool signed=signers.All(signer=>
        {
            var certificates=cms.GetCertificates().EnumerateMatches(signer.SignerID).Take(2).ToArray();
            return certificates.Length==1&&signer.Verify(certificates[0]);
        });
        using var memory=new MemoryStream();cms.SignedContent.Write(memory);
        if(memory.Length>MetadataLimit)throw new IOException(I18n.Diagnostic("The embedded profile is too large.", "190bd160ebd9"));
        var profile=Plist(memory.ToArray());
        var entitlements=Value(profile,"Entitlements") as Dictionary<string,object?>??new();
        string app=Text(entitlements,"application-identifier",256);
        return new(Text(profile,"Name"),Date(Value(profile,"ExpirationDate")),(Value(profile,"ProvisionedDevices") as object?[])?.Length,
            Value(profile,"ProvisionsAllDevices") as bool?,Value(entitlements,"get-task-allow") as bool?,app.Length==0?null:app,
            MatchBundle(identifier,app),signed,entitlements.Keys.Order(StringComparer.Ordinal).Take(128).ToArray());
    }
    private static string Architecture(uint cpu,uint subtype)=>cpu switch
    {
        7=>"x86",0x01000007=>"x86-64",12=>"ARM",0x0100000C=>(subtype&0xFFFFFF)==2?"ARM64e":"ARM64",
        0x0200000C=>"ARM64_32",_=>"CPU 0x"+cpu.ToString("X8",CultureInfo.InvariantCulture)
    };
    private static async Task<IpaExecutable?> ReadExecutable(ZipArchiveEntry entry,CancellationToken token)
    {
        if(entry.Length<8)return null;
        await using var stream=entry.Open();
        byte[] first=new byte[8];await stream.ReadExactlyAsync(first,token).ConfigureAwait(false);
        uint magic=BinaryPrimitives.ReadUInt32BigEndian(first);
        bool little=magic is 0xCEFAEDFE or 0xCFFAEDFE or 0xBEBAFECA or 0xBFBAFECA;
        uint Word(ReadOnlySpan<byte> bytes)=>little?BinaryPrimitives.ReadUInt32LittleEndian(bytes):BinaryPrimitives.ReadUInt32BigEndian(bytes);
        if(magic is 0xCAFEBABE or 0xBEBAFECA or 0xCAFEBABF or 0xBFBAFECA)
        {
            uint count=Word(first.AsSpan(4));int size=magic is 0xCAFEBABF or 0xBFBAFECA?32:20;
            if(count is <1 or >32||8L+count*size>entry.Length)throw new IOException(I18n.Diagnostic("Invalid universal Mach-O-Header.", "0ef78ced1bda"));
            byte[] table=new byte[checked((int)count*size)];await stream.ReadExactlyAsync(table,token).ConfigureAwait(false);
            var architectures=new List<string>();
            for(int i=0;i<count;i++)architectures.Add(Architecture(Word(table.AsSpan(i*size)),Word(table.AsSpan(i*size+4))));
            return new(architectures.Distinct().ToArray(),null,null);
        }
        if(magic is not (0xFEEDFACE or 0xCEFAEDFE or 0xFEEDFACF or 0xCFFAEDFE))return null;
        int headerSize=magic is 0xFEEDFACF or 0xCFFAEDFE?32:28;
        if(entry.Length<headerSize)throw new IOException(I18n.Diagnostic("Incomplete Mach-O-Header.", "616d0d882b08"));
        byte[] rest=new byte[headerSize-8];
        await stream.ReadExactlyAsync(rest,token).ConfigureAwait(false);
        string architecture=Architecture(Word(first.AsSpan(4)),Word(rest));
        uint commands=Word(rest.AsSpan(8)),commandBytes=Word(rest.AsSpan(12));
        if(commands>4096||commandBytes>4*1024*1024||headerSize+(long)commandBytes>entry.Length)
            throw new IOException(I18n.Diagnostic("The Mach-O loading commands are invalid or too large.", "de092fcfb467"));
        byte[] data=new byte[(int)commandBytes];
        await stream.ReadExactlyAsync(data,token).ConfigureAwait(false);
        int offset=0;bool signature=false,encrypted=false;
        for(int i=0;i<commands;i++)
        {
            if(offset>data.Length-8)throw new IOException(I18n.Diagnostic("Incomplete Mach-O charge command.", "2a2e3451b952"));
            uint command=Word(data.AsSpan(offset)),size=Word(data.AsSpan(offset+4));
            if(size<8||size>data.Length-offset)throw new IOException(I18n.Diagnostic("Invalid Mach-O load command.", "69a02162bb63"));
            if(command==0x1D&&size>=16)
            {
                uint start=Word(data.AsSpan(offset+8)),length=Word(data.AsSpan(offset+12));
                signature=length>0&&(long)start+length<=entry.Length;
            }
            if((command is 0x21 or 0x2C)&&size>=20)encrypted|=Word(data.AsSpan(offset+16))!=0;
            offset+=(int)size;
        }
        if(offset!=data.Length)throw new IOException(I18n.Diagnostic("Inconsistent Mach-O charge commands.", "1ceac5bc5355"));
        return new([architecture],signature,encrypted);
    }
    private static bool AppBundle(string path)
    {
        string[] components=path.Split('/');
        return components.Length>=3&&components[0]=="Payload"&&components[1].EndsWith(".app",StringComparison.Ordinal)&&
            components[^1]=="Info.plist"&&(components[^2].EndsWith(".app",StringComparison.Ordinal)||components[^2].EndsWith(".appex",StringComparison.Ordinal));
    }
    private static bool ValidArchivePath(string value)=>value.Length is >0 and <=1024&&!value.Contains('\\')&&!value.Contains(':')&&
        !value.Any(char.IsControl)&&value.TrimEnd('/').Split('/').All(x=>x.Length>0&&x is not ("." or ".."));
    internal static async Task<IpaPackageInfo> Inspect(string path,CancellationToken token)
    {
        if(!Path.GetExtension(path).Equals(".ipa",StringComparison.OrdinalIgnoreCase))throw new FormatException("Select a local IPA file.");
        using var input=LocalShareFiles.Open(path);
        long length=input.Length;
        string digest=Convert.ToHexStringLower(await SHA256.HashDataAsync(input,token).ConfigureAwait(false));
        input.Position=0;using var zip=new ZipArchive(input,ZipArchiveMode.Read,true);
        if(zip.Entries.Count is <1 or >200000)throw new IOException(I18n.Diagnostic("The app package’s ZIP file list is too large or empty.", "a5b434b9363a"));
        var entries=new Dictionary<string,ZipArchiveEntry>(StringComparer.Ordinal);
        var notes=new List<string>();long expanded=0;int invalid=0;
        foreach(var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            if(!ValidArchivePath(entry.FullName)){invalid++;continue;}
            if(!entries.TryAdd(entry.FullName,entry))throw new IOException(I18n.Diagnostic("Duplicate file paths in the IPA package.", "6ee0fdde4d71"));
            expanded=checked(expanded+entry.Length);
        }
        if(invalid>0)notes.Add(invalid+" Invalid archive paths");
        var bundleEntries=entries.Values.Where(entry=>AppBundle(entry.FullName)).ToArray();
        if(bundleEntries.Length is <1 or >128||!bundleEntries.Any(x=>x.FullName.Count(c=>c=='/')==2))
            throw new IOException(I18n.Diagnostic("No unique iOS app structure found in the IPA package.", "7bdab2a89a77"));
        var bundles=new List<IpaBundle>();
        foreach(var info in bundleEntries.OrderBy(x=>x.FullName,StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            string prefix=info.FullName[..^"Info.plist".Length];
            var localNotes=new List<string>();
            Dictionary<string,object?> map;
            try{map=Plist(await Metadata(info,token).ConfigureAwait(false));}
            catch(Exception error)when(error is IOException or FormatException or XmlException or OverflowException)
            {notes.Add(prefix+" · Info.plist not readable");continue;}
            string identifier=Text(map,"CFBundleIdentifier",256),name=Text(map,"CFBundleDisplayName");
            if(name.Length==0)name=Text(map,"CFBundleName");
            if(name.Length==0)name=prefix.TrimEnd('/').Split('/')[^1];
            string executable=Value(map,"CFBundleExecutable") as string??"";
            IpaExecutable? binary=null;IpaProvisioning? provisioning=null;
            if(executable.Length>0&&ValidArchivePath(executable)&&!executable.Contains('/')&&entries.TryGetValue(prefix+executable,out var binaryEntry))
            {
                try{binary=await ReadExecutable(binaryEntry,token).ConfigureAwait(false);}
                catch(IOException){localNotes.Add("Mach-O header not readable");}
            }
            if(binary==null)localNotes.Add("No readable Mach-O program found");
            if(entries.TryGetValue(prefix+"embedded.mobileprovision",out var profile))
            {
                try{provisioning=ReadProvisioning(await Metadata(profile,token).ConfigureAwait(false),identifier);}
                catch(Exception error)when(error is not (OutOfMemoryException or OperationCanceledException))
                {localNotes.Add("Embedded Deployment Profile Not Readable");}
            }
            if(identifier.Length==0)localNotes.Add("Bundle ID is missing");
            bundles.Add(new(prefix,identifier,name,Text(map,"CFBundleShortVersionString"),Text(map,"CFBundleVersion"),Text(map,"MinimumOSVersion"),
                Strings(Value(map,"CFBundleSupportedPlatforms")),DeviceFamilies(Value(map,"UIDeviceFamily")),RequiredCapabilities(Value(map,"UIRequiredDeviceCapabilities")),
                binary,entries.ContainsKey(prefix+"_CodeSignature/CodeResources"),provisioning,localNotes.ToArray()));
        }
        if(bundles.Count==0)throw new IOException(I18n.Diagnostic("The IPA app metadata could not be read.", "35bed78d2939"));
        if(bundles.Count(x=>x.ArchivePath.Count(c=>c=='/')==2)>1)notes.Add("Multiple main app bundles exist");
        return new(path,Path.GetFileName(path),length,digest,expanded,entries.Count,bundles.ToArray(),notes.ToArray());
    }
    internal static async Task<IpaExportResult> Export(IpaExportRequest request,Func<bool> allowed,CancellationToken token)
    {
        string file=LocalShareFiles.ValidatePath(request.Path),folder=LocalShareFiles.ValidateLocalOutputDirectory(request.Directory);
        if(!Path.GetExtension(file).Equals(".ipa",StringComparison.OrdinalIgnoreCase)||request.Sha256.Length!=64||!request.Sha256.All(char.IsAsciiHexDigit))
            throw new FormatException(I18n.Diagnostic("Specify a checked IPA file and its SHA-256 checksum.", "965048cb93a8"));
        string target=Path.Combine(folder,LocalSendProtocol.FileName(Path.GetFileName(file)));
        if(target.Equals(file,StringComparison.OrdinalIgnoreCase))throw new IOException("The IPA file is already in the selected folder.");
        if(!Directory.Exists(folder)||File.Exists(target))throw new IOException("Select an existing folder without a file of the same name.");
        using var input=LocalShareFiles.Open(file);
        if(new DriveInfo(Path.GetPathRoot(folder)!).AvailableFreeSpace<input.Length)throw new IOException("Too little free memory for the copy.");
        string temporary=Path.Combine(folder,".mtdl-ipa-"+Guid.NewGuid().ToString("N")+".part");
        bool created=false;
        try
        {
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);long bytes=0;
            await using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous))
            {
                created=true;byte[] buffer=new byte[65536];
                while(true){if(!allowed())throw new IOException(I18n.Diagnostic("The IPA export was revoked.", "5ff5586f0305"));
                    int n=await input.ReadAsync(buffer,token).ConfigureAwait(false);if(n==0)break;
                    await output.WriteAsync(buffer.AsMemory(0,n),token).ConfigureAwait(false);hash.AppendData(buffer,0,n);bytes+=n;}
                await output.FlushAsync(token).ConfigureAwait(false);
            }
            string digest=Convert.ToHexStringLower(hash.GetHashAndReset());
            if(bytes!=input.Length||!digest.Equals(request.Sha256,StringComparison.OrdinalIgnoreCase))
                throw new IOException(I18n.Diagnostic("The selected IPA file has been changed since the check.", "3e5f4d58fb5b"));
            token.ThrowIfCancellationRequested();
            if(!allowed()||LocalShareFiles.ValidateLocalOutputDirectory(folder)!=folder)throw new IOException(I18n.Diagnostic("The destination folder or release has been changed.", "decd6018597a"));
            File.Move(temporary,target,false);created=false;
            return new(target,bytes,digest);
        }
        finally{if(created)try{File.Delete(temporary);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
}
