using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record KdePresenterRequest(string Session,double X=0,double Y=0,bool Stop=false,bool Confirm=false);
public sealed record KdePresenterStatus(bool Ready=false,bool Visible=false,DateTimeOffset? LastMovement=null);
internal sealed record KdePresenterMotion(double X,double Y,bool Stop);

internal sealed partial class KdeConnectSession
{
    private readonly SemaphoreSlim presenterWrites=new(1,1);
    private bool presenterReady,presenterVisible,presenterOutgoing;
    private double presenterDx,presenterDy;
    private long presenterDeadline;

    internal async Task<bool> SendPresenter(KdePresenterRequest request,CancellationToken token)
    {
        if(!review.RemotePresenter||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm presentation pointers.", "ea1996a819d9"));
        RequireCapability(request.Session,KdeConnectWire.Presenter);
        if(!double.IsFinite(request.X)||!double.IsFinite(request.Y)||Math.Abs(request.X)>1||Math.Abs(request.Y)>1)
            throw new FormatException(I18n.Diagnostic("Invalid relative presentation pointer movement.", "294a0e20f271"));
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);
        await presenterWrites.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            RequireCapability(request.Session,KdeConnectWire.Presenter);
            if(request.Stop)
            {
                await Write(KdeConnectWire.Presenter,new{stop=true},linked.Token).ConfigureAwait(false);
                presenterOutgoing=false;
            }
            else
            {
                presenterOutgoing=true;
                await Write(KdeConnectWire.Presenter,new{dx=request.X,dy=request.Y},linked.Token).ConfigureAwait(false);
            }
            return true;
        }
        finally{presenterWrites.Release();}
    }
    private async Task ReleasePresenter()
    {
        if(stop.IsCancellationRequested)return;
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await presenterWrites.WaitAsync(deadline.Token).ConfigureAwait(false);
            try
            {
                if(presenterOutgoing&&View().Paired)
                    await Write(KdeConnectWire.Presenter,new{stop=true},deadline.Token).ConfigureAwait(false);
                presenterOutgoing=false;
            }
            finally{presenterWrites.Release();}
        }
        catch(Exception error)when(error is IOException or OperationCanceledException){}
    }
    internal bool SetPresenterReady(bool ready)
    {
        ready=ready&&Active&&review.ReceivePresenter&&Allowed();
        lock(gate)
        {
            ready=ready&&status.Paired;
            if(!ready){presenterVisible=false;presenterDx=presenterDy=0;presenterDeadline=0;}
            presenterReady=ready;
            status=status with{Presenter=new(ready,presenterVisible,status.Presenter?.LastMovement)};
            return ready;
        }
    }
    private static double PresenterNumber(KdePacket packet,string key)=>
        packet.Body.TryGetProperty(key,out var element)&&element.ValueKind==JsonValueKind.Number&&element.TryGetDouble(out double number)&&
        double.IsFinite(number)?Math.Clamp(number,-1,1):0;
    private void ReceivePresenter(KdePacket packet)
    {
        lock(gate)
        {
            if(!review.ReceivePresenter||!presenterReady||!status.Paired)return;
            if(packet.Flag("stop"))
            {
                presenterVisible=false;presenterDx=presenterDy=0;presenterDeadline=0;
                status=status with{Presenter=new(true,false,status.Presenter?.LastMovement)};return;
            }
            if(!packet.Has("dx")||!packet.Has("dy"))return;
            presenterDx=Math.Clamp(presenterDx+PresenterNumber(packet,"dx"),-2,2);
            presenterDy=Math.Clamp(presenterDy+PresenterNumber(packet,"dy"),-2,2);
            presenterVisible=true;presenterDeadline=Environment.TickCount64+500;
            status=status with{Presenter=new(true,true,DateTimeOffset.UtcNow)};
        }
    }
    internal KdePresenterMotion TakePresenter()
    {
        lock(gate)
        {
            if(!presenterReady||!presenterVisible||Environment.TickCount64>=presenterDeadline)
            {
                presenterVisible=false;presenterDx=presenterDy=0;
                status=status with{Presenter=new(presenterReady,false,status.Presenter?.LastMovement)};
                return new(0,0,true);
            }
            var motion=new KdePresenterMotion(presenterDx,presenterDy,false);
            presenterDx=presenterDy=0;return motion;
        }
    }
}
public sealed partial class Engine
{
    public Task<bool> SendKdePresenter(KdePresenterRequest request,CancellationToken token)=>KdeSession(request.Session).SendPresenter(request,token);
    internal string? UpdateKdePresenterReady(bool ready)
    {
        KdeConnectSession? session;lock(gate)session=kdeSession;
        return session!=null&&session.SetPresenterReady(ready&&!LocalUsers.Locked)?session.Id:null;
    }
    internal KdePresenterMotion TakeKdePresenter(string id)
    {
        KdeConnectSession? session;lock(gate)session=kdeSession;
        return session?.Id==id&&!LocalUsers.Locked?session.TakePresenter():new(0,0,true);
    }
}
