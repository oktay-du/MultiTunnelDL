using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;

internal static class Files
{
    internal const string Gui="MultiTunnelDL starten.exe";
    const string Prefix="MultiTunnelDL/";
    static Stream Resource(string name)=>typeof(Files).Assembly.GetManifestResourceStream(name)??throw new InvalidDataException();
    static string Digest(Stream input){
        using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(input)).Replace("-","").ToLowerInvariant();
    }
    static string Existing(string path){
        if(!File.Exists(path))return null;
        using(var input=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None))return Digest(input);
    }
    static void Check(string path){
        for(var p=path;p!=null;p=Path.GetDirectoryName(p)){
            try{
                if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new IOException("Verknüpfter Pfad. Bitte einen lokalen Ordner ohne Umleitungen wählen.");
            }catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
        }
    }
    static bool HasApp(string folder)=>File.Exists(Path.Combine(folder,"MultiTunnelDL.exe")) &&
        File.Exists(Path.Combine(folder,"MultiTunnelDL.dll"));
    internal static bool Installed(string root)=>HasApp(Path.Combine(root,"dist","Windows")) || HasApp(Path.Combine(root,"Windows"));
    internal static string Root(string destination){
        if(string.IsNullOrWhiteSpace(destination) || !Path.IsPathRooted(destination) ||
            (Path.DirectorySeparatorChar=='\\' && (destination.Length<3 || destination[1]!=':' ||
             (destination[2]!='\\' && destination[2]!='/'))))throw new IOException("Bitte einen vollständigen lokalen Pfad wählen.");
        var folder=new DirectoryInfo(Path.GetFullPath(destination));
        if(folder.Name.Equals("Windows",StringComparison.OrdinalIgnoreCase) && HasApp(folder.FullName)){
            folder=folder.Parent;
            if(folder!=null && folder.Name.Equals("dist",StringComparison.OrdinalIgnoreCase))folder=folder.Parent;
        }else if(folder.Name.Equals("dist",StringComparison.OrdinalIgnoreCase) && HasApp(Path.Combine(folder.FullName,"Windows")))
            folder=folder.Parent;
        if(folder==null || folder.Parent==null || folder.FullName.StartsWith(@"\\",StringComparison.Ordinal))
            throw new IOException("Wähle den lokalen MultiTunnelDL-Ordner.");
        string root=folder.FullName.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
        if(HasApp(Path.Combine(root,"dist","Windows")) && HasApp(Path.Combine(root,"Windows")))
            throw new IOException("Hier liegen zwei Installationen. Bitte zuerst die Ordner trennen.");
        return root;
    }
    internal static string Apply(string destination){
        string root=Root(destination);
        Check(root);
        bool flat=HasApp(Path.Combine(root,"Windows"));
        bool upgrade=Installed(root);
        if(!upgrade && Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
            throw new IOException("Keine Installation erkannt. Bitte den Programmordner oder einen leeren Ordner wählen.");
        var entries=new Dictionary<string,ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        var known=new HashSet<string>(StringComparer.Ordinal);
        using(var reader=new StreamReader(Resource("previous"))){
            string line;
            while((line=reader.ReadLine())!=null)known.Add(line);
        }
        var changes=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var hashes=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        using(var stream=Resource("app.zip"))
        using(var zip=new ZipArchive(stream,ZipArchiveMode.Read)){
            foreach(var entry in zip.Entries){
                if(!entry.FullName.StartsWith(Prefix,StringComparison.Ordinal))throw new InvalidDataException();
                string name=entry.FullName.Substring(Prefix.Length);
                if(name.Split('/').Any(s=>s==""||s=="."||s==".."||s.IndexOfAny(Path.GetInvalidFileNameChars())>=0))
                    throw new InvalidDataException();
                if(flat && name.StartsWith("dist/Windows/",StringComparison.Ordinal))name=name.Substring(5);
                entries.Add(name,entry);
                var path=Path.Combine(root,name);
                if(Directory.Exists(path))throw new IOException("Ordner anstelle einer Programmdatei: "+name);
                Check(path);
                using(var input=entry.Open())hashes.Add(name,Digest(input));
                var old=Existing(path);
                if(old==hashes[name])continue;
                if(old!=null && !known.Contains(old+"  "+name))
                    throw new IOException("Abweichende Datei bleibt unverändert. Update gestoppt.\n"+name);
                changes.Add(name,old);
            }
            if(!hashes.ContainsKey(Gui) || !hashes.ContainsKey(flat?"Windows/MultiTunnelDL.exe":"dist/Windows/MultiTunnelDL.exe"))throw new InvalidDataException();
            if(changes.Count==0)return "Alle Programmdateien sind aktuell.";
            string id=Guid.NewGuid().ToString("N");
            string stage=Path.Combine(root,".install-"+id),backup=Path.Combine(root,"Safety"+id);
            var written=new List<string>();
            try{
                foreach(var name in changes.Keys){
                    var path=Path.Combine(stage,name);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using(var output=File.Open(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    using(var input=entries[name].Open())input.CopyTo(output);
                    if(Existing(path)!=hashes[name])throw new InvalidDataException();
                }
                foreach(var pair in changes){
                    string path=Path.Combine(root,pair.Key);
                    Check(path);
                    if(Existing(path)!=pair.Value)throw new IOException("Datei während des Updates geändert. Bitte erneut prüfen.");
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    string next=Path.Combine(stage,pair.Key);
                    if(pair.Value==null)File.Move(next,path);
                    else{
                        string previous=Path.Combine(backup,pair.Key);
                        Directory.CreateDirectory(Path.GetDirectoryName(previous));
                        File.Replace(next,path,previous);
                    }
                    written.Add(pair.Key);
                    if(Existing(path)!=hashes[pair.Key])throw new IOException("Schreibprüfung fehlgeschlagen: "+pair.Key);
                }
                if(!upgrade)return "Installation abgeschlossen. Starte die App über „MultiTunnelDL starten.exe“.";
                return "Update abgeschlossen. Einstellungen bleiben erhalten."+
                    (Directory.Exists(backup)?"\nProgrammsicherung: "+backup:"");
            }catch{
                bool failed=false;
                written.Reverse();
                foreach(string name in written){
                    try{
                        string path=Path.Combine(root,name);
                        if(Existing(path)!=hashes[name])throw new IOException();
                        if(changes[name]==null)File.Delete(path);
                        else File.Replace(Path.Combine(backup,name),path,null);
                    }catch{failed=true;}
                }
                if(failed)throw new IOException("Wiederherstellung unvollständig. Bitte Sicherung prüfen: "+backup);
                throw;
            }finally{
                try{if(Directory.Exists(stage))Directory.Delete(stage,true);}catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
    }
}
