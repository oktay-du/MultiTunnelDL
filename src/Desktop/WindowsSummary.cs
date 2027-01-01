using MultiTunnelDL.Core;

// The regular desktop and CLI both use the package-scoped Windows AI worker.
internal static class WindowsSummary
{
    internal static bool Included=>WindowsSilica.Installed;
    internal static async Task<int> CheckForUser(Form owner,CancellationToken token, Action<string>? progress=null)
    {
        var state=await WindowsSilica.StatusAsync(token);
        if(owner.IsDisposed)return state;
        if(state==53 && MessageBox.Show(owner,
            "Should Windows request sharing for local text summary in MultiTunnelDL?",
            "Windows-KI",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes)
            state=await WindowsSilica.RequestAsync(token);
        if(state==10 && !owner.IsDisposed){
            if(AiPreferences.Load().OnlineDisabled)throw new FormatException(I18n.Get("The Windows model is missing. Setup via Windows Update is turned off when online AI is locked.", "22aadc2e7b9d"));
            if(MessageBox.Show(owner,
                "Windows can load multiple GB of the local model through Windows Update, and your text won't be passed on. Windows can continue downloading after closing this view. Set up now?",
                "Setting up the Windows model",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes)
            {
                progress?.Invoke(I18n.Get("Windows sets up the language model. Progress in Settings → Windows Update. Cancel stops waiting.", "e906295f9af3"));
                state=await WindowsSilica.PrepareAsync(token);
            }
        }
        return state;
    }
}
