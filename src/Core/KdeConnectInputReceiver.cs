using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal sealed record KdeInboundInput(string Action,double X,double Y,string? Text,int SpecialKey,bool Ctrl,bool Shift,bool Alt,bool Super,
    long Deadline,TaskCompletionSource<bool>? Completion);

internal sealed partial class KdeConnectSession
{
    private readonly object inboundInputGate=new();
    private readonly Queue<KdeInboundInput> inboundInputs=new();
    private long inputReadyUntil;
    private bool? lastInputState;

    private bool InputAvailable()=>review.ReceiveInput&&Allowed()&&View().Paired&&Environment.TickCount64<Volatile.Read(ref inputReadyUntil);
    internal bool SetInputReady(bool ready)
    {
        bool enabled=ready&&review.ReceiveInput&&Allowed()&&View().Paired;
        lock(inboundInputGate)
        {
            Volatile.Write(ref inputReadyUntil,enabled?Environment.TickCount64+300:0);
            if(!enabled)while(inboundInputs.TryDequeue(out var discarded))discarded.Completion?.TrySetResult(false);
        }
        return enabled;
    }

    internal KdeInboundInput? TakeInput()
    {
        if(!InputAvailable())return null;
        lock(inboundInputGate)
        {
            if(Environment.TickCount64>=inputReadyUntil)return null;
            while(inboundInputs.TryDequeue(out var input))
            {
                if(input.Deadline>Environment.TickCount64)return input;
                input.Completion?.TrySetResult(false);
            }
            return null;
        }
    }

    private async Task SendInputState(CancellationToken token)
    {
        bool available=InputAvailable();
        if(available==lastInputState)return;
        lastInputState=available;
        Update(old=>old with{InputReady=available});
        if(remoteIncoming.Contains(KdeConnectWire.MousepadKeyboardState,StringComparer.Ordinal))
            await Write(KdeConnectWire.MousepadKeyboardState,new{state=available},token).ConfigureAwait(false);
    }

    private static bool ReadAxis(KdePacket packet,string name,out double value)
    {
        value=0;
        if(!packet.Body.TryGetProperty(name,out var field))return true;
        return field.ValueKind==JsonValueKind.Number&&field.TryGetDouble(out value)&&double.IsFinite(value)&&Math.Abs(value)<=2500;
    }

    private async Task ReceiveInput(KdePacket packet)
    {
        if(!InputAvailable()||packet.Size.HasValue||!ReadAxis(packet,"dx",out double x)||!ReadAxis(packet,"dy",out double y))return;
        string text=packet.Text("key");long special=packet.Number("specialKey");
        string[] buttons=["singleclick","doubleclick","rightclick","middleclick","singlehold","singlerelease"];
        var selected=buttons.Where(packet.Flag).ToArray();
        bool key=text.Length>0||special!=0;
        bool moving=x!=0||y!=0;
        bool scroll=packet.Flag("scroll");
        if(selected.Length>1||special is <0 or >32||key&&(moving||scroll||selected.Length!=0)||
            selected.Length>0&&(moving||scroll)||!key&&!moving&&selected.Length==0)return;
        if(text.Length>0&&(special!=0||text.Length>8||text.EnumerateRunes().Count()!=1||text.EnumerateRunes().Any(Rune.IsControl)))return;
        string action=key?"key":selected.Length>0?selected[0]:scroll?"scroll":"move";
        TaskCompletionSource<bool>? completion=key&&packet.Flag("sendAck")?new(TaskCreationOptions.RunContinuationsAsynchronously):null;
        var input=new KdeInboundInput(action,x,y,text.Length==0?null:text,(int)special,packet.Flag("ctrl"),packet.Flag("shift"),
            packet.Flag("alt"),packet.Flag("super"),Environment.TickCount64+250,completion);
        lock(inboundInputGate)
        {
            if(Environment.TickCount64>=inputReadyUntil||inboundInputs.Count>=64)return;
            inboundInputs.Enqueue(input);
        }
        if(completion==null)return;
        try
        {
            if(!await completion.Task.WaitAsync(TimeSpan.FromMilliseconds(350),stop.Token).ConfigureAwait(false)||!InputAvailable())return;
        }
        catch(TimeoutException){return;}
        if(remoteIncoming.Contains(KdeConnectWire.MousepadEcho,StringComparer.Ordinal))
            await Write(KdeConnectWire.MousepadEcho,new{key=text,specialKey=special,ctrl=input.Ctrl,shift=input.Shift,alt=input.Alt,super=input.Super,isAck=true},
                stop.Token).ConfigureAwait(false);
    }
}
