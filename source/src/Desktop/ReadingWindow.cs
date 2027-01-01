internal sealed class ReadingWindow : Form
{
    private readonly TextBox text;
    private readonly Button zoom=new(){Name="readingZoom",AutoSize=true,Text="A+",TabIndex=1,
        AccessibleName=I18n.Get("Enlarge or reset text", "e75b6ac92497"),AccessibleDescription=I18n.Get("Ctrl and plus or minus only change this text. ctrl and 0 resizes it.", "29f24933cd2b")};
    private Font? custom;
    private int level;
    private static readonly float[] factors=[1f,1.25f,1.5f,2f];
    internal ReadingWindow(string message)
    {
        ServicesWindow.Style(this,I18n.Get("Read message", "8789fc6db361"),new Size(640,380));
        FormBorderStyle=FormBorderStyle.Sizable;
        MinimumSize=new Size(315,245);
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=2,Padding=new Padding(12)};
        root.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        text=new TextBox{HideSelection=false,Multiline=true,ReadOnly=true,Text=message,WordWrap=true,
            Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical,TabIndex=0,
            AccessibleDescription=I18n.Get("Unchanged text from the time of opening. Ctrl+A marks everything, Esc closes the window.", "e3917966363b")};
        DesktopAccess.Identify(text,"readingText",I18n.Get("Current reporting", "b869a8e22f22"));
        var close=new Button{Text=I18n.Get("Close", "b808f6e97075"),AutoSize=true,Name="readingClose",TabIndex=1,DialogResult=DialogResult.Cancel};
        root.Controls.Add(text,0,0);
        var buttons=new FlowLayoutPanel{AutoSize=true,TabIndex=1,Dock=DockStyle.Fill};
        var speak=new Button{Name="readingSpeak",Text=I18n.Get("Reading out …", "e150a5786c10"),AutoSize=true,TabIndex=2,
            Enabled=!MultiTunnelDL.Core.AiPreferences.Load().LocalDisabled,
            AccessibleDescription=I18n.Get("Opens the local voice output for the marker or all text, start only after confirmation.", "aedc77b8536e")};
        speak.Click+=(_,_)=>{
            string selected=text.SelectionLength==0?text.Text:text.SelectedText;
            using var speech=new SpeechWindow(selected);
            WindowsImageOptions.ShowChild(this,speech);
        };
        close.TabIndex=3;
        foreach(var button in new[]{zoom,speak,close})button.AutoSizeMode=AutoSizeMode.GrowAndShrink;
        buttons.Controls.AddRange([zoom,speak,close]);
        root.Controls.Add(buttons,0,1);
        zoom.Click+=(_,_)=>ScaleText((level+1)%factors.Length);
        KeyDown+=(_,e)=>{
            int target=e.KeyData switch {
                (Keys.Control|Keys.Add) or (Keys.Control|Keys.Oemplus)=>Math.Min(level+1,factors.Length-1),
                (Keys.Control|Keys.Subtract) or (Keys.Control|Keys.OemMinus)=>Math.Max(0,level-1),
                (Keys.Control|Keys.D0) or (Keys.Control|Keys.NumPad0)=>0,
                _=>-1
            };
            if(target>=0){e.SuppressKeyPress=true;ScaleText(target);}
        };
        Controls.Add(root);
        CancelButton=close;
        // No horizontal viewport for a text-only dialog. Word wrap follows the real client width
        // even when the user reads at 200 percent on a narrow display.
        // A vertical scroll area leaves space for the text when buttons wrap at high zoom.
        DesktopAccess.AdaptiveDialog(this,root,()=>{
            int width=Math.Max(140,ClientSize.Width-root.Padding.Horizontal-2*SystemInformation.VerticalScrollBarWidth);
            int bar=buttons.GetPreferredSize(new Size(width,0)).Height;
            float factor=DesktopAppearance.Current.TextPercent/100f;
            return new Size(0,(int)Math.Ceiling((bar+root.Padding.Vertical+Font.Height*4+20)/factor));
        },text,buttons);
        Shown+=(_,_)=>{text.Focus();text.Select(0,0);};
    }
    private void ScaleText(int index)
    {
        int start=text.SelectionStart,length=text.SelectionLength;
        level=index;
        var old=custom;
        custom=level==0?null:new Font(Font.FontFamily,Font.SizeInPoints*factors[level],Font.Style);
        text.Font=custom??Font;
        old?.Dispose();
        text.Select(start,length);
        text.ScrollToCaret();
        zoom.Text=level==factors.Length-1?"1×":"A+";
        zoom.AccessibleName=$"{I18n.Get("Text size in the reading window", "4efebaf2969f")} {factors[level]:P0} · "+(level==factors.Length-1?I18n.Get("Reset", "3bd1943c7994"):I18n.Get("Increase in size", "047616b9edc8"));
    }
    protected override void Dispose(bool disposing){
        if(disposing){custom?.Dispose();custom=null;}
        base.Dispose(disposing);
    }
}
