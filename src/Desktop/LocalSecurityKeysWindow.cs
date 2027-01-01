using MultiTunnelDL.Core;
using System.Security.Cryptography;

internal sealed class LocalSecurityKeysWindow:Form
{
    private readonly ListBox keys=new(){Dock=DockStyle.Top,Height=110,IntegralHeight=false,AccessibleName=I18n.Get("Registered FIDO2 keys", "0a2df0481c59")};
    private readonly Label state=new(){AutoSize=true};
    private readonly Label result=new(){AutoSize=true,UseMnemonic=false};
    private readonly TextBox password=new(){Dock=DockStyle.Top,UseSystemPasswordChar=true,MaxLength=256,AccessibleName=I18n.Get("Current password", "7bdf6e89701c")};
    private readonly Button add=new(){Text=I18n.Get("Add keys …", "d051f103def9"),AutoSize=true};
    private readonly Button remove=new(){AutoSize=true};
    internal bool Changed {get;private set;}
    private bool busy;

    internal LocalSecurityKeysWindow()
    {
        Text=I18n.Get("MultiTunnelDL · FIDO2 for the active profile", "1423d5597ffe");
        Font=new Font("Segoe UI",10);
        ClientSize=new Size(666,570);
        MinimumSize=new Size(490,420);
        MaximizeBox=false;
        StartPosition=FormStartPosition.CenterParent;
        var panel=new TableLayoutPanel{ColumnCount=1,Padding=new(18),AutoScroll=true,Dock=DockStyle.Fill};
        panel.ColumnStyles.Add(new(SizeType.Percent,100));
        var help=new Label{AutoSize=true,Text=I18n.Get("In addition to the password, you can use up to four external FIDO2 keys with PRF and PIN or biometrics. When learning, multiple confirmations are required.", "a3ee6a46fe40")};
        var risk=new Label{AutoSize=true,Text=I18n.Get("Keep a second key separately, the recovery code replaces only the password, and if you lose all keys, the profile is locked, and any change will invalidate the previous code. Older versions of the app will not be able to read the updated catalog.", "74efa78766f9")};
        keys.Name="securityKeys";
        state.Name="securityState";
        password.Name="securityPassword";
        add.Name="securityAdd";
        remove.Name="securityRemove";
        var done=new Button{Text=I18n.Get("Close", "b808f6e97075"),AutoSize=true,DialogResult=DialogResult.Cancel};
        var actions=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Top};
        actions.Controls.AddRange([add,remove,done]);
        foreach(Control item in new Control[]{state,keys,help,risk,new Label{AutoSize=true,Text=I18n.Get("Current password", "7bdf6e89701c")},password,actions,result})
        {
            item.Margin=new Padding(3,4,3,7);
            panel.Controls.Add(item);
        }
        done.Name="securityClose";
        LocalFormAccess.Attach(this,panel,"security",result,keys,password,actions);
        keys.SelectedIndexChanged+=(_,_)=>remove.Enabled=!busy && keys.SelectedIndex>=0;
        add.Click+=(_,_)=>Apply(true);
        remove.Click+=(_,_)=>Apply(false);
        FormClosing+=(_,e)=>{if(busy && e.CloseReason==CloseReason.UserClosing)e.Cancel=true;};
        FormClosed+=(_,_)=>LocalFormAccess.Wipe(password);
        CancelButton=done;
        RefreshList();
    }

    private void RefreshList()
    {
        keys.Items.Clear();
        keys.Items.AddRange(LocalUsers.SecurityKeyLabels());
        state.Text=keys.Items.Count==0?I18n.Get("FIDO2 is turned off.", "a0d83cfbfb91"):$"{I18n.Get("FIDO2 is active ·", "28c0d08434d3")} {keys.Items.Count} {I18n.Get("of 4 keys registered", "4ad321f54282")}";
        add.Enabled=keys.Items.Count<4;
        remove.Text=keys.Items.Count==1?I18n.Get("Deactivate FIDO2 …", "5c08023e7bf1"):I18n.Get("Remove selection …", "26d5c0f08d50");
        remove.Enabled=false;
    }
    private void Apply(bool adding)
    {
        int index=keys.SelectedIndex;
        if(busy || !adding && index<0)return;
        if(password.TextLength<12){result.Text=I18n.Get("First enter your current password.", "4d972b66ce79");password.Focus();return;}
        string question=adding?(keys.Items.Count==0?
            I18n.Get("From now on, a suitable security key is always required to open it, even when restored.", "06295154f273"):
            I18n.Get("First, confirm with a registered key, and then you'll be prompted to switch.", "e9c22f6fab41")):
            keys.Items.Count==1?I18n.Get("Remove the last key and return to login only with password?", "7ef5d2b1444c"):
            $"Registration {keys.SelectedItem} Remove? Use a key that remains registered.";
        if(MessageBox.Show(this,question+("\n\n" + I18n.Get("The previous recovery code expires upon success.", "94bd9b0ae2d6")),"Change the key",
            MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        busy=true;
        add.Enabled=remove.Enabled=false;
        try
        {
            if(adding)LocalUsers.AddSecurityKey(password.Text.AsSpan(),Handle,()=>{
                if(MessageBox.Show(this,"Now connect the new key and confirm it several times.","Changing keys",
                    MessageBoxButtons.OKCancel,MessageBoxIcon.Information)!=DialogResult.OK)
                    throw new UnauthorizedAccessException(I18n.Get("Registration terminated.", "ff6b7494e2ee"));
            });
            else LocalUsers.RemoveSecurityKey(password.Text.AsSpan(),Handle,index);
            Changed=true;
            result.Text=I18n.Get("Saved. Release a new recovery code under \"Local Users.\"", "61b807c9d966");
        }
        catch(CryptographicException){result.Text=I18n.Get("Password, key or PRF check invalid. No change saved.", "eff943253f69");}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
        {result.Text=I18n.Display(e.Message);}
        finally
        {
            busy=false;password.Clear();RefreshList();
        }
    }
}
