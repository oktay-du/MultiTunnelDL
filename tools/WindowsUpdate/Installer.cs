using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

internal class Installer:Form
{
    static readonly string Local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static readonly string Pointer=Path.Combine(Local,"MultiTunnelDL-Setup","install.txt");
    readonly TextBox target=new TextBox{Width=455,AccessibleName="Installationsordner"};
    readonly CheckBox desktop=new CheckBox{Text="Desktop",AutoSize=true};
    readonly CheckBox menu=new CheckBox{Text="Startmenü",AutoSize=true};
    readonly Button apply=new Button{AutoSize=true};
    readonly Label status=new Label{AutoSize=true,MaximumSize=new Size(640,0)};
    bool running;
    static string Locate(string path){
        try{
            string folder=Files.Root(path.Trim().Trim('"'));
            if(Files.Installed(folder))return folder;
        }catch(Exception e)when(e is IOException || e is ArgumentException || e is UnauthorizedAccessException || e is NotSupportedException){}
        return null;
    }
    static string Guess(string[] args){
        if(args.Length==2 && args[0]=="--root")return Locate(args[1])??args[1];
        try{
            if(File.Exists(Pointer)){
                var remembered=Locate(File.ReadAllText(Pointer));
                if(remembered!=null)return remembered;
            }
        }catch(IOException){}catch(UnauthorizedAccessException){}
        foreach(var place in new[]{Environment.SpecialFolder.DesktopDirectory,Environment.SpecialFolder.Programs}){
            try{
                string link=Path.Combine(Environment.GetFolderPath(place),"MultiTunnelDL.lnk");
                if(!File.Exists(link))continue;
                var shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
                var shortcut=shell.GetType().InvokeMember("CreateShortcut",BindingFlags.InvokeMethod,null,shell,new object[]{link});
                var exe=(string)shortcut.GetType().InvokeMember("TargetPath",BindingFlags.GetProperty,null,shortcut,null);
                if(!Path.GetFileName(exe).StartsWith("MultiTunnelDL",StringComparison.OrdinalIgnoreCase))continue;
                var path=Locate(Path.GetDirectoryName(exe));
                if(path!=null)return path;
            }catch(Exception e)when(!(e is OutOfMemoryException)){}
        }
        foreach(string folder in new[]{AppDomain.CurrentDomain.BaseDirectory,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"MultiTunnelDL"),
            Path.Combine(Local,"Programs","MultiTunnelDL"),Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"MultiTunnelDL"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads","MultiTunnelDL"),@"C:\MultiTunnelDL"}){
            var found=Locate(folder);
            if(found!=null)return found;
        }
        return "";
    }
    static void Shortcut(Environment.SpecialFolder place,string root){
        string link=Path.Combine(Environment.GetFolderPath(place),"MultiTunnelDL.lnk");
        string exe=Path.Combine(root,Files.Gui);
        var shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
        var shortcut=shell.GetType().InvokeMember("CreateShortcut",BindingFlags.InvokeMethod,null,shell,new object[]{link});
        var type=shortcut.GetType();
        if(File.Exists(link)){
            var old=(string)type.InvokeMember("TargetPath",BindingFlags.GetProperty,null,shortcut,null);
            if(!string.Equals(old,exe,StringComparison.OrdinalIgnoreCase) && MessageBox.Show("Bestehende Verknüpfung ersetzen?\n"+link,
                "MultiTunnelDL",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        }
        void Set(string key,string value)=>type.InvokeMember(key,BindingFlags.SetProperty,null,shortcut,new object[]{value});
        Set("TargetPath",exe);Set("Arguments","");Set("WorkingDirectory",root);
        type.InvokeMember("Save",BindingFlags.InvokeMethod,null,shortcut,null);
    }
    Installer(string[] args){
        Text="MultiTunnelDL · Update";StartPosition=FormStartPosition.CenterScreen;
        Font=new Font("Segoe UI",11);AutoScaleMode=AutoScaleMode.Dpi;
        ClientSize=new Size(720,510);MinimumSize=new Size(710,525);
        bool hc=SystemInformation.HighContrast;
        var mint=hc?SystemColors.Highlight:Color.FromArgb(114,255,186);
        BackColor=hc?SystemColors.Window:Color.FromArgb(9,20,17);
        ForeColor=hc?SystemColors.WindowText:Color.FromArgb(239,255,247);
        var panel=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoScroll=true,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new Padding(22)};
        Controls.Add(panel);
        void Row(params Control[] items){
            var row=new FlowLayoutPanel{AutoSize=true,Margin=new Padding(0,7,0,7)};
            row.Controls.AddRange(items);panel.Controls.Add(row);
        }
        void Style(Button b,bool primary=false){
            b.AutoSize=true;b.FlatStyle=FlatStyle.Flat;b.Padding=new Padding(8,4,8,4);
            if(primary){b.BackColor=mint;b.ForeColor=hc?SystemColors.HighlightText:Color.Black;}
        }
        panel.Controls.Add(new Label{Text="MultiTunnelDL   @VERSION@",AutoSize=true,Font=new Font("Segoe UI",19,FontStyle.Bold),ForeColor=hc?ForeColor:mint});
        Row(new Label{AutoSize=true,Text="Windows x64   /   Installation und Update"});
        panel.Controls.Add(new Label{AutoSize=true,Text="Installationsordner"});
        var browse=new Button{Text="Ordner wählen"};Style(browse);
        browse.Click+=(_,_)=>{using(var d=new FolderBrowserDialog{SelectedPath=target.Text})if(d.ShowDialog(this)==DialogResult.OK)target.Text=d.SelectedPath;};
        Row(target,browse);
        panel.Controls.Add(new Label{AutoSize=true,Text="Optionale Verknüpfungen"});
        Row(desktop,menu);
        var cancel=new Button{Text="Abbrechen"};Style(cancel);Style(apply,true);
        cancel.Click+=(_,_)=>Close();CancelButton=cancel;
        void RefreshTarget(){
            var current=Locate(target.Text);
            bool installed=current!=null;
            apply.Enabled=!string.IsNullOrWhiteSpace(target.Text);
            apply.Text=installed?"Update installieren":"Ordner prüfen";
            status.Text=installed?"Installation erkannt. Bitte MultiTunnelDL, CLI, MCP und API schließen.\nEinstellungen bleiben erhalten. Geänderte Programmdateien werden gesichert.":
                "Wähle den bisherigen MultiTunnelDL-Ordner mit „dist“ oder „Windows“.\nFür eine Neuinstallation ist ein leerer Ordner nötig.";
        }
        target.TextChanged+=(_,_)=>RefreshTarget();
        target.Text=Guess(args);
        RefreshTarget();
        Row(apply,cancel);panel.Controls.Add(status);
        FormClosing+=(_,e)=>e.Cancel=running;
        apply.Click+=async(_,_)=>{
            string path;
            try{path=Files.Root(target.Text.Trim().Trim('"'));}
            catch(Exception error){status.Text=error.Message;return;}
            if(!Files.Installed(path) && MessageBox.Show(this,
                "Hier wurde keine Installation gefunden. Neuinstallation in diesem Ordner?\n"+path+
                "\nFür ein Update bitte „Nein“ wählen und den bisherigen Programmordner angeben.",
                "MultiTunnelDL",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            target.Text=path;
            void SetBusy(bool busy){
                running=busy;
                target.ReadOnly=busy;
                apply.Enabled=cancel.Enabled=desktop.Enabled=menu.Enabled=browse.Enabled=!busy;
            }
            SetBusy(true);
            status.Text="Programmdateien werden geprüft und aktualisiert …";
            try{
                var result=await Task.Run(()=>Files.Apply(path));
                try{
                    Directory.CreateDirectory(Path.GetDirectoryName(Pointer));File.WriteAllText(Pointer,path);
                    if(desktop.Checked)Shortcut(Environment.SpecialFolder.DesktopDirectory,path);
                    if(menu.Checked)Shortcut(Environment.SpecialFolder.Programs,path);
                    status.Text=result;
                }catch(Exception e){status.Text=result+"\nVerknüpfung oder Speicherort prüfen. "+e.Message;}
                cancel.Text="Schließen";apply.Text="Erneut prüfen";
            }catch(Exception e){status.Text="Update gestoppt. "+e.Message;}
            finally{SetBusy(false);}
        };
    }
    [STAThread]static void Main(string[] args){
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);Application.Run(new Installer(args));
    }
}
