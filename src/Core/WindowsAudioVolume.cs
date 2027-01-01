using System.Runtime.InteropServices;

namespace MultiTunnelDL.Core;

internal static class WindowsAudioVolume
{
    private static readonly Guid EnumeratorClass=new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid VolumeId=new("5CDF2C82-841E-4546-9722-0CF74078229A");
    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey {internal Guid Format;internal uint Id;}
    [StructLayout(LayoutKind.Explicit,Size=24)]
    private struct PropertyValue
    {
        [FieldOffset(0)] internal ushort Type;
        [FieldOffset(8)] internal IntPtr Pointer;
    }
    [DllImport("ole32.dll")]private static extern int PropVariantClear(ref PropertyValue value);

    [ComImport,Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceEnumerator
    {
        [PreserveSig]int EnumAudioEndpoints(int flow,uint mask,out IDeviceCollection devices);
        [PreserveSig]int GetDefaultAudioEndpoint(int flow,int role,out IDevice device);
        [PreserveSig]int GetDevice([MarshalAs(UnmanagedType.LPWStr)]string id,out IDevice device);
    }
    [ComImport,Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceCollection
    {
        [PreserveSig]int GetCount(out uint count);
        [PreserveSig]int Item(uint index,out IDevice device);
    }
    [ComImport,Guid("D666063F-1587-4E43-81F1-B948E807363F"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        [PreserveSig]int Activate(ref Guid iid,uint context,IntPtr parameters,[MarshalAs(UnmanagedType.IUnknown)]out object instance);
        [PreserveSig]int OpenPropertyStore(uint mode,out IPropertyStore store);
        [PreserveSig]int GetId(out IntPtr id);
        [PreserveSig]int GetState(out uint state);
    }
    [ComImport,Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig]int GetCount(out uint count);
        [PreserveSig]int GetAt(uint index,out PropertyKey key);
        [PreserveSig]int GetValue(ref PropertyKey key,out PropertyValue value);
    }
    [ComImport,Guid("5CDF2C82-841E-4546-9722-0CF74078229A"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEndpointVolume
    {
        [PreserveSig]int RegisterControlChangeNotify(IntPtr callback);
        [PreserveSig]int UnregisterControlChangeNotify(IntPtr callback);
        [PreserveSig]int GetChannelCount(out uint count);
        [PreserveSig]int SetMasterVolumeLevel(float level,IntPtr context);
        [PreserveSig]int SetMasterVolumeLevelScalar(float level,IntPtr context);
        [PreserveSig]int GetMasterVolumeLevel(out float level);
        [PreserveSig]int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig]int SetChannelVolumeLevel(uint channel,float level,IntPtr context);
        [PreserveSig]int SetChannelVolumeLevelScalar(uint channel,float level,IntPtr context);
        [PreserveSig]int GetChannelVolumeLevel(uint channel,out float level);
        [PreserveSig]int GetChannelVolumeLevelScalar(uint channel,out float level);
        [PreserveSig]int SetMute([MarshalAs(UnmanagedType.Bool)]bool muted,IntPtr context);
        [PreserveSig]int GetMute([MarshalAs(UnmanagedType.Bool)]out bool muted);
    }
    private static IDeviceEnumerator Enumerator()
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException(I18n.Diagnostic("Windows audio outputs are only available on Windows.", "c123d2c3abb4"));
        var type=Type.GetTypeFromCLSID(EnumeratorClass,throwOnError:true)!;
        return (IDeviceEnumerator)(Activator.CreateInstance(type)??throw new IOException(I18n.Diagnostic("Windows audio devices are not available.", "f0067546be9e")));
    }
    private static void Check(int error){if(error<0)Marshal.ThrowExceptionForHR(error);}
    private static void Release(object? value){if(OperatingSystem.IsWindows() && value!=null && Marshal.IsComObject(value))Marshal.ReleaseComObject(value);}
    private static string DeviceId(IDevice device)
    {
        Check(device.GetId(out var pointer));
        try{return Marshal.PtrToStringUni(pointer)??throw new IOException(I18n.Diagnostic("Windows audio output without identifier.", "b1a1014a3e16"));}
        finally{Marshal.FreeCoTaskMem(pointer);}
    }
    private static string Description(IDevice device)
    {
        if(device.OpenPropertyStore(0,out var store)<0)return "Audioausgang";
        try
        {
            var key=new PropertyKey{Format=new("A45C254E-DF1C-4EFD-8020-67D146A850E0"),Id=14};
            if(store.GetValue(ref key,out var value)<0)return "Audioausgang";
            try{return value.Type==31?TvLibrary.Title(Marshal.PtrToStringUni(value.Pointer),160):"Audioausgang";}
            finally{_=PropVariantClear(ref value);}
        }
        finally{Release(store);}
    }
    private static IEndpointVolume Activate(IDevice device)
    {
        var iid=VolumeId;Check(device.Activate(ref iid,23,IntPtr.Zero,out var instance));
        return (IEndpointVolume)instance;
    }
    internal static KdeVolumeSink[] Sinks()
    {
        var enumerator=Enumerator();IDeviceCollection? collection=null;IDevice? defaultDevice=null;
        try
        {
            string? defaultId=null;
            if(enumerator.GetDefaultAudioEndpoint(0,1,out defaultDevice)>=0&&defaultDevice!=null)defaultId=DeviceId(defaultDevice);
            Check(enumerator.EnumAudioEndpoints(0,1,out collection));Check(collection.GetCount(out uint count));
            var result=new List<KdeVolumeSink>();
            for(uint i=0;i<Math.Min(count,64u);i++)
            {
                IDevice? device=null;IEndpointVolume? volume=null;
                try
                {
                    Check(collection.Item(i,out device));
                    string id=DeviceId(device);volume=Activate(device);
                    Check(volume.GetMasterVolumeLevelScalar(out float scale));Check(volume.GetMute(out bool muted));
                    if(!float.IsFinite(scale)||scale is <0 or >1)continue;
                    result.Add(new(id,Description(device),(int)Math.Round(scale*100),100,muted,id==defaultId));
                }
                catch(COMException){} // An endpoint may disappear during enumeration.
                finally{Release(volume);Release(device);}
            }
            return result.OrderBy(item=>item.Name,StringComparer.Ordinal).ToArray();
        }
        finally{Release(defaultDevice);Release(collection);Release(enumerator);}
    }
    internal static void Apply(string id,int? volume,bool? muted)
    {
        if(volume is <0 or >100||volume==null&&muted==null)throw new FormatException(I18n.Diagnostic("Check the Windows volume.", "7e30ac96dafe"));
        if(!Sinks().Any(item=>item.Name==id))throw new IOException(I18n.Diagnostic("The confirmed audio output is no longer available.", "897f298d3245"));
        var enumerator=Enumerator();IDevice? device=null;IEndpointVolume? control=null;
        try
        {
            Check(enumerator.GetDevice(id,out device));Check(device.GetState(out uint state));
            if((state&1)==0)throw new IOException(I18n.Diagnostic("The audio output is not active.", "7d5336edae5f"));
            control=Activate(device);
            if(volume is int level)Check(control.SetMasterVolumeLevelScalar(level/100f,IntPtr.Zero));
            if(muted is bool silence)Check(control.SetMute(silence,IntPtr.Zero));
        }
        finally{Release(control);Release(device);Release(enumerator);}
    }
}
