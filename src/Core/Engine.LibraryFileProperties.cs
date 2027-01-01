using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record LibraryFilePropertyRequest(string Id,bool InspectMedia=true,bool ComputeHash=false,bool VerifySignature=false);
public sealed record LibrarySoftwareProperties(string Architecture,bool Library,bool Managed,string? Product,string? ProductVersion,
    string? FileVersion,string? Publisher,string? Description);
public sealed record LibraryFileProperties(string Id,string Name,string Category,string Extension,string? DetectedFormat,
    long Bytes,DateTime ModifiedUtc,bool Package,int? Members,string? Identity,string? Sha256,FileChecksumResult? Integrity,
    InspectionResult? Signature,LibrarySoftwareProperties? Software,TheaterMediaInspection? Media,string? MediaStatus);

public sealed partial class Engine
{
    private DownloadItem LibraryPropertyItem(string id)
    {
        if(string.IsNullOrWhiteSpace(id)||id.Length>192)throw new FormatException(I18n.Diagnostic("Select a file from the media library.", "5fdd70555652"));
        if(id.StartsWith("file-",StringComparison.Ordinal))
        {
            var local=TheaterCatalog.Snapshot().Files.GetValueOrDefault(id)??
                throw new FormatException(I18n.Diagnostic("The library entry has been removed.", "f35bdcec25b7"));
            _=TheaterCatalog.PlaybackFile(id);
            return TheaterCatalog.Link(local);
        }
        return ContentJob(id);
    }

