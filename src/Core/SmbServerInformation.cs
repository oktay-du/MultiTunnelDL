using System.Text;

namespace MultiTunnelDL.Core;

internal static class SmbServerInformation
{
    private static byte[] Basic(WebDavLocalEntry entry)
    {
        byte[] result=new byte[40];ulong time=SmbServerWire.FileTime(entry.Modified);
        for(int index=0;index<4;index++)SmbWire.U64(result,index*8,time);
        SmbWire.U32(result,32,SmbServerWire.Attributes(entry));return result;
    }
    private static byte[] Standard(WebDavLocalEntry entry,bool deleting)
    {
        byte[] result=new byte[24];SmbWire.U64(result,0,SmbServerWire.Allocation(entry.Bytes));
        SmbWire.U64(result,8,(ulong)entry.Bytes);SmbWire.U32(result,16,1);result[20]=deleting?(byte)1:(byte)0;
        result[21]=entry.Directory?(byte)1:(byte)0;return result;
    }
    private static byte[] Long(ulong value){byte[] result=new byte[8];SmbWire.U64(result,0,value);return result;}
    private static byte[] Integer(uint value){byte[] result=new byte[4];SmbWire.U32(result,0,value);return result;}
    private static byte[] Name(string path)
    {
        byte[] name=Encoding.Unicode.GetBytes("\\"+path.Replace('/','\\'));return [..Integer((uint)name.Length),..name];
    }
    private static byte[] Stream(WebDavLocalEntry entry)
    {
        if(entry.Directory)return [];
        byte[] name=Encoding.Unicode.GetBytes("::$DATA"),result=new byte[24+name.Length];
        SmbWire.U32(result,4,(uint)name.Length);SmbWire.U64(result,8,(ulong)entry.Bytes);
        SmbWire.U64(result,16,SmbServerWire.Allocation(entry.Bytes));name.CopyTo(result,24);return result;
    }
    private static byte[] NetworkOpen(WebDavLocalEntry entry)
    {
        byte[] result=new byte[56],basic=Basic(entry);basic.AsSpan(0,32).CopyTo(result);
        SmbWire.U64(result,32,SmbServerWire.Allocation(entry.Bytes));SmbWire.U64(result,40,(ulong)entry.Bytes);
        SmbWire.U32(result,48,SmbServerWire.Attributes(entry));return result;
    }
    private static byte[] FileId(ulong volume,ulong id)
    {
        byte[] result=new byte[24];SmbWire.U64(result,0,volume);SmbWire.U64(result,8,id);return result;
    }
    internal static byte[]? File(byte type,WebDavLocalEntry entry,ulong stableId,ulong volume,uint access,long position,bool deleting)
    {
        return type switch
        {
            4=>Basic(entry),5=>Standard(entry,deleting),6=>Long(stableId),7=>Integer(0),8=>Integer(access),
            9 or 21 or 48=>Name(entry.Name),14=>Long((ulong)position),16 or 17=>Integer(0),
            18=>[..Basic(entry),..Standard(entry,deleting),..Long(stableId),..Integer(0),..Integer(access),
                ..Long((ulong)position),..Integer(0),..Integer(0),..Name(entry.Name)],
            22=>Stream(entry),34=>NetworkOpen(entry),35=>[..Integer(SmbServerWire.Attributes(entry)),..Integer(0)],
            59=>FileId(volume,stableId),_=>null
        };
    }
    internal static byte[]? Volume(byte type,string label,ulong serial,bool writable,long maximum,long? availableBytes=null,uint cloneBlock=0)
    {
        byte[] result;
        uint allocation=cloneBlock>0?cloneBlock:4096U;
        ulong units=(ulong)Math.Max(1,maximum/allocation);
        ulong available=writable?(ulong)Math.Max(0,Math.Min(maximum,availableBytes??maximum)/allocation):0;
        switch(type)
        {
            case 1:
                byte[] name=Encoding.Unicode.GetBytes(label);
                result=new byte[18+name.Length];SmbWire.U64(result,0,(ulong)DateTime.UtcNow.ToFileTimeUtc());
                SmbWire.U32(result,8,(uint)serial);SmbWire.U32(result,12,(uint)name.Length);name.CopyTo(result,18);return result;
            case 3:
                result=new byte[24];SmbWire.U64(result,0,units);SmbWire.U64(result,8,available);
                SmbWire.U32(result,16,allocation/512);SmbWire.U32(result,20,512);return result;
            case 4:
                return [..Integer(7),..Integer(0x10U|(writable?0U:2U))];
            case 5:
                byte[] format=Encoding.Unicode.GetBytes("MTDL");
                return [..Integer(0x00000006U|(writable?0U:0x00080000U)|(cloneBlock>0?0x08000000U:0U)),..Integer(240),..Integer((uint)format.Length),..format];
            case 7:
                result=new byte[32];SmbWire.U64(result,0,units);SmbWire.U64(result,8,available);SmbWire.U64(result,16,available);
                SmbWire.U32(result,24,allocation/512);SmbWire.U32(result,28,512);return result;
            case 11:
                result=new byte[28];SmbWire.U32(result,0,512);SmbWire.U32(result,4,4096);SmbWire.U32(result,8,4096);
                SmbWire.U32(result,12,4096);return result;
            default:return null;
        }
    }
}
