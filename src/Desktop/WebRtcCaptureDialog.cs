using MultiTunnelDL.Core;

internal sealed class WebRtcCaptureDialog:Form
{
    private sealed record Option(WebRtcCaptureDevice? Device)
    {public override string ToString()=>Device?.Name??I18n.Get("None", "8a572015c49b");}
    private readonly ComboBox video=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=440,AccessibleName=I18n.Get("Screen or camera", "87cef7df08bc")};
    private readonly ComboBox audio=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=440,AccessibleName=I18n.Get("Sound recording apparatus", "e45fcff67f61")};
    private readonly CheckBox cursor=new(){Text=I18n.Get("Show mouse cursors in the screen image", "89af55e3fbff"),Checked=true,AutoSize=true};
    internal WebRtcCaptureChoice Choice{get;private set;}=new();
    internal string SourceName{get;private set;}="";
    internal WebRtcCaptureDialog(WebRtcCaptureDevice[] devices,WebRtcCaptureChoice? previous)
    {
        ServicesWindow.Style(this,I18n.Get("Select Live Media Source", "1131aac3d073"),new Size(560,245));
        MinimumSize=new Size(480,245);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=5,Padding=new Padding(12)};
        for(int row=0;row<5;row++)layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        video.Items.Add(new Option(null));audio.Items.Add(new Option(null));
        foreach(var device in devices)
        {
            if(device.Kind is "screen" or "camera")video.Items.Add(new Option(device));
            else if(device.Kind=="audio")audio.Items.Add(new Option(device));
        }
        video.SelectedIndex=0;audio.SelectedIndex=0;
        for(int i=1;i<video.Items.Count;i++)if(video.Items[i] is Option option&&option.Device?.Id is string id&&
            (id==previous?.Screen||id==previous?.Camera))video.SelectedIndex=i;
        for(int i=1;i<audio.Items.Count;i++)if(audio.Items[i] is Option option&&option.Device?.Id==previous?.Audio)audio.SelectedIndex=i;
        cursor.Checked=previous?.Cursor??true;
        var done=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);var cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
        done.Click+=(_,_)=>Accept();cancel.DialogResult=DialogResult.Cancel;CancelButton=cancel;AcceptButton=done;
        void RefreshChoice()
        {
            cursor.Enabled=(video.SelectedItem as Option)?.Device?.Kind=="screen";
            done.Enabled=video.SelectedIndex>0||audio.SelectedIndex>0;
        }
        video.SelectedIndexChanged+=(_,_)=>RefreshChoice();audio.SelectedIndexChanged+=(_,_)=>RefreshChoice();
        layout.Controls.Add(new Label{Text=I18n.Get("Screen or camera", "87cef7df08bc"),AutoSize=true},0,0);layout.Controls.Add(video,0,1);
        var audioLine=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false};
        audioLine.Controls.Add(new Label{Text=I18n.Get("Sound recording apparatus (optional)", "f42cdda2761b"),AutoSize=true});audioLine.Controls.Add(audio);
        layout.Controls.Add(audioLine,0,2);layout.Controls.Add(cursor,0,3);
        var buttons=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill};buttons.Controls.Add(done);buttons.Controls.Add(cancel);
        layout.Controls.Add(buttons,0,4);Controls.Add(layout);RefreshChoice();
    }
    private void Accept()
    {
        var image=(video.SelectedItem as Option)?.Device;var sound=(audio.SelectedItem as Option)?.Device;
        if(image==null&&sound==null)return;
        Choice=new(image?.Kind=="screen"?image.Id:null,image?.Kind=="camera"?image.Id:null,sound?.Id,cursor.Checked);
        SourceName=string.Join(" · ",new[]{image?.Name,sound?.Name}.Where(name=>name!=null));
        DialogResult=DialogResult.OK;Close();
    }
}
