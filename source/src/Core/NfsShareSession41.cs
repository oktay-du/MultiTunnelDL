using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed partial class NfsShareProtocol
{
    private const uint BadSession41=10052,BadSlot41=10053,CompleteAlready41=10054,
        SequenceMisordered41=10063,SequencePosition41=10064,RequestTooBig41=10065,ReplyTooBig41=10067,
        TooManyOps41=10070,NotInSession41=10071,ClientBusy41=10074,FalseRetry41=10076,NotOnlyOp41=10081;
    private readonly Dictionary<ulong,SessionClient41> clients41=[];
    private readonly Dictionary<string,Session41> sessions41=new(StringComparer.Ordinal);
    private Client4? currentClient41;
    private sealed class SessionClient41(Client4 client)
    {
        internal readonly Client4 Client=client;
        internal uint NextCreate=1;
        internal byte[]? LastCreateRequest,LastCreateResponse;
        internal bool ReclaimComplete;
    }
    private sealed class Slot41
    {
        internal uint Next=1;
        internal byte[]? Request,Response;
    }
    private sealed class Session41(SessionClient41 client,Channel41 channel)
    {
        internal readonly SessionClient41 Client=client;
        internal readonly Channel41 Channel=channel;
        internal readonly byte[] Id=RandomNumberGenerator.GetBytes(16);
        internal readonly Slot41[] Slots=Enumerable.Range(0,(int)channel.Requests).Select(_=>new Slot41()).ToArray();
        internal string Key=>Convert.ToHexString(Id);
    }
    private sealed record Channel41(uint Request,uint Response,uint Cached,uint Operations,uint Requests)
    {
        internal static Channel41 Read(XdrReader reader)
        {
            _=reader.UInt();
            var channel=new Channel41(reader.UInt(),reader.UInt(),reader.UInt(),reader.UInt(),reader.UInt());
            uint rdma=reader.UInt();
            if(rdma>1)throw new NfsStatusException(BadXdr4);
            if(rdma==1)_=reader.UInt();
            return channel;
        }
        internal XdrWriter Write(XdrWriter writer)=>writer.UInt(0).UInt(Request).UInt(Response).UInt(Cached).UInt(Operations).UInt(Requests).UInt(0);
        internal Channel41 Fore()
        {
            if(Request<4096||Response<4096||Cached<1024||Operations<6||Requests<1)
                throw new NfsStatusException(10018);
            uint response=Math.Min(Response,262144U);
            return new(Math.Min(Request,262144U),response,Math.Min(Cached,response),Math.Min(Operations,32U),Math.Min(Requests,4U));
        }
        internal Channel41 Back()=>new(Math.Min(Request,4096U),Math.Min(Response,4096U),Math.Min(Cached,4096U),Math.Min(Operations,4U),Math.Min(Requests,1U));
    }
    private void RequireSessionOwner41(Client4 owner)
    {
        if(currentClient41!=null&&currentClient41!=owner)throw new NfsStatusException(BadState4);
    }
    private byte[] StateArgument41(Context4 context,XdrReader reader)
    {
        byte[] value=reader.Fixed(16);
        if(currentClient41!=null&&BinaryPrimitives.ReadUInt32BigEndian(value)==1&&value.AsSpan(4).IndexOfAnyExcept((byte)0)<0)
            return context.CurrentState??throw new NfsStatusException(BadState4);
        return value;
    }
    private void RemoveSessions41(Client4 client)
    {
        foreach(var session in sessions41.Values.Where(value=>value.Client.Client==client).ToArray())sessions41.Remove(session.Key);
        clients41.Remove(client.Id);
    }
    private Session41 SessionFor41(byte[] id)
    {
        if(id.Length!=16||!sessions41.TryGetValue(Convert.ToHexString(id),out var session))throw new NfsStatusException(BadSession41);
        _=ClientFor4(session.Client.Client.Id);return session;
    }
    private XdrWriter Exchange41(XdrReader reader)
    {
        byte[] verifier=reader.Fixed(8),owner=reader.Opaque(1024);
        uint flags=reader.UInt(),protection=reader.UInt();
        if(owner.Length==0||protection!=0||(flags&0x40000000)!=0)throw new NfsStatusException(NotSupported);
        uint implementations=reader.UInt();
        if(implementations>1)throw new NfsStatusException(BadXdr4);
        if(implementations==1){_=reader.String(1024);_=reader.String(1024);_=reader.ULong();_=reader.UInt();}
        OncRpcServer.End(reader);
        string name=Convert.ToHexString(owner);
        var state=clients41.Values.FirstOrDefault(value=>value.Client.Name==name&&
            CryptographicOperations.FixedTimeEquals(value.Client.BootVerifier,verifier));
        if(state==null)
        {
            if(clients4.Count>=16)throw new NfsStatusException(10018);
            ulong id;
            do{id=BinaryPrimitives.ReadUInt64BigEndian(RandomNumberGenerator.GetBytes(8));}while(id==0||clients4.ContainsKey(id));
            var client=new Client4(id,name,verifier,RandomNumberGenerator.GetBytes(8));
            clients4.Add(id,client);state=new(client);clients41.Add(id,state);
        }
        _=ClientFor4(state.Client.Id,false);
        byte[] server=Encoding.ASCII.GetBytes("MultiTunnelDL-"+fsid.ToString("X16"));
        return new XdrWriter().ULong(state.Client.Id).UInt(state.NextCreate).UInt(0x10000U|(state.Client.Confirmed?0x80000000U:0U))
            .UInt(0).ULong(fsid).Opaque(server).Opaque(server).UInt(0);
    }
    private static void ReadCallbackSecurity41(XdrReader reader)
    {
        _=reader.UInt();uint count=reader.UInt();
        if(count>8)throw new NfsStatusException(BadXdr4);
        for(int i=0;i<count;i++)
        {
            uint flavor=reader.UInt();
            if(flavor==0)continue;
            if(flavor==1)
            {
                _=reader.UInt();_=reader.String(256);_=reader.UInt();_=reader.UInt();
                uint groups=reader.UInt();if(groups>16)throw new NfsStatusException(BadXdr4);
                for(int group=0;group<groups;group++)_=reader.UInt();
            }
            else if(flavor==6)
            {
                _=reader.UInt();_=reader.Opaque(1024);_=reader.Opaque(1024);
            }
            else throw new NfsStatusException(BadXdr4);
        }
    }
    private XdrWriter CreateSession41(XdrReader reader)
    {
        int start=reader.Position;
        ulong id=reader.ULong();uint sequence=reader.UInt();_=reader.UInt();
        var fore=Channel41.Read(reader).Fore();var back=Channel41.Read(reader).Back();
        ReadCallbackSecurity41(reader);OncRpcServer.End(reader);
        if(!clients41.TryGetValue(id,out var client))throw new NfsStatusException(BadClient4);
        _=ClientFor4(id,false);
        byte[] digest=SHA256.HashData(reader.Consumed(start));
        if(sequence==unchecked(client.NextCreate-1)&&client.LastCreateResponse!=null)
        {
            if(client.LastCreateRequest==null||!CryptographicOperations.FixedTimeEquals(client.LastCreateRequest,digest))
                throw new NfsStatusException(FalseRetry41);
            return new XdrWriter().Raw(client.LastCreateResponse);
        }
        if(sequence!=client.NextCreate)throw new NfsStatusException(SequenceMisordered41);
        if(sessions41.Count>=16)throw new NfsStatusException(10018);
        foreach(var previous in clients41.Values.Where(value=>value.Client.Id!=id&&value.Client.Name==client.Client.Name).ToArray())
        {
            foreach(var key in states4.Where(pair=>pair.Value.Owner.Client==previous.Client).Select(pair=>pair.Key).ToArray())states4.Remove(key);
            foreach(var key in closed4.Where(pair=>pair.Value.Owner.Client==previous.Client).Select(pair=>pair.Key).ToArray())closed4.Remove(key);
            RemoveClientLocks4(previous.Client);RemoveSessions41(previous.Client);clients4.Remove(previous.Client.Id);
        }
        var session=new Session41(client,fore);
        sessions41.Add(session.Key,session);client.Client.Confirmed=true;
        var answer=fore.Write(new XdrWriter().Fixed(session.Id).UInt(sequence).UInt(0));back.Write(answer);
        client.LastCreateRequest=digest;client.LastCreateResponse=answer.Bytes();client.NextCreate++;
        return answer;
    }
    private XdrWriter Destroy41(XdrReader reader)
    {
        var session=SessionFor41(reader.Fixed(16));OncRpcServer.End(reader);
        sessions41.Remove(session.Key);return new();
    }
    private XdrWriter DestroyClient41(XdrReader reader)
    {
        ulong id=reader.ULong();OncRpcServer.End(reader);
        if(!clients41.TryGetValue(id,out var client))throw new NfsStatusException(BadClient4);
        if(sessions41.Values.Any(value=>value.Client==client)||states4.Values.Any(value=>value.Owner.Client==client.Client))
            throw new NfsStatusException(ClientBusy41);
        RemoveClientLocks4(client.Client);
        foreach(string key in closed4.Where(pair=>pair.Value.Owner.Client==client.Client).Select(pair=>pair.Key).ToArray())closed4.Remove(key);
        RemoveSessions41(client.Client);clients4.Remove(id);return new();
    }
    private XdrWriter Bind41(XdrReader reader)
    {
        var session=SessionFor41(reader.Fixed(16));uint direction=reader.UInt();bool rdma=reader.Bool();OncRpcServer.End(reader);
        if(direction is not (1 or 3)||rdma)throw new NfsStatusException(NotSupported);
        return new XdrWriter().Fixed(session.Id).UInt(1).Bool(false);
    }
    private XdrWriter TestStates41(XdrReader reader)
    {
        uint count=reader.UInt();if(count>64)throw new NfsStatusException(BadXdr4);
        var answer=new XdrWriter().UInt(count);
        for(int i=0;i<count;i++)
        {
            byte[] state=reader.Fixed(16);string key=Convert.ToHexString(state.AsSpan(4));uint status=BadState4;
            try
            {
                if(states4.TryGetValue(key,out var opened)){_=StateFor4(opened.Node,state);status=0;}
                else if(lockStates4.TryGetValue(key,out var locked)){_=LockStateFor4(locked.Open.Node,state);status=0;}
            }
            catch(NfsStatusException error){status=error.Status;}
            answer.UInt(status);
        }
        return answer;
    }
    private XdrWriter FreeState41(XdrReader reader)
    {
        byte[] state=reader.Fixed(16);string key=Convert.ToHexString(state.AsSpan(4));
        if(states4.TryGetValue(key,out var opened)){_=StateFor4(opened.Node,state);throw new NfsStatusException(LocksHeld4);}
        if(!lockStates4.TryGetValue(key,out var locked))throw new NfsStatusException(BadState4);
        _=LockStateFor4(locked.Open.Node,state);
        if(locked.Ranges.Count>0)throw new NfsStatusException(LocksHeld4);
        lockStates4.Remove(key);return new();
    }
    private async Task<XdrWriter> SessionOperation41(uint operation,Session41 session,Context4 context,XdrReader reader,CancellationToken token)
    {
        switch(operation)
        {
            case 20:case 30:case 35:case 36:case 39:throw new NfsStatusException(NotSupported);
            case 41:case 42:case 43:case 44:case 57:throw new NfsStatusException(NotOnlyOp41);
            case 45:return FreeState41(reader);
            case 52:
                uint style=reader.UInt();_=context.File;
                if(style>1)throw new NfsStatusException(Invalid);
                context.Current=null;context.CurrentState=null;
                return SecurityInfo4();
            case 53:throw new NfsStatusException(SequencePosition41);
            case 55:return TestStates41(reader);
            case 58:
                if(reader.Bool())_=context.File;
                if(session.Client.ReclaimComplete)throw new NfsStatusException(CompleteAlready41);
                session.Client.ReclaimComplete=true;return new();
            case 59 when minorVersion4==2:return await SpaceRange42(context,reader,true,token).ConfigureAwait(false);
            case 60 when minorVersion4==2:return await CopyWithinShare42(context,reader,token).ConfigureAwait(false);
            case 62 when minorVersion4==2:return await SpaceRange42(context,reader,false,token).ConfigureAwait(false);
            case 68 when minorVersion4==2:return await ReadPlus42(context,reader,token).ConfigureAwait(false);
            case 69 when minorVersion4==2:return Seek42(context,reader);
            case 71 when minorVersion4==2:return await CloneWithinShare42(context,reader,token).ConfigureAwait(false);
            default:
                if(operation>39)throw new NfsStatusException(operation<=(minorVersion4==2?71U:58U)?NotSupported:InvalidOp4);
                return await Operation4(operation,context,reader,token).ConfigureAwait(false);
        }
    }
    private static XdrWriter Compound41(string tag,uint status,uint count,XdrWriter operations)=>
        new XdrWriter().UInt(status).String(tag).UInt(count).Raw(operations.Bytes());
    private async Task<byte[]> Dispatch41(OncRpcServer.Call call,XdrReader reader,int compoundStart,string tag,uint count,CancellationToken token)
    {
        byte[] Reply(uint state,uint done,XdrWriter operations)=>OncRpcServer.Accepted(call.Xid,Compound41(tag,state,done,operations));
        if(count==0){OncRpcServer.End(reader);return Reply(0,0,new());}
        if(count>32)return Reply(TooManyOps41,0,new());
        uint first=reader.UInt();
        if(first!=53)
        {
            uint status=0;XdrWriter? response=null;
            try
            {
                if(count!=1&&first is 41 or 42 or 43 or 44 or 57)throw new NfsStatusException(NotOnlyOp41);
                response=first switch
                {
                    41=>Bind41(reader),42=>Exchange41(reader),43=>CreateSession41(reader),44=>Destroy41(reader),57=>DestroyClient41(reader),
                    _=>throw new NfsStatusException(first>(minorVersion4==2?71U:58U)?InvalidOp4:NotInSession41)
                };
            }
            catch(NfsStatusException error){status=error.Status;}
            catch(FormatException){status=BadXdr4;}
            catch(IOException){status=BadXdr4;}
            var result=new XdrWriter().UInt(status==InvalidOp4?10044U:first).UInt(status);
            if(status==0&&response!=null)result.Raw(response.Bytes());
            return Reply(status,1,result);
        }
        Session41 session;uint sequence,slot;bool cache;
        // RPC transaction identifiers and AUTH_SYS timestamps may change on a retransmission.
        byte[] digest=SHA256.HashData(reader.Snapshot[compoundStart..]);
        try
        {
            session=SessionFor41(reader.Fixed(16));sequence=reader.UInt();slot=reader.UInt();
            uint highest=reader.UInt();cache=reader.Bool();
            if(slot>=session.Slots.Length)throw new NfsStatusException(BadSlot41);
            if(highest<slot)throw new NfsStatusException(10077);
            if(count>session.Channel.Operations)throw new NfsStatusException(TooManyOps41);
            if(reader.Snapshot.Length>session.Channel.Request)throw new NfsStatusException(RequestTooBig41);
        }
        catch(NfsStatusException error){return Reply(error.Status,1,new XdrWriter().UInt(53).UInt(error.Status));}
        catch(IOException){return Reply(BadXdr4,1,new XdrWriter().UInt(53).UInt(BadXdr4));}
        var selected=session.Slots[slot];
        if(sequence==unchecked(selected.Next-1)&&selected.Response!=null)
        {
            if(selected.Request==null||!CryptographicOperations.FixedTimeEquals(selected.Request,digest))
                return Reply(FalseRetry41,1,new XdrWriter().UInt(53).UInt(FalseRetry41));
            return OncRpcServer.Accepted(call.Xid,new XdrWriter().Raw(selected.Response));
        }
        if(sequence!=selected.Next)return Reply(SequenceMisordered41,1,new XdrWriter().UInt(53).UInt(SequenceMisordered41));
        uint high=(uint)session.Slots.Length-1;
        var operations41=new XdrWriter().UInt(53).UInt(0).Fixed(session.Id).UInt(sequence).UInt(slot).UInt(high).UInt(high).UInt(0);
        var context=new Context4();
        uint outcome=0,completed=1;
        currentClient41=session.Client.Client;
        try
        {
            if(count>1&&!mounted){mounted=true;mountChanged(true);}
            for(int index=1;index<count;index++)
            {
                uint operation;
                try{operation=reader.UInt();}
                catch(IOException)
                {
                    outcome=BadXdr4;completed++;operations41.UInt(10044).UInt(outcome);break;
                }
                XdrWriter? response=null;
                uint maximum=cache?Math.Min(session.Channel.Response,session.Channel.Cached):session.Channel.Response;
                context.ReplyBudget=(int)maximum-operations41.Bytes().Length-512;
                try
                {
                    if(context.ReplyBudget<128)throw new NfsStatusException(ReplyTooBig41);
                    response=await SessionOperation41(operation,session,context,reader,token).ConfigureAwait(false);
                }
                catch(LockDeniedException4 error){outcome=LockDenied4;response=new XdrWriter().Raw(error.Response);}
                catch(NfsStatusException error){outcome=error.Status;}
                catch(FormatException){outcome=Invalid;}
                catch(UnauthorizedAccessException){outcome=Permission;}
                catch(IOException){outcome=5;}
                completed++;operations41.UInt(outcome==InvalidOp4?10044U:operation).UInt(outcome);
                if(outcome==0&&response!=null)operations41.Raw(response.Bytes());
                else
                {
                    if(operation==34)operations41.UInt(0);
                    if(outcome==LockDenied4&&response!=null&&(operation is 12 or 13))operations41.Raw(response.Bytes());
                    break;
                }
            }
            if(outcome==0&&reader.Remaining!=0)outcome=BadXdr4;
            byte[] body=Compound41(tag,outcome,completed,operations41).Bytes();
            selected.Next++;selected.Request=digest;selected.Response=body;
            return OncRpcServer.Accepted(call.Xid,new XdrWriter().Raw(body));
        }
        finally{currentClient41=null;}
    }
}
