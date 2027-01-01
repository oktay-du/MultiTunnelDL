using MultiTunnelDL.Core;

internal sealed partial class MainWindow
{
    private readonly Button bossKeyButton=Button("Boss Key");
    private readonly Button bossModeButton=Button("Boss Mode");

    private void SetupBossButtons()
    {
        DesktopAccess.Identify(bossKeyButton,"bossKey",I18n.Get("Boss Key · Hide and lock windows", "00333e9b85d3"));
        DesktopAccess.Identify(bossModeButton,"bossMode",I18n.Get("Boss Mode · Quit and pause Autostart", "761130f7595e"));
        bossKeyButton.Visible=bossModeButton.Visible=false;
        bossKeyButton.Click+=(_,_)=>LocalSessionGuard.ActivateBossKey();
        bossModeButton.Click+=(_,_)=>LocalSessionGuard.ActivateBossMode();
    }

    internal void ApplyBossButtons(LocalSessionPolicy options)
    {
        string throttle=options.BossDownloadMbps>0?$"Download limitation total {options.BossDownloadMbps:0.##} Mbit/s.":I18n.Get("No additional download limit.", "805cb894bb3d");
        string hint=(I18n.Get("Lock all app windows.", "93fb2fdef023") + " ")+throttle+
            (options.MinimizeBossLogin?(" " + I18n.Get("Open again via the taskbar.", "c3515c97182f")):"")+
            (options.BossShortcut?(" " + I18n.Get("Ctrl+switch+B.", "0c67f46d8a39")):"");
        string exit=I18n.Get("Quit MultiTunnelDL and suspend autostart until this profile is opened manually.", "b41093dcaec6")+
            (options.ConfirmBossExit?(" " + I18n.Get("With question.", "a10f61f79b8c")):(" " + I18n.Get("Immediately and without question.", "61ebda782109")));
        bossKeyButton.AccessibleDescription=hint;
        bossModeButton.AccessibleDescription=exit;
        actionTips.SetToolTip(bossKeyButton,hint);
        actionTips.SetToolTip(bossModeButton,exit);
        bossKeyButton.Visible=options.BossKey;
        bossModeButton.Visible=options.BossMode;
    }

    internal void BossDownloadCeiling(int bytesPerSecond)=>engine.SetBossDownloadCeiling(bytesPerSecond);

    internal void AutostartResumed()=>Report(DesktopStartupPause.Pending
        ?I18n.Get("Boss Mode for this profile is finished. The autostart pause of another profile is still active.", "5277b381e751")
        :I18n.Get("Boss Mode is over. The previous autostart setting is back.", "bfecdd5f0753"));
}
