using MultiTunnelDL.Core;

internal sealed class TranscriptWindow:Form
{
    private const int PageSize=100;
    private readonly TextBox search=new(){Dock=DockStyle.Fill,MaxLength=160,TabIndex=0,PlaceholderText=I18n.Get("Search for subtitles or song lyrics", "b3867b7587c7")};
    private readonly ListBox lines=new(){Dock=DockStyle.Fill,HorizontalScrollbar=true,IntegralHeight=false,TabIndex=2};
    private readonly TextBox reading=new(){Dock=DockStyle.Fill,ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,WordWrap=true,TabIndex=3};
    private readonly Button find=new(){AutoSize=true,Text=I18n.Get("&Search", "16a082b046ac"),TabIndex=0};
    private readonly Button ask=new(){AutoSize=true,Text=I18n.Get("&Question about the text", "7db88fed2785"),TabIndex=1};
    private readonly Button previous=new(){AutoSize=true,Text=I18n.Get("Previous page", "e626e7985513"),TabIndex=2};
    private readonly Button next=new(){AutoSize=true,Text=I18n.Get("Next page", "85cd976e06fc"),TabIndex=3};
    private readonly Button jump=new(){AutoSize=true,Text=I18n.Get("&To the time mark", "9b2f5a10e7c0"),TabIndex=0,Enabled=false};
    private readonly Label status=new(){AutoSize=true,MaximumSize=new Size(680,0),UseMnemonic=false};
    private readonly MediaTimeline? first,second;
    private readonly int delay,duration;
    private TranscriptHit[] hits=[];
    private int start;
    private CancellationTokenSource? pending;
    internal long? ChosenMs{get;private set;}
    internal TranscriptWindow():this(null,null,0,0,1){}
    internal TranscriptWindow(MediaTimeline? first,MediaTimeline? second,int delay,int current,int duration)
    {
        this.first=first;this.second=second;this.delay=delay;this.duration=duration;
        ServicesWindow.Style(this,I18n.Get("Searching text tracks", "bb8e00a60335"),new Size(765,610));
        FormBorderStyle=FormBorderStyle.Sizable;MinimumSize=new Size(410,335);
        var root=new TableLayoutPanel{ColumnCount=1,RowCount=6,Dock=DockStyle.Fill,Padding=new Padding(14)};
        Controls.Add(root);
        for(int i=0;i<6;i++)root.RowStyles.Add(new RowStyle(i==2 || i==3?SizeType.Percent:SizeType.AutoSize,i==2?60:40));
        DesktopAccess.Identify(search,"transcriptSearch",I18n.Get("Search for text in both tracks", "f38d17d16e60"));
        DesktopAccess.Identify(lines,"transcriptHits",I18n.Get("Time stamps and lines of text", "266ba733283c"));
        DesktopAccess.Identify(reading,"transcriptText",I18n.Get("Complete section", "31bb91ede322"));
        DesktopAccess.Identify(find,"transcriptFind",I18n.Get("Search", "dd097e77dd73"));
        DesktopAccess.Identify(ask,"transcriptAsk",I18n.Get("Question on text", "f98837cfc277"));
        DesktopAccess.Identify(previous,"transcriptPrevious",I18n.Get("Previous page", "e626e7985513"));
        DesktopAccess.Identify(next,"transcriptNext",I18n.Get("Next page", "85cd976e06fc"));
        DesktopAccess.Identify(jump,"transcriptJump",I18n.Get("To the time stamp", "ad756bdfe01b"));
        ask.AccessibleDescription=I18n.Get("The local evaluation shows up to three matching original passages from both text tracks.", "5501dac0b9c2");
        DesktopAccess.Status(status,"transcriptStatus",I18n.Get("Text search in the player", "b7ae5b500a77"));
        var bar=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,TabIndex=1};
        var end=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,TabIndex=4};
        var close=new Button{Text=I18n.Get("Close", "b808f6e97075"),AutoSize=true,DialogResult=DialogResult.Cancel,TabIndex=1};
        bar.Controls.AddRange([find,ask,previous,next]);end.Controls.AddRange([jump,close]);
        root.Controls.Add(search,0,0);root.Controls.Add(bar,0,1);root.Controls.Add(lines,0,2);
        root.Controls.Add(reading,0,3);root.Controls.Add(status,0,4);root.Controls.Add(end,0,5);
        CancelButton=close;
        DesktopAccess.Dialog(this,root,new Size(710,520),search,bar,lines,reading,end);
        search.TextChanged+=(_,_)=>{
            pending?.Cancel();
            hits=[];Page(0);
            status.Text=I18n.Get("The blank search field shows all time stamps.", "e3e2a59d5b39");
        };
        find.Click+=async (_,_)=>await Filter(false);
        ask.Click+=async (_,_)=>await Filter(true);
        search.KeyDown+=(_,e)=>{if(e.KeyData==Keys.Enter){e.SuppressKeyPress=true;find.PerformClick();}};
        lines.SelectedIndexChanged+=(_,_)=>SelectLine();
        previous.Click+=(_,_)=>Page(start-PageSize);
        next.Click+=(_,_)=>Page(start+PageSize);
        lines.KeyDown+=(_,e)=>{if(e.KeyData==Keys.Enter){e.SuppressKeyPress=true;reading.Focus();}};
        jump.Click+=(_,_)=>{
            if(lines.SelectedIndex<0 || !jump.Enabled)return;
            ChosenMs=Math.Max(hits[start+lines.SelectedIndex].StartMs,0);
            DialogResult=DialogResult.OK;
        };
        KeyDown+=(_,e)=>{if(e.KeyData==(Keys.Control|Keys.F)){e.SuppressKeyPress=true;search.Focus();search.SelectAll();}};
        FormClosing+=(_,_)=>pending?.Cancel();
        ask.Enabled=!AiPreferences.Load().LocalDisabled;
        hits=MediaTranscript.Find(first,second,delay,"",false,default);
        int active=Array.FindLastIndex(hits,h=>h.StartMs<=current);
        Page(Math.Max(0,active));
        Shown+=(_,_)=>search.Focus();
    }

    internal bool ReadSelected()=>lines.SelectedIndex>=0 && reading.Focus();

    private async Task Filter(bool question)
    {
        pending?.Cancel();
        using var source=pending=new CancellationTokenSource();
        string term=search.Text;
        hits=[];Page(0);status.Text=I18n.Get("Text traces are searched …", "49b52369c732");
        try{
            var result=await Task.Run(()=>MediaTranscript.Find(first,second,delay,term,question,source.Token),source.Token);
            source.Token.ThrowIfCancellationRequested();
            if(IsDisposed)return;
            if(question)AiPreferences.RequireLocal();
            hits=result;Page(0);
            if(hits.Length>0)lines.Focus();
        }
        catch(OperationCanceledException){}
        catch(Exception e){
            if(!IsDisposed && pending==source)status.Text=e is FormatException?e.Message:I18n.Get("Text traces are not readable.", "df88e643feae");
        }
        finally{
            if(pending==source){
                pending=null;
                if(!IsDisposed)ask.Enabled=!AiPreferences.Load().LocalDisabled;
            }
        }
    }

    private string Body(TranscriptHit hit)=>(hit.Track==1?first:second)!.Lines[hit.Cue-1].Text;
    private static string Stamp(long ms)
    {
        long t=Math.Abs(ms);
        return (ms<0?"−":"")+$"{t/3600000:00}:{t/60000%60:00}:{t/1000%60:00}.{t%1000:000}";
    }
    private void Page(int index)
    {
        start=index/PageSize*PageSize;
        lines.BeginUpdate();
        try{
            lines.Items.Clear();
            foreach(var hit in hits.Skip(start).Take(PageSize)){
                string value=Body(hit);
                if(value.Length>120)value=value[..120]+" …";
                lines.Items.Add($"{Stamp(hit.StartMs)} · Spur {hit.Track} · {value.ReplaceLineEndings(" ")}");
            }
        }finally{lines.EndUpdate();}
        previous.Enabled=start>0;next.Enabled=start+PageSize<hits.Length;
        if(lines.Items.Count>0)lines.SelectedIndex=index-start;
        else{jump.Enabled=false;reading.Clear();status.Text=I18n.Get("Not a suitable line.", "2922a0d0608c");}
    }
    private void SelectLine()
    {
        if(lines.SelectedIndex<0)return;
        int index=start+lines.SelectedIndex;
        var hit=hits[index];
        reading.Text=Body(hit).ReplaceLineEndings();
        reading.Select(0,0);reading.ScrollToCaret();
        jump.Enabled=hit.EndMs>0 && hit.StartMs<duration;
        string hint=jump.Enabled?I18n.Get("Jumps to the time stamp without playback start.", "362175f2676e"):I18n.Get("Outside of playtime. Reading is possible.", "0809603f1bd5");
        status.Text=$"{index+1} von {hits.Length} · Spur {hit.Track} · {Stamp(hit.StartMs)} bis {Stamp(hit.EndMs)} · {hint}";
    }
}
