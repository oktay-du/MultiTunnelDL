namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed record KdePlayerSnapshot(KdeLocalPlayer Player,long Observed,bool Focused);
    private readonly object kdePlayerGate=new();
    private readonly Dictionary<string,KdePlayerSnapshot> kdePlayers=new(StringComparer.Ordinal);
    private readonly Queue<KdeLocalPlayerCommand> kdePlayerCommands=new();

    internal bool KdeLocalPlayerInterested
    {
        get
        {
            if(LocalUsers.Locked)return false;
            KdeConnectSession? session;lock(gate)session=kdeSession;
            return session?.CanControlLocalPlayer==true;
        }
    }
    internal void UpdateKdeLocalPlayer(KdeLocalPlayer player,bool focused)
    {
        if(!KdeLocalPlayerInterested||player.Profile!=Storage.Root){RemoveKdeLocalPlayer(player.Id);return;}
        lock(kdePlayerGate)
        {
            long now=Environment.TickCount64;
            foreach(string id in kdePlayers.Where(pair=>now-pair.Value.Observed>3000).Select(pair=>pair.Key).ToArray())kdePlayers.Remove(id);
            kdePlayers[player.Id]=new(player,now,focused);
        }
    }
    internal void RemoveKdeLocalPlayer(string id){lock(kdePlayerGate)kdePlayers.Remove(id);}
    private KdeLocalPlayer? CurrentKdeLocalPlayer()
    {
        if(LocalUsers.Locked)return null;
        lock(kdePlayerGate)
        {
            long now=Environment.TickCount64;
            return kdePlayers.Values.Where(entry=>entry.Player.Profile==Storage.Root&&now-entry.Observed<=1500)
                .OrderByDescending(entry=>entry.Focused).ThenByDescending(entry=>entry.Player.Playing)
                .ThenByDescending(entry=>entry.Observed).FirstOrDefault()?.Player;
        }
    }
    private bool QueueKdeLocalPlayer(string sessionId,string profile,KdeLocalPlayer player,string action,long? value)
    {
        if(!KdeLocalPlayerInterested||Storage.Root!=profile||player.Profile!=profile||
            CurrentKdeLocalPlayer()?.Id!=player.Id)return false;
        KdeConnectSession? session;lock(gate)session=kdeSession;
        if(session?.CanControlLocalPlayer!=true||session.Id!=sessionId)return false;
        lock(kdePlayerGate)
        {
            var now=DateTimeOffset.UtcNow;
            while(kdePlayerCommands.Count>0&&kdePlayerCommands.Peek().Expires<=now)kdePlayerCommands.Dequeue();
            if(kdePlayerCommands.Count>=16)return false;
            kdePlayerCommands.Enqueue(new(session.Id,player.Id,profile,action,value,now.AddSeconds(2)));return true;
        }
    }
    internal KdeLocalPlayerCommand? TakeKdeLocalPlayerCommand(string player)
    {
        if(!KdeLocalPlayerInterested||CurrentKdeLocalPlayer()?.Id!=player)return null;
        KdeConnectSession? session;lock(gate)session=kdeSession;
        if(session?.CanControlLocalPlayer!=true)return null;
        lock(kdePlayerGate)
        {
            var now=DateTimeOffset.UtcNow;
            while(kdePlayerCommands.Count>0)
            {
                var pending=kdePlayerCommands.Peek();
                if(pending.Expires<=now||pending.Session!=session.Id||pending.Profile!=Storage.Root){kdePlayerCommands.Dequeue();continue;}
                if(pending.Player!=player)return null;
                return kdePlayerCommands.Dequeue();
            }
            return null;
        }
    }
}
