using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal sealed record NfsLayoutRecall(uint Kind,byte[]? Handle=null,ulong Offset=0,ulong Length=ulong.MaxValue,byte[]? State=null,uint Type=1,uint Mode=3);
internal sealed record NfsDeviceNotice(uint Type,byte[] Device,bool Immediate,bool Deleted);

internal sealed class Nfs41Callback(Func<byte[]?> session,Func<NfsLayoutRecall,uint> recall,Action invalidate,Func<uint,uint[],uint> recallAny,Action<NfsDeviceNotice> deviceNotice)
{
    private const uint Sequence=11,LayoutRecall=5,NotifyDevice=14,RecallAny=8,RecallSlot=10,
        BadSession=10052,BadSlot=10053,BadXdr=10036,Misordered=10063,FalseRetry=10076,NotInSession=10071;
    internal uint Program{get;}=(uint)RandomNumberGenerator.GetInt32(0x40000000,0x60000000);
    private uint lastSequence;
    private byte[]? lastRequest,lastReply;
    private static byte[] Compound(uint status,string tag,uint count,XdrWriter results)=>
        new XdrWriter().UInt(status).String(tag).UInt(count).Raw(results.Bytes()).Bytes();
    private static byte[] SequenceError(uint status,string tag)=>Compound(status,tag,1,new XdrWriter().UInt(Sequence).UInt(status));
    internal byte[] Respond(byte[] packet)
    {
        var call=OncRpcServer.Parse(packet);
        if(call.Program!=Program)return OncRpcServer.Error(call.Xid,1);
        if(call.Version!=4)return OncRpcServer.Error(call.Xid,2,4,4);
        if(call.Identity!=null)throw new OncRpcServer.AuthException();
        if(call.Procedure==0)
        {
            OncRpcServer.End(call.Arguments);return OncRpcServer.Accepted(call.Xid,new());
        }
        if(call.Procedure!=1)return OncRpcServer.Error(call.Xid,3);
        var result=Handle(call.Arguments);
        return OncRpcServer.Accepted(call.Xid,new XdrWriter().Raw(result));
    }
    private byte[] Handle(XdrReader input)
    {
        int start=input.Position;
        string tag=input.String(256);uint minor=input.UInt();_=input.UInt();uint count=input.UInt();
        if(minor is not (1U or 2U))return Compound(10021,tag,0,new());
        if(count is <1 or >8)return Compound(10070,tag,0,new());
        uint first=input.UInt();
        if(first!=Sequence)return Compound(NotInSession,tag,1,new XdrWriter().UInt(first).UInt(NotInSession));
        byte[] id=input.Fixed(16);uint number=input.UInt(),slot=input.UInt(),highest=input.UInt();_=input.Bool();
        uint references=input.UInt();if(references>32)return SequenceError(BadXdr,tag);
        for(int i=0;i<references;i++)
        {
            _=input.Fixed(16);uint calls=input.UInt();if(calls>64)return SequenceError(BadXdr,tag);
            for(int j=0;j<calls;j++){_=input.UInt();_=input.UInt();}
        }
        if(session() is not {} current||!id.AsSpan().SequenceEqual(current))return SequenceError(BadSession,tag);
        if(slot!=0)return SequenceError(BadSlot,tag);
        if(highest<slot)return SequenceError(10077,tag);
        byte[] request=SHA256.HashData(input.Snapshot[start..]);
        if(number==lastSequence)
            return lastReply!=null&&lastRequest!=null&&request.AsSpan().SequenceEqual(lastRequest)?lastReply:
                SequenceError(lastReply==null?Misordered:FalseRetry,tag);
        if(number!=unchecked(lastSequence+1))return SequenceError(Misordered,tag);
        var results=new XdrWriter().UInt(Sequence).UInt(0).Fixed(id).UInt(number).UInt(0).UInt(0).UInt(0);
        uint completed=1,status=0;
        try
        {
            for(int i=1;i<count;i++)
            {
                uint operation=input.UInt(),responseOperation=operation;
                switch(operation)
                {
                    case LayoutRecall:status=Recall(input);break;
                    case NotifyDevice:status=Notify(input);break;
                    case RecallAny:
                        status=recallAny(input.UInt(),Bitmap(input));break;
                    case RecallSlot:status=input.UInt()==0?0U:10077;break;
                    case Sequence:status=10064;break;
                    case 3 or 4 or 6 or 7 or 9 or 12 or 13:status=10004;break;
                    default:responseOperation=10044;status=10044;break;
                }
                results.UInt(responseOperation).UInt(status);completed++;
                if(status!=0)break;
            }
            if(status==0&&input.Remaining!=0)throw new IOException(I18n.Diagnostic("Unexpected NFS return channel data.", "ff42d0e701b2"));
        }
        catch(Exception error)when(error is IOException or FormatException or ArgumentException)
        {
            // Do not accept further data I/O after an ambiguous recall.
            invalidate();status=BadXdr;
            return SequenceError(status,tag);
        }
        byte[] reply=Compound(status,tag,completed,results);
        lastSequence=number;lastRequest=request;lastReply=reply;
        return reply;
    }
    private uint Recall(XdrReader input)
    {
        uint type=input.UInt(),mode=input.UInt();_=input.Bool();uint kind=input.UInt();
        NfsLayoutRecall value;
        if(kind==1)value=new(kind,input.Opaque(128),input.ULong(),input.ULong(),input.Fixed(16));
        else if(kind==2){_=input.ULong();_=input.ULong();value=new(kind);}
        else if(kind==3)value=new(kind);
        else return 22;
        if(type is not (1U or 4U))return 10062;
        if(mode is not (1U or 2U or 3U))return 10049;
        if(kind==1&&(value.Length==0||value.Handle is not {Length:>0}))return 22;
        return recall(value with{Type=type,Mode=mode});
    }
    private uint Notify(XdrReader input)
    {
        uint count=input.UInt();if(count>32)return BadXdr;
        var notices=new List<NfsDeviceNotice>();
        for(int i=0;i<count;i++)
        {
            var mask=Bitmap(input);var values=new XdrReader(input.Opaque(4096));
            uint bits=mask.Length==0?0:mask[0];
            if((bits&~6U)!=0||mask.Skip(1).Any(word=>word!=0))throw new IOException(I18n.Diagnostic("Unknown NFS device notification.", "04fb0e2fda01"));
            if((bits&2)!=0)notices.Add(new(values.UInt(),values.Fixed(16),values.Bool(),false));
            if((bits&4)!=0)notices.Add(new(values.UInt(),values.Fixed(16),true,true));
            if(values.Remaining!=0)throw new IOException(I18n.Diagnostic("Invalid NFS device notification.", "b20245acb0a3"));
        }
        foreach(var notice in notices)deviceNotice(notice);
        return 0;
    }
    private static uint[] Bitmap(XdrReader input)
    {
        uint length=input.UInt();if(length>8)throw new IOException(I18n.Diagnostic("NFS backchannel bit mask is too large.", "68ef10fcc0b2"));
        var words=new uint[length];for(int i=0;i<words.Length;i++)words[i]=input.UInt();return words;
    }
}
