using MultiTunnelDL.Core;

internal sealed class TheaterMultiViewWindow : Form
{
    private readonly TableLayoutPanel layout=new(){Dock=DockStyle.Fill,ColumnCount=2,RowCount=1};
    private readonly Panel[] panels=[new(){Dock=DockStyle.Fill},new(){Dock=DockStyle.Fill}];
    private readonly TheaterPlayerPreview[] views;
    private readonly Label[] titles;
    internal TheaterMultiViewWindow(string first,string second,Func<BroadcastSink,CancellationToken,Task> left,
        Func<BroadcastSink,CancellationToken,Task> right,TvVersion? leftVersion=null,TvVersion? rightVersion=null,TvPolicy? policy=null)
    {
        ServicesWindow.Style(this,I18n.Get("Live TV · Two channels", "47a14e9a2660"),new Size(1270,650));
        FormBorderStyle=FormBorderStyle.Sizable;MinimumSize=new Size(700,440);MaximizeBox=true;
        views=[new(first,left,initiallyMuted:false,embedded:true,broadcastVersion:leftVersion,broadcastPolicy:policy,
                strictAudio:TvLibrary.Fiction(leftVersion?.Show)),
            new(second,right,initiallyMuted:true,embedded:true,broadcastVersion:rightVersion,broadcastPolicy:policy,
                strictAudio:TvLibrary.Fiction(rightVersion?.Show))];
        titles=[new(){Text=first,Dock=DockStyle.Top,Height=32,AccessibleName=I18n.Get("First television channel", "614a21902b20"),UseMnemonic=false},
            new(){Text=second,Dock=DockStyle.Top,Height=32,AccessibleName=I18n.Get("Second television channel", "930c3abcfbd0"),UseMnemonic=false}];
        for(int i=0;i<2;i++)
        {
            int index=i;
            var view=views[i];
            view.Dock=DockStyle.Fill;
            panels[i].Controls.AddRange([view,titles[i]]);
            view.AudioEnabled+=()=>{var other=views[1-index];if(!other.IsDisposed)other.SetAudioMuted(true);};
            view.FormClosed+=(_,_)=>{
                if(IsDisposed || Disposing)return;
                titles[index].Text=(index==0?first:second)+(" " + I18n.Get("· Reproduction is completed", "64bcee96cef8"));
            };
        }
        Controls.Add(layout);
        Resize+=(_,_)=>Arrange();
        Shown+=(_,_)=>{
            Arrange();
            foreach(var view in views)if(!view.IsDisposed)view.Show();
        };
        FormClosing+=(_,_)=>{foreach(var view in views)if(!view.IsDisposed)view.Close();};
    }

    private void Arrange()
    {
        bool vertical=ClientSize.Width<ClientSize.Height*1.3;
        int columns=vertical?1:2;
        if(layout.Controls.Count==2 && layout.ColumnCount==columns)return;
        layout.SuspendLayout();
        try
        {
            layout.Controls.Clear();
            layout.ColumnStyles.Clear();layout.RowStyles.Clear();
            layout.ColumnCount=columns;layout.RowCount=vertical?2:1;
            for(int i=0;i<layout.ColumnCount;i++)layout.ColumnStyles.Add(new(SizeType.Percent,100f/layout.ColumnCount));
            for(int i=0;i<layout.RowCount;i++)layout.RowStyles.Add(new(SizeType.Percent,100f/layout.RowCount));
            layout.Controls.Add(panels[0],0,0);
            layout.Controls.Add(panels[1],vertical?0:1,vertical?1:0);
        }
        finally{layout.ResumeLayout(true);}
    }
}
