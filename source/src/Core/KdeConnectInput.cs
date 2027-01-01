using System.Text;

namespace MultiTunnelDL.Core;

public sealed record KdeRemoteInputRequest(string Session,string Action,double X=0,double Y=0,
    string? Text=null,int SpecialKey=0,bool Ctrl=false,bool Shift=false,bool Alt=false,bool Super=false,bool Confirm=false);

internal sealed partial class KdeConnectSession
{
    private int remotePointerHeld;
    private readonly SemaphoreSlim remoteInputActions=new(1,1);
    internal async Task<bool> SendRemoteInput(KdeRemoteInputRequest request,CancellationToken token)
    {
        using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);
        await remoteInputActions.WaitAsync(cancellation.Token).ConfigureAwait(false);
        try{return await SendRemoteInputCore(request,cancellation.Token).ConfigureAwait(false);}
        finally{remoteInputActions.Release();}
    }
    private async Task<bool> SendRemoteInputCore(KdeRemoteInputRequest request,CancellationToken token)
    {
        RequireCapability(request.Session,KdeConnectWire.MousepadRequest);
        if(!review.RemoteInput||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm input to the coupled device.", "5b7d52826596"));
        if(request.Action is "move" or "scroll")
        {
            if(!double.IsFinite(request.X)||!double.IsFinite(request.Y)||Math.Abs(request.X)>2500||Math.Abs(request.Y)>2500)
                throw new FormatException(I18n.Diagnostic("Invalid relative pointer movement.", "f7ae4278fe9c"));
            await Write(KdeConnectWire.MousepadRequest,new{dx=request.X,dy=request.Y,scroll=request.Action=="scroll"},token).ConfigureAwait(false);
            return true;
        }
        string? button=request.Action switch
        {
            "click"=>"singleclick","double-click"=>"doubleclick","right-click"=>"rightclick","middle-click"=>"middleclick",
            "hold"=>"singlehold","release"=>"singlerelease",_=>null
        };
        if(button!=null)
        {
            if(request.Action=="hold")Interlocked.Exchange(ref remotePointerHeld,1);
            await Write(KdeConnectWire.MousepadRequest,new Dictionary<string,bool>{{button,true}},token).ConfigureAwait(false);
            if(request.Action=="release")Interlocked.Exchange(ref remotePointerHeld,0);
            return true;
        }
        if(View().RemoteKeyboardReady==false)throw new IOException(I18n.Diagnostic("The keyboard input of the counterpart is not ready at this time.", "68a29a37da30"));
        if(request.Action=="special-key")
        {
            if(request.SpecialKey is <1 or >32)throw new FormatException(I18n.Diagnostic("Select KDE Connect special key from 1 to 32.", "454b974ea913"));
            await Write(KdeConnectWire.MousepadRequest,new{specialKey=request.SpecialKey,ctrl=request.Ctrl,shift=request.Shift,alt=request.Alt,super=request.Super},token)
                .ConfigureAwait(false);
            return true;
        }
        if(request.Action is not ("key" or "text")||string.IsNullOrEmpty(request.Text))
            throw new FormatException(I18n.Diagnostic("Select a pointer or keyboard input.", "8f52e8df0a40"));
        var characters=request.Text.EnumerateRunes().ToArray();
        if(characters.Length is <1 or >256||request.Action=="key"&&characters.Length!=1||characters.Any(Rune.IsControl))
            throw new FormatException(I18n.Diagnostic("Up to 256 printable characters or a single key.", "53db075c3c53"));
        foreach(var character in characters)
        {
            token.ThrowIfCancellationRequested();RequireCapability(request.Session,KdeConnectWire.MousepadRequest);
            await Write(KdeConnectWire.MousepadRequest,new{key=character.ToString(),ctrl=request.Ctrl,shift=request.Shift,alt=request.Alt,super=request.Super},token)
                .ConfigureAwait(false);
        }
        return true;
    }
    private async Task ReleaseRemotePointer()
    {
        if(stop.IsCancellationRequested)return;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await remoteInputActions.WaitAsync(timeout.Token).ConfigureAwait(false);
            try
            {
                if(Interlocked.Exchange(ref remotePointerHeld,0)!=0&&View().Paired)
                    await Write(KdeConnectWire.MousepadRequest,new{singlerelease=true},timeout.Token).ConfigureAwait(false);
            }
            finally{remoteInputActions.Release();}
        }
        catch(Exception error)when(error is IOException or OperationCanceledException){}
    }
}
