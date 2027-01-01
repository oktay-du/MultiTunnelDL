using System.Globalization;
using System.Net;
using System.Net.Http;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed partial class CinemaClient
    {
        private string? cinemaPlaybackSession,cinemaPlaybackDevice;
        private void ApplyCinemaReportHeaders(HttpRequestMessage request)
        {
            if(cinemaPlaybackSession==null||cinemaPlaybackDevice==null)return;
            if(Kind=="plex")
            {
                request.Headers.Remove("X-Plex-Client-Identifier");
                request.Headers.Add("X-Plex-Client-Identifier",cinemaPlaybackDevice);
                request.Headers.Add("X-Plex-Session-Identifier",cinemaPlaybackSession);
                request.Headers.Add("X-Plex-Product","MultiTunnelDL");
                request.Headers.Add("X-Plex-Platform","Windows");
            }
            else if(Kind is "jellyfin" or "emby")
            {
                string version=typeof(Engine).Assembly.GetName().Version?.ToString()??"1.0";
                request.Headers.Add("X-Emby-Authorization",
                    $"MediaBrowser Client=\"MultiTunnelDL\", Device=\"Windows\", DeviceId=\"{cinemaPlaybackDevice}\", Version=\"{version}\"");
            }
        }

        internal async Task<bool> PlayLibraryWithCinemaReport(TheaterItem item,BroadcastSink sink,Action validate,
            Action validateReport,CancellationToken token,int startPositionMs)
        {
            if(Kind is not ("jellyfin" or "emby" or "plex"))throw new FormatException(I18n.Diagnostic("Unknown playback report.", "bd2b14a46315"));
            cinemaPlaybackSession=Guid.NewGuid().ToString("N");
            cinemaPlaybackDevice=TvLibrary.Hash("mtdl-cinema\n"+Storage.Root+"\n"+service.Name);
            using var end=CancellationTokenSource.CreateLinkedTokenSource(token);
            var reporter=CinemaReportLoop(item,sink,validateReport,end.Token);
            try
            {
                bool played=await PlayLibrary(item,sink,validate,token,startPositionMs:startPositionMs).ConfigureAwait(false);
                // Decoder feedback may continue after the last network byte.
                sink.Complete();
                await reporter.WaitAsync(token).ConfigureAwait(false);
                return played;
            }
            finally
            {
                await end.CancelAsync().ConfigureAwait(false);
                await reporter.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                cinemaPlaybackSession=null;cinemaPlaybackDevice=null;
            }
        }
        private async Task CinemaReportLoop(TheaterItem item,BroadcastSink sink,Action validate,CancellationToken token)
        {
            bool started=false;
            MediaReceiverFeedback? prior=null;
            long sentAt=0;
            string id=Id(item.Id),session=cinemaPlaybackSession!;
            async Task Report(string operation,MediaReceiverFeedback feedback,CancellationToken ct)
            {
                validate();
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromSeconds(5));
                long ms=Math.Clamp(feedback.PositionMs,0,604800000);
                if(feedback.DurationMs>0)ms=Math.Min(ms,feedback.DurationMs);
                HttpStatusCode status;
                if(Kind=="plex")
                {
                    string state=operation=="stop"?"stopped":feedback.Paused?"paused":"playing";
                    string endpoint=":/timeline?ratingKey="+Uri.EscapeDataString(id)+"&key="+
                        Uri.EscapeDataString("/library/metadata/"+id)+"&identifier=com.plexapp.plugins.library&state="+state+
                        "&time="+ms.ToString(CultureInfo.InvariantCulture)+"&duration="+
                        Math.Clamp(feedback.DurationMs,0,604800000).ToString(CultureInfo.InvariantCulture);
                    status=await CatalogCommand(endpoint,HttpMethod.Post,deadline.Token).ConfigureAwait(false);
                    if(status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
                    {
                        validate();
                        status=await CatalogCommand(endpoint,HttpMethod.Get,deadline.Token).ConfigureAwait(false);
                    }
                }
                else
                {
                    string endpoint=operation switch{"start"=>"Sessions/Playing","stop"=>"Sessions/Playing/Stopped",_=>"Sessions/Playing/Progress"};
                    string eventName=prior!=null&&prior.Paused!=feedback.Paused?
                        feedback.Paused?"pause":"unpause":"timeupdate";
                    var message=new
                    {
                        ItemId=id,UserId=Id(service.User),PlaySessionId=session,PositionTicks=ms*TimeSpan.TicksPerMillisecond,
                        IsPaused=feedback.Paused,IsMuted=feedback.Muted,VolumeLevel=Math.Clamp(feedback.Volume,0,100),
                        CanSeek=feedback.Seekable,PlayMethod="DirectPlay",EventName=eventName
                    };
                    status=await CatalogCommand(endpoint,HttpMethod.Post,deadline.Token,message).ConfigureAwait(false);
                }
                if((int)status is <200 or >=300)throw new IOException($"Wiedergabebericht · HTTP {(int)status}.");
            }
            try
            {
                sink.SetPlaybackReportStatus("Playback report is waiting for the player.");
                while(!token.IsCancellationRequested&&!sink.HasEndedPlayback)
                {
                    if(sink.LastPlayback is {} feedback)
                    {
                        long now=Environment.TickCount64;
                        long elapsed=Math.Max(0,now-sentAt);
                        long expected=prior==null?feedback.PositionMs:prior.PositionMs+(prior.Paused?0:elapsed);
                        bool changed=prior==null||prior.Paused!=feedback.Paused||prior.Muted!=feedback.Muted||
                            Math.Abs(feedback.PositionMs-expected)>4000;
                        if(!started||changed||elapsed>=10000)
                        {
                            await Report(started?"progress":"start",feedback,token).ConfigureAwait(false);
                            started=true;prior=feedback;sentAt=now;
                            sink.SetPlaybackReportStatus("Reported playback progress on the server.");
                        }
                    }
                    await Task.Delay(750,token).ConfigureAwait(false);
                }
            }
            catch(OperationCanceledException)when(token.IsCancellationRequested){}
            catch(Exception error)when(error is not OutOfMemoryException)
            {
                sink.SetPlaybackReportStatus("The media server has interrupted the playback report.");
            }
            finally
            {
                if(started&&sink.LastPlayback is {} feedback)
                {
                    try
                    {
                        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        if(sink.PlaybackCompleted&&feedback.DurationMs>0)feedback=feedback with{PositionMs=feedback.DurationMs};
                        await Report("stop",feedback,stop.Token).ConfigureAwait(false);
                        sink.SetPlaybackReportStatus("Playback position on the server is completed.");
                    }
                    catch(Exception error)when(error is not OutOfMemoryException)
                    {sink.SetPlaybackReportStatus("Last playback position could not be confirmed.");}
                }
            }
        }
    }
}
