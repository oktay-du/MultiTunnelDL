using MultiTunnelDL.Core;

internal static class ReaderLayoutPlayback
{
    internal static void Show(IWin32Window owner,LibraryReader book,int page,ReaderLayoutResource resource,CancellationToken lifetime)
    {
        using var preview=new TheaterPlayerPreview(resource.Label,async (sink,token)=>
        {
            using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime);
            var input=book.OpenLayoutMedia(page,resource.Id,linked.Token);
            try
            {
                sink.ReadyLocal(input);
                await Task.Delay(Timeout.InfiniteTimeSpan,linked.Token).ConfigureAwait(false);
            }
            catch(OperationCanceledException)when(linked.IsCancellationRequested){}
            finally{sink.Complete();input.Dispose();}
        },startupSeconds:10);
        preview.ShowDialog(owner);
    }
}
