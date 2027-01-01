using MultiTunnelDL.Core;

internal sealed class LocalRecoveryWindow:Form
{
    private readonly TextBox verify=Secret(I18n.Get("Current password", "7bdf6e89701c"));
    private readonly TextBox first=Secret(I18n.Get("New password", "88bba54d70a5"));
    private readonly TextBox again=Secret(I18n.Get("Repeat the password", "9288852600c0"));
    private readonly TextBox output=new(){Name="recoveryOutput",ReadOnly=true,Dock=DockStyle.Top,UseSystemPasswordChar=true,
        Visible=false,AccessibleName=I18n.Get("New recovery code", "ade69b2ed6c5")};
    private readonly CheckBox show=new(){Name="recoveryReveal",Text=I18n.Get("Show new code", "22287506f4d2"),AutoSize=true,Visible=false};
    private readonly Label info=new(){AutoSize=true,UseMnemonic=false};
    private readonly Label status=new(){AutoSize=true,UseMnemonic=false};
    private readonly Button confirm=new(){AutoSize=true};
    private readonly Button done=new(){Text=I18n.Get("Cancel", "f7ff1178af20"),AutoSize=true,DialogResult=DialogResult.Cancel};
    private readonly bool resetting;
    internal bool Changed {get;private set;}
    private static TextBox Secret(string name)=>new(){UseSystemPasswordChar=true,AccessibleName=name,Dock=DockStyle.Top,MaxLength=256};

    internal LocalRecoveryWindow(bool reset)
    {
        resetting=reset;
        Text=reset?I18n.Get("Unlock with a one-time code", "b1b51af5545f"):I18n.Get("Issuing a recovery code", "b08c5b1cd774");
        ClientSize=new(570,reset?520:396);
        MinimumSize=new(440,310);
        StartPosition=FormStartPosition.CenterParent;
        Font=new Font("Segoe UI",10);
        var panel=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,AutoScroll=true,Padding=new(17)};
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        verify.Name="recoveryVerify";
        first.Name="recoveryFirst";
        again.Name="recoveryRepeat";
        confirm.Name="recoveryConfirm";
        done.Name="recoveryCancel";
        info.Text=reset?I18n.Get("Enter the code and a new password with 12 to 256 characters, and after resetting, you will get a new code, and the previous password and old code will expire.", "f96655ef8a48"):
            I18n.Get("This one-time code allows you to reset the password in the same Windows account, and if you have the code and access to the user account, you can do so too.", "aefb113bfcf6");
        if(LocalUsers.RequiresFido)
        {
            ClientSize=new Size(604,ClientSize.Height+84);
            info.Text=reset?I18n.Get("Enter code and new password with 12 to 256 characters. A registered FIDO2 key is also required, and after successful reset you will receive a new code.", "001f7809f0fa"):
                I18n.Get("Your code will replace only the password, a registered FIDO2 key will remain necessary and the previous code will expire.", "7911f5a73554");
        }
        panel.Controls.Add(info);
        void Field(string name,TextBox box)
        {
            box.AccessibleName=name;
            panel.Controls.Add(new Label{Text=name,AutoSize=true,Margin=new Padding(3,9,3,3)});
            panel.Controls.Add(box);
        }
        Field(reset?"Wiederherstellungscode":I18n.Get("Current password", "7bdf6e89701c"),verify);
        if(reset){Field(I18n.Get("New password", "88bba54d70a5"),first);Field(I18n.Get("Repeat the password", "9288852600c0"),again);}
        panel.Controls.Add(status);
        panel.Controls.Add(show);
        show.CheckedChanged+=(_,_)=>{
            output.UseSystemPasswordChar=!show.Checked;
            output.SelectionStart=0;
            output.SelectionLength=0;
            output.ScrollToCaret();
        };
        panel.Controls.Add(output);
        confirm.Text=reset?I18n.Get("Resetting the password", "6c616ac63f2a"):I18n.Get("Issuing new code", "b8fb251321a7");
        confirm.Click+=(_,_)=>Submit();
        var buttons=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Top};
        buttons.Controls.AddRange([confirm,done]);
        panel.Controls.Add(buttons);
        LocalFormAccess.Attach(this,panel,"recovery",status,verify,first,again,show,output,buttons);
        CancelButton=done;
        Shown+=(_,_)=>verify.Focus();
        FormClosed+=(_,_)=>LocalFormAccess.Wipe(verify,first,again,output);
    }

    private void Submit()
    {
        if(Changed)return;
        confirm.Enabled=false;
        try
        {
            if(string.IsNullOrWhiteSpace(verify.Text))
            {
                verify.Focus();
                throw new FormatException(resetting?I18n.Get("Enter the recovery code.", "6b629c0b412e"):I18n.Get("Enter the current password.", "2a9b6f55ae91"));
            }
            if(resetting && (first.Text.Length<12 || string.IsNullOrWhiteSpace(first.Text)))
            {
                first.Focus();
                throw new FormatException(I18n.Get("Use at least 12 characters for the new password.", "0dbb956f8388"));
            }
            if(resetting && !first.Text.Equals(again.Text,StringComparison.Ordinal))
            {
                again.Focus();
                throw new FormatException(I18n.Get("The passwords do not match.", "0b96cfcc88e1"));
            }
            var code=resetting?LocalUsers.ResetWithRecoveryCode(verify.Text,first.Text.AsSpan(),Handle):
                LocalUsers.IssueRecoveryCode(verify.Text.AsSpan(),Handle);
            Changed=true;
            verify.Enabled=first.Enabled=again.Enabled=false;
            output.Text=code;
            show.Visible=output.Visible=true;
            confirm.Visible=false;
            done.Text=I18n.Get("Close", "b808f6e97075");
            done.DialogResult=DialogResult.OK;
            status.Text=I18n.Get("The new code is only available now. Select to read \"Show new code.\" Keep separately.", "b7c404a7f948")+
                (resetting?(" " + I18n.Get("Then log in with the new password.", "c8f90f1183f5")):"");
            show.Focus();
        }
        catch(IOException){status.Text=I18n.Get("Access to user catalog failed. Close other instances and try again.", "3224c4d0f8cb");}
        catch(Exception ex)when(ex is UnauthorizedAccessException or FormatException or ArgumentException or System.Security.Cryptography.CryptographicException)
        {status.Text=I18n.Display(ex.Message);}
        finally
        {
            LocalFormAccess.Wipe(verify,first,again);
            confirm.Enabled=!Changed;
            if(!Changed)verify.Focus();
        }
    }
}
