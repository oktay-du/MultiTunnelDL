namespace MultiTunnelDL.Core;

internal sealed partial class DaapLibraryServer
{
    private async Task HandleSlimStream(Stream network,Request request,CancellationTokenSource idle)
    {
        if(slim?.FindResource(request.Path) is not {} resource)
        {
            await Reply(network,"404 Not Found",[],request.Head,idle.Token).ConfigureAwait(false);return;
        }
        bool Authorized()=>slim.ResourceAllowed(resource);
        if(!Authorized())return;
        if(resource.Converted&&rokuAudio!=null)
        {
            if(await SendRokuConverted(network,request,resource.Track,"mp3",idle,startSeconds:resource.Offset,
                authorize:Authorized).ConfigureAwait(false))return;
        }
        else if(await SendTrack(network,request with{Path=$"/databases/1/items/{resource.Track}.{resource.Format}"},
            Authorized,idle).ConfigureAwait(false))return;
        await Reply(network,"404 Not Found",[],request.Head,idle.Token).ConfigureAwait(false);
    }
}
