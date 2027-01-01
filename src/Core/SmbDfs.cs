using System.Text;

namespace MultiTunnelDL.Core;

public sealed record SmbDfsRequest(string Profile,string? Path=null,bool Confirm=false);
public sealed record SmbDfsTarget(string Server,string Share,string Path,string Target,int Version,uint TtlSeconds,bool RootTarget,
    bool StorageServer,bool ReferralServer=false);
public sealed record SmbDfsResult(string Requested,string Matched,SmbDfsTarget[] Targets);
public sealed record SmbDfsPolicyRequest(string Profile,string[]? Targets=null,string? Revision=null,bool Confirm=false);
public sealed record SmbDfsPolicyReview(string Revision,SmbProfileView Namespace,SmbProfileView[] Targets);

internal static class SmbDfs
{
    private static readonly UnicodeEncoding Unicode=new(false,false,true);
    private sealed record Entry(int Offset,int Size,int Version,uint Ttl,bool Root,int StringOffset);
    private static string Text(byte[] bytes,int offset,int limit)
    {
        if(offset<0||offset>=limit||(offset&1)!=0||limit>bytes.Length)throw SmbWire.Invalid();
        for(int end=offset;end+1<limit&&end-offset<=2048;end+=2)
            if(bytes[end]==0&&bytes[end+1]==0)return Unicode.GetString(bytes,offset,end-offset);
        throw SmbWire.Invalid();
    }
    internal static SmbDfsResult Parse(string requested,byte[] bytes)
    {
        if(bytes.Length<8)throw SmbWire.Invalid();
        int consumed=SmbWire.U16(bytes,0),count=SmbWire.U16(bytes,2);
        uint headerFlags=SmbWire.U32(bytes,4);
        bool storage=(headerFlags&2)!=0,referral=(headerFlags&1)!=0;
        if((consumed&1)!=0||consumed>requested.Length*2||count>128)throw SmbWire.Invalid();
        string matched=requested[..(consumed/2)],remaining=requested[(consumed/2)..];
        if(matched.Length>0&&remaining.Length>0&&!matched.EndsWith('\\')&&!remaining.StartsWith('\\'))throw SmbWire.Invalid();
        string suffix=remaining.TrimStart('\\');
        var entries=new List<Entry>();int offset=8,expectedVersion=0;
        for(int i=0;i<count;i++)
        {
            if(bytes.Length-offset<8)throw SmbWire.Invalid();
            int version=SmbWire.U16(bytes,offset),size=SmbWire.U16(bytes,offset+2);
            if(version is <1 or >4||size<(version switch{1=>10,2=>22,_=>18})||size>bytes.Length-offset||
                expectedVersion!=0&&expectedVersion!=version)throw SmbWire.Invalid();
            expectedVersion=version;
            bool root=SmbWire.U16(bytes,offset+4)==1;
            int flags=SmbWire.U16(bytes,offset+6);
            // Domain-controller name-list entries are not file targets.
            if(version>=3&&(flags&2)!=0){offset+=size;continue;}
            uint ttl=version==1?0:SmbWire.U32(bytes,offset+(version==2?12:8));
            int target=version==1?8:SmbWire.U16(bytes,offset+(version==2?20:16));
            entries.Add(new(offset,size,version,ttl,root,target));offset+=size;
        }
        var result=new List<SmbDfsTarget>();
        foreach(var entry in entries)
        {
            int textOffset=entry.Offset+entry.StringOffset;
            if(entry.Version!=1&&textOffset<offset)throw SmbWire.Invalid();
            string target=Text(bytes,textOffset,entry.Version==1?entry.Offset+entry.Size:bytes.Length);
            if(!target.StartsWith('\\')||target.Contains('/')||target.Any(char.IsControl))throw SmbWire.Invalid();
            string[] parts=target.TrimStart('\\').Split('\\');
            if(parts.Length<2||parts[0].Length>253||!parts[0].All(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or '-' or '_')||
                parts[1].Length==0||parts[1].Any(c=>char.IsControl(c)||c is '/' or ':' or '*' or '?' or '"'))throw SmbWire.Invalid();
            string path=string.Join('/',parts.Skip(2).Where(part=>part.Length>0).Concat(suffix.Split('\\',StringSplitOptions.RemoveEmptyEntries)));
            path=SmbClient.PathName(path);
            result.Add(new(parts[0],parts[1],path,target,entry.Version,entry.Ttl,entry.Root,storage,referral));
        }
        return new(requested,matched,result.ToArray());
    }
}
