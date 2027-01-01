using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;

// The bootstrapper targets the .NET Framework included with Windows 10/11.
// Nothing from the downloaded archives is run during extraction.
internal static class Runtime
{
    internal const string Version = "10.0.16";
    internal const long Total = 48560117L + 39173088L;
    internal static readonly string[] Names = { "aspnetcore-runtime", "windowsdesktop" };
    static readonly long[] Sizes = { 48560117, 39173088 };
    static readonly string[] Hashes = {
        "f269067d5c062825b6fde8a098fe04454827dc33f61a553214526b436199d717dd800e601e4c357deb49662614ce30a1cc7e809b6d12ee0e6c8bacf94beb6c8f",
        "081637c3a6da892d79d44b7590bbfb5d773788999b91b56dc3a944bc292f5c52a158861b3d71f685037702604aec89e48b2d938407d44b582eb80513de361a76"
    };
    const string Microsoft = "https://builds.dotnet.microsoft.com/dotnet/";
    static readonly string[] Urls = {
        Microsoft+"aspnetcore/Runtime/"+Version+"/aspnetcore-runtime-"+Version+"-win-x64.zip",
        Microsoft+"WindowsDesktop/"+Version+"/windowsdesktop-runtime-"+Version+"-win-x64.zip"
    };

    internal static bool HasDesktop(string root)
    {
        if(string.IsNullOrEmpty(root) || !File.Exists(Path.Combine(root,"dotnet.exe")))return false;
        try {
            foreach(string dir in Directory.GetDirectories(Path.Combine(root,"shared","Microsoft.WindowsDesktop.App"),"10.0.*")) {
                System.Version v;
                if(!System.Version.TryParse(Path.GetFileName(dir),out v) || v.Major!=10 || v.Minor!=0 ||
                   !File.Exists(Path.Combine(dir,"System.Windows.Forms.dll")))continue;
                foreach(string core in Directory.GetDirectories(Path.Combine(root,"shared","Microsoft.NETCore.App"),"10.0.*")) {
                    System.Version c;
                    if(System.Version.TryParse(Path.GetFileName(core),out c) && c>=v &&
                       File.Exists(Path.Combine(core,"coreclr.dll")) && Directory.Exists(Path.Combine(root,"host","fxr")))return true;
                }
            }
        } catch(IOException){} catch(UnauthorizedAccessException){}
        return false;
    }
    static string Digest(HashAlgorithm hash, Stream input)
    {
        using(hash) return BitConverter.ToString(hash.ComputeHash(input)).Replace("-","").ToLowerInvariant();
    }
    static bool Redirected(string path) => (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0;

    // Verify the complete local tree, including the host and native dependencies.
    internal static bool Verified(string root,CancellationToken cancel)
    {
        if(!Directory.Exists(root))return false;
        try {
            var files=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            using(var r=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("runtime.sha256"))) {
                string line;
                while((line=r.ReadLine())!=null)files.Add(Path.Combine(root,line.Substring(66).Replace('/',Path.DirectorySeparatorChar)),line.Substring(0,64));
            }
            var dirs=new Stack<string>();dirs.Push(root);
            while(dirs.Count>0) {
                string current=dirs.Pop();
                if(Redirected(current))return false;
                foreach(string f in Directory.EnumerateFileSystemEntries(current)) {
                    cancel.ThrowIfCancellationRequested();
                    if(Redirected(f))return false;
                    if(Directory.Exists(f)){dirs.Push(f);continue;}
                    string expected;
                    if(!files.TryGetValue(f,out expected))return false;
                    using(var input=File.OpenRead(f)) if(Digest(SHA256.Create(),input)!=expected)return false;
                    files.Remove(f);
                }
            }
            return files.Count==0 && HasDesktop(root);
        } catch(IOException){return false;} catch(UnauthorizedAccessException){return false;}
    }

    internal static void Install(string cache,HttpClient client,Action<string,int> progress,CancellationToken cancel)
    {
        string parent=Path.GetDirectoryName(cache);
        Directory.CreateDirectory(parent);
        if(Redirected(parent))throw new IOException("The runtime folder is redirected.");
        using(var gate=new FileStream(Path.Combine(parent,"setup.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)) {
            if(Verified(cache,cancel))return;
            var temp=Path.Combine(parent,"setup-"+Guid.NewGuid().ToString("N"));
            var stage=Path.Combine(temp,"runtime");
            Directory.CreateDirectory(stage);
            try {
                long received=0;
                for(int i=0;i<Urls.Length;i++) {
                    cancel.ThrowIfCancellationRequested();
                    string label=i==0?".NET und API":"Windows Desktop";
                    string path=Path.Combine(temp,Names[i]+".zip");
                    using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None)) {
                        using(var request=new HttpRequestMessage(HttpMethod.Get,Urls[i]))
                        using(var response=client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancel).GetAwaiter().GetResult()) {
                            response.EnsureSuccessStatusCode();
                            using(var input=response.Content.ReadAsStreamAsync().GetAwaiter().GetResult()) {
                                byte[] buffer=new byte[131072];int n;
                                while((n=input.ReadAsync(buffer,0,buffer.Length,cancel).GetAwaiter().GetResult())>0) {
                                    if(stream.Length+n>Sizes[i])throw new InvalidDataException("Unexpected package size.");
                                    stream.Write(buffer,0,n);received+=n;
                                    progress(label+" Loading from Microsoft",(int)(92*received/Total));
                                }
                            }
                        }
                        stream.Position=0;
                        if(stream.Length!=Sizes[i] || Digest(SHA512.Create(),stream)!=Hashes[i])
                            throw new InvalidDataException("The Microsoft package is damaged or incomplete.");
                        cancel.ThrowIfCancellationRequested();
                        progress(label+" entpacken",(int)(92*received/Total));
                        stream.Position=0;
                        using(var zip=new ZipArchive(stream,ZipArchiveMode.Read))
                        {
                            foreach(var entry in zip.Entries) {
                                cancel.ThrowIfCancellationRequested();
                                string target=Path.GetFullPath(Path.Combine(stage,entry.FullName));
                                if(!target.StartsWith(stage+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                                    throw new InvalidDataException("Invalid file path in the package.");
                                Directory.CreateDirectory(Path.GetDirectoryName(target));
                                using(var source=entry.Open())
                                using(var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                                    source.CopyTo(output);
                            }
                        }
                    }
                }
                progress("Checking files",95);
                if(!Verified(stage,cancel))throw new InvalidDataException("Prüfung der .NET-Dateien fehlgeschlagen.");
                cancel.ThrowIfCancellationRequested();
                if(Directory.Exists(cache)) {
                    if(Redirected(cache))throw new IOException("The local runtime is redirected.");
                    Directory.Move(cache,cache+".alt-"+Guid.NewGuid().ToString("N"));
                }
                Directory.Move(stage,cache);
            } finally {
                try{Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
    }
}
