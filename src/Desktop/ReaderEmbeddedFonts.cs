using System.Drawing.Text;
using System.Runtime.InteropServices;
using MultiTunnelDL.Core;

internal sealed class ReaderEmbeddedFonts:IDisposable
{
    [DllImport("gdi32.dll")]private static extern nint AddFontMemResourceEx(nint data,uint size,nint reserved,out uint count);
    [DllImport("gdi32.dll")]private static extern bool RemoveFontMemResourceEx(nint handle);
    private sealed record Entry(ReaderLayoutFont Face,string NativeFamily,nint Memory,nint Registration);
    private readonly PrivateFontCollection privateFonts=new();
    private readonly List<Entry> entries=[];
    private FontFamily[] families=[];
    private bool disposed;

    internal ReaderEmbeddedFonts(IEnumerable<ReaderEmbeddedFontData> assets)
    {
        long bytes=0;
        try
        {
            foreach(var asset in assets.Take(32))
            {
                if(asset.Bytes.Length==0||bytes+asset.Bytes.Length>32*1024*1024)continue;
                if(Add(asset))bytes+=asset.Bytes.Length;
            }
            families=privateFonts.Families;
        }
        catch{Dispose();throw;}
    }
    private bool Add(ReaderEmbeddedFontData asset)
    {
        nint memory=Marshal.AllocHGlobal(asset.Bytes.Length),registration=0;
        bool added=false,keep=false;
        try
        {
            Marshal.Copy(asset.Bytes,0,memory,asset.Bytes.Length);
            // The memory registration is visible only to this process.
            registration=AddFontMemResourceEx(memory,(uint)asset.Bytes.Length,0,out _);
            try{privateFonts.AddMemoryFont(memory,asset.Bytes.Length);added=true;}
            catch(Exception error) when(error is ArgumentException or ExternalException or OutOfMemoryException){}
            if(!added&&registration==0)return false;
            entries.Add(new(asset.Face,asset.NativeFamily,memory,registration));keep=true;
            return true;
        }
        finally
        {
            if(!keep)
            {
                if(registration!=0)RemoveFontMemResourceEx(registration);
                // Keep the backing bytes if GDI+ retained them. The
                // constructor's cleanup releases the failed collection.
                if(!added)Marshal.FreeHGlobal(memory);
                else{privateFonts.Dispose();Marshal.FreeHGlobal(memory);}
            }
        }
    }
    internal Font? Create(ReaderLayoutStyle style,float pixels,FontStyle flags)
    {
        if(disposed||style.FontFamily==null)return null;
        var entry=entries.Where(item=>item.Face.Family.Equals(style.FontFamily,StringComparison.OrdinalIgnoreCase))
            .OrderBy(item=>item.Face.Bold!=style.Bold).ThenBy(item=>item.Face.Italic!=style.Italic).FirstOrDefault();
        if(entry==null)return null;
        var family=families.FirstOrDefault(item=>item.Name.Equals(entry.NativeFamily,StringComparison.OrdinalIgnoreCase));
        if(family==null&&families.Length==1)family=families[0];
        try
        {
            if(family!=null)
            {
                FontStyle face=flags&(FontStyle.Bold|FontStyle.Italic);
                if(family.IsStyleAvailable(face))return new Font(family,pixels,flags,GraphicsUnit.Pixel);
                foreach(var candidate in new[]{FontStyle.Regular,FontStyle.Bold,FontStyle.Italic,FontStyle.Bold|FontStyle.Italic})
                    if(family.IsStyleAvailable(candidate))
                        return new Font(family,pixels,candidate|(flags&FontStyle.Underline),GraphicsUnit.Pixel);
            }
            if(entry.Registration!=0)return new Font(entry.NativeFamily,pixels,flags,GraphicsUnit.Pixel);
        }
        catch(Exception error) when(error is ArgumentException or ExternalException or OutOfMemoryException){}
        return null;
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;
        foreach(var family in families)family.Dispose();
        families=[];
        privateFonts.Dispose();
        foreach(var entry in entries)
        {
            if(entry.Registration!=0)RemoveFontMemResourceEx(entry.Registration);
            Marshal.FreeHGlobal(entry.Memory);
        }
        entries.Clear();
    }
}