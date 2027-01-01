using MultiTunnelDL.Core;

// Opening this window only lists installed voices. The first audible action always
// requires a separate Start. Nothing here changes the Windows voice or volume.
internal sealed class SpeechWindow : Form
{
    private readonly TextBox preview=new(){Name="speechText",AccessibleName=I18n.Get("Text for reading", "9bad301672a9"),ReadOnly=true,
        Multiline=true,ScrollBars=ScrollBars.Vertical,Dock=DockStyle.Fill,TabIndex=0};
    private readonly ComboBox voices=new(){Name="speechVoices",AccessibleName=I18n.Get("Local Windows Voice", "7b42b873946b"),
        DropDownStyle=ComboBoxStyle.DropDownList,Width=270,Enabled=false,TabIndex=0};
    private readonly ComboBox speed=new(){Name="speechSpeed",AccessibleName=I18n.Get("Spratsmpo", "a10b9d88f4b2"),
        DropDownStyle=ComboBoxStyle.DropDownList,Width=122,TabIndex=1};
    private readonly Button play=new(){Name="speechPlay",Text=I18n.Get("Ready to read", "aa20c7e73b46"),AutoSize=true,Enabled=false,TabIndex=0,
        AccessibleDescription=I18n.Get("Read the text displayed with the selected local voice.", "85f66742b392")};
    private readonly Button pause=new(){Name="speechPause",Text="Pause",AutoSize=true,Enabled=false,TabIndex=1};
    private readonly Button stop=new(){Name="speechStop",Text=I18n.Get("Stop", "268829685bf7"),AutoSize=true,Enabled=false,TabIndex=2};
    private readonly Label status=new(){AutoSize=true,UseMnemonic=false,Text=I18n.Get("Local voices are loaded …", "d6c4f3b45d70"),MaximumSize=new Size(480,0)};
    private readonly Button close=new(){Name="speechClose",Text=I18n.Get("Close", "b808f6e97075"),AutoSize=true,TabIndex=3,DialogResult=DialogResult.Cancel};
    private readonly LocalSpeech speaker=new();
    private CancellationTokenSource? active;

    internal SpeechWindow(string text)
    {
        ServicesWindow.Style(this,I18n.Get("Read locally", "eeb18e015361"),new Size(600,430));
        FormBorderStyle=FormBorderStyle.Sizable;
        MinimumSize=new Size(355,265);
        var root=new TableLayoutPanel{ColumnCount=1,RowCount=4,Dock=DockStyle.Fill,Padding=new Padding(12)};
        root.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        for(int i=0;i<3;i++)root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        preview.Text=text;
        speed.Items.AddRange(["75 %","100 %","125 %","150 %"]);
        speed.SelectedIndex=1;
        var options=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,TabIndex=1};
        options.Controls.AddRange([voices,speed]);
        var actions=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,TabIndex=2};
        actions.Controls.AddRange([play,pause,stop,close]);
        DesktopAccess.Status(status,"speechStatus",I18n.Get("Voice output", "bb830909a502"));
        root.Controls.Add(preview,0,0);
        root.Controls.Add(options,0,1);
        root.Controls.Add(status,0,2);
        root.Controls.Add(actions,0,3);
        Controls.Add(root);
        CancelButton=close;
        DesktopAccess.Dialog(this,root,new Size(515,330),preview,options,actions);
        Shown+=async (_,_)=>{
            preview.Focus();preview.Select(0,0);
            if(string.IsNullOrWhiteSpace(text) || text.Length>LocalSpeech.Limit){
                status.Text=I18n.Get("Please select 1 to 32,000 characters in the reading window for reading aloud.", "13c894c3a00a");
                return;
            }
            try{
                var names=await Task.Run(LocalSpeech.Voices);
                if(IsDisposed || Disposing)return;
                AiPreferences.RequireLocal();
                if(names.Length==0){status.Text=I18n.Get("There is no local voice for Windows, and the text remains readable.", "9f413410ce6f");return;}
                voices.Items.AddRange(names);
                int match=Array.FindIndex(names,n=>n.EndsWith(" · "+System.Globalization.CultureInfo.CurrentUICulture.Name,StringComparison.OrdinalIgnoreCase));
                voices.SelectedIndex=Math.Max(0,match);
                voices.Enabled=play.Enabled=true;
                status.Text=$"{text.Length:N0} {I18n.Get("The output starts with “read aloud”.", "5ed599db7fe8")}";
            }catch(Exception ex){Report(ex);}
        };
        play.Click+=async (_,_)=>await Speak();
        pause.Click+=(_,_)=>{
            if(active==null || active.IsCancellationRequested)return;
            speaker.Paused=!speaker.Paused;
            pause.Text=speaker.Paused?I18n.Get("Next", "1e14bdf34c3b"):"Pause";
            status.Text=speaker.Paused?I18n.Get("Reading aloud pauses.", "383433366ced"):I18n.Get("Reading is ongoing.", "abd80bc5d389");
        };
        stop.Click+=(_,_)=>{
            active?.Cancel();
            status.Text=I18n.Get("Reading aloud is finished …", "f3713457bcc9");
        };
        FormClosing+=(_,_)=>active?.Cancel();
    }

    private async Task Speak()
    {
        if(active!=null || voices.SelectedItem is not string voice)return;
        using var op=new CancellationTokenSource();
        active=op;
        int rate=75+25*speed.SelectedIndex;
        string value=preview.Text;
        speaker.Paused=false;
        pause.Enabled=stop.Enabled=true;
        if(play.ContainsFocus)pause.Focus();
        play.Enabled=voices.Enabled=speed.Enabled=false;
        status.Text=I18n.Get("Reading is ongoing.", "abd80bc5d389");
        try{
            await Task.Run(()=>speaker.Read(value,voice,rate,op.Token),op.Token);
            if(!IsDisposed)status.Text=I18n.Get("Reading aloud is complete.", "3786df67ee67");
        }catch(OperationCanceledException){
            if(!IsDisposed)status.Text=I18n.Get("Reading aloud stopped.", "e5415912d4e4");
        }catch(Exception ex){Report(ex);}
        finally{
            active=null;
            if(!IsDisposed && !Disposing){
                speed.Enabled=voices.Enabled=play.Enabled=!AiPreferences.Load().LocalDisabled;
                if(pause.ContainsFocus || stop.ContainsFocus)(play.Enabled?play:close).Focus();
                pause.Enabled=stop.Enabled=false;
                pause.Text="Pause";
            }
        }
    }
    private void Report(Exception ex)
    {
        if(!IsDisposed && !Disposing)status.Text=ex is FormatException or NotSupportedException
            ?ex.Message:I18n.Get("The local voice output is not available, the text remains readable.", "2d0bf8ecdbf0");
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing)active?.Cancel();
        base.Dispose(disposing);
    }
}
