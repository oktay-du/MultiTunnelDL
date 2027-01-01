using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MultiTunnelDL.Core;

// The local partial contains only file bytes. Every complete block, including blocks behind a gap, is
// rechecked against the newly authenticated peer's index before reuse.
internal sealed class SyncthingPartialFile:IAsyncDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        internal uint Attributes,CreatedLow,CreatedHigh,AccessedLow,AccessedHigh,WrittenLow,WrittenHigh,Volume,
            SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file,out FileInformation information);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file,StringBuilder path,uint capacity,uint flags);
    private readonly FileStream stream;
    private readonly bool[] verified;
    private readonly BepFile file;
    private volatile bool closed;
    private readonly SemaphoreSlim access=new(1,1);
    internal bool Opened=>!closed;
    internal string Path{get;}
    internal long Bytes{get;private set;}
    internal int Blocks{get;private set;}
    private SyncthingPartialFile(string path,FileStream stream,BepFile file)
    {Path=path;this.stream=stream;this.file=file;verified=new bool[file.Blocks.Length];}
    internal static string Name(string directory,string scope,string relative,bool keep)
    {
        string prefix=keep?Prefix(scope):".mtdl-bep-";
        string key=keep?Hash(relative.ToUpperInvariant()):Guid.NewGuid().ToString("N");
        return System.IO.Path.Combine(directory,prefix+key+".part");
    }
    internal static string Scope(string own,string folder,string directory,string? peer)
        =>string.Join('\n',own,folder,System.IO.Path.TrimEndingDirectorySeparator(directory).ToUpperInvariant(),peer??"sync");
    private static string Hash(string value)=>Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    internal static string Prefix(string scope)=>".mtdl-bep-"+Hash(scope)[..32]+"-";
    internal static bool CacheName(string scope,string file)
    {
        string prefix=Prefix(scope);
        return file.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)&&file.EndsWith(".part",StringComparison.OrdinalIgnoreCase)&&
            file.Length==prefix.Length+64+5&&file.AsSpan(prefix.Length,64).ToArray().All(char.IsAsciiHexDigit);
    }
    internal static async Task<SyncthingPartialFile> Open(string path,BepFile file,bool keep,CancellationToken token)
    {
        string parent=LocalShareFiles.ValidateLocalOutputDirectory(System.IO.Path.GetDirectoryName(path)!);
        if(!Directory.Exists(parent))throw new IOException(I18n.Diagnostic("Syncthing reception folder is missing.", "9036d873a2a2"));
        if(File.Exists(path))LocalShareFiles.ValidatePath(path);
        var stream=new FileStream(path,keep?FileMode.OpenOrCreate:FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.Asynchronous|FileOptions.RandomAccess);
        var partial=new SyncthingPartialFile(path,stream,file);
        try
        {
            // An existing cache file must be exactly the selected local
            // path, without a reparse point or a second hard-link name.
            if(!GetFileInformationByHandle(stream.SafeFileHandle,out var information)||information.Links!=1||
                (information.Attributes&(uint)(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
                throw new IOException(I18n.Diagnostic("Syncthing cache does not have a unique local file path.", "a5a140fcd4b0"));
            var name=new StringBuilder(32768);
            uint count=GetFinalPathNameByHandle(stream.SafeFileHandle,name,(uint)name.Capacity,0);
            string final=name.ToString();
            if(count==0||count>=name.Capacity||!final.StartsWith("\\\\?\\",StringComparison.Ordinal)||
                !string.Equals(final[4..],path,StringComparison.OrdinalIgnoreCase))
                throw new IOException(I18n.Diagnostic("Syncthing cache file was redirected.", "f527902b6ddd"));
            await partial.Restore(token).ConfigureAwait(false);
            long occupied=stream.Length;
            if((information.Attributes&(uint)(FileAttributes.SparseFile|FileAttributes.Compressed))!=0)occupied=partial.Bytes;
            if(new DriveInfo(System.IO.Path.GetPathRoot(path)!).AvailableFreeSpace<Math.Max(0,file.Size-occupied))
                throw new IOException(I18n.Diagnostic("Not enough memory for the remaining syncthing blocks.", "cf6aafa60d8c"));
            return partial;
        }
        catch
        {
            await partial.DisposeAsync().ConfigureAwait(false);
            if(!keep)try{File.Delete(path);}catch(IOException){}catch(UnauthorizedAccessException){}
            throw;
        }
    }
    internal bool HasBlock(int number)=>!closed&&number>=0&&number<verified.Length&&Volatile.Read(ref verified[number]);
    internal int[] AvailableBlocks()=>Enumerable.Range(0,verified.Length).Where(HasBlock).ToArray();

    private byte[] Buffer()=>new byte[Math.Max(1,file.Blocks.Length==0?0:file.Blocks.Max(block=>block.Size))];

    private static bool Matches(BepBlock block,ReadOnlySpan<byte> bytes)=>
        bytes.Length==block.Size&&CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes),block.Hash);

    private async Task Restore(CancellationToken token)
    {
        if(stream.Length>file.Size)stream.SetLength(file.Size);
        long length=stream.Length;var buffer=Buffer();
        for(int number=0;number<file.Blocks.Length;number++)
        {
            token.ThrowIfCancellationRequested();
            var block=file.Blocks[number];
            if(block.Offset>length||block.Size>length-block.Offset)continue;
            stream.Position=block.Offset;
            if(block.Size>0)await stream.ReadExactlyAsync(buffer.AsMemory(0,block.Size),token).ConfigureAwait(false);
            if(!Matches(block,buffer.AsSpan(0,block.Size)))continue;
            verified[number]=true;Bytes+=block.Size;Blocks++;
        }
    }

    internal async Task WriteBlock(int number,byte[] data,CancellationToken token)
    {
        await access.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if(closed||number<0||number>=file.Blocks.Length)throw new IOException(I18n.Diagnostic("Syncthing block is outside the cache file.", "6339a2f8a530"));
            var block=file.Blocks[number];
            if(!Matches(block,data))throw new IOException(I18n.Diagnostic("Syncthing block does not match the confirmed index.", "74f352f86ae5"));
            if(verified[number])return;
            if(data.Length>0)
            {
                stream.Position=block.Offset;
                await stream.WriteAsync(data,token).ConfigureAwait(false);
                await stream.FlushAsync(token).ConfigureAwait(false);
            }
            Volatile.Write(ref verified[number],true);Bytes+=data.Length;Blocks++;
        }
        finally{access.Release();}
    }

    internal async Task<byte[]?> ReadVerified(int number,CancellationToken token)
    {
        await access.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if(!HasBlock(number))return null;
            var block=file.Blocks[number];var bytes=new byte[block.Size];stream.Position=block.Offset;
            if(bytes.Length>0)await stream.ReadExactlyAsync(bytes,token).ConfigureAwait(false);
            if(Matches(block,bytes))return bytes;
            Volatile.Write(ref verified[number],false);Bytes-=block.Size;Blocks--;return null;
        }
        finally{access.Release();}
    }

    internal async Task<string> Finish(CancellationToken token)
    {
        await access.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if(closed||Bytes!=file.Size||Blocks!=file.Blocks.Length||stream.Length!=file.Size)
                throw new IOException(I18n.Diagnostic("Syncthing file is incomplete.", "4618f6ad5a26"));
            await stream.FlushAsync(token).ConfigureAwait(false);stream.Flush(true);
            using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer=Buffer();
            foreach(var block in file.Blocks)
            {
                token.ThrowIfCancellationRequested();stream.Position=block.Offset;
                if(block.Size>0)await stream.ReadExactlyAsync(buffer.AsMemory(0,block.Size),token).ConfigureAwait(false);
                if(!Matches(block,buffer.AsSpan(0,block.Size)))throw new IOException(I18n.Diagnostic("Syncthing cachet has lost a verified block.", "fe8dc13856f6"));
                digest.AppendData(buffer.AsSpan(0,block.Size));
            }
            string hash=Convert.ToHexStringLower(digest.GetHashAndReset());
            await CloseLocked().ConfigureAwait(false);
            return hash;
        }
        finally{access.Release();}
    }
    private async ValueTask CloseLocked()
    {
        if(closed)return;closed=true;
        await stream.DisposeAsync().ConfigureAwait(false);
    }
    public async ValueTask DisposeAsync()
    {
        await access.WaitAsync().ConfigureAwait(false);
        try{await CloseLocked().ConfigureAwait(false);}
        finally{access.Release();}
    }
}