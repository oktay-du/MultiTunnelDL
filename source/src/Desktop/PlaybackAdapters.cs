using System.Runtime.InteropServices;

// Only select a device for this mpv instance. Nothing is written to Windows
// graphics settings. The stored name must still occur in DXGI's current list.
internal static class PlaybackAdapters
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct Description
    {
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Name;
        public uint Vendor,Device,Subsystem,Revision;
        public nuint DedicatedVideo,DedicatedSystem,SharedSystem;
        public long Luid;
        public uint Flags;
    }
    [DllImport("dxgi.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CreateDXGIFactory1(ref Guid iid,out nint factory);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Enumerate(nint self,uint index,out nint adapter);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Describe(nint self,out Description info);
    private static T Method<T>(nint instance,int slot) where T:Delegate=>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance),slot*IntPtr.Size));

    internal sealed record Device(string Name,uint Vendor,long Luid,ulong Memory)
    {
        internal bool Nvidia=>Vendor==0x10de;
        internal bool Amd=>Vendor is 0x1002 or 0x1022;
        internal bool Intel=>Vendor==0x8086;
        internal int RtxSeries{
            get{
                if(!Nvidia)return 0;
                var m=System.Text.RegularExpressions.Regex.Match(Name,@"(?i)\bRTX\s*(20|30|40|50)\d{2}(?!\d)");
                return m.Success?int.Parse(m.Groups[1].Value):0;
            }
        }
        internal string Key=>Luid.ToString("X16",System.Globalization.CultureInfo.InvariantCulture);
    }
    internal static string[] Names()=>Devices().Select(x=>x.Name).Distinct().ToArray();
    internal static Device? Select(string preferred){
        var devices=Devices();
        return devices.FirstOrDefault(d=>d.Name==preferred)??devices
            .OrderByDescending(d=>d.Memory).FirstOrDefault();
    }
    internal static Device[] Devices()
    {
        var list=new List<Device>();
        try
        {
            var id=new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1
            if(CreateDXGIFactory1(ref id,out var factory)<0 || factory==0)return [];
            try
            {
                var next=Method<Enumerate>(factory,12); // EnumAdapters1
                for(uint i=0;i<32;i++)
                {
                    if(next(factory,i,out var gpu)<0 || gpu==0)break;
                    try
                    {
                        if(Method<Describe>(gpu,10)(gpu,out var desc)<0 || (desc.Flags&2)!=0)continue; // GetDesc1
                        var name=desc.Name?.Trim();
                        if(!string.IsNullOrEmpty(name) && !name.Any(char.IsControl) && desc.Luid!=0)
                            list.Add(new(name,desc.Vendor,desc.Luid,(ulong)desc.DedicatedVideo));
                    }
                    finally{Marshal.Release(gpu);}
                }
            }
            finally{Marshal.Release(factory);}
        }
        catch(Exception e) when(e is DllNotFoundException or EntryPointNotFoundException or COMException){return [];}
        return list.ToArray();
    }
}
