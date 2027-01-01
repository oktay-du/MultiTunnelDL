using MultiTunnelDL.Core;

internal sealed class TheaterPlayerPreview : Form
{
    private readonly Panel surface=new(){Dock=DockStyle.Fill,BackColor=Color.Black,AccessibleName=I18n.Get("Preview", "69337f6de914")};
    private readonly FlowLayoutPanel controls=new(){Dock=DockStyle.Bottom,AutoSize=true};
    private readonly System.Windows.Forms.Timer timer=new(){Interval=220};
    private TheaterPlayer? player;
    private Button? muteButton;
    private bool desiredMuted;
    private bool audioConfirmed=true;
    internal bool ReachedEnd{get;private set;}
    internal event Action? AudioEnabled;
    internal TheaterPlayerPreview(string path):this("Trailer",path,null,false,false,0,0,100){}
    internal TheaterPlayerPreview(string title,Func<BroadcastSink,CancellationToken,Task> stream,bool compact=false,bool initiallyMuted=false,
        bool embedded=false,bool lowLatency=false,Func<string>? telemetry=null,int startupSeconds=40,
        Func<MediaReceiverCommand[]>? remoteCommands=null,Action<MediaReceiverFeedback>? remoteFeedback=null,
        TvVersion? broadcastVersion=null,TvPolicy? broadcastPolicy=null,bool strictAudio=false,BroadcastCaptionChoice? broadcastCaption=null,
        int initialPositionMs=0,SubsonicLyricsTrack[]? lyrics=null)
        :this(title,null,stream,compact,initiallyMuted,0,0,100,embedded,lowLatency,telemetry,startupSeconds,remoteCommands,remoteFeedback,
            broadcastVersion,broadcastPolicy,strictAudio,broadcastCaption,initialPositionMs,lyrics){}
    internal TheaterPlayerPreview(string title,Func<BroadcastSink,CancellationToken,Task> stream,bool compact,bool initiallyMuted,
        int audioMs,int captionMs,int volume,TvVersion? broadcastVersion=null,TvPolicy? broadcastPolicy=null,bool strictAudio=false,
        BroadcastCaptionChoice? broadcastCaption=null)
        :this(title,null,stream,compact,initiallyMuted,audioMs,captionMs,volume,
            broadcastVersion:broadcastVersion,broadcastPolicy:broadcastPolicy,strictAudio:strictAudio,broadcastCaption:broadcastCaption){}
    private TheaterPlayerPreview(string title,string? path,Func<BroadcastSink,CancellationToken,Task>? stream,bool compact,bool initiallyMuted,
        int audioMs,int captionMs,int volume,bool embedded=false,bool lowLatency=false,Func<string>? telemetry=null,int startupSeconds=40,
        Func<MediaReceiverCommand[]>? remoteCommands=null,Action<MediaReceiverFeedback>? remoteFeedback=null,
        TvVersion? broadcastVersion=null,TvPolicy? broadcastPolicy=null,bool strictAudio=false,BroadcastCaptionChoice? broadcastCaption=null,
        int initialPositionMs=0,SubsonicLyricsTrack[]? lyrics=null)
    {
        ServicesWindow.Style(this,title,compact?new Size(510,318):new Size(910,575));
        if(embedded)TopLevel=false;
        FormBorderStyle=embedded?FormBorderStyle.None:compact?FormBorderStyle.SizableToolWindow:FormBorderStyle.Sizable;
        MaximizeBox=!compact && !embedded;TopMost=compact && !embedded;MinimumSize=new Size(310,210);
        if(compact)StartPosition=FormStartPosition.Manual;
        var timeline=new TrackBar{Dock=DockStyle.Bottom,Minimum=0,Maximum=1000,TickStyle=TickStyle.None,
            AccessibleName="Wiedergabeposition",Visible=false};
        var clock=new Label{AutoSize=true,Text="",AccessibleName=I18n.Get("Playback time", "dff47b122295"),Padding=new Padding(4,8,4,4)};
        var pause=MainWindow.Button("Pause");var end=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        desiredMuted=initiallyMuted;
        audioConfirmed=broadcastVersion==null;
        var mute=muteButton=MainWindow.Button(initiallyMuted?"Ton an":I18n.Get("Clay of clay", "53b5658e3ccd"));
        mute.Enabled=audioConfirmed;
        CancelButton=end;end.DialogResult=DialogResult.Cancel;end.Click+=(_,_)=>Close();
        var viewport=new Panel{Dock=DockStyle.Fill};
        viewport.Controls.Add(surface);
        var status=new Label{AutoSize=true,UseMnemonic=false,Padding=new Padding(4,8,4,4)};
        DesktopAccess.Status(status,"trailerEnhancement",I18n.Get("Improvement of the image for trailers", "f37fa95bcf13"));
        var gear=MainWindow.Button("⚙");gear.AccessibleName="Bildeinstellungen";
        controls.Controls.AddRange([pause,mute]);
        var wand=new EnhancementWand(viewport,controls,text=>status.Text=text);
        bool fullscreen=false;
        Rectangle normal=Bounds;
        void Full()
        {
            if(embedded)return;
            if(fullscreen){FormBorderStyle=compact?FormBorderStyle.SizableToolWindow:FormBorderStyle.Sizable;Bounds=normal;}
            else{normal=Bounds;FormBorderStyle=FormBorderStyle.None;Bounds=Screen.FromControl(this).Bounds;}
            fullscreen=!fullscreen;
        }
        gear.Click+=(_,_)=>{
            try{TheaterPlayer.ShowOptions(this,gear,player,wand,text=>status.Text=text,embedded?null:Full);}
            catch(Exception failure) when(failure is not OutOfMemoryException){status.Text=I18n.Get("Playeroption is not currently available.", "1a144d321281");}
        };
        KeyPreview=true;
        KeyDown+=(_,e)=>{
            if(!embedded && (e.KeyCode==Keys.F11 || e.KeyCode==Keys.Escape && fullscreen))
            {Full();e.SuppressKeyPress=true;return;}
            wand.HandleKey(e);
        };
        controls.Controls.AddRange([gear,clock,end,status]);Controls.AddRange([viewport,timeline,controls]);
        var metrics=new Label{AutoSize=true,UseMnemonic=false,Visible=telemetry!=null,AccessibleName=I18n.Get("Transmission diagnosis", "40e7b923fc34"),
            Padding=new Padding(4,8,4,4)};
        controls.Controls.Add(metrics);
        var reportNotice=new Label{AutoSize=true,UseMnemonic=false,Visible=false,
            AccessibleName=I18n.Get("State of playback progress on the media server", "a1285f5cba28"),Padding=new Padding(4,8,4,4)};
        controls.Controls.Add(reportNotice);
        var lyricLine=new Label{Dock=DockStyle.Bottom,AutoSize=true,MaximumSize=new Size(720,0),Padding=new Padding(8),
            TextAlign=ContentAlignment.MiddleCenter,UseMnemonic=false,Visible=false,AccessibleName=I18n.Get("Current song line", "857ce61985ef")};
        var lyricChoice=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=155,AccessibleName="Liedtextsprache"};
        if(lyrics is {Length:>0})
        {
            lyricChoice.Items.Add(I18n.Get("Lyrics from", "2bb3184d0d3d"));
            foreach(var track in lyrics)lyricChoice.Items.Add(track.Language+(track.Synchronized?(" " + I18n.Get("· synchronous", "503f3e972c94")):" · Text"));
            lyricChoice.SelectedIndex=1;controls.Controls.Add(lyricChoice);
            Controls.Add(lyricLine);lyricLine.BringToFront();
        }
        lyricChoice.SelectedIndexChanged+=(_,_)=>{lyricLine.Visible=lyricChoice.SelectedIndex>0;};
        void RenderLyric(long position)
        {
            if(lyrics==null||lyricChoice.SelectedIndex<=0||lyricChoice.SelectedIndex>lyrics.Length){lyricLine.Visible=false;return;}
            var track=lyrics[lyricChoice.SelectedIndex-1];
            lyricLine.Visible=true;
            if(track.Synchronized)
                lyricLine.Text=track.Lines.LastOrDefault(line=>line.StartMs is long start&&start+track.OffsetMs<=position)?.Text??"";
            else lyricLine.Text=string.Join(Environment.NewLine,track.Lines.Take(4).Select(line=>line.Text));
        }
        bool paused=false;
        bool adjusted=false;
        bool initialSeekPending=initialPositionMs>0;
        int sourceOffsetMs=0,relativeInitialMs=initialPositionMs;
        long initialSeekDeadline=0;
        bool preparing=false;
        var lifetime=new CancellationTokenSource();
        BroadcastSink? output=null;
        Task? producer=null;
        BroadcastAudioDecision? audioDecision=null;
        mute.Click+=(_,_)=>{
            if(!audioConfirmed||player is not {Ready:true} current)return;
            try
            {
                SetAudioMuted(!current.Silent);
                if(!desiredMuted)AudioEnabled?.Invoke();
            }
            catch(IOException){}
        };
        timeline.Scroll+=(_,_)=>{
            if(player is not {Ready:true,CanSeek:true} current)return;
            current.Move((int)((long)current.Duration*timeline.Value/timeline.Maximum),!paused);
        };
        pause.Click+=(_,_)=>{
            if(player is not {Ready:true})return;
            try{if(paused)player.Resume();else player.Pause();paused=!paused;pause.Text=paused?I18n.Get("Next", "1e14bdf34c3b"):"Pause";}
            catch(IOException){Close();}
        };
        Shown+=async (_,_)=>{
            try
            {
                TheaterPlayer opened;
                if(stream==null)opened=new TheaterPlayer(surface.Handle,path);
                else
                {
                    status.Text=I18n.Get("Protected playback is being prepared …", "b10575a867fb");
                    output=new BroadcastSink(lowLatency);
                    var sink=output;
                    var token=lifetime.Token;
                    producer=Task.Run(()=>stream(sink,token),token);
                    preparing=true;
                    if(telemetry!=null)timer.Start();
                    bool split=await sink.Tracks.Task.WaitAsync(TimeSpan.FromSeconds(Math.Clamp(startupSeconds,10,240)),token);
                    if(IsDisposed || token.IsCancellationRequested || LocalSessionGuard.Covered)return;
                    sourceOffsetMs=sink.PresentationOffsetMs;
                    relativeInitialMs=Math.Max(0,initialPositionMs-sourceOffsetMs);initialSeekPending=relativeInitialMs>0;
                    if(broadcastVersion!=null)TheaterPlayer.PrepareBroadcastCaptions(sink,broadcastCaption);
                    opened=new TheaterPlayer(surface.Handle,null,sink,split);
                    if(broadcastVersion!=null)audioDecision=new(broadcastVersion,broadcastPolicy??TvPolicy.Default,strictAudio,split,sink);
                }
                preparing=false;player=opened;timeline.Visible=opened.CanSeek;
                initialSeekDeadline=Environment.TickCount64+10000;
                opened.Silent=desiredMuted||!audioConfirmed||initialSeekPending;
                opened.Volume=volume;
                wand.Bind(opened);opened.Move(0,true);timer.Start();status.Text="";
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                preparing=false;if(!IsDisposed)timer.Stop();
                if(!IsDisposed)
                {
                    status.Text=I18n.Get("Playback not available. Select or download other versions.", "fcf8ad9e6b37");
                    if(telemetry!=null)
                    {
                        try{metrics.Text=telemetry();}
                        catch(Exception failure)when(failure is not OutOfMemoryException){}
                    }
                    pause.Enabled=false;
                }
                if(!lifetime.IsCancellationRequested)lifetime.Cancel();
                output?.Dispose();
            }
        };
        timer.Tick+=(_,_)=>{
            if(LocalSessionGuard.Covered){Close();return;}
            if(player==null)
            {
                if(!preparing){timer.Stop();return;}
                if(telemetry!=null)
                {
                    try{metrics.Text=telemetry();}
                    catch(Exception failure)when(failure is not OutOfMemoryException){}
                }
                return;
            }
            try
            {
                if(producer?.IsFaulted==true)
                {
                    _=producer.Exception;
                    timer.Stop();player.Dispose();player=null;wand.Bind(null);
                    pause.Enabled=false;status.Text=I18n.Get("Interrupted playback. Select or download other versions.", "4f7d011e5abf");
                    return;
                }
                player.Pump();
                if(telemetry!=null)metrics.Text=telemetry();
                if(player.Stopped)
                {
                    ReachedEnd=true;
                    var last=output?.LastPlayback;
                    bool completed=!player.Error&&(last==null||last.DurationMs<=0||last.PositionMs>=Math.Max(0,last.DurationMs-3500));
                    output?.PlaybackEnded(completed);
                    Close();return;
                }
                if(player.Ready)
                {
                    if(initialSeekPending)
                    {
                        if(player.CanSeek&&player.Duration<=0&&Environment.TickCount64<initialSeekDeadline)return;
                        initialSeekPending=false;
                        if(player.CanSeek&&player.Duration>0)player.Move(Math.Clamp(relativeInitialMs,0,Math.Max(0,player.Duration-1)),!paused);
                        else status.Text=I18n.Get("This source does not support jumping to the stored position.", "d264b1ffa6d7");
                        player.Silent=desiredMuted||!audioConfirmed;
                    }
                    if(!audioConfirmed&&audioDecision!=null)
                    {
                        var decision=audioDecision.Update(player);
                        if(decision==BroadcastAudioState.Rejected)
                        {
                            lifetime.Cancel();output?.Dispose();
                            timer.Stop();player.Dispose();player=null;wand.Bind(null);
                            pause.Enabled=false;mute.Enabled=false;status.Text=I18n.Get("No suitable soundtrack available.", "c46f56d56a48");
                            return;
                        }
                        if(decision==BroadcastAudioState.Accepted)
                        {
                            player.RestoreBroadcastCaptions(broadcastCaption,broadcastPolicy??TvPolicy.Default);
                            audioConfirmed=true;player.Silent=desiredMuted;mute.Enabled=true;
                            if(!desiredMuted)AudioEnabled?.Invoke();
                        }
                    }
                    if(remoteCommands!=null)
                    {
                        foreach(var command in remoteCommands())
                        {
                            switch(command.Action)
                            {
                                case "pause":if(!paused){player.Pause();paused=true;}break;
                                case "play":if(paused){player.Resume();paused=false;}break;
                                case "seek" when player.CanSeek:
                                    player.Move((int)Math.Clamp(command.Value,0,player.Duration),!paused);break;
                                case "volume":player.Volume=(int)Math.Clamp(command.Value,0,100);break;
                                case "mute":SetAudioMuted(command.Value!=0);break;
                            }
                        }
                        pause.Text=paused?I18n.Get("Next", "1e14bdf34c3b"):"Pause";
                    }
                    var feedback=new MediaReceiverFeedback((long)player.Position+sourceOffsetMs,player.Duration>0?(long)player.Duration+sourceOffsetMs:0,
                        paused,player.Volume,player.Silent,player.CanSeek);
                    output?.PlaybackFeedback(feedback);
                    string report=output?.PlaybackReportStatus??"";
                    if(reportNotice.Text!=report){reportNotice.Text=report;reportNotice.Visible=report.Length>0;}
                    remoteFeedback?.Invoke(feedback);
                    if(lyrics is {Length:>0})RenderLyric(feedback.PositionMs);
                    if(!adjusted)
                    {
                        adjusted=true;
                        if(audioMs!=0 || captionMs!=0)player.SetTiming(audioMs,captionMs);
                    }
                    wand.RefreshFrame();
                    if(timeline.Visible && player.CanSeek&&player.Duration>0)
                    {
                        timeline.Value=(int)Math.Clamp((long)player.Position*timeline.Maximum/player.Duration,0,timeline.Maximum);
                    }
                    if(timeline.Visible)
                        clock.Text=TimeSpan.FromMilliseconds(Math.Max(0,feedback.PositionMs)).ToString(@"hh\:mm\:ss")+
                            (feedback.DurationMs>0?" / "+TimeSpan.FromMilliseconds(feedback.DurationMs).ToString(@"hh\:mm\:ss"):"");
                }
            }
            catch(IOException){Close();}
        };
        FormClosed+=(_,_)=>{
            timer.Stop();timer.Dispose();output?.PlaybackEnded();lifetime.Cancel();output?.Dispose();player?.Dispose();
            if(producer==null)lifetime.Dispose();
            else _=producer.ContinueWith(task=>{_=task.Exception;lifetime.Dispose();},CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        };
    }
    internal void SetAudioMuted(bool muted)
    {
        desiredMuted=muted;
        if(player is {Ready:true} current)current.Silent=muted||!audioConfirmed;
        if(muteButton!=null && !muteButton.IsDisposed)muteButton.Text=muted?"Ton an":I18n.Get("Clay of clay", "53b5658e3ccd");
    }
    internal void AddToolButton(string caption,string accessibleName,Action open)
    {
        var button=MainWindow.Button(caption);button.AccessibleName=accessibleName;
        button.Click+=(_,_)=>open();controls.Controls.Add(button);
    }
}
