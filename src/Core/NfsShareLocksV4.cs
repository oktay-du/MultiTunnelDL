using System.Buffers.Binary;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal sealed partial class NfsShareProtocol
{
    private const uint LockDenied4=10010,Locked4=10012,LockRangeError4=10028,NoGrace4=10033,LocksHeld4=10037;
    private readonly Dictionary<string,LockState4> lockStates4=new(StringComparer.Ordinal);
    private sealed class LockDeniedException4(byte[] response):IOException(I18n.Diagnostic("NFSv4 file area is locked.", "a99c0769dc18"))
    {
        internal readonly byte[] Response=response;
    }
    private sealed class LockOwner4(Client4 client,uint sequence,string key):SequenceOwner4(client,sequence)
    {
        internal readonly string Key=key;
    }
    private sealed class LockState4(State4 opened,LockOwner4 owner)
    {
        internal readonly State4 Open=opened;
        internal readonly LockOwner4 Owner=owner;
        internal readonly byte[] Other=RandomNumberGenerator.GetBytes(12);
        internal uint Sequence=1;
        internal List<ByteLock4> Ranges=[];
        internal string Key=>Convert.ToHexString(Other);
        internal byte[] Value=>new XdrWriter().UInt(Sequence).Fixed(Other).Bytes();
    }
    private sealed record ByteLock4(ulong First,ulong Last,bool Write)
    {
        internal bool Overlaps(ByteLock4 other)=>First<=other.Last&&other.First<=Last;
        internal ulong Length=>Last==ulong.MaxValue?ulong.MaxValue:Last-First+1;
    }
    private static ByteLock4 Range4(uint type,ulong offset,ulong length)
    {
        if(type is <1 or >4)throw new NfsStatusException(Invalid);
        if(length==0||length!=ulong.MaxValue&&length-1>ulong.MaxValue-offset)
            throw new NfsStatusException(LockRangeError4);
        return new(offset,length==ulong.MaxValue?ulong.MaxValue:offset+(length-1),type is 2 or 4);
    }
    private IEnumerable<LockState4> LocksFor4(State4 opened)=>lockStates4.Values.Where(value=>value.Open==opened);
    private void RemoveOpenLocks4(State4 opened)
    {
        foreach(var state in LocksFor4(opened).ToArray())lockStates4.Remove(state.Key);
    }
    private void RemoveClientLocks4(Client4 client)
    {
        foreach(var state in lockStates4.Values.Where(value=>value.Owner.Client==client).ToArray())lockStates4.Remove(state.Key);
    }
    private LockState4 LockStateFor4(Node node,byte[] state,bool checkSequence=true)
    {
        uint sequence=BinaryPrimitives.ReadUInt32BigEndian(state);
        string key=Convert.ToHexString(state.AsSpan(4));
        if(!lockStates4.TryGetValue(key,out var opened)||opened.Open.Node!=node)
            throw new NfsStatusException(BadState4);
        RequireSessionOwner41(opened.Owner.Client);
        _=ClientFor4(opened.Owner.Client.Id);
        if(checkSequence&&sequence!=opened.Sequence&&!(currentClient41!=null&&sequence==0))
            throw new NfsStatusException(unchecked((int)(sequence-opened.Sequence))<0?10024U:BadState4);
        return opened;
    }
    private LockOwner4? IoState4(Node node,byte[] state,uint access)
    {
        if(lockStates4.ContainsKey(Convert.ToHexString(state.AsSpan(4))))
        {
            var locked=LockStateFor4(node,state);
            if((locked.Open.Access&access)!=access)throw new NfsStatusException(OpenMode4);
            return locked.Owner;
        }
        _=StateFor4(node,state,access);return null;
    }
    private (LockState4 State,ByteLock4 Range)? Conflict4(Node node,ByteLock4 requested,LockOwner4? owner)
    {
        foreach(var state in lockStates4.Values.Where(value=>value.Open.Node==node&&value.Owner!=owner))
            foreach(var range in state.Ranges)
                if(range.Overlaps(requested)&&(range.Write||requested.Write))return (state,range);
        return null;
    }
    private void CheckIoLocks4(Node node,ulong offset,ulong length,bool write,LockOwner4? owner)
    {
        if(length==0)return;
        var range=Range4(write?2U:1U,offset,length);
        if(Conflict4(node,range,owner)!=null)throw new NfsStatusException(Locked4);
    }
    private static LockDeniedException4 Denied4((LockState4 State,ByteLock4 Range) match)
    {
        var owner=match.State.Owner;var range=match.Range;
        return new(new XdrWriter().ULong(range.First).ULong(range.Length).UInt(range.Write?2U:1U)
            .ULong(owner.Client.Id).Opaque(Convert.FromHexString(owner.Key)).Bytes());
    }
    private static List<ByteLock4> ReplaceRange4(IEnumerable<ByteLock4> previous,ByteLock4 requested,bool unlock)
    {
        var result=new List<ByteLock4>();
        foreach(var range in previous)
        {
            if(!range.Overlaps(requested)){result.Add(range);continue;}
            if(range.First<requested.First)result.Add(range with{Last=requested.First-1});
            if(range.Last>requested.Last)result.Add(range with{First=requested.Last+1});
        }
        if(!unlock)result.Add(requested);
        var merged=new List<ByteLock4>();
        foreach(var range in result.OrderBy(range=>range.First))
        {
            if(merged.Count>0&&merged[^1].Write==range.Write&&
                (merged[^1].Last==ulong.MaxValue||merged[^1].Last+1>=range.First))
                merged[^1]=merged[^1] with{Last=Math.Max(merged[^1].Last,range.Last)};
            else merged.Add(range);
        }
        if(merged.Count>1024)throw new NfsStatusException(10018);
        return merged;
    }
    private XdrWriter GrantLock4(State4 opened,LockOwner4 owner,ByteLock4 range,LockState4? existing)
    {
        if((opened.Access&(range.Write?2U:1U))==0)throw new NfsStatusException(OpenMode4);
        if(Conflict4(opened.Node,range,owner) is {} conflict)throw Denied4(conflict);
        // A lock owner may use multiple files, but a separate open of the
        // same file must not establish a second, overlapping lock-state.
        if(existing==null&&lockStates4.Values.Any(value=>value.Owner==owner&&value.Open.Node==opened.Node))
            throw new NfsStatusException(BadSequence4);
        if(existing==null&&lockStates4.Count>=1024)throw new NfsStatusException(10018);
        var state=existing??new LockState4(opened,owner);
        var updated=ReplaceRange4(state.Ranges,range,false);
        if(lockStates4.Values.Sum(value=>value.Ranges.Count)-state.Ranges.Count+updated.Count>8192)
            throw new NfsStatusException(10018);
        state.Ranges=updated;
        if(existing==null)lockStates4.Add(state.Key,state);else state.Sequence++;
        return new XdrWriter().Fixed(state.Value);
    }
    private XdrWriter Lock4(Context4 context,XdrReader reader)
    {
        var node=context.File;int start=reader.Position;
        uint type=reader.UInt();bool reclaim=reader.Bool();ulong offset=reader.ULong(),length=reader.ULong();
        bool newOwner=reader.Bool();
        if(!newOwner)
        {
            byte[] state=StateArgument41(context,reader);uint sequence=reader.UInt();
            var current=LockStateFor4(node,state,checkSequence:false);
            return Sequence4(current.Owner,sequence,12,context,reader.Consumed(start),()=>{
                if(reclaim)throw new NfsStatusException(NoGrace4);
                var verified=LockStateFor4(node,state);
                var result=GrantLock4(verified.Open,verified.Owner,Range4(type,offset,length),verified);
                context.CurrentState=verified.Value;return result;
            });
        }
        uint openSequence=reader.UInt();byte[] openState=StateArgument41(context,reader);uint lockSequence=reader.UInt();
        ulong client=reader.ULong();string key=Convert.ToHexString(reader.Opaque(1024));
        var openOwner=OwnerForState4(node,openState);
        if(currentClient41==null&&client!=openOwner.Client.Id)throw new NfsStatusException(BadState4);
        if(key.Length==0)throw new NfsStatusException(Invalid);
        byte[] arguments=reader.Consumed(start).ToArray();
        return Sequence4(openOwner,openSequence,12,context,arguments,()=>{
            var opened=StateFor4(node,openState);
            var owners=openOwner.Client.LockOwners;
            if(!owners.TryGetValue(key,out var lockOwner))
            {
                if(owners.Count>=256)throw new NfsStatusException(10018);
                lockOwner=new LockOwner4(openOwner.Client,lockSequence,key);owners.Add(key,lockOwner);
            }
            return Sequence4(lockOwner,lockSequence,12,context,arguments,()=>{
                if(reclaim)throw new NfsStatusException(NoGrace4);
                var result=GrantLock4(opened,lockOwner,Range4(type,offset,length),null);
                context.CurrentState=result.Bytes();return result;
            });
        });
    }
    private XdrWriter TestLock4(Context4 context,XdrReader reader)
    {
        var node=context.File;uint type=reader.UInt();ulong offset=reader.ULong(),length=reader.ULong();
        ulong client=reader.ULong();string key=Convert.ToHexString(reader.Opaque(1024));
        if(node.Metadata.Directory)throw new NfsStatusException(IsDirectory);
        var state=ClientFor4(currentClient41?.Id??client);
        state.LockOwners.TryGetValue(key,out var lockOwner);
        if(Conflict4(node,Range4(type,offset,length),lockOwner) is {} conflict)throw Denied4(conflict);
        return new();
    }
    private XdrWriter Unlock4(Context4 context,XdrReader reader)
    {
        var node=context.File;int start=reader.Position;uint type=reader.UInt(),sequence=reader.UInt();
        byte[] state=StateArgument41(context,reader);ulong offset=reader.ULong(),length=reader.ULong();
        var current=LockStateFor4(node,state,checkSequence:false);
        return Sequence4(current.Owner,sequence,14,context,reader.Consumed(start),()=>{
            var verified=LockStateFor4(node,state);
            var range=Range4(type,offset,length);
            verified.Ranges=ReplaceRange4(verified.Ranges,range,true);
            verified.Sequence++;
            context.CurrentState=verified.Value;
            return new XdrWriter().Fixed(verified.Value);
        });
    }
    private XdrWriter ReleaseLockOwner4(XdrReader reader)
    {
        ulong client=reader.ULong();string key=Convert.ToHexString(reader.Opaque(1024));
        var state=ClientFor4(client);
        if(!state.LockOwners.TryGetValue(key,out var owner))return new();
        var locks=lockStates4.Values.Where(value=>value.Owner==owner).ToArray();
        if(locks.Any(value=>value.Ranges.Count>0))throw new NfsStatusException(LocksHeld4);
        foreach(var value in locks)lockStates4.Remove(value.Key);
        state.LockOwners.Remove(key);
        return new();
    }
}
