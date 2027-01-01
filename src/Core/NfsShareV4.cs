using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed partial class NfsShareProtocol
{
    private const uint NoHandle4=10020,BadState4=10025,BadSequence4=10026,BadXdr4=10036,OpenMode4=10038,
        BadClient4=10022,Expired4=10011,ShareDenied4=10015,InvalidOp4=10044,UnsupportedAttribute4=10032;
    private const int LeaseSeconds4=90;
    private static readonly int[] SupportedAttributes4=
        [0,1,2,3,4,5,6,7,8,9,10,11,13,14,15,16,17,18,19,20,21,22,23,25,26,27,28,29,30,31,
         33,34,35,36,37,41,42,43,44,45,46,47,50,51,52,53,55];
    private static readonly int[] SupportedSessionAttributes4=[..SupportedAttributes4,75];
    private int[] AvailableAttributes4()=>minorVersion4==0?SupportedAttributes4:
        minorVersion4==2&&files.CloneBlockSize>0?[..SupportedSessionAttributes4,77]:SupportedSessionAttributes4;
    private readonly Dictionary<string,Node> pseudo4=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<ulong,Client4> clients4=[];
    private readonly Dictionary<string,State4> states4=new(StringComparer.Ordinal);
    private readonly Dictionary<string,State4> closed4=new(StringComparer.Ordinal);
    private readonly Dictionary<string,(DateTimeOffset Stamp,byte[] Response)> replay4=new(StringComparer.Ordinal);

    private sealed class Client4(ulong id,string name,byte[] bootVerifier,byte[] confirmation)
    {
        internal readonly ulong Id=id;
        internal readonly string Name=name;
        internal readonly byte[] BootVerifier=bootVerifier;
        internal readonly byte[] Confirmation=confirmation;
        internal bool Confirmed;
        internal DateTimeOffset Expires=DateTimeOffset.UtcNow.AddSeconds(LeaseSeconds4);
        internal readonly Dictionary<string,Owner4> Owners=new(StringComparer.Ordinal);
        internal readonly Dictionary<string,LockOwner4> LockOwners=new(StringComparer.Ordinal);
    }
    private abstract class SequenceOwner4(Client4 client,uint sequence)
    {
        internal readonly Client4 Client=client;
        internal uint Next=sequence;
        internal SequenceReply4? Last;
    }
    private sealed class Owner4(Client4 client,uint sequence):SequenceOwner4(client,sequence)
    {
        internal bool Confirmed;
    }
    private sealed record SequenceReply4(uint Operation,byte[] Arguments,Node Before,Node After,uint Status,byte[] Response);
    private sealed class State4(Node node,Owner4 owner,uint access,uint deny)
    {
        internal readonly Node Node=node;
        internal readonly Owner4 Owner=owner;
        internal readonly byte[] Other=RandomNumberGenerator.GetBytes(12);
        internal uint Sequence=1,Access=access,Deny=deny;
        internal string Key=>Convert.ToHexString(Other);
        internal byte[] Value=>new XdrWriter().UInt(Sequence).Fixed(Other).Bytes();
    }
    private sealed class Context4
    {
        internal Node? Current,Saved;
        internal int ReplyBudget=65536;
        internal byte[]? CurrentState;
        internal Node File=>Current??throw new NfsStatusException(NoHandle4);
        internal Node SavedFile=>Saved??throw new NfsStatusException(10030);
    }

    private Node Pseudo4(string prefix)
    {
        if(prefix==export)return Find("")!;
        if(pseudo4.TryGetValue(prefix,out var previous))return previous;
        var node=new Node(new WebDavLocalEntry(prefix,null,true,0,DateTimeOffset.UtcNow.UtcTicks,null,"")){V4Prefix=prefix};
        handles.Add(Convert.ToHexString(node.Handle),node);pseudo4.Add(prefix,node);return node;
    }
    private Node Root4()=>export=="/"?Find("")!:Pseudo4("/");
    private Node Get4(XdrReader reader)
    {
        byte[] handle=reader.Opaque(128);
        if(handle.Length!=32||!handles.TryGetValue(Convert.ToHexString(handle),out var node))throw new NfsStatusException(Stale);
        return node;
    }
    private Node Parent4(Node node)
    {
        if(node.V4Prefix is {} prefix)
        {
            if(prefix=="/")throw new NfsStatusException(Missing);
            int index=prefix.LastIndexOf('/');
            return Pseudo4(index==0?"/":prefix[..index]);
        }
        if(node.Metadata.Name.Length!=0)return Parent(node);
        if(export=="/")throw new NfsStatusException(Missing);
        int split=export.LastIndexOf('/');
        return Pseudo4(split==0?"/":export[..split]);
    }
    private Node? Lookup4(Node directory,string name)
    {
        RequireDirectory(directory);name=LocalSendProtocol.FileName(name);
        if(directory.V4Prefix is not {} prefix)return Lookup(directory,name);
        string path=prefix=="/"?"/"+name:prefix+"/"+name;
        if(path==export||export.StartsWith(path+"/",StringComparison.Ordinal))return Pseudo4(path);
        return null;
    }
    private List<(string Name,Node Node)> Children4(Node directory)
    {
        RequireDirectory(directory);
        if(directory.V4Prefix is {} prefix)
        {
            string name=export[(prefix=="/"?1:prefix.Length+1)..].Split('/')[0];
            return [(name,Lookup4(directory,name)!)];
        }
        var result=new List<(string,Node)>();
        string parent=directory.Metadata.Name;
        var names=files.Children(parent).Select(entry=>entry.Name)
            .Concat(paths.Keys.Where(path=>path.Length>0&&WebDavProtocol.Parent(path).Equals(parent,StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name=>name,StringComparer.Ordinal).ToArray();
        foreach(string path in names)if(Find(path) is {} node)result.Add((path.Split('/')[^1],node));
        return result;
    }
    private static int[] Bitmap4(XdrReader reader)
    {
        uint count=reader.UInt();if(count>8)throw new NfsStatusException(BadXdr4);
        var bits=new List<int>();
        for(int word=0;word<count;word++)
        {
            uint value=reader.UInt();
            for(int bit=0;bit<32;bit++)if((value&(1U<<bit))!=0)bits.Add(word*32+bit);
        }
        return bits.ToArray();
    }
    private static XdrWriter Bitmap4(XdrWriter writer,IReadOnlyCollection<int> fields)
    {
        int count=fields.Count==0?0:fields.Max()/32+1;uint[] words=new uint[count];
        foreach(int bit in fields)words[bit/32]|=1U<<(bit%32);
        writer.UInt((uint)count);foreach(uint word in words)writer.UInt(word);return writer;
    }
    private static void Time4(XdrWriter writer,long ticks)
    {
        var value=new DateTimeOffset(ticks<=0?DateTimeOffset.UnixEpoch.UtcTicks:ticks,TimeSpan.Zero);
        writer.ULong(unchecked((ulong)value.ToUnixTimeSeconds())).UInt((uint)(value.Ticks%TimeSpan.TicksPerSecond*100));
    }
    private bool Writable4(Node node)=>node.V4Prefix==null&&files.Writable&&
        (node.Metadata.Name=="incoming"||node.Metadata.Directory&&files.VirtualFolder(node.Metadata.Name)||node.Upload is {Published:false});
    private XdrWriter Attributes4(Node node,int[] requested)
    {
        int[] supported=AvailableAttributes4();
        var fields=requested.Where(field=>supported.Contains(field)).ToArray();
        var entry=node.Metadata;bool write=Writable4(node);
        ulong capacity=(ulong)files.Maximum,free=(ulong)files.Available;
        var values=new XdrWriter();
        foreach(int field in fields)
        {
            switch(field)
            {
                case 0:Bitmap4(values,[..supported,48,54]);break;
                case 1:values.UInt(entry.Directory?2U:1U);break;
                case 2:values.UInt(2);break; // handles are scoped to this temporary server
                case 3:values.ULong(node.V4Change);break;
                case 4:values.ULong((ulong)entry.Bytes);break;
                case 5:values.Bool(files.Writable);break;
                case 6:case 7:case 14:case 25:case 46:values.Bool(false);break;
                case 8:values.ULong(fsid).ULong(0);break;
                case 9:case 16:case 17:case 18:case 26:case 34:values.Bool(true);break;
                case 10:values.UInt(LeaseSeconds4);break;
                case 11:case 13:values.UInt(0);break;
                case 15:values.Bool(files.Writable);break;
                case 19:values.Opaque(node.Handle);break;
                case 20:case 55:values.ULong(node.FileId);break;
                case 21:case 22:values.ULong(files.Writable?8192U:0U);break;
                case 23:values.ULong(8192);break;
                case 27:values.ULong(capacity);break;
                case 28:values.UInt(files.Writable?2U:1U);break;
                case 29:values.UInt(240);break;
                case 30:case 31:values.ULong(65536);break;
                case 33:values.UInt(entry.Directory?(write?0x1f8U:0x16dU):(write?0x1b0U:0x124U));break;
                case 35:values.UInt(entry.Directory||node.Upload is {Published:true}?2U:1U);break;
                case 36:values.String(uid.ToString(CultureInfo.InvariantCulture));break;
                case 37:values.String(gid.ToString(CultureInfo.InvariantCulture));break;
                case 41:values.UInt(0).UInt(0);break;
                case 42:case 43:values.ULong(free);break;
                case 44:values.ULong(capacity);break;
                case 45:values.ULong((ulong)(node.Upload is {Published:false} upload?upload.AllocatedLength:entry.Bytes));break;
                case 47:case 50:case 52:case 53:Time4(values,entry.Modified);break;
                case 51:values.ULong(0).UInt(100);break;
                case 75:Bitmap4(values,[4,33,36,37,48,54]);break;
                case 77:values.UInt(files.CloneBlockSize);break;
            }
        }
        return Bitmap4(new XdrWriter(),fields).Opaque(values.Bytes());
    }
    private static ulong Change4(Node node)
    {
        ulong before=node.V4Change;
        node.V4Change=Math.Max(before+1,(ulong)DateTimeOffset.UtcNow.UtcTicks);
        return before;
    }
    private static XdrWriter Changed4(Node node,ulong before)=>new XdrWriter().Bool(true).ULong(before).ULong(node.V4Change);
    private static uint AccessMask4(Node node,bool write)
    {
        uint result=node.Metadata.Directory?0x23U:1U;
        return write?result|0x1cU:result;
    }
    private void Prune4()
    {
        var now=DateTimeOffset.UtcNow;
        foreach(var client in clients4.Values.Where(client=>client.Expires<=now).ToArray())
        {
            foreach(string key in states4.Where(pair=>pair.Value.Owner.Client==client).Select(pair=>pair.Key).ToArray())states4.Remove(key);
            foreach(string key in closed4.Where(pair=>pair.Value.Owner.Client==client).Select(pair=>pair.Key).ToArray())closed4.Remove(key);
            RemoveClientLocks4(client);
            RemoveSessions41(client);
            clients4.Remove(client.Id);
        }
        foreach(string key in replay4.Where(pair=>now-pair.Value.Stamp>TimeSpan.FromSeconds(LeaseSeconds4)).Select(pair=>pair.Key).ToArray())
            replay4.Remove(key);
    }
    private Client4 ClientFor4(ulong id,bool confirmed=true)
    {
        if(!clients4.TryGetValue(id,out var client)||confirmed&&!client.Confirmed)throw new NfsStatusException(BadClient4);
        if(client.Expires<=DateTimeOffset.UtcNow)throw new NfsStatusException(Expired4);
        client.Expires=DateTimeOffset.UtcNow.AddSeconds(LeaseSeconds4);return client;
    }
    private XdrWriter SetClient4(XdrReader reader)
    {
        byte[] boot=reader.Fixed(8),owner=reader.Opaque(1024);
        _=reader.UInt();_=reader.String(64);_=reader.String(1024);_=reader.UInt();
        if(owner.Length==0)throw new NfsStatusException(Invalid);
        string name=Convert.ToHexString(owner);
        var previous=clients4.Values.FirstOrDefault(client=>client.Name==name&&client.BootVerifier.AsSpan().SequenceEqual(boot));
        if(previous!=null)return new XdrWriter().ULong(previous.Id).Fixed(previous.Confirmation);
        if(clients4.Count>=64)throw new NfsStatusException(10018);
        ulong id;
        do{id=BinaryPrimitives.ReadUInt64BigEndian(RandomNumberGenerator.GetBytes(8));}while(id==0||clients4.ContainsKey(id));
        var client=new Client4(id,name,boot,RandomNumberGenerator.GetBytes(8));clients4.Add(id,client);
        // The private share never calls a callback address supplied by the client.
        return new XdrWriter().ULong(id).Fixed(client.Confirmation);
    }
    private XdrWriter ConfirmClient4(XdrReader reader)
    {
        ulong id=reader.ULong();byte[] verifier=reader.Fixed(8);var client=ClientFor4(id,false);
        if(!CryptographicOperations.FixedTimeEquals(verifier,client.Confirmation))throw new NfsStatusException(BadClient4);
        foreach(var previous in clients4.Values.Where(value=>value.Id!=id&&value.Name==client.Name).ToArray())
        {
            foreach(string key in states4.Where(pair=>pair.Value.Owner.Client==previous).Select(pair=>pair.Key).ToArray())states4.Remove(key);
            foreach(string key in closed4.Where(pair=>pair.Value.Owner.Client==previous).Select(pair=>pair.Key).ToArray())closed4.Remove(key);
            RemoveClientLocks4(previous);
            RemoveSessions41(previous);
            clients4.Remove(previous.Id);
        }
        client.Confirmed=true;return new();
    }
    private State4 StateFor4(Node node,byte[] state,uint access=0,bool requireConfirmed=true)
    {
        var reader=new XdrReader(state);uint sequence=reader.UInt();string key=Convert.ToHexString(reader.Fixed(12));
        if(!states4.TryGetValue(key,out var opened)||opened.Node!=node||requireConfirmed&&!opened.Owner.Confirmed)
            throw new NfsStatusException(BadState4);
        RequireSessionOwner41(opened.Owner.Client);
        _=ClientFor4(opened.Owner.Client.Id);
        if(!(currentClient41!=null&&sequence==0))
        {
            if(sequence!=opened.Sequence&&unchecked((int)(sequence-opened.Sequence))<0)throw new NfsStatusException(10024);
            if(sequence!=opened.Sequence)throw new NfsStatusException(BadState4);
        }
        if((opened.Access&access)!=access)throw new NfsStatusException(OpenMode4);
        return opened;
    }
    private Owner4 OwnerForState4(Node node,byte[] value)
    {
        string key=Convert.ToHexString(value.AsSpan(4));
        if((!states4.TryGetValue(key,out var state)&&!closed4.TryGetValue(key,out state))||state.Node!=node)
            throw new NfsStatusException(BadState4);
        RequireSessionOwner41(state.Owner.Client);
        _=ClientFor4(state.Owner.Client.Id);return state.Owner;
    }
    private XdrWriter Sequence4(SequenceOwner4 owner,uint sequence,uint operation,Context4 context,ReadOnlySpan<byte> arguments,Func<XdrWriter> execute)
    {
        if(currentClient41!=null){RequireSessionOwner41(owner.Client);return execute();}
        byte[] digest=SHA256.HashData(arguments);
        Node before=context.File;
        if(sequence==unchecked(owner.Next-1)&&owner.Last is {} last)
        {
            if(last.Operation!=operation||last.Before!=before||!CryptographicOperations.FixedTimeEquals(last.Arguments,digest))
                throw new NfsStatusException(BadSequence4);
            if(last.Status==LockDenied4)throw new LockDeniedException4(last.Response);
            if(last.Status!=0)throw new NfsStatusException(last.Status);
            context.Current=last.After;
            return new XdrWriter().Raw(last.Response);
        }
        if(sequence!=owner.Next)throw new NfsStatusException(BadSequence4);
        uint status=0;byte[] response=[];
        try{response=execute().Bytes();}
        catch(LockDeniedException4 error){status=LockDenied4;response=error.Response;}
        catch(NfsStatusException error){status=error.Status;}
        catch(FormatException){status=Invalid;}
        catch(UnauthorizedAccessException){status=Permission;}
        catch(IOException){status=5;}
        // Errors which do not consume an owner sequence are defined in RFC 7530,
        // section 9.1.7. The next request may reuse the same sequence.
        if(status is not (BadClient4 or 10023 or BadState4 or BadSequence4 or BadXdr4 or 10018 or NoHandle4 or 10019))
        {
            owner.Next=unchecked(owner.Next+1);
            owner.Last=new(operation,digest,before,context.File,status,response);
            if(owner is Owner4 openOwner)
                foreach(string key in closed4.Where(pair=>pair.Value.Owner==openOwner&&
                    (operation!=4||pair.Value.Node!=before)).Select(pair=>pair.Key).ToArray())closed4.Remove(key);
        }
        if(status==LockDenied4)throw new LockDeniedException4(response);
        if(status!=0)throw new NfsStatusException(status);
        return new XdrWriter().Raw(response);
    }
    private sealed record Changes4(int[] Fields,long? Size,DateTimeOffset? Modified);
    private Changes4 ReadChanges4(XdrReader reader)
    {
        int[] fields=Bitmap4(reader);var values=new XdrReader(reader.Opaque(65536));
        long? size=null;DateTimeOffset? modified=null;
        foreach(int field in fields)
        {
            switch(field)
            {
                case 4:
                    ulong length=values.ULong();if(length>long.MaxValue)throw new NfsStatusException(Invalid);
                    size=(long)length;break;
                case 33:_=values.UInt();break; // Windows ACLs remain controlled by the local user.
                case 36:case 37:
                    uint expected=field==36?uid:gid;
                    if(values.String(1024)!=expected.ToString(CultureInfo.InvariantCulture))throw new NfsStatusException(Permission);
                    break;
                case 48:case 54:
                    uint mode=values.UInt();DateTimeOffset timestamp;
                    if(mode==0)timestamp=DateTimeOffset.UtcNow;
                    else if(mode==1)
                    {
                        long seconds=unchecked((long)values.ULong());uint nanos=values.UInt();
                        if(nanos>=1000000000||seconds<DateTimeOffset.MinValue.ToUnixTimeSeconds()||seconds>DateTimeOffset.MaxValue.ToUnixTimeSeconds())
                            throw new NfsStatusException(Invalid);
                        timestamp=DateTimeOffset.FromUnixTimeSeconds(seconds).AddTicks(nanos/100);
                    }
                    else throw new NfsStatusException(Invalid);
                    if(field==54)modified=timestamp;
                    break;
                default:throw new NfsStatusException(UnsupportedAttribute4);
            }
        }
        if(values.Remaining!=0)throw new NfsStatusException(BadXdr4);
        return new(fields,size,modified);
    }
    private static void Apply4(PrivateShareStore.Upload upload,Changes4 changes)
    {
        if(changes.Size.HasValue)upload.SetLength(changes.Size.Value);
        if(changes.Modified.HasValue)upload.Modified=changes.Modified;
    }
    private XdrWriter Open4(Context4 context,XdrReader reader)
    {
        Node parent=context.File;
        int start=reader.Position;
        uint sequence=reader.UInt(),access=reader.UInt(),deny=reader.UInt();ulong id=reader.ULong();
        if(currentClient41!=null)
        {
            uint requested=access;
            if((requested&~0x3ff03U)!=0||(requested&0xff00)>0x500)throw new NfsStatusException(Invalid);
            access&=3;
            id=currentClient41.Id;
        }
        string ownerId=Convert.ToHexString(reader.Opaque(1024));
        if(ownerId.Length==0)throw new NfsStatusException(Invalid);
        uint create=reader.UInt(),mode=0,parseStatus=0;Changes4? changes=null;byte[]? verifier=null;
        if(create==1)
        {
            mode=reader.UInt();
            if(mode is 0 or 1)
            {
                try{changes=ReadChanges4(reader);}
                catch(NfsStatusException error)when(error.Status!=BadXdr4){parseStatus=error.Status;}
            }
            else if(mode==2)verifier=reader.Fixed(8);
            else if(mode==3&&currentClient41!=null)
            {
                verifier=reader.Fixed(8);changes=ReadChanges4(reader);
            }
            else throw new NfsStatusException(BadXdr4);
        }
        else if(create!=0)throw new NfsStatusException(BadXdr4);
        uint claim=reader.UInt();string name="";
        switch(claim)
        {
            case 0:name=reader.String(1024);break;
            case 1:_=reader.UInt();parseStatus=NotSupported;break;
            case 2:_=reader.Fixed(16);_=reader.String(1024);parseStatus=NotSupported;break;
            case 3:_=reader.String(1024);parseStatus=NotSupported;break;
            case 4 when currentClient41!=null:
                if(create!=0||parent.Metadata.Directory)parseStatus=Invalid;
                break;
            case 5 when currentClient41!=null:_=reader.Fixed(16);parseStatus=NotSupported;break;
            case 6 when currentClient41!=null:parseStatus=NotSupported;break;
            default:throw new NfsStatusException(BadXdr4);
        }
        var client=ClientFor4(id);
        if(!client.Owners.TryGetValue(ownerId,out var owner))
        {
            if(client.Owners.Count>=256)throw new NfsStatusException(10018);
            owner=new Owner4(client,sequence){Confirmed=currentClient41!=null};client.Owners.Add(ownerId,owner);
        }
        return Sequence4(owner,sequence,18,context,reader.Consumed(start),()=>{
            if(parseStatus!=0)throw new NfsStatusException(parseStatus);
            if(claim==4)
                return OpenFile4(context,Parent4(parent),owner,access,deny,0,mode,changes,verifier,parent.Metadata.Name.Split('/')[^1],parent);
            RequireDirectory(parent);
            if(access is <1 or >3||deny>3)throw new NfsStatusException(Invalid);
            return OpenFile4(context,parent,owner,access,deny,create,mode,changes,verifier,LocalSendProtocol.FileName(name));
        });
    }
    private XdrWriter OpenFile4(Context4 context,Node parent,Owner4 owner,uint access,uint deny,uint create,uint mode,
        Changes4? changes,byte[]? verifier,string name,Node? existingFile=null)
    {
        if(access is <1 or >3||deny>3)throw new NfsStatusException(Invalid);
        var node=existingFile??Lookup4(parent,name);bool created=false;ulong before=parent.V4Change;
        if(create==1)
        {
            if(!Writable4(parent))throw new NfsStatusException(ReadOnly);
            if((access&2)==0)throw new NfsStatusException(Invalid);
            if(node!=null)
            {
                if(node.Upload is not {Published:false}||mode==1||
                    (mode is 2 or 3)&&(node.CreateVerifier==null||!node.CreateVerifier.AsSpan().SequenceEqual(verifier)))
                    throw new NfsStatusException(Exists);
            }
            else
            {
                if(states4.Count>=1024)throw new NfsStatusException(10018);
                var upload=files.Create(ChildName(parent,name));
                try
                {
                    if(changes!=null)Apply4(upload,changes);
                    node=Add(upload.Entry,upload);node.CreateVerifier=verifier;created=true;Change4(parent);
                }
                catch{upload.Dispose();throw;}
            }
        }
        if(node==null)throw new NfsStatusException(Missing);
        if(node.Metadata.Directory)throw new NfsStatusException(IsDirectory);
        if((access&2)!=0&&node.Upload is not {Published:false})throw new NfsStatusException(ReadOnly);
        if(states4.Values.Any(state=>state.Node==node&&state.Owner!=owner&&
            ((state.Access&deny)!=0||(state.Deny&access)!=0)))throw new NfsStatusException(ShareDenied4);
        if(!created&&mode!=3&&changes!=null&&node.Upload is {Published:false} existing)
        {
            if(changes.Size is {} size&&size!=node.Metadata.Bytes)
                CheckIoLocks4(node,(ulong)Math.Min(size,node.Metadata.Bytes),(ulong)Math.Abs(size-node.Metadata.Bytes),true,null);
            Apply4(existing,changes);Change4(node);
        }
        var opened=states4.Values.FirstOrDefault(state=>state.Owner==owner&&state.Node==node);
        if(opened==null)
        {
            if(states4.Count>=1024)throw new NfsStatusException(10018);
            opened=new State4(node,owner,access,deny);states4.Add(opened.Key,opened);
        }
        else{opened.Access|=access;opened.Deny|=deny;opened.Sequence++;}
        context.Current=node;
        context.CurrentState=opened.Value;
        var response=new XdrWriter().Fixed(opened.Value).Raw(Changed4(parent,before).Bytes()).UInt(owner.Confirmed?4U:6U);
        return Bitmap4(response,changes?.Fields??[]).UInt(0); // no delegations or external callbacks
    }
    private XdrWriter ConfirmOpen4(Context4 context,XdrReader reader)
    {
        int start=reader.Position;byte[] state=StateArgument41(context,reader);uint sequence=reader.UInt();
        var owner=OwnerForState4(context.File,state);
        return Sequence4(owner,sequence,20,context,reader.Consumed(start),()=>{
            var opened=StateFor4(context.File,state,requireConfirmed:false);
            if(opened.Owner.Confirmed)throw new NfsStatusException(BadState4);
            opened.Owner.Confirmed=true;opened.Sequence++;
            return new XdrWriter().Fixed(opened.Value);
        });
    }
    private XdrWriter Close4(Context4 context,XdrReader reader)
    {
        int start=reader.Position;uint sequence=reader.UInt();byte[] state=StateArgument41(context,reader);
        var owner=OwnerForState4(context.File,state);
        return Sequence4(owner,sequence,4,context,reader.Consumed(start),()=>{
            var opened=StateFor4(context.File,state);
            if(LocksFor4(opened).Any(value=>value.Ranges.Count!=0))throw new NfsStatusException(LocksHeld4);
            opened.Sequence++;
            RemoveOpenLocks4(opened);
            foreach(string key in closed4.Where(pair=>pair.Value.Owner==owner).Select(pair=>pair.Key).ToArray())closed4.Remove(key);
            states4.Remove(opened.Key);closed4[opened.Key]=opened;context.CurrentState=null;
            return new XdrWriter().Fixed(opened.Value);
        });
    }
    private XdrWriter Downgrade4(Context4 context,XdrReader reader)
    {
        int start=reader.Position;byte[] state=StateArgument41(context,reader);uint sequence=reader.UInt(),access=reader.UInt(),deny=reader.UInt();
        var owner=OwnerForState4(context.File,state);
        return Sequence4(owner,sequence,21,context,reader.Consumed(start),()=>{
            var opened=StateFor4(context.File,state);
            if(access==0||(access&~opened.Access)!=0||(deny&~opened.Deny)!=0)throw new NfsStatusException(Invalid);
            if(LocksFor4(opened).Any(value=>value.Ranges.Any(range=>(access&(range.Write?2U:1U))==0)))
                throw new NfsStatusException(LocksHeld4);
            opened.Access=access;opened.Deny=deny;opened.Sequence++;
            context.CurrentState=opened.Value;
            return new XdrWriter().Fixed(opened.Value);
        });
    }
    private LockOwner4? ReadOwner4(Node node,byte[] state)
    {
        bool anonymous=state.All(value=>value==0)||state.All(value=>value==255);
        if(!anonymous)return IoState4(node,state,1);
        if(states4.Values.Any(item=>item.Node==node&&(item.Deny&1)!=0))throw new NfsStatusException(ShareDenied4);
        return null;
    }
    private sealed record ReadChunk4(ulong Offset,byte[] Data,bool Eof);
    private async Task<ReadChunk4> ReadData4(Context4 context,XdrReader reader,CancellationToken token)
    {
        var node=context.File;byte[] state=StateArgument41(context,reader);ulong offset=reader.ULong();uint count=reader.UInt();
        if(node.Metadata.Directory)throw new NfsStatusException(IsDirectory);
        var lockOwner=ReadOwner4(node,state);
        CheckIoLocks4(node,offset,count,false,lockOwner);
        if(node.Upload is {Published:false})throw new NfsStatusException(Permission);
        if(offset>long.MaxValue)throw new NfsStatusException(Invalid);
        using var input=files.Read(node.Entry);
        int length=(int)Math.Min(Math.Min(count,(uint)Math.Min(65536,context.ReplyBudget)),(ulong)input.Length-Math.Min(offset,(ulong)input.Length));
        var data=new byte[length];
        if(length>0)
        {
            input.Position=(long)offset;await input.ReadExactlyAsync(data,token).ConfigureAwait(false);
            node.ReadCoverage.Add((long)offset,(long)offset+length);
        }
        return new(offset,data,offset+(ulong)length>=(ulong)input.Length);
    }
    private async Task<XdrWriter> Read4(Context4 context,XdrReader reader,CancellationToken token)
    {
        var chunk=await ReadData4(context,reader,token).ConfigureAwait(false);
        sent(chunk.Data.Length);return new XdrWriter().Bool(chunk.Eof).Opaque(chunk.Data);
    }
    private async Task<XdrWriter> Write4(Context4 context,XdrReader reader,CancellationToken token)
    {
        var node=context.File;byte[] state=StateArgument41(context,reader);ulong offset=reader.ULong();uint stability=reader.UInt();
        byte[] data=reader.Opaque(65536);var lockOwner=IoState4(node,state,2);
        if(offset>long.MaxValue||stability>2)throw new NfsStatusException(Invalid);
        CheckIoLocks4(node,offset,(ulong)data.Length,true,lockOwner);
        if(node.Upload is not {Published:false} upload)throw new NfsStatusException(ReadOnly);
        await upload.Write((long)offset,data,token).ConfigureAwait(false);await upload.Flush(token).ConfigureAwait(false);
        Change4(node);return new XdrWriter().UInt((uint)data.Length).UInt(2).Fixed(writeVerifier);
    }
    private async Task<XdrWriter> Commit4(Context4 context,XdrReader reader,CancellationToken token)
    {
        var node=context.File;_=reader.ULong();_=reader.UInt();
        if(node.Upload is not {Published:false} upload)throw new NfsStatusException(ReadOnly);
        await upload.Flush(token).ConfigureAwait(false);return new XdrWriter().Fixed(writeVerifier);
    }
    private XdrWriter SetAttr4(Context4 context,XdrReader reader)
    {
        var node=context.File;byte[] state=StateArgument41(context,reader);var changes=ReadChanges4(reader);
        if(node.Upload is not {Published:false} upload)throw new NfsStatusException(ReadOnly);
        var lockOwner=IoState4(node,state,2);
        if(changes.Size is {} size&&size!=node.Metadata.Bytes)
            CheckIoLocks4(node,(ulong)Math.Min(size,node.Metadata.Bytes),(ulong)Math.Abs(size-node.Metadata.Bytes),true,lockOwner);
        Apply4(upload,changes);Change4(node);
        return Bitmap4(new XdrWriter(),changes.Fields);
    }
    private XdrWriter ReadDir4(Context4 context,XdrReader reader)
    {
        Node directory=context.File;ulong cookie=reader.ULong();byte[] verifier=reader.Fixed(8);
        uint directoryLimit=reader.UInt(),maximum=reader.UInt();int[] attributes=Bitmap4(reader);
        var entries=Children4(directory);
        byte[] expected=SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\0",entries.Select(item=>item.Name+"|"+item.Node.FileId))))[..8];
        if(cookie>(ulong)entries.Count||cookie!=0&&!verifier.AsSpan().SequenceEqual(expected))throw new NfsStatusException(BadCookie);
        var reply=new XdrWriter().Fixed(expected);int limit=(int)Math.Min(maximum,(uint)Math.Min(65536,context.ReplyBudget)),used=16,nameBytes=0,index=(int)cookie;
        if(limit<used)throw new NfsStatusException(TooSmall);
        for(;index<entries.Count;index++)
        {
            var entry=entries[index];
            var item=new XdrWriter().Bool(true).ULong((ulong)index+1).String(entry.Name);int nameLength=item.Bytes().Length;
            item.Raw(Attributes4(entry.Node,attributes).Bytes());byte[] data=item.Bytes();
            if(used+data.Length>limit||nameBytes+nameLength>directoryLimit)break;
            reply.Raw(data);used+=data.Length;nameBytes+=nameLength;
        }
        if(index==(int)cookie&&index<entries.Count)throw new NfsStatusException(TooSmall);
        return reply.Bool(false).Bool(index==entries.Count);
    }
    private XdrWriter Remove4(Context4 context,XdrReader reader)
    {
        Node directory=context.File;string name=reader.String(1024);
        if(directory.V4Prefix!=null)throw new NfsStatusException(ReadOnly);
        string path=ChildName(directory,name);var node=Find(path)??throw new NfsStatusException(Missing);
        if(node.Metadata.Directory)
        {
            if(!files.VirtualFolder(path))throw new NfsStatusException(ReadOnly);
            if(Children4(node).Count!=0)throw new NfsStatusException(66);
            files.RemoveFolder(path);paths.Remove(path);handles.Remove(Convert.ToHexString(node.Handle));
            ulong previous=Change4(directory);return Changed4(directory,previous);
        }
        if(files.PackageFileExists(path))
        {
            if(states4.Values.Any(value=>value.Node==node))throw new NfsStatusException(10046);
            RemovePackageNode(path,node);ulong previous=Change4(directory);return Changed4(directory,previous);
        }
        if(node.Upload==null||node.Upload.Published&&node.Entry.Name.Equals(path,StringComparison.OrdinalIgnoreCase))
            throw new NfsStatusException(ReadOnly);
        if(states4.Values.Any(value=>value.Node==node))throw new NfsStatusException(10046);
        ulong before=Change4(directory);paths.Remove(path);node.Upload.Dispose();node.Upload=null;
        if(!paths.Values.Contains(node))handles.Remove(Convert.ToHexString(node.Handle));
        return Changed4(directory,before);
    }
    private async Task<XdrWriter> Link4(Context4 context,XdrReader reader,CancellationToken token)
    {
        Node source=context.SavedFile,directory=context.File;string name=reader.String(1024);
        if(!Writable4(directory)||source.Upload is not {Published:false} upload)
            throw new NfsStatusException(ReadOnly);
        if(states4.Values.Any(value=>value.Node==source&&(value.Access&2)!=0))throw new NfsStatusException(10046);
        string target=ChildName(directory,name);
        if(Find(target)!=null)throw new NfsStatusException(Exists);
        await Publish(source,upload,target,token,false).ConfigureAwait(false);
        Change4(source);ulong before=Change4(directory);return Changed4(directory,before);
    }
    private async Task<XdrWriter> Rename4(Context4 context,XdrReader reader,CancellationToken token)
    {
        Node from=context.SavedFile,to=context.File;string oldName=reader.String(1024),newName=reader.String(1024);
        if(!Writable4(from)||!Writable4(to))throw new NfsStatusException(ReadOnly);
        string old=ChildName(from,oldName),target=ChildName(to,newName);
        Node node=Find(old)??throw new NfsStatusException(Missing);
        if(node.Metadata.Directory&&files.PackageDirectory(old))
        {
            if(Find(target)!=null)throw new NfsStatusException(Exists);
            await RenamePackageNodes(old,target,token).ConfigureAwait(false);
            ulong fromPrevious=Change4(from),toPrevious=from==to?fromPrevious:Change4(to);
            return Changed4(from,fromPrevious).Raw(Changed4(to,toPrevious).Bytes());
        }
        if(node.Upload is not {Published:false} upload)throw new NfsStatusException(ReadOnly);
        if(states4.Values.Any(value=>value.Node==node))throw new NfsStatusException(10046);
        if(Find(target)!=null)throw new NfsStatusException(Exists);
        await Publish(node,upload,target,token,false).ConfigureAwait(false);
        paths.Remove(old);upload.Dispose();node.Upload=null;Change4(node);
        ulong fromBefore=Change4(from),toBefore=from==to?fromBefore:Change4(to);
        return Changed4(from,fromBefore).Raw(Changed4(to,toBefore).Bytes());
    }
    private XdrWriter CreateDirectory4(Context4 context,XdrReader reader)
    {
        var parent=context.File;RequireDirectory(parent);
        uint type=reader.UInt();
        if(type!=2)throw new NfsStatusException(NotSupported);
        string name=reader.String(1024);var changes=ReadChanges4(reader);
        if(changes.Size!=null)throw new NfsStatusException(Invalid);
        if(!Writable4(parent))throw new NfsStatusException(ReadOnly);
        string path=ChildName(parent,name);
        if(Find(path)!=null)throw new NfsStatusException(Exists);
        files.CreateFolder(path);
        context.Current=Find(path)??throw new NfsStatusException(5);
        ulong before=Change4(parent);
        return Changed4(parent,before).Raw(Bitmap4(new XdrWriter(),changes.Fields).Bytes());
    }
    private XdrWriter VerifyAttributes4(Context4 context,XdrReader reader,bool inverse)
    {
        int[] fields=Bitmap4(reader);byte[] expected=reader.Opaque(65536);
        if(fields.Any(value=>!AvailableAttributes4().Contains(value)))throw new NfsStatusException(UnsupportedAttribute4);
        var actual=new XdrReader(Attributes4(context.File,fields).Bytes());_=Bitmap4(actual);
        bool same=actual.Opaque(65536).AsSpan().SequenceEqual(expected);
        if(same==inverse)throw new NfsStatusException(inverse?10009U:10027U);
        return new();
    }
    private async Task<XdrWriter> Operation4(uint operation,Context4 context,XdrReader reader,CancellationToken token)
    {
        Require(token);
        switch(operation)
        {
            case 3:
                uint requested=reader.UInt(),mask=AccessMask4(context.File,Writable4(context.File));
                return new XdrWriter().UInt(requested&0x3fU).UInt(requested&mask);
            case 4:return Close4(context,reader);
            case 5:return await Commit4(context,reader,token).ConfigureAwait(false);
            case 6:return CreateDirectory4(context,reader);
            case 9:return Attributes4(context.File,Bitmap4(reader));
            case 10:return new XdrWriter().Opaque(context.File.Handle);
            case 11:return await Link4(context,reader,token).ConfigureAwait(false);
            case 12:return Lock4(context,reader);
            case 13:return TestLock4(context,reader);
            case 14:return Unlock4(context,reader);
            case 15:
                context.Current=Lookup4(context.File,reader.String(1024))??throw new NfsStatusException(Missing);return new();
            case 16:context.Current=Parent4(context.File);return new();
            case 17:return VerifyAttributes4(context,reader,true);
            case 18:return Open4(context,reader);
            case 20:return ConfirmOpen4(context,reader);
            case 21:return Downgrade4(context,reader);
            case 22:context.Current=Get4(reader);return new();
            case 23:case 24:context.Current=Root4();return new();
            case 25:return await Read4(context,reader,token).ConfigureAwait(false);
            case 26:return ReadDir4(context,reader);
            case 28:return Remove4(context,reader);
            case 29:return await Rename4(context,reader,token).ConfigureAwait(false);
            case 30:_=ClientFor4(reader.ULong());return new();
            case 31:context.Current=context.SavedFile;return new();
            case 32:context.Saved=context.File;return new();
            case 33:
                _=Lookup4(context.File,reader.String(1024))??throw new NfsStatusException(Missing);
                return SecurityInfo4();
            case 34:return SetAttr4(context,reader);
            case 35:return SetClient4(reader);
            case 36:return ConfirmClient4(reader);
            case 37:return VerifyAttributes4(context,reader,false);
            case 38:return await Write4(context,reader,token).ConfigureAwait(false);
            case 39:return ReleaseLockOwner4(reader);
            default:throw new NfsStatusException(operation is >=3 and <=39?NotSupported:InvalidOp4);
        }
    }
    internal async Task<byte[]> Dispatch4(byte[] packet,OncRpcServer.Call call,CancellationToken token)
    {
        await serial.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Require(token);
            if(call.Procedure==0){OncRpcServer.End(call.Arguments);return OncRpcServer.Accepted(call.Xid,new());}
            if(call.Procedure!=1)return OncRpcServer.Error(call.Xid,3);
            if(!Identity(call.Identity))return OncRpcServer.Denied(call.Xid,1);
            Prune4();
            string key=Convert.ToHexStringLower(SHA256.HashData(packet));
            if(replay4.TryGetValue(key,out var cached))return cached.Response;
            var reader=call.Arguments;int compoundStart=reader.Position;
            string tag=reader.String(256);uint minor=reader.UInt(),count=reader.UInt();
            if(minor>=1&&minor==minorVersion4)return await Dispatch41(call,reader,compoundStart,tag,count,token).ConfigureAwait(false);
            var result=new XdrWriter();uint status=0,completed=0;bool mutating=false,sequenced=false;
            if(minor!=0||minorVersion4!=0)status=10021;
            else if(count>32)status=10018;
            else
            {
                var context=new Context4();
                if(!mounted){mounted=true;mountChanged(true);}
                for(int index=0;index<count;index++)
                {
                    uint operation=reader.UInt();XdrWriter? response=null;
                    mutating|=operation is 5 or 6 or 11 or 28 or 29 or 34 or 35 or 36 or 38;
                    sequenced|=operation is 4 or 12 or 13 or 14 or 18 or 20 or 21 or 30 or 39;
                    try{response=await Operation4(operation,context,reader,token).ConfigureAwait(false);}
                    catch(LockDeniedException4 error){status=LockDenied4;response=new XdrWriter().Raw(error.Response);}
                    catch(NfsStatusException error){status=error.Status;}
                    catch(FormatException){status=Invalid;}
                    catch(UnauthorizedAccessException){status=Permission;}
                    catch(IOException){status=5;}
                    completed++;
                    result.UInt(status==InvalidOp4?10044U:operation).UInt(status);
                    if(status==0&&response!=null)result.Raw(response.Bytes());
                    else
                    {
                        if(operation==34)result.UInt(0); // SETATTR always returns an attribute bitmap
                        if(status==LockDenied4&&response!=null&&operation is 12 or 13)result.Raw(response.Bytes());
                        break;
                    }
                    if(result.Bytes().Length>OncRpcServer.Maximum-1024)throw new IOException(I18n.Diagnostic("NFSv4 response is too big.", "5a9a474c4c13"));
                }
            }
            if(status==0)OncRpcServer.End(reader);
            byte[] reply=OncRpcServer.Accepted(call.Xid,new XdrWriter().UInt(status).String(tag).UInt(completed).Raw(result.Bytes()));
            if(mutating&&!sequenced&&reply.Length<=131072)
            {
                replay4[key]=(DateTimeOffset.UtcNow,reply);
                if(replay4.Count>128)
                    foreach(string old in replay4.OrderBy(pair=>pair.Value.Stamp).Take(replay4.Count-128).Select(pair=>pair.Key).ToArray())replay4.Remove(old);
            }
            return reply;
        }
        finally{serial.Release();}
    }
}
