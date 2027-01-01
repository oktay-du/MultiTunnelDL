using MultiTunnelDL.Core;

// Passwords are never accepted as command line arguments, persisted in history or sent over IPC.
internal sealed class LocalPasswordWindow:Form
{
    private readonly TextBox first=new(){Dock=DockStyle.Top,UseSystemPasswordChar=true,MaxLength=256,AccessibleName=I18n.Get("Password", "a36c101570cc")};
    private readonly TextBox repeat=new(){Dock=DockStyle.Top,UseSystemPasswordChar=true,MaxLength=256,AccessibleName=I18n.Get("Repeat the password", "9288852600c0")};
    private readonly Label result=new(){AutoSize=true,UseMnemonic=false};
    private readonly Button confirm=new(){AutoSize=true};
    private readonly CheckBox migrate=new(){AutoSize=true,Text=I18n.Get("Change this profile to Argon2id after registration", "b8a45454eb66")};
    private readonly string? newName;
    private readonly bool changing;
    private readonly TextBox previous=new(){Dock=DockStyle.Top,UseSystemPasswordChar=true,MaxLength=256,AccessibleName=I18n.Get("Current password", "7bdf6e89701c")};
    internal LocalUser? Added {get;private set;}

    internal LocalPasswordWindow(string? createName)
        :this(createName,false) { }

    internal LocalPasswordWindow(string? createName,bool change)
    {
        changing=change;
        newName=createName;
        bool adding=createName!=null || changing;
        Text=changing?I18n.Get("Change the password", "4da6cfe64f1e"):adding?I18n.Get("Create Users with Password", "d1c378860638"):I18n.Get("MultiTunnelDL · Unlock", "9e9618fd7ee5");
        Font=new Font("Segoe UI",10);
        StartPosition=adding?FormStartPosition.CenterParent:FormStartPosition.CenterScreen;
        ClientSize=new Size(580,changing?456:adding?403:296);
        MinimumSize=new Size(460,280);
        MaximizeBox=false;
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,AutoSize=false,Padding=new Padding(18),AutoScroll=true};
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        var info=new Label{AutoSize=true,UseMnemonic=false,Text=changing?
            I18n.Get("Enter the current password and enter the new password with 12 to 256 characters twice. A previous recovery code expires and then issue a new code.", "46d9ad348411"):adding?
            I18n.Get("For ‘", "dd6ee7cde603")+createName+I18n.Get("“ Choose a password with 12 to 256 characters. It protects the app state. Downloads and external files remain readable. Desktop only. After the first login, you can create a recovery code. Without a password or code, access is lost.", "bbeeee5b8962"):
            I18n.Get("Password for ‘", "c929bf37252e")+LocalUsers.Current().Name+I18n.Get("Enter “. To lock again, completely terminate MultiTunnelDL.", "856af79f63fd")};
        first.Name="passwordFirst";
        first.AccessibleName=changing || adding?I18n.Get("New password", "88bba54d70a5"):I18n.Get("Password", "a36c101570cc");
        previous.Name="passwordPrevious";
        repeat.Name="passwordRepeat";
        migrate.Name="passwordUpgrade";
        layout.Controls.Add(info);
        if(newName==null && LocalUsers.RequiresFido)
        {
            ClientSize=new Size(615,ClientSize.Height+91);
            layout.Controls.Add(new Label{AutoSize=true,MaximumSize=new Size(510,0),
                Text=I18n.Get("Additionally, have a registered FIDO2 key available. confirm PIN or biometrics only in the Windows dialog.", "e429aec5d5f4")});
        }
        if(changing)
        {
            layout.Controls.Add(new Label{AutoSize=true,Text=I18n.Get("Current password", "7bdf6e89701c")});
            layout.Controls.Add(previous);
        }
        layout.Controls.Add(new Label{AutoSize=true,Text=changing?I18n.Get("New password", "88bba54d70a5"):I18n.Get("Password", "a36c101570cc"),Margin=new Padding(3,12,3,4)});
        layout.Controls.Add(first);
        if(!adding && LocalUsers.LegacyPassword)
        {
            ClientSize=new Size(605,402);
            layout.Controls.Add(migrate);
            layout.Controls.Add(new Label{AutoSize=true,MaximumSize=new Size(505,0),
                Text=I18n.Get("Password and recovery code remain valid. Older versions of the app cannot read the updated user catalog.", "e7f87a827047")});
        }
        if(adding)
        {
            layout.Controls.Add(new Label{AutoSize=true,Text=I18n.Get("Repeat the password", "9288852600c0")});
            layout.Controls.Add(repeat);
        }
        layout.Controls.Add(result);
        var cancel=new Button{Text=I18n.Get("Cancel", "f7ff1178af20"),AutoSize=true,DialogResult=DialogResult.Cancel};
        confirm.Name="passwordConfirm";
        cancel.Name="passwordCancel";
        confirm.Text=changing?I18n.Get("Change the password", "4da6cfe64f1e"):adding?I18n.Get("Create with password", "7c2bf1f44a84"):I18n.Get("Unlocking", "06f32aa8b021");
        confirm.Click+=(_,_)=>Submit();
        var actions=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Top};
        actions.Controls.AddRange([confirm,cancel]);
        if(!adding && LocalUsers.HasRecoveryCode)
        {
            var recover=new Button{AutoSize=true,Text=I18n.Get("Reset with code …", "5874988d0769")};
            recover.Name="passwordRecover";
            recover.Click+=(_,_)=>{
                LocalFormAccess.Wipe(first);
                using var dialog=new LocalRecoveryWindow(true);
                dialog.ShowDialog(this);
                if(dialog.Changed)result.Text=I18n.Get("Please enter the new password.", "605656a06e07");
                first.Focus();
            };
            actions.Controls.Add(recover);
        }
        layout.Controls.Add(actions);
        LocalFormAccess.Attach(this,layout,"password",result,previous,first,repeat,migrate,actions);
        AcceptButton=confirm;
        CancelButton=cancel;
        Shown+=(_,_)=>(changing?previous:first).Focus();
        FormClosed+=(_,_)=>LocalFormAccess.Wipe(previous,first,repeat);
    }

    private void Submit()
    {
        confirm.Enabled=false;
        try
        {
            var value=first.Text;
            if(newName!=null || changing)
            {
                if(value.Length<12 || string.IsNullOrWhiteSpace(value))
                    throw new FormatException(I18n.Get("Use at least 12 characters.", "4c4800d0c4ab"));
                if(!value.Equals(repeat.Text,StringComparison.Ordinal))
                    throw new FormatException(I18n.Get("The passwords do not match.", "0b96cfcc88e1"));
                if(changing)LocalUsers.ChangePassword(previous.Text.AsSpan(),value.AsSpan(),Handle);
                else Added=LocalUsers.Create(newName!,value.AsSpan());
            }
            else LocalUsers.Unlock(value.AsSpan(),migrate.Checked,Handle);
            DialogResult=DialogResult.OK;
        }
        catch(Exception ex)when(ex is FormatException or ArgumentException or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            result.Text=I18n.Display(ex.Message);
            LocalFormAccess.Wipe(previous,first,repeat);
            (changing?previous:first).Focus();
        }
        finally{confirm.Enabled=true;}
    }
}
