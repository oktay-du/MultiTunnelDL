using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal sealed partial class Nfs4
{
    private const uint ExchangeId41=42,CreateSession41=43,DestroySession41=44,Sequence41=53,
        DestroyClientId41=57,ReclaimComplete41=58;
    private byte[]? session41;
    private uint sequence41=1;
    private bool broken41;
    private bool layoutEnabled;
    private Nfs41Callback? callbacks;
    private sealed record Channel41(uint Request,uint Response,uint Cached,uint Operations,uint Requests)
    {
        internal XdrWriter Write(XdrWriter writer)=>writer.UInt(0).UInt(Request).UInt(Response).UInt(Cached)
            .UInt(Operations).UInt(Requests).UInt(0);
        internal static Channel41 Read(XdrReader reader)
        {
            _=reader.UInt();
            var result=new Channel41(reader.UInt(),reader.UInt(),reader.UInt(),reader.UInt(),reader.UInt());
            uint rdma=reader.UInt();if(rdma>1)throw new IOException(I18n.Diagnostic("Invalid NFSv4.1 channel attributes.", "1e3f4720136f"));
            if(rdma==1)_=reader.UInt();
            return result;
        }
    }
    private async Task Initialize41(CancellationToken token,byte[]? owner=null,byte[]? verifier=null)
    {
        uint requestedRole=dataServer?0x40000U:layoutOptions!=null?0x30000U:0x10000U;
        var exchange=new XdrWriter().Fixed(verifier??clientVerifier).Opaque(owner??clientOwner)
            .UInt(requestedRole).UInt(0).UInt(0);
        var reply=await CompoundRaw(token,false,new Operation(ExchangeId41,exchange)).ConfigureAwait(false);
        Expect(reply,ExchangeId41);ulong id=reply.ULong();uint createSequence=reply.UInt(),flags=reply.UInt();
        if(id==0||(flags&requestedRole)==0||reply.UInt()!=0)
            throw new IOException(I18n.Diagnostic("NFSv4.1-Agenda does not offer a suitable session without pNFS.", "ab57f1554d86"));
        _=reply.ULong();_=reply.Opaque(1024);_=reply.Opaque(1024);
        uint implementations=reply.UInt();
        if(implementations>1)throw new IOException(I18n.Diagnostic("Too many NFSv4.1 server identifiers.", "7e4d53d53203"));
        if(implementations==1){_=reply.String(1024);_=reply.String(1024);_=reply.ULong();_=reply.UInt();}
        if(reply.Remaining!=0)throw new IOException(I18n.Diagnostic("Invalid NFSv4.1 server identifier.", "fefc5ecb1710"));
        clientId=id;
        bool requestBackchannel=!dataServer&&layoutOptions!=null&&(flags&0x20000)!=0;
        if(requestBackchannel)
        {
            callbacks=new(()=>session41,RecallLayout,InvalidateLayout,RecallAnyLayout,NotifyLayoutDevice);
            rpc.EnableBackchannel(callbacks.Respond);
        }
        var fore=new Channel41(131072,131072,131072,32,1);
        var back=new Channel41(4096,4096,4096,8,1);
        var create=fore.Write(new XdrWriter().ULong(id).UInt(createSequence).UInt(requestBackchannel?2U:0U));
        back.Write(create).UInt(callbacks?.Program??0).UInt(1).UInt(0); // AUTH_NONE inside the pinned TLS connection
        reply=await CompoundRaw(token,false,new Operation(CreateSession41,create)).ConfigureAwait(false);
        Expect(reply,CreateSession41);byte[] session=reply.Fixed(16);
        if(session.All(value=>value==0)||reply.UInt()!=createSequence)
            throw new IOException(I18n.Diagnostic("NFSv4.1 meeting was unexpectedly negotiated.", "2244b5b13e85"));
        uint sessionFlags=reply.UInt();if((sessionFlags&~(requestBackchannel?2U:0U))!=0)throw new IOException(I18n.Diagnostic("Unexpected NFSv4.1 session flags.", "429a434147e2"));
        var chosen=Channel41.Read(reply);var backChosen=Channel41.Read(reply);
        if(reply.Remaining!=0||chosen.Operations<6||chosen.Requests<1||
            chosen.Request<8192||chosen.Response<8192||chosen.Cached<8192||
            chosen.Request>fore.Request||chosen.Response>fore.Response||chosen.Cached>fore.Cached)
            throw new IOException(I18n.Diagnostic("NFSv4.1 channel boundaries are unsuitable for file retrieval.", "e84e4c50045b"));
        uint maximum=Math.Min(chosen.Request,Math.Min(chosen.Response,chosen.Cached));
        transferBlock=(int)Math.Min(MaximumBlock,maximum-2048);
        session41=session;
        layoutEnabled=requestBackchannel&&(sessionFlags&2)!=0&&backChosen.Requests==1&&backChosen.Operations==back.Operations;
        if(layoutOptions!=null&&!layoutEnabled)layoutOptions.Report?.Invoke(new("metadata-server",Issue:"No pNFS return channel negotiated."));
        if(dataServer)return;
        try
        {
            reply=await Compound(token,new Operation(ReclaimComplete41,new XdrWriter().Bool(false))).ConfigureAwait(false);
            Expect(reply,ReclaimComplete41);
        }
        catch(NfsStatusException error)when(error.Status==10054){}
    }
    private void ReadSequence41(XdrReader reply)
    {
        Expect(reply,Sequence41);
        if(!reply.Fixed(16).AsSpan().SequenceEqual(session41)||reply.UInt()!=sequence41||reply.UInt()!=0)
            throw new IOException(I18n.Diagnostic("NFSv4.1 session or slot identifier is not correct.", "39cce1357e93"));
        _=reply.UInt();_=reply.UInt();uint status=reply.UInt();
        sequence41=unchecked(sequence41+1);
        if((status&0x47)!=0&&layoutEnabled){layoutEnabled=false;InvalidateLayout();}
        if((status&0x1b8)!=0)throw new IOException(I18n.Diagnostic("NFSv4.1 server reports revoked or new file status.", "3abe8b6c09df"));
    }
    private async Task Shutdown41()
    {
        if(broken41||!allowed())return;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            if(session41!=null)
            {
                var reply=await CompoundRaw(timeout.Token,false,new Operation(DestroySession41,new XdrWriter().Fixed(session41))).ConfigureAwait(false);
                Expect(reply,DestroySession41);session41=null;
            }
            if(!dataServer&&clientId is {} id)
            {
                var reply=await CompoundRaw(timeout.Token,false,new Operation(DestroyClientId41,new XdrWriter().ULong(id))).ConfigureAwait(false);
                Expect(reply,DestroyClientId41);clientId=null;
            }
        }
        catch(Exception error)when(error is IOException or OperationCanceledException or System.Net.Sockets.SocketException){}
    }
}
