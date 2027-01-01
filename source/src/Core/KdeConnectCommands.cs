using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record KdeCommand(string Key,string Name,string Command);
public sealed record KdeCommandOutput(long Id,string State,string? Command,string[] Standard,string[] Error,int? ExitCode=null);
public sealed record KdeCommandListRequest(string Session,bool Confirm=false);
public sealed record KdeCommandList(KdeCommand[] Commands,KdeCommandOutput[] Output);
public sealed record KdeCommandRequest(string Session,string Key,string? Revision=null,bool Confirm=false);
public sealed record KdeCommandReview(string Revision,string Session,string Peer,string Fingerprint,KdeCommand Command);

internal sealed partial class KdeConnectSession
{
    private readonly Func<string,string>? localCommand;
    private readonly Dictionary<string,KdeCommand> remoteCommands=new(StringComparer.Ordinal);
    private readonly Dictionary<long,KdeCommandOutput> commandOutput=[];
    private bool commandsRequested,commandsPublished;
    private int localCommandSequence;
    private static readonly KdeCommand[] AppCommands=
    [
        new("mtdl.queue.state","Download queue – status","MultiTunnelDL: queue status"),
        new("mtdl.queue.hold","New downloads are still ongoing","MultiTunnelDL: Stop the queue"),
        new("mtdl.queue.start","Starting the download queue","MultiTunnelDL: Starting the queue")
    ];

