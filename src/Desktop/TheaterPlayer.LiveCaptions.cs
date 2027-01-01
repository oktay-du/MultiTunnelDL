using System.Runtime.InteropServices;
using MultiTunnelDL.Core;

internal sealed record BroadcastCaptionChoice(string Kind,string? Name=null,string? Language=null,
    bool HearingImpaired=false,int? SourcePid=null);

internal sealed partial class TheaterPlayer
{
    private LiveCaptionOverlay? captionOverlay;
    private LiveCaptionImageOverlay? captionImageOverlay;
    private System.Windows.Forms.Timer? liveCaptionTimer;
    private TheaterCaptionStyle liveCaptionStyle=new();
    private long liveCaptionTimeOffset;
    private int liveCaptionLastRaw=-1;
    private long lastCaptionReset=-1;
    internal BroadcastCaptionStatus? LiveCaptionStatus=>live?.Captions.Status;
    internal BroadcastCaptionChoice? ManualBroadcastCaptionChoice{get;private set;}

    internal static void PrepareBroadcastCaptions(BroadcastSink sink,BroadcastCaptionChoice? choice)
    {
        if(choice==null)return;
        if(choice.Kind!="live"){sink.Captions.Restore(0);return;}
        var tracks=sink.Captions.Status.Tracks;
        string code=TvLibrary.Code(choice.Language);
        var selected=tracks.FirstOrDefault(track=>track.Name==choice.Name&&TvLibrary.Code(track.Language)==code)??
            tracks.Where(track=>code!=""&&TvLibrary.Code(track.Language)==code)
                .OrderBy(track=>choice.HearingImpaired&&!track.HearingImpaired).FirstOrDefault();
        sink.Captions.Restore(selected?.Id??0);
    }

    private sealed record EmbeddedCaption(int Id,string Name,string Language,bool HearingImpaired,bool Forced,int? SourcePid);
    private EmbeddedCaption[] EmbeddedBroadcastCaptions()
    {
        int count=(int)Math.Clamp(Number("track-list/count"),0,128);
        var tracks=new List<EmbeddedCaption>();
        for(int index=0;index<count;index++)
        {
            string prefix="track-list/"+index+"/";
            if(Value(prefix+"type")!="sub"||!LiveTrackAllowed(prefix,"sub")||TrackNumber(prefix+"id") is not int id)continue;
            string name=TvLibrary.Title(Value(prefix+"title"),100),language=TvLibrary.Code(Value(prefix+"lang"));
            bool hearing=Flag(prefix+"hearing-impaired");
            int? pid=TrackNumber(prefix+"src-id");
            if(pid is int sourcePid&&liveProgrammeTables.FirstOrDefault(program=>program.Number==liveProgrammeScope)?.Tracks
                .FirstOrDefault(track=>track.Pid==sourcePid&&track.Kind=="subtitle") is {} described)
            {
                var languages=described.Subtitles.Select(page=>page.Language).Concat(described.Languages.Select(item=>item.Code))
                    .Where(code=>code!="").Distinct(StringComparer.Ordinal).ToArray();
                if(language==""&&languages.Length==1)language=languages[0];
                hearing|=language!=""&&(described.Subtitles.Any(page=>page.Language==language&&page.HearingImpaired)||
                    described.Languages.Any(item=>item.Code==language&&item.HearingImpaired));
            }
            tracks.Add(new(id,name==""?(I18n.Get("Subtitles", "7618f19c5dfa") + " ")+id:name,language,hearing,Flag(prefix+"forced"),pid));
        }
        return tracks.ToArray();
    }

