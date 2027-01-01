using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

public sealed record AppleUsbDevice(string Serial,long DeviceId,long ProductId);
public sealed record AppleUsbStatus(string Provider,string State,AppleUsbDevice[] Devices);
public sealed record AppleUsbListRequest(bool Confirm=false);
public sealed record AppleUsbRequest(string Serial,string? PairRecordPath=null,bool Confirm=false);
public sealed record AppleUsbDeviceInfo(string Serial,string Name,string Product,string Version,string Build,string DeviceClass,bool SessionEncrypted);
public sealed record AppleUsbApp(string Identifier,string Name,string Version,string Build,string Type,bool? FileSharing=null);
public sealed record AppleUsbApps(string Serial,AppleUsbApp[] Applications);

internal static class AppleUsbMux
{
    private const int Port=27015,Maximum=2*1024*1024;
    private const string Service="Apple Mobile Device Service";
    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        internal uint Type,State,Controls,ExitCode,ServiceExitCode,Checkpoint,WaitHint,ProcessId,Flags;
    }
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern nint OpenSCManager(string? machine,string? database,uint access);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern nint OpenService(nint manager,string name,uint access);
    [DllImport("advapi32.dll",SetLastError=true)]
    private static extern bool QueryServiceStatusEx(nint service,int level,out ServiceStatus status,int size,out int needed);
    [DllImport("advapi32.dll",SetLastError=true)]
    private static extern bool CloseServiceHandle(nint handle);
    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(nint table,ref int size,bool sort,int family,int tableClass,uint reserved);
    private static int ServiceProcess()
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException(I18n.Diagnostic("Apple device connection requires Windows.", "17dfdd7e0733"));
        nint manager=OpenSCManager(null,null,1);
        if(manager==0)throw new IOException(I18n.Diagnostic("Local service status is not available.", "d4410aa98d33"));
        try
        {
            nint service=OpenService(manager,Service,4);
            if(service==0)throw new IOException(I18n.Diagnostic("Apple Mobile Device Service is missing. Set up Apple Devices or iTunes.", "e30b36a33435"));
            try
            {
                if(!QueryServiceStatusEx(service,0,out var status,Marshal.SizeOf<ServiceStatus>(),out _)||status.State!=4||status.ProcessId==0)
                    throw new IOException(I18n.Diagnostic("Apple Mobile Device Service is not active.", "6f3a51315300"));
                return checked((int)status.ProcessId);
            }
            finally{CloseServiceHandle(service);}
        }
        finally{CloseServiceHandle(manager);}
    }
    private static bool OwnsConnection(Socket socket,int pid)
    {
        if(socket.LocalEndPoint is not IPEndPoint local||socket.RemoteEndPoint is not IPEndPoint remote||
            !local.Address.Equals(IPAddress.Loopback)||!remote.Address.Equals(IPAddress.Loopback)||remote.Port!=Port)return false;
        int size=0;GetExtendedTcpTable(0,ref size,false,2,5,0);
        if(size is <4 or >16777216)throw new IOException(I18n.Diagnostic("The local Apple service cannot be identified.", "fb61aa6751c9"));
        size+=4096;nint table=Marshal.AllocHGlobal(size);
        try
        {
            if(GetExtendedTcpTable(table,ref size,false,2,5,0)!=0)return false;
            int count=Marshal.ReadInt32(table);
            int ReadPort(int k)=>(ushort)IPAddress.NetworkToHostOrder(Marshal.ReadInt16(table,k));
            for(int i=0,k=4;i<count&&k+24<=size;i++,k+=24)
                if(Marshal.ReadInt32(table,k)==5&&Marshal.ReadInt32(table,k+4)==0x0100007F&&Marshal.ReadInt32(table,k+12)==0x0100007F&&
                    ReadPort(k+8)==remote.Port&&ReadPort(k+16)==local.Port&&Marshal.ReadInt32(table,k+20)==pid)return true;
            return false;
        }
        finally{Marshal.FreeHGlobal(table);}
    }
    private static async Task<NetworkStream> Open(CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Selected Apple USB connection");
        int pid=ServiceProcess();
        var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback,Port),token).ConfigureAwait(false);
            if(ServiceProcess()!=pid||!OwnsConnection(socket,pid))throw new IOException(I18n.Diagnostic("The local USB port is not part of the Apple device service.", "63972abf9f51"));
            return new NetworkStream(socket,true);
        }
        catch{socket.Dispose();throw;}
    }
    internal static object? Value(Dictionary<string,object?> map,string key)=>map.TryGetValue(key,out var value)?value:null;
    internal static string String(Dictionary<string,object?> map,string key)=>Value(map,key) as string??"";
    internal static long Number(Dictionary<string,object?> map,string key)=>Value(map,key) is long number?number:-1;
    internal static bool Bool(Dictionary<string,object?> map,string key)=>Value(map,key) is true;
    internal static string DeviceSerial(string serial)
    {
        if(serial.Length is <8 or >80||!serial.All(c=>char.IsAsciiHexDigit(c)||c=='-'))
            throw new FormatException(I18n.Diagnostic("Use a selected Apple USB device identifier.", "37162262181a"));
        return serial;
    }
    internal static byte[] Xml(Dictionary<string,object?> map)
    {
        XElement Element(object? value,int depth)
        {
            if(depth>16)throw new FormatException(I18n.Diagnostic("Apple properties are too deeply nested.", "a891830d7af0"));
            return value switch
            {
                string text=>new XElement("string",text),
                bool flag=>new XElement(flag?"true":"false"),
                int number=>new XElement("integer",number.ToString(CultureInfo.InvariantCulture)),
                long number=>new XElement("integer",number.ToString(CultureInfo.InvariantCulture)),
                byte[] bytes=>new XElement("data",Convert.ToBase64String(bytes)),
                Dictionary<string,object?> fields=>new XElement("dict",fields.SelectMany(item=>new[]{new XElement("key",item.Key),Element(item.Value,depth+1)})),
                object?[] list=>new XElement("array",list.Select(x=>Element(x,depth+1))),
                _=>throw new FormatException(I18n.Diagnostic("Unsupported Apple Property List property.", "ed84b9520480"))
            };
        }
        var doc=new XDocument(new XDeclaration("1.0","UTF-8",null),new XElement("plist",new XAttribute("version","1.0"),Element(map,0)));
        byte[] payload=Encoding.UTF8.GetBytes(doc.ToString(SaveOptions.DisableFormatting));
        if(payload.Length>Maximum)throw new IOException(I18n.Diagnostic("The Apple log message is too big.", "c7e5fbe50773"));
        return payload;
    }
    private static async Task<Dictionary<string,object?>> Exchange(NetworkStream stream,string type,Dictionary<string,object?> fields,CancellationToken token)
    {
        fields["MessageType"]=type;fields["ClientVersionString"]="MultiTunnelDL";fields["ProgName"]="MultiTunnelDL";fields["kLibUSBMuxVersion"]=3;
        byte[] payload=Xml(fields),header=new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(header,(uint)(payload.Length+16));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4),1);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8),8);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12),1);
        await stream.WriteAsync(header,token).ConfigureAwait(false);
        await stream.WriteAsync(payload,token).ConfigureAwait(false);
        await stream.ReadExactlyAsync(header,token).ConfigureAwait(false);
        uint length=BinaryPrimitives.ReadUInt32LittleEndian(header),version=BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)),
            message=BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8)),tag=BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12));
        if(length<16||length>Maximum+16||tag!=1)throw new IOException(I18n.Diagnostic("Invalid USBMux response.", "06573d7cd26b"));
        byte[] reply=new byte[(int)length-16];await stream.ReadExactlyAsync(reply,token).ConfigureAwait(false);
        try
        {
            if(version==0&&message==1&&reply.Length==4)return new(){{"Number",(long)BinaryPrimitives.ReadUInt32LittleEndian(reply)}};
            if(version!=1||message!=8)throw new IOException(I18n.Diagnostic("The USBMux protocol version is not supported.", "96e3137f9f26"));
            return IpaPackage.Plist(reply,Maximum);
        }
        finally{CryptographicOperations.ZeroMemory(reply);}
    }
    internal static async Task<AppleUsbDevice[]> List(CancellationToken token)
    {
        using var stream=await Open(token).ConfigureAwait(false);
        var response=await Exchange(stream,"ListDevices",new(),token).ConfigureAwait(false);
        if(Value(response,"DeviceList") is not object?[] list||list.Length>128)
            throw new IOException(I18n.Diagnostic("Apple device list could not be read.", "726ff241824b"));
        var devices=new List<AppleUsbDevice>();
        foreach(var value in list.OfType<Dictionary<string,object?>>())
        {
            if(Value(value,"Properties") is not Dictionary<string,object?> properties||String(properties,"ConnectionType")!="USB")continue;
            long id=Number(value,"DeviceID");if(id<0)id=Number(properties,"DeviceID");
            string serial=String(properties,"SerialNumber");
            try{DeviceSerial(serial);}catch(FormatException){continue;}
            if(id is <1 or >uint.MaxValue)continue;
            devices.Add(new(serial,id,Number(properties,"ProductID")));
        }
        return devices.DistinctBy(x=>x.Serial,StringComparer.OrdinalIgnoreCase).ToArray();
    }
    internal static async Task<NetworkStream> Connect(AppleUsbDevice device,int port,CancellationToken token)
    {
        if(port is <1 or >65535)throw new FormatException(I18n.Diagnostic("Invalid Apple device service port.", "ac45f6f48c0f"));
        var fresh=(await List(token).ConfigureAwait(false)).SingleOrDefault(x=>x.Serial.Equals(device.Serial,StringComparison.OrdinalIgnoreCase));
        if(fresh==null||fresh.DeviceId!=device.DeviceId)throw new IOException(I18n.Diagnostic("The selected USB device port has been changed.", "9b690740ce7d"));
        var stream=await Open(token).ConfigureAwait(false);
        try
        {
            var reply=await Exchange(stream,"Connect",new(){{"DeviceID",device.DeviceId},{"PortNumber",(long)(ushort)IPAddress.HostToNetworkOrder((short)port)}},token).ConfigureAwait(false);
            if(Number(reply,"Number")!=0)throw new IOException(I18n.Diagnostic("The selected Apple device has declined the connection.", "b65ba468bd58"));
            return stream;
        }
        catch{stream.Dispose();throw;}
    }
    internal static async Task<Dictionary<string,object?>> PairRecord(AppleUsbDevice device,string? path,CancellationToken token)
    {
        byte[] data;
        if(!string.IsNullOrWhiteSpace(path))
        {
            using var file=LocalShareFiles.Open(path);
            data=await Torrent.ReadBounded(file,256*1024,token).ConfigureAwait(false);
        }
        else
        {
            using var stream=await Open(token).ConfigureAwait(false);
            var reply=await Exchange(stream,"ReadPairRecord",new(){{"PairRecordID",device.Serial}},token).ConfigureAwait(false);
            data=Value(reply,"PairRecordData") as byte[]??throw new IOException(I18n.Diagnostic("No existing pairing data set available. Trust device in Apple devices and try again.", "8971ba634adf"));
        }
        try{return IpaPackage.Plist(data);}
        finally{CryptographicOperations.ZeroMemory(data);}
    }
    internal static async Task<string> SystemBuid(CancellationToken token)
    {
        using var stream=await Open(token).ConfigureAwait(false);
        var reply=await Exchange(stream,"ReadBUID",new(),token).ConfigureAwait(false);
        return String(reply,"BUID");
    }
}