    private void ClearCommands()
    {
        lock(gate)
        {
            remoteCommands.Clear();commandOutput.Clear();
            commandsRequested=commandsPublished=false;
            status=status with{RemoteCommandCount=0};
        }
    }
    private async Task RefreshCommands(CancellationToken token)
    {
        bool request=false,publish=false;
        lock(gate)
        {
            if(review.RemoteCommands&&!commandsRequested&&remoteIncoming.Contains(KdeConnectWire.RunCommandRequest,StringComparer.Ordinal))
                request=commandsRequested=true;
            if(review.ShareCommands&&!commandsPublished&&remoteIncoming.Contains(KdeConnectWire.RunCommand,StringComparer.Ordinal))
                publish=commandsPublished=true;
        }
        if(request)await Write(KdeConnectWire.RunCommandRequest,new{requestCommandList=true},token).ConfigureAwait(false);
        if(publish)await PublishCommands(token).ConfigureAwait(false);
    }
    private Task PublishCommands(CancellationToken token)
    {
        var commands=AppCommands.ToDictionary(item=>item.Key,item=>new{name=item.Name,command=item.Command},StringComparer.Ordinal);
        return Write(KdeConnectWire.RunCommand,new{commandList=JsonSerializer.Serialize(commands,Storage.Json),canAddCommand=false},token);
    }
    private void ReceiveCommandList(KdePacket packet)
    {
        if(packet.Size.HasValue||!packet.Has("commandList"))return;
        string raw=packet.Text("commandList");
        if(raw.Length==0||Encoding.UTF8.GetByteCount(raw)>49152)return;
        var list=new Dictionary<string,KdeCommand>(StringComparer.Ordinal);
        try
        {
            using var document=JsonDocument.Parse(raw,new JsonDocumentOptions{MaxDepth=8});
            if(document.RootElement.ValueKind!=JsonValueKind.Object)return;
            foreach(var entry in document.RootElement.EnumerateObject().Take(128))
            {
                if(entry.Name.Length is <1 or >128||entry.Name.Any(char.IsControl)||entry.Value.ValueKind!=JsonValueKind.Object)continue;
                if(!entry.Value.TryGetProperty("name",out var name)||name.ValueKind!=JsonValueKind.String||
                    !entry.Value.TryGetProperty("command",out var command)||command.ValueKind!=JsonValueKind.String)continue;
                string value=command.GetString()??"";
                if(value.Length is <1 or >4096||value.Contains('\0'))continue;
                list[entry.Name]=new(entry.Name,TvLibrary.Title(name.GetString(),160),value);
            }
        }
        catch(JsonException){return;}
        lock(gate)
        {
            if(!status.Paired)return;
            remoteCommands.Clear();foreach(var entry in list)remoteCommands.Add(entry.Key,entry.Value);
            status=status with{RemoteCommandCount=remoteCommands.Count};
        }
    }
    private void ReceiveCommandOutput(KdePacket packet)
    {
        if(packet.Size.HasValue)return;
        long id=packet.Number("id",-1);if(id<0)return;
        lock(gate)
        {
            if(!status.Paired)return;
            if(packet.Flag("commandStarted"))
            {
                if(commandOutput.Count>=16&&!commandOutput.ContainsKey(id))commandOutput.Remove(commandOutput.Keys.First());
                commandOutput[id]=new(id,"running",TvLibrary.Title(packet.Text("command"),256),[],[]);
            }
            else if(commandOutput.TryGetValue(id,out var current))
            {
                if(packet.Flag("commandFinished"))
                    commandOutput[id]=current with{State=packet.Flag("success")?"finished":"failed",ExitCode=(int)Math.Clamp(packet.Number("exitCode"),int.MinValue,int.MaxValue)};
                else if(current.State=="running"&&packet.Flag("commandOutput"))
                    commandOutput[id]=current with{Standard=Lines("stdout",current.Standard),Error=Lines("stderr",current.Error)};
            }
        }
        string[] Lines(string key,string[] existing)
        {
            if(!packet.Body.TryGetProperty(key,out var array)||array.ValueKind!=JsonValueKind.Array)return existing;
            return existing.Concat(array.EnumerateArray().Take(128).Where(value=>value.ValueKind==JsonValueKind.String)
                .Select(value=>TvLibrary.Title(value.GetString(),512))).TakeLast(128).ToArray();
        }
    }
    internal KdeCommandList Commands(KdeCommandListRequest request)
    {
        RequireCapability(request.Session,KdeConnectWire.RunCommandRequest);
        if(!review.RemoteCommands||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the display command list of the coupled counterpart.", "151d1607bf4e"));
        lock(gate)return new(remoteCommands.Values.OrderBy(item=>item.Name,StringComparer.CurrentCultureIgnoreCase).ToArray(),commandOutput.Values.ToArray());
    }
    internal async Task<bool> RequestCommands(KdeCommandListRequest request,CancellationToken token)
    {
        _=Commands(request);
        await Write(KdeConnectWire.RunCommandRequest,new{requestCommandList=true},token).ConfigureAwait(false);return true;
    }
    internal KdeCommandReview CommandReview(KdeCommandRequest request)
    {
        RequireCapability(request.Session,KdeConnectWire.RunCommandRequest);
        if(!review.RemoteCommands)throw new FormatException(I18n.Diagnostic("Commands from the opposite office are deactivated in this session.", "aec1942e5df1"));
        lock(gate)
        {
            if(!status.Paired||!remoteCommands.TryGetValue(request.Key,out var command))throw new IOException(I18n.Diagnostic("The device command is not available.", "a8f3b6cdaea0"));
            string fingerprint=status.Fingerprint!;
            string revision=Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{Session=Id,Fingerprint=fingerprint,Command=command})));
            return new(revision,Id,status.RemoteName??status.Peer!,fingerprint,command);
        }
    }
    internal async Task<bool> RunRemoteCommand(KdeCommandRequest request,CancellationToken token)
    {
        var selection=CommandReview(request);
        if(!request.Confirm||request.Revision!=selection.Revision)throw new FormatException(I18n.Diagnostic("Confirm the exact device command.", "5d38be81ec73"));
        await Write(KdeConnectWire.RunCommandRequest,new{key=selection.Command.Key},token).ConfigureAwait(false);return true;
    }
    private async Task ReceiveCommandRequest(KdePacket packet)
    {
        if(packet.Size.HasValue||localCommand==null)return;
        if(packet.Flag("requestCommandList"))
        {
            await PublishCommands(stop.Token).ConfigureAwait(false);return;
        }
        string key=packet.Text("key");
        var command=AppCommands.FirstOrDefault(item=>item.Key==key);
        if(command==null)return;
        bool output=remoteIncoming.Contains(KdeConnectWire.RunCommandOutput,StringComparer.Ordinal);
        int id=Interlocked.Increment(ref localCommandSequence);
        bool accepted=await Consent(new(Guid.NewGuid().ToString("N"),OfferToken(),"command",command.Name,null,
            command.Command,DateTimeOffset.UtcNow.AddSeconds(25))).ConfigureAwait(false);
        if(!accepted)return;
        Require();
        if(!View().Paired)return;
        if(output)await Write(KdeConnectWire.RunCommandOutput,new{commandStarted=true,command=command.Command,id},stop.Token).ConfigureAwait(false);
        string result;bool success;
        try
        {
            Require();
            if(!View().Paired)return;
            result=localCommand(key);success=true;
        }
        catch(Exception error)when(error is IOException or FormatException or UnauthorizedAccessException)
        {result="MultiTunnelDL action could not be executed.";success=false;}
        if(output)
        {
            string[] standard=success?[result]:[],errors=success?[]:[result];
            await Write(KdeConnectWire.RunCommandOutput,new{commandOutput=true,stdout=standard,stderr=errors,id},stop.Token).ConfigureAwait(false);
            await Write(KdeConnectWire.RunCommandOutput,new{commandFinished=true,success,exitCode=success?0:1,id},stop.Token).ConfigureAwait(false);
        }
    }
}