    internal void RestoreBroadcastCaptions(BroadcastCaptionChoice? choice,TvPolicy policy)
    {
        if(live==null)return;
        if(choice?.Kind=="off")
        {
            live.Captions.Restore(0);Apply("sid","no");return;
        }
        if(live.Captions.Status.Selected!=0&&choice?.Kind!="embedded")
        {Apply("sid","no");return;}
        var tracks=EmbeddedBroadcastCaptions();
        EmbeddedCaption? selected;
        if(choice!=null)
        {
            string code=TvLibrary.Code(choice.Language);
            var matching=tracks.Where(track=>code!=""&&track.Language==code||
                code==""&&choice.Name!=null&&track.Name==choice.Name).ToArray();
            selected=matching.OrderBy(track=>track.Name!=choice.Name)
                .ThenBy(track=>choice.HearingImpaired&&!track.HearingImpaired)
                .ThenBy(track=>choice.SourcePid!=null&&track.SourcePid!=choice.SourcePid).FirstOrDefault();
            if(selected==null&&code!="")
            {
                var alternative=live.Captions.Status.Tracks.Where(track=>TvLibrary.Code(track.Language)==code)
                    .OrderBy(track=>choice.HearingImpaired&&!track.HearingImpaired).FirstOrDefault();
                if(alternative!=null){live.Captions.Restore(alternative.Id);Apply("sid","no");return;}
            }
        }
        else
        {
            var preferred=policy.SubtitleLanguages??policy.Languages;
            selected=tracks.Where(track=>preferred.Contains(track.Language))
                .OrderBy(track=>policy.SubtitleRank(track.Language))
                .ThenBy(track=>policy.PreferHearingImpairedCaptions&&!track.HearingImpaired)
                .ThenByDescending(track=>track.Forced).FirstOrDefault();
        }
        live.Captions.Restore(0);
        if(selected==null)Apply("sid","no");
        else Apply("sid",selected.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    internal BroadcastCaptionChoice? CurrentBroadcastCaptionChoice()
    {
        if(live==null)return null;
        if(ManualBroadcastCaptionChoice!=null)return ManualBroadcastCaptionChoice;
        var captions=live.Captions.Status;
        var selected=captions.Tracks.FirstOrDefault(track=>track.Id==captions.Selected);
        if(selected!=null)return new("live",selected.Name,selected.Language,selected.HearingImpaired);
        int id=(int)Number("sid");
        var track=EmbeddedBroadcastCaptions().FirstOrDefault(item=>item.Id==id);
        return track==null?new("off"):new("embedded",track.Name,track.Language,track.HearingImpaired,track.SourcePid);
    }

    private void InitializeLiveCaptions()
    {
        if(live==null || live.Captions.Status.Tracks.Length==0 ||
            Control.FromHandle(videoParent) is not {} host || host.InvokeRequired)return;
        captionOverlay=new(host);captionImageOverlay=new(host);
        if(live.Captions.Status.Selected!=0)set(handle,"sid","no");
        liveCaptionTimer=new(){Interval=50};
        liveCaptionTimer.Tick+=(_,_)=>{
            try{RefreshLiveCaption();}
            catch(Exception error) when(error is IOException or InvalidOperationException or ArgumentException or FormatException or ExternalException)
            {captionOverlay?.Hide();captionImageOverlay?.Hide();}
        };
        liveCaptionTimer.Start();
    }
    private void RefreshLiveCaption()
    {
        if(captionOverlay==null || live==null)return;
        if(handle==0 || !Ready || LocalSessionGuard.Covered || !HasVideo)
        {captionOverlay.Hide();captionImageOverlay?.Hide();return;}
        int position=Position;
        if(!Flag("pause") && !Flag("paused-for-cache") && rtx?.PresentedTime is double shown &&
            double.IsFinite(shown) && Math.Abs(shown*1000-position)<2000)
            position=(int)Math.Clamp(shown*1000,0,int.MaxValue);
        else if(!Flag("pause") && RtxBound)
            position=Math.Max(0,position-correction);
        if(!live.CanSeek && liveCaptionLastRaw>=0 && position<liveCaptionLastRaw-2000)
        {
            var reset=live.Captions.ConfirmedReset(liveCaptionTimeOffset+liveCaptionLastRaw,lastCaptionReset);
            if(reset==null){captionOverlay.Hide();captionImageOverlay?.Hide();return;}
            liveCaptionTimeOffset=reset.Value-position;lastCaptionReset=reset.Value;
        }
        liveCaptionLastRaw=position;
        long at=liveCaptionTimeOffset+position;
        var images=live.Captions.ImagesAt(at,CaptionMs);
        var textCues=live.Captions.TextCuesAt(at,CaptionMs);
        bool authored=!liveCaptionStyle.Enabled&&textCues.Any(cue=>cue.Layout!=null);
        var graphics=authored?images.Concat(textCues).ToArray():images;
        if(graphics.Length==0)captionImageOverlay?.Hide();else captionImageOverlay?.ShowCues(graphics,Resolution);
        if(authored){captionOverlay.Hide();return;}
        string text=string.Join(Environment.NewLine,textCues.Select(cue=>cue.Text).Distinct(StringComparer.Ordinal));
        if(text.Length>1000)text=text[..997]+"…";
        if(text.Length==0){captionOverlay.Hide();return;}
        captionOverlay.ShowCaption(text,Resolution,liveCaptionStyle);
    }
    private void SelectLiveCaption(int id)
    {
        if(live==null)return;
        if(id!=0)Apply("sid","no");
        live.Captions.Select(id);
        var track=live.Captions.Status.Tracks.FirstOrDefault(item=>item.Id==id);
        ManualBroadcastCaptionChoice=track==null?new("off"):new("live",track.Name,track.Language,track.HearingImpaired);
        RefreshLiveCaption();
    }
    private void SelectEmbeddedCaption(int id)
    {
        if(live!=null)
        {
            var track=EmbeddedBroadcastCaptions().FirstOrDefault(item=>item.Id==id)
                ??throw new FormatException(I18n.Get("The subtitle track is not available.", "422e1eaa2ca1"));
            live.Captions.Restore(0);
            ManualBroadcastCaptionChoice=new("embedded",track.Name,track.Language,track.HearingImpaired,track.SourcePid);
        }
        Apply("sid",id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        RefreshLiveCaption();
    }
    private void DisposeLiveCaptions()
    {
        liveCaptionTimer?.Stop();liveCaptionTimer?.Dispose();liveCaptionTimer=null;
        captionOverlay?.Dispose();captionOverlay=null;captionImageOverlay?.Dispose();captionImageOverlay=null;
        liveCaptionTimeOffset=0;liveCaptionLastRaw=-1;lastCaptionReset=-1;
    }
    private static string LiveCaptionMessage(string state)=>Hls.CaptionStatusText(state);

    // A small independent text surface stays above both the native player
    // window and the optional DX12 output. It follows presented media time,
    // so image enhancement never has to interpolate or upscale the text.
    private sealed class LiveCaptionOverlay : Label
    {
        [DllImport("user32.dll")]private static extern bool SetWindowPos(nint window,nint after,int x,int y,int cx,int cy,uint flags);
        private readonly Control host;
        private Font? captionFont;
        private string lastFont="";
        private int lastPixels;
        private string lastText="";
        private Rectangle lastArea;
        private TheaterCaptionStyle? lastStyle;
        internal LiveCaptionOverlay(Control parent)
        {
            host=parent;
            UseMnemonic=false;AutoSize=false;AutoEllipsis=false;
            TextAlign=ContentAlignment.MiddleCenter;
            AccessibleName=I18n.Get("Live subtitles", "515175212080");AccessibleRole=AccessibleRole.StaticText;
            TabStop=false;SetStyle(ControlStyles.Selectable,false);
            Padding=new Padding(8,3,8,3);
            BackColor=Color.Black;ForeColor=Color.White;Visible=false;
            host.Controls.Add(this);
        }
        internal void ShowCaption(string text,(int Width,int Height) resolution,TheaterCaptionStyle settings)
        {
            if(IsDisposed || host.IsDisposed || !host.IsHandleCreated || host.ClientSize.Width<24 || host.ClientSize.Height<24)return;
            var area=host.ClientRectangle;
            if(resolution.Width>0 && resolution.Height>0)
            {
                double scale=Math.Min(area.Width/(double)resolution.Width,area.Height/(double)resolution.Height);
                int width=Math.Max(1,(int)(resolution.Width*scale)),height=Math.Max(1,(int)(resolution.Height*scale));
                area=new((area.Width-width)/2,(area.Height-height)/2,width,height);
            }
            var style=settings.Enabled?settings:new TheaterCaptionStyle();
            if(lastText!=text || lastArea!=area || lastStyle!=style || !Visible)
            {
                int pixels=Math.Clamp((int)Math.Round(style.Size*area.Height/720d),12,96);
                if(captionFont==null || lastPixels!=pixels || lastFont!=style.Font)
                {
                    var next=new Font(style.Font,pixels,FontStyle.Regular,GraphicsUnit.Pixel);
                    Font=next;captionFont?.Dispose();captionFont=next;lastFont=style.Font;lastPixels=pixels;
                }
                ForeColor=style.Contrast=="yellow"?Color.Yellow:Color.White;
                BackColor=Color.Black;
                int allowed=Math.Max(20,area.Width-20);
                var measured=TextRenderer.MeasureText(text,Font,new Size(allowed-16,int.MaxValue),
                    TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix);
                int width=Math.Min(allowed,measured.Width+16);
                int height=Math.Min(Math.Max(20,area.Height/2),measured.Height+8);
                int x=area.Left+(area.Width-width)/2;
                int y=area.Top+(int)Math.Round(Math.Max(0,area.Height-height)*Math.Clamp(style.Position,0,100)/100d);
                Bounds=new(x,y,width,height);Text=text;
                AccessibleDescription=text;
                lastText=text;lastArea=area;lastStyle=style;
            }
            Visible=true;
            if(IsHandleCreated)SetWindowPos(Handle,0,0,0,0,0,0x13); // no activate, preserve bounds
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing)captionFont?.Dispose();
            base.Dispose(disposing);
        }
    }
}