internal sealed partial class AppleUsbSession: IAsyncDisposable
{
    private readonly AppleUsbDevice device;
    private readonly X509Certificate2 host,peer;
    private Stream stream;
    private readonly string session;
    private readonly Func<bool> allowed;
    internal bool Encrypted{get;}
    private AppleUsbSession(AppleUsbDevice device,X509Certificate2 host,X509Certificate2 peer,Stream stream,string session,bool encrypted,Func<bool> allowed)
    {this.device=device;this.host=host;this.peer=peer;this.stream=stream;this.session=session;Encrypted=encrypted;this.allowed=allowed;}
    private static byte[] Data(Dictionary<string,object?> map,string key)=>AppleUsbMux.Value(map,key) as byte[]??
        throw new IOException(I18n.Diagnostic("The Apple Coupling Dataset is incomplete.", "14c85a3736ab"));
    private static string Id(Dictionary<string,object?> map,string key)
    {
        string value=AppleUsbMux.String(map,key);
        if(value.Length is <1 or >128||value.Any(char.IsControl))throw new IOException(I18n.Diagnostic("The Apple Coupling Dataset is incomplete.", "14c85a3736ab"));
        return value;
    }
    private static X509Certificate2 Certificate(byte[] bytes)=>bytes.AsSpan().StartsWith("-----BEGIN"u8)?
        X509Certificate2.CreateFromPem(Encoding.ASCII.GetString(bytes)):X509CertificateLoader.LoadCertificate(bytes);
    private static X509Certificate2 HostCertificate(Dictionary<string,object?> record)
    {
        byte[] cert=Data(record,"HostCertificate"),key=Data(record,"HostPrivateKey");
        try
        {
            using var certificate=Certificate(cert);
            using var rsa=RSA.Create();
            if(key.AsSpan().StartsWith("-----BEGIN"u8))rsa.ImportFromPem(Encoding.ASCII.GetString(key));
            else
            {
                try{rsa.ImportPkcs8PrivateKey(key,out int read);if(read!=key.Length)throw new CryptographicException(I18n.Diagnostic("Invalid private host key.", "fe2d5bba9141"));}
                catch(CryptographicException){rsa.ImportRSAPrivateKey(key,out int read);if(read!=key.Length)throw new CryptographicException(I18n.Diagnostic("Invalid private host key.", "fe2d5bba9141"));}
            }
            return certificate.CopyWithPrivateKey(rsa);
        }
        finally{CryptographicOperations.ZeroMemory(key);}
    }
    private static async Task<SslStream> Encrypt(Stream stream,X509Certificate2 host,X509Certificate2 peer,CancellationToken token)
    {
        var ssl=new SslStream(stream,false,(_,certificate,_,_)=>certificate!=null&&
            CryptographicOperations.FixedTimeEquals(certificate.GetRawCertData(),peer.RawData));
        try
        {
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost="AppleDevice",ClientCertificates=new(){host},EnabledSslProtocols=SslProtocols.None,
                CertificateRevocationCheckMode=X509RevocationMode.NoCheck
            },token).ConfigureAwait(false);
            return ssl;
        }
        catch{await ssl.DisposeAsync().ConfigureAwait(false);throw;}
    }
    private static async Task<Dictionary<string,object?>> Receive(Stream stream,CancellationToken token)
    {
        byte[] length=new byte[4];await stream.ReadExactlyAsync(length,token).ConfigureAwait(false);
        uint count=BinaryPrimitives.ReadUInt32BigEndian(length);
        if(count is <1 or >2*1024*1024)throw new IOException(I18n.Diagnostic("Apple device response is too big.", "37dc5ce96e9f"));
        byte[] payload=new byte[(int)count];await stream.ReadExactlyAsync(payload,token).ConfigureAwait(false);
        try{return IpaPackage.Plist(payload,2*1024*1024);}
        finally{CryptographicOperations.ZeroMemory(payload);}
    }
    private static async Task Send(Stream stream,Dictionary<string,object?> fields,CancellationToken token)
    {
        byte[] payload=AppleUsbMux.Xml(fields),length=new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length,(uint)payload.Length);
        await stream.WriteAsync(length,token).ConfigureAwait(false);await stream.WriteAsync(payload,token).ConfigureAwait(false);
    }
    private static void Check(Dictionary<string,object?> reply)
    {
        string error=AppleUsbMux.String(reply,"Error");
        if(error.Length>0)throw new IOException((I18n.Diagnostic("Apple device:", "ba10a39211c8") + " ")+TvLibrary.Title(error,100));
        if(AppleUsbMux.String(reply,"Result")=="Failure")throw new IOException(I18n.Diagnostic("Apple device has declined the request.", "1243b34a647f"));
    }
    private static async Task<Dictionary<string,object?>> Call(Stream stream,string method,Dictionary<string,object?> fields,CancellationToken token)
    {
        fields["Label"]="MultiTunnelDL";fields["Request"]=method;
        await Send(stream,fields,token).ConfigureAwait(false);
        var reply=await Receive(stream,token).ConfigureAwait(false);Check(reply);
        if(AppleUsbMux.String(reply,"Request") is {Length:>0} returned&&returned!=method)
            throw new IOException(I18n.Diagnostic("Unexpected Apple device response.", "03a1ce2ca105"));
        return reply;
    }
    internal static async Task<AppleUsbSession> Open(AppleUsbRequest request,Func<bool> allowed,CancellationToken token)
    {
        if(!allowed())throw new IOException(I18n.Diagnostic("Apple device access has been revoked.", "33b92326f14a"));
        string serial=AppleUsbMux.DeviceSerial(request.Serial);
        var device=(await AppleUsbMux.List(token).ConfigureAwait(false)).SingleOrDefault(x=>x.Serial.Equals(serial,StringComparison.OrdinalIgnoreCase))??
            throw new IOException(I18n.Diagnostic("The selected Apple device is not connected via USB.", "7d77fbc32fa7"));
        var record=await AppleUsbMux.PairRecord(device,request.PairRecordPath,token).ConfigureAwait(false);
        X509Certificate2? host=null,peer=null;Stream? stream=null;
        try
        {
            string hostId=Id(record,"HostID"),buid=AppleUsbMux.String(record,"SystemBUID");
            if(buid.Length==0)buid=await AppleUsbMux.SystemBuid(token).ConfigureAwait(false);
            if(buid.Length is <1 or >128||buid.Any(char.IsControl))throw new IOException(I18n.Diagnostic("Apple system identifier is missing.", "998e48f7330b"));
            host=HostCertificate(record);peer=Certificate(Data(record,"DeviceCertificate"));
            if(!allowed())throw new IOException(I18n.Diagnostic("Apple device access has been revoked.", "33b92326f14a"));
            stream=await AppleUsbMux.Connect(device,62078,token).ConfigureAwait(false);
            var type=await Call(stream,"QueryType",new(),token).ConfigureAwait(false);
            if(AppleUsbMux.String(type,"Type")!="com.apple.mobile.lockdown")throw new IOException(I18n.Diagnostic("The USB device service is not lockdown.", "124b744eb59b"));
            var start=await Call(stream,"StartSession",new(){{"HostID",hostId},{"SystemBUID",buid}},token).ConfigureAwait(false);
            string session=Id(start,"SessionID");
            bool encrypted=AppleUsbMux.Bool(start,"EnableSessionSSL");
            if(!encrypted)throw new IOException(I18n.Diagnostic("The selected Apple device does not offer an encrypted lockdown session.", "4e0c7b52f040"));
            stream=await Encrypt(stream,host,peer,token).ConfigureAwait(false);
            var identity=await Call(stream,"GetValue",new(){{"Key","UniqueDeviceID"}},token).ConfigureAwait(false);
            if(!AppleUsbMux.String(identity,"Value").Equals(serial,StringComparison.OrdinalIgnoreCase))
                throw new IOException(I18n.Diagnostic("The USB device identifier does not match the paired device.", "72a693fe5f05"));
            return new(device,host,peer,stream,session,true,allowed);
        }
        catch{if(stream!=null)await stream.DisposeAsync().ConfigureAwait(false);host?.Dispose();peer?.Dispose();throw;}
        finally
        {
            foreach(var value in record.Values.OfType<byte[]>())CryptographicOperations.ZeroMemory(value);
        }
    }
    internal async Task<AppleUsbDeviceInfo> Info(CancellationToken token)
    {
        var values=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(string key in new[]{"DeviceName","ProductType","ProductVersion","BuildVersion","DeviceClass"})
        {
            if(!allowed())throw new IOException(I18n.Diagnostic("Apple device access has been revoked.", "33b92326f14a"));
            var reply=await Call(stream,"GetValue",new(){{"Key",key}},token).ConfigureAwait(false);
            values[key]=TvLibrary.Title(AppleUsbMux.String(reply,"Value"),100);
        }
        return new(device.Serial,values["DeviceName"],values["ProductType"],values["ProductVersion"],values["BuildVersion"],values["DeviceClass"],Encrypted);
    }
    internal async Task<Stream> StartService(string name,CancellationToken token)
    {
        if(!allowed())throw new IOException(I18n.Diagnostic("Apple device access has been revoked.", "33b92326f14a"));
        if(name is not ("com.apple.mobile.installation_proxy" or "com.apple.afc" or "com.apple.mobile.house_arrest"))
            throw new FormatException(I18n.Diagnostic("Unsupported Apple Device Service.", "2971ff51d516"));
        var reply=await Call(stream,"StartService",new(){{"Service",name}},token).ConfigureAwait(false);
        long port=AppleUsbMux.Number(reply,"Port");
        if(port is <1 or >65535)throw new IOException(I18n.Diagnostic("Apple Device Service does not report a valid port.", "0dc131860759"));
        string returned=AppleUsbMux.String(reply,"Service");
        if(returned.Length>0&&returned!=name)throw new IOException(I18n.Diagnostic("Another Apple device service was offered.", "1bd0726057f3"));
        var connection=await AppleUsbMux.Connect(device,(int)port,token).ConfigureAwait(false);
        try{return AppleUsbMux.Bool(reply,"EnableServiceSSL")?await Encrypt(connection,host,peer,token).ConfigureAwait(false):connection;}
        catch{await connection.DisposeAsync().ConfigureAwait(false);throw;}
    }
    internal async Task<AppleUsbApps> Apps(CancellationToken token)
    {
        await using var proxy=await StartService("com.apple.mobile.installation_proxy",token).ConfigureAwait(false);
        await Send(proxy,new(){{"Command","Browse"},{"ClientOptions",new Dictionary<string,object?>{{"ApplicationType","User"},
            {"ReturnAttributes",new object?[]{"CFBundleIdentifier","CFBundleDisplayName","CFBundleName","CFBundleShortVersionString","CFBundleVersion","ApplicationType",
                "UIFileSharingEnabled"}}}}},token).ConfigureAwait(false);
        var apps=new Dictionary<string,AppleUsbApp>(StringComparer.Ordinal);
        for(int message=0;message<512;message++)
        {
            if(!allowed())throw new IOException(I18n.Diagnostic("Apple device access has been revoked.", "33b92326f14a"));
            var reply=await Receive(proxy,token).ConfigureAwait(false);Check(reply);
            if(AppleUsbMux.Value(reply,"CurrentList") is object?[] list)
                foreach(var app in list.OfType<Dictionary<string,object?>>())
                {
                    string id=AppleUsbMux.String(app,"CFBundleIdentifier");
                    if(id.Length is <1 or >256||!id.All(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or '-'))continue;
                    string name=AppleUsbMux.String(app,"CFBundleDisplayName");if(name.Length==0)name=AppleUsbMux.String(app,"CFBundleName");
                    apps[id]=new(id,TvLibrary.Title(name.Length==0?id:name,160),TvLibrary.Title(AppleUsbMux.String(app,"CFBundleShortVersionString"),64),
                        TvLibrary.Title(AppleUsbMux.String(app,"CFBundleVersion"),64),TvLibrary.Title(AppleUsbMux.String(app,"ApplicationType"),40),
                        AppleUsbMux.Value(app,"UIFileSharingEnabled") is bool fileSharing?fileSharing:null);
                    if(apps.Count>10000)throw new IOException(I18n.Diagnostic("The Apple app list is too big.", "6cbd94498d2f"));
                }
            if(AppleUsbMux.String(reply,"Status")=="Complete")return new(device.Serial,apps.Values.OrderBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase).ToArray());
        }
        throw new IOException(I18n.Diagnostic("The Apple app list was not fully transferred.", "18eb6793e9ff"));
    }
    internal async Task<AppleAfc> OpenAfc(string? appIdentifier,CancellationToken token)
    {
        if(appIdentifier==null)return new(await StartService("com.apple.afc",token).ConfigureAwait(false),allowed);
        if(appIdentifier.Length is <1 or >256||!appIdentifier.All(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or '-'))
            throw new FormatException(I18n.Diagnostic("Use a selected Apple App Bundle ID.", "b5ee611ac90f"));
        var app=(await Apps(token).ConfigureAwait(false)).Applications.SingleOrDefault(item=>item.Identifier==appIdentifier);
        if(app==null||app.FileSharing==false)throw new IOException(I18n.Diagnostic("The selected user app does not offer document sharing.", "d9663e47ee53"));
        var connection=await StartService("com.apple.mobile.house_arrest",token).ConfigureAwait(false);
        try
        {
            await Send(connection,new(){{"Command","VendDocuments"},{"Identifier",appIdentifier}},token).ConfigureAwait(false);
            var reply=await Receive(connection,token).ConfigureAwait(false);Check(reply);
            if(AppleUsbMux.String(reply,"Status")!="Complete")throw new IOException(I18n.Diagnostic("The app did not confirm document sharing.", "6063e69269ac"));
            var afc=new AppleAfc(connection,allowed,"/Documents");
            if((await afc.Info("/",token).ConfigureAwait(false)).Kind!="directory")
                throw new IOException(I18n.Diagnostic("The shared app document folder is not available.", "5f8c23e3ca81"));
            return afc;
        }
        catch{await connection.DisposeAsync().ConfigureAwait(false);throw;}
    }
    internal async Task<(bool Installed,string? Error)> Install(string path,bool upgrade,Action sent,Action<string,int?> progress,CancellationToken token)
    {
        if(!path.StartsWith("/PublicStaging/mtdl-",StringComparison.Ordinal)||!path.EndsWith(".ipa",StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Invalid Apple installation path.", "a9f53218dff9"));
        await using var proxy=await StartService("com.apple.mobile.installation_proxy",token).ConfigureAwait(false);
        if(!allowed())throw new IOException(I18n.Diagnostic("Apple device access has been revoked.", "33b92326f14a"));
        token.ThrowIfCancellationRequested();sent();
        await Send(proxy,new(){{"Command",upgrade?"Upgrade":"Install"},{"PackagePath",path.TrimStart('/')},
            {"ClientOptions",new Dictionary<string,object?>{{"SkipUninstall",true}}}},token).ConfigureAwait(false);
        for(int i=0;i<4096;i++)
        {
            if(!allowed())throw new IOException(I18n.Diagnostic("Apple device access has been revoked.", "33b92326f14a"));
            var reply=await Receive(proxy,token).ConfigureAwait(false);
            string error=AppleUsbMux.String(reply,"Error");
            if(error.Length>0)return (false,TvLibrary.Title(error+" · "+AppleUsbMux.String(reply,"ErrorDescription"),240));
            string status=AppleUsbMux.String(reply,"Status");long percent=AppleUsbMux.Number(reply,"PercentComplete");
            progress(TvLibrary.Title(status,80),percent is >=0 and <=100?(int)percent:null);
            if(status=="Complete")return (true,null);
            if(status=="Failure"||AppleUsbMux.String(reply,"Result")=="Failure")return (false,"Apple device has declined installation.");
        }
        throw new IOException(I18n.Diagnostic("Apple device installation does not report a closure.", "401d2dfe5656"));
    }
    public async ValueTask DisposeAsync()
    {
        try
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try{await Call(stream,"StopSession",new(){{"SessionID",session}},stop.Token).ConfigureAwait(false);}
            catch(Exception error)when(error is not OutOfMemoryException){}
        }
        finally
        {
            try{await stream.DisposeAsync().ConfigureAwait(false);}
            finally{host.Dispose();peer.Dispose();}
        }
    }
}
