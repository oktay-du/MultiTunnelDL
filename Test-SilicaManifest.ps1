# Local, read-only build check. Nothing is installed or registered.
param([Parameter(Mandatory)][string]$Manifest)
$ErrorActionPreference='Stop'
$Manifest=(Resolve-Path -LiteralPath $Manifest).Path
if (-not ('WindowsManifestCheck' -as [type])) {
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Collections.Generic;
public static class WindowsManifestCheck {
 [DllImport("shlwapi.dll", CharSet=CharSet.Unicode, ExactSpelling=true, PreserveSig=false)]
 static extern void SHCreateStreamOnFileEx(string path, uint mode, uint flags, bool create, IStream template, out IStream stream);
 [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown),Guid("beb94909-e451-438b-b5a7-d79e767b75d8")]
 interface IFactory{void Writer();void Reader();void Manifest(IStream stream,[MarshalAs(UnmanagedType.IUnknown)]out object instance);}
 [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown),Guid("C43825AB-69B7-400A-9709-CC37F5A72D24")]
 interface IManifest{void Id();void Props();void Deps();void Caps();void Res();void Device();void Prereq();void Apps();void Stream();void Qualified(); void Capabilities(int cls,out ICaps caps);}
 [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown),Guid("11D22258-F470-42C1-B291-8361C5437E41")]
 interface ICaps {void Current([MarshalAs(UnmanagedType.LPWStr)]out string name);void Has(out int more);void Next(out int more);}
 public static string Read(string file){
 // AppxPackaging.h. Only CreateManifestReader and the class enumerator are called.
 var f=(IFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("5842a140-ff9f-4166-8f5c-62f5b7b0c781")));
 IStream s; SHCreateStreamOnFileEx(file,0x40,0,false,null,out s);
 object inst;
 f.Manifest(s,out inst);
 var m=(IManifest)inst;
 var names=new List<string>();
 ICaps caps;m.Capabilities(7,out caps);int more;caps.Has(out more);
 while(more!=0){string name;caps.Current(out name);names.Add(name);caps.Next(out more);}
 Marshal.ReleaseComObject(caps);
 Marshal.ReleaseComObject(inst);
 Marshal.ReleaseComObject(s);
 Marshal.ReleaseComObject(f);
 return string.Join(",",names);
 }
}
'@
}
$recognized=[WindowsManifestCheck]::Read($Manifest).Split(',')
if ($recognized.Count -ne 2 -or $recognized -cnotcontains 'runFullTrust' -or $recognized -cnotcontains 'systemAIModels') {
    throw "The Windows package reader does not recognize the expected rights. $($recognized -join', ') was found."
}
"Windows-Paketleser OK ($($recognized -join ', '))"