    public async Task<LibraryFileProperties> InspectLibraryFile(LibraryFilePropertyRequest request,CancellationToken token)
    {
        string root,ffmpeg,category;
        DownloadItem item;
        lock(gate)
        {
            TvLibrary.Require();
            root=Storage.Root;item=LibraryPropertyItem(request.Id);ffmpeg=state.Settings.HlsFfmpegPath;
            var card=TheaterCatalog.Snapshot().Cards.GetValueOrDefault(item.Id)??new();
            category=TheaterCatalog.SectionFor(item,card,[]);
        }
        string path=LocalShareFiles.ValidatePath(item.File);
        string name=TvLibrary.Title(Path.GetFileName(path),260),extension=Path.GetExtension(path).ToLowerInvariant();
        if(Directory.Exists(path))
        {
            if(!item.OwnedOutput||item.Kind is not ("torrent" or "torrent-i2p" or "usenet"))
                throw new FormatException(I18n.Diagnostic("Select your own finished package folder.", "0104948fe1e2"));
            ContentIdentity? identity=null;
            if(request.ComputeHash)
                identity=await ContentFiles.Identify(item,token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            lock(gate){TvLibrary.Require(root);CurrentContentJob(item);}
            return new(item.Id,name,category,"","package",identity?.Length??item.Bytes,Directory.GetLastWriteTimeUtc(path),true,
                identity?.Files.Length,identity?.Key,null,null,null,null,null,null);
        }
        await using var input=LocalShareFiles.Open(path,true);
        var modified=File.GetLastWriteTimeUtc(input.SafeFileHandle);
        long bytes=input.Length;
        string sample=LocalShareFiles.SampleSha256(input);
        byte[] header=new byte[(int)Math.Min(1024,bytes)];
        await input.ReadExactlyAsync(header,token).ConfigureAwait(false);
        string? detected=LibraryFileHeader(header);
        LibrarySoftwareProperties? software=null;
        if(detected=="mz")
        {
            input.Position=0;
            software=ReadLibraryExecutable(input);
            if(software!=null)detected="pe";
        }
        FileChecksumResult? integrity=null;
        InspectionResult? signature=null;
        string? hash=null;
        if(request.ComputeHash||request.VerifySignature)
        {
            TvLibrary.Require(root);
            if(item.Kind!=TheaterCatalog.LocalKind)
            {
                var review=await InspectFile(item.Id,request.VerifySignature,token).ConfigureAwait(false);
                if(review.Length!=bytes||review.ModifiedUtc!=modified)throw new IOException(I18n.Diagnostic("The file was changed during the exam.", "d88f8f3c992c"));
                (hash,integrity,signature)=(review.Sha256,review.Integrity,review.Signature);
            }
            else
            {
                input.Position=0;
                hash=ContentFiles.Hex(await SHA256.HashDataAsync(input,token).ConfigureAwait(false));
                integrity=new("SHA256",hash.ToUpperInvariant(),null,DateTimeOffset.UtcNow);
                if(request.VerifySignature)
                    signature=new(await Task.Run(()=>AuthenticodeCheck.Verify(input),token).ConfigureAwait(false),DateTimeOffset.UtcNow);
            }
        }
        TheaterMediaInspection? media=null;
        string? mediaStatus=null;
        if(request.InspectMedia&&TheaterMediaFiles.Supported(path))
        {
            TvLibrary.Require(root);
            try{media=await InspectTheaterMedia(item.Id,token).ConfigureAwait(false);mediaStatus=media.Status;}
            catch(Exception error)when(error is IOException or FormatException or UnauthorizedAccessException or
                System.Text.Json.JsonException or InvalidOperationException)
            {mediaStatus="The media traces could not be read in full.";}
        }
        token.ThrowIfCancellationRequested();
        lock(gate)
        {
            TvLibrary.Require(root);
            if(item.Kind==TheaterCatalog.LocalKind)
            {
                var current=LibraryPropertyItem(item.Id);
                if(current.File!=item.File||current.Bytes!=item.Bytes)throw new IOException(I18n.Diagnostic("The library entry has been changed.", "46b197578889"));
            }
            else CurrentContentJob(item);
            if(input.Length!=bytes||File.GetLastWriteTimeUtc(input.SafeFileHandle)!=modified||
                LocalShareFiles.SampleSha256(input)!=sample||request.InspectMedia&&state.Settings.HlsFfmpegPath!=ffmpeg)
                throw new IOException(I18n.Diagnostic("File or media helpers were changed during the exam.", "551a8d418da7"));
        }
        return new(item.Id,name,category,extension,detected,bytes,modified,false,null,hash==null?null:"sha256:"+hash,hash,
            integrity,signature,software,media,mediaStatus);
    }

    private static string? LibraryFileHeader(ReadOnlySpan<byte> header)
    {
        if(header.StartsWith("MZ"u8))return "mz";
        if(header.StartsWith("%PDF-"u8))return "pdf";
        if(header.StartsWith("PK\u0003\u0004"u8)||header.StartsWith("PK\u0005\u0006"u8))return "zip";
        if(header.StartsWith("Rar!\u001a\u0007"u8))return "rar";
        if(header.StartsWith(new byte[]{0x37,0x7a,0xbc,0xaf,0x27,0x1c}))return "7z";
        if(header.StartsWith(new byte[]{0x1f,0x8b}))return "gzip";
        if(header.StartsWith(new byte[]{0xfd,0x37,0x7a,0x58,0x5a,0x00}))return "xz";
        if(header.StartsWith(new byte[]{0x89,0x50,0x4e,0x47,0x0d,0x0a,0x1a,0x0a}))return "png";
        if(header.StartsWith(new byte[]{0xff,0xd8,0xff}))return "jpeg";
        if(header.StartsWith("GIF87a"u8)||header.StartsWith("GIF89a"u8))return "gif";
        if(header.StartsWith("fLaC"u8))return "flac";
        if(header.StartsWith("OggS"u8))return "ogg";
        if(header.StartsWith("ID3"u8))return "id3-audio";
        if(header.StartsWith(new byte[]{0x1a,0x45,0xdf,0xa3}))return "ebml";
        if(header.StartsWith("SQLite format 3\0"u8))return "sqlite";
        if(header.StartsWith(new byte[]{0x7f,0x45,0x4c,0x46}))return "elf";
        if(header.Length>=12)
        {
            if(header.Slice(4,4).SequenceEqual("ftyp"u8))return "iso-bmff";
            if(header.StartsWith("RIFF"u8)||header.StartsWith("RF64"u8))
            {
                if(header.Slice(8,4).SequenceEqual("WAVE"u8))return "wave";
                if(header.Slice(8,4).SequenceEqual("WEBP"u8))return "webp";
                if(header.Slice(8,4).SequenceEqual("AVI "u8))return "avi";
            }
        }
        if(TransportStreamSignal.HasPacketLayout(header))return "mpeg-ts";
        return null;
    }

    private static LibrarySoftwareProperties? ReadLibraryExecutable(FileStream file)
    {
        try
        {
            using var reader=new PEReader(file,PEStreamOptions.LeaveOpen);
            var headers=reader.PEHeaders;
            if(headers.PEHeader==null)return null;
            var coff=headers.CoffHeader;
            FileVersionInfo? version=null;
            if(OperatingSystem.IsWindows())
            {
                try{version=FileVersionInfo.GetVersionInfo(file.Name);}
                catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){}
            }
            static string? Text(string? value)=>TvLibrary.Title(value,240) is {Length:>0} cleaned?cleaned:null;
            return new(coff.Machine.ToString(),(coff.Characteristics&Characteristics.Dll)!=0,headers.CorHeader!=null,
                Text(version?.ProductName),Text(version?.ProductVersion),Text(version?.FileVersion),
                Text(version?.CompanyName),Text(version?.FileDescription));
        }
        catch(Exception error)when(error is BadImageFormatException or IOException or ArgumentException or InvalidOperationException)
        {return null;}
    }
}
