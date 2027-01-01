using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class Start
{
    const string Title="MultiTunnelDL";
    static string SystemRuntime()
    {
        var custom=Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\dotnet\Setup\InstalledVersions\x64","InstallLocation",null) as string;
        foreach(string path in new[]{custom,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"dotnet")})
            if(Runtime.HasDesktop(path))return path;
        return null;
    }
    static void Launch(string exe,string runtime)
    {
        var start=new ProcessStartInfo(exe){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe)};
        start.EnvironmentVariables["DOTNET_ROOT_X64"]=runtime;
        start.EnvironmentVariables["DOTNET_ROOT"]=runtime;
        using(var app=Process.Start(start))if(app==null)throw new IOException("Windows could not open the app.");
    }
    [STAThread]
    static int Main()
    {
        Application.EnableVisualStyles();
        try {
            string root=AppDomain.CurrentDomain.BaseDirectory;
            string exe=Path.Combine(root,"dist","Windows","MultiTunnelDL.exe");
            if(!File.Exists(exe))exe=Path.Combine(root,"Windows","MultiTunnelDL.exe");
            if(!File.Exists(exe))throw new IOException("Please unpack the entire ZIP into your own folder.");
            string bundled=Path.Combine(Path.GetDirectoryName(exe),"runtime");
            if(Directory.Exists(bundled)){
                if(!Runtime.HasDesktop(bundled))throw new IOException("Die mitgelieferte .NET-Laufzeit ist unvollständig. Bitte den Updater erneut ausführen.");
                Launch(exe,bundled);return 0;
            }
            string system=SystemRuntime();
            if(system!=null){Launch(exe,system);return 0;}
            string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if(string.IsNullOrEmpty(local))throw new IOException("The local app folder is not available.");
            string cache=Path.Combine(local,"MultiTunnelDL-Runtime","win-x64-"+Runtime.Version);
            if(Runtime.Verified(cache,CancellationToken.None)){Launch(exe,cache);return 0;}
            if(!Prepare(cache))return 1;
            Launch(exe,cache);
            return 0;
        } catch(Exception e) {
            MessageBox.Show("MultiTunnelDL could not start.\n\n"+e.Message,Title,MessageBoxButtons.OK,MessageBoxIcon.Warning);
            return 2;
        }
    }
    static bool Prepare(string cache)
    {
        using(var form=new Form{Text=Title,ClientSize=new Size(510,174),StartPosition=FormStartPosition.CenterScreen,
            FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,AutoScaleMode=AutoScaleMode.Dpi,
            Font=SystemFonts.MessageBoxFont})
        using(var stop=new CancellationTokenSource())
        using(var handler=new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false})
        using(var client=new HttpClient(handler)) {
            ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
            var text=new Label{Text="Erster Start · .NET 10 wird für dein Benutzerkonto eingerichtet.",AutoEllipsis=true};text.SetBounds(18,18,474,26);
            var status=new Label{Text="Charge Microsoft packages · 88 MB",AutoEllipsis=true};status.SetBounds(18,51,474,22);
            var bar=new ProgressBar();bar.SetBounds(18,80,474,18);
            var cancel=new Button{Text="Cancel"};cancel.SetBounds(376,121,116,32);
            form.Controls.AddRange(new Control[]{text,status,bar,cancel});
            bool done=false,ready=false;
            cancel.Click+=(_,e)=>form.Close();
            form.FormClosing+=(_,e)=>{if(!done){e.Cancel=true;cancel.Enabled=false;status.Text="The process is terminated …";stop.Cancel();}};
            form.Shown+=async (_,e)=>{
                stop.CancelAfter(TimeSpan.FromMinutes(15));
                int last=-1;string previous=null;
                try {
                    await Task.Run(()=>Runtime.Install(cache,client,(phase,value)=>{
                        if(last==value&&previous==phase)return;
                        last=value;previous=phase;
                        form.BeginInvoke(new Action(()=>{if(!stop.IsCancellationRequested){bar.Value=value;status.Text=phase+" · "+value+" %";}}));
                    },stop.Token));
                    ready=!stop.IsCancellationRequested;
                } catch(OperationCanceledException) when(!cancel.Enabled) {}
                catch(Exception error) {
                    MessageBox.Show(form,"Die lokale .NET-Laufzeit konnte nicht eingerichtet werden. Bitte Internetverbindung und freien Speicher prüfen und den Starter erneut öffnen.\n\n"+error.Message,Title,MessageBoxButtons.OK,MessageBoxIcon.Warning);
                } finally {done=true;form.Close();}
            };
            Application.Run(form);
            return ready;
        }
    }
}
