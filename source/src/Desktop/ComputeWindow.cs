using MultiTunnelDL.Core;

internal sealed class ComputeWindow:Form
{
    private readonly ComboBox choice=new(){DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Fill,TabIndex=0};
    private readonly Button start=new(){Text=I18n.Get("&Comparisons", "41d9c0c5003d"),AutoSize=true,TabIndex=0};
    private readonly Button stop=new(){Text=I18n.Get("& Cancellation", "ca474d6105ee"),AutoSize=true,Enabled=false,TabIndex=1};
    private readonly TextBox output=new(){ReadOnly=true,Multiline=true,WordWrap=true,Dock=DockStyle.Fill,
        ScrollBars=ScrollBars.Vertical,MinimumSize=new Size(100,148),TabIndex=2};
    private readonly Label status=new(){AutoSize=true,MaximumSize=new Size(620,0),UseMnemonic=false};
    private CancellationTokenSource? running;

    internal ComputeWindow()
    {
        ServicesWindow.Style(this,I18n.Get("Compare computational paths for images", "2f61ff85be83"),new Size(710,525));
        FormBorderStyle=FormBorderStyle.Sizable;
        MinimumSize=new Size(405,330);
        var root=new TableLayoutPanel{ColumnCount=1,RowCount=6,Dock=DockStyle.Fill,Padding=new Padding(16)};
        Controls.Add(root);
        for(int i=0;i<6;i++)root.RowStyles.Add(new RowStyle(i==3?SizeType.Percent:SizeType.AutoSize,100));
        root.Controls.Add(new Label{AutoSize=true,MaximumSize=new Size(615,0),
            Text=I18n.Get("How does my device enlarge a small cover image? The internal CPU and the path selected process the same 144×96 pixel color pattern that you created.", "6ddf1afde784")},0,0);
        DesktopAccess.Identify(choice,"computeDevice",I18n.Get("Compare with the internal CPU", "cd16a019c0bf"));
        choice.Items.AddRange(["Windows ML · CPU","Windows ML · DirectX"]);
        choice.SelectedIndex=0;
        root.Controls.Add(choice,0,1);
        var bar=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,TabIndex=1};
        var close=new Button{Text=I18n.Get("Close", "b808f6e97075"),AutoSize=true,TabIndex=2,DialogResult=DialogResult.Cancel};
        DesktopAccess.Identify(start,"computeStart",I18n.Get("Comparisons", "9ced3dc6dc78"));
        DesktopAccess.Identify(stop,"computeStop",I18n.Get("Cancel", "f7ff1178af20"));
        bar.Controls.AddRange([start,stop,close]);root.Controls.Add(bar,0,2);
        DesktopAccess.Identify(output,"computeResult",I18n.Get("Measurements and image differences", "f9749cddba36"));
        root.Controls.Add(output,0,3);
        root.Controls.Add(new Label{AutoSize=true,MaximumSize=new Size(615,0),
            Text=I18n.Get("The time contains the model start and can vary. The adapter belongs to this run, individual calculation steps can run on the CPU. The measurement does not occupy NPU use.", "84f6edf8dcd5")},0,4);
        DesktopAccess.Status(status,"computeStatus",I18n.Get("Comparison", "79a63c24b8cc"));
        root.Controls.Add(status,0,5);
        CancelButton=close;
        DesktopAccess.Dialog(this,root,new Size(665,486),choice,bar,output);
        void Reset(){
            start.Enabled=!AiPreferences.Load().LocalDisabled;
            output.Clear();
            status.Text=start.Enabled?I18n.Get("Ready. The comparison starts on request.", "17a5d41cb76d"):I18n.Get("Local AI is deactivated.", "5f417dee1912");
        }
        Reset();
        choice.SelectedIndexChanged+=(_,_)=>{if(running==null)Reset();};
        start.Click+=async (_,_)=>await Measure();
        stop.Click+=(_,_)=>{status.Text=I18n.Get("Cancellation requested.", "5fdf021b9c2b");running?.Cancel();};
        FormClosing+=(_,_)=>running?.Cancel();
    }

    internal static string AdapterText(string kind)=>kind switch{
        "hardware"=>I18n.Get("DirectX with hardware adapter", "cf16516c27de"),
        "software"=>I18n.Get("DirectX with software adapter", "55ee317910e3"),
        "remote"=>I18n.Get("DirectX with Remote Adapter", "a7096d24b847"),
        "cpu"=>"CPU",
        _=>I18n.Get("Adaptors unknown", "490420e88b2e")
    };

    private async Task Measure()
    {
        if(running!=null)return;
        using var cts=running=new CancellationTokenSource();
        string name=choice.Text;
        status.Text=I18n.Get("Comparison is underway …", "6c29e91d4f6d");
        output.Clear();stop.Enabled=true;choice.Enabled=start.Enabled=false;
        stop.Focus();
        try{
            var result=await LocalCompute.Compare(new(choice.SelectedIndex==1?"directx":"winml"),cts.Token,
                new Progress<string>(line=>{if(!IsDisposed && stop.Enabled)status.Text=line;}));
            if(IsDisposed)return;
            cts.Token.ThrowIfCancellationRequested();
            AiPreferences.RequireLocal();
            string outcome=result.Status switch{
                "invalid-output"=>I18n.Get("Component or result could not be verified.", "1a15f489b422"),
                "unavailable"=>I18n.Get("The selected computation path is not available here.", "850f871ba1e0"),
                _=>result.ChangedPixels==0?I18n.Get("The pixels match exactly.", "d3b3da4ce948"):I18n.Get("The result differs from the internal CPU image.", "f71f27fd2bc0")
            };
            output.Text=$"{I18n.Get("Issued", "2044d31dfac7")} {result.Width} × {result.Height} Pixel\r\nInterne CPU  {result.CpuMs:0.###} ms\r\n"+
                (result.ModelMs.HasValue?$"{name}  {result.ModelMs:0.###} ms\r\nRechenweg  {AdapterText(result.Adapter)}\r\nDeviating pixels  {result.ChangedPixels:N0} von {result.Width*result.Height:N0}\r\nLargest difference per colour channel  {result.MaxChannelDelta} of 255\r\n":name+"\r\n")+outcome;
            status.Text=result.ModelMs.HasValue?$"{AdapterText(result.Adapter)}. {outcome}":outcome;
        }
        catch(OperationCanceledException){if(!IsDisposed)status.Text=I18n.Get("Comparison terminated.", "0cde2493b7f0");}
        catch(Exception e){if(!IsDisposed)status.Text=e is FormatException or GpuJobException?e.Message:I18n.Get("Comparison is not possible.", "f48377830b92");}
        finally{
            running=null;
            if(!IsDisposed){
                bool restore=stop.Focused;
                choice.Enabled=true;start.Enabled=!AiPreferences.Load().LocalDisabled;
                if(restore)(output.TextLength>0?(Control)output:choice).Focus();
                stop.Enabled=false;
            }
        }
    }
}
