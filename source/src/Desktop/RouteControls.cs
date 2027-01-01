using MultiTunnelDL.Core;

internal static class RouteControls
{
    internal static string Label(IntakeRoute route)
    {
        var sign = route.Offline ? "✕ " : route.Slow ? "🐢 " : "";
        return sign + route.Name + (route.Exit is string ip ? $" · {ip}" : "") +
            (route.Account is string account ? $" · {account}" : "") +
            (route.Capability?.Confirmed == true ? (" " + I18n.Get("· Service confirmed", "6601b7616892")) : route.Capability?.Status == "failed" ? (" " + I18n.Get("· Test failed", "19aebfbb5e4b")) : "") +
            (route.Usage is { } usage ? $" · {usage.Active} active · {usage.Completed24Hours?.ToString() ?? "—"} in 24 h" : "");
    }

    internal static Color TextColor(IntakeRoute route, Color normal) =>
        route.Offline ? Color.IndianRed : route.Slow ? Color.DarkOrange : route.InUse ? Color.Gray : normal;

    internal static CheckBox DirectCheckBox(Engine engine, string scope, string? text = null)
    {
        var item = new CheckBox { Checked = engine.DirectAllowed(scope), Text = text ?? I18n.Get("Allowance without additional tunnels", "b046c6c7d6f5"), AutoSize = true };
        bool restoring = false;
        item.CheckedChanged += (_, _) =>
        {
            if (restoring) return;
            var name = Engine.DirectServiceOptions.First(option => option.Id == scope).Name;
            if (item.Checked && MessageBox.Show(item.FindForm(),
                $"{I18n.Get("For", "6dd86f1d7a22")} {name} {I18n.Get("The remote location sees its public source IP. Internet without VPN also needs confirmation under Host-VPN.", "2a3a8e298a9b")}",
                "Sharing a visible IP address?", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                Restore();
                return;
            }
            try { engine.SetDirectService(scope, item.Checked); }
            catch (Exception error)
            {
                Restore();
                MessageBox.Show(item.FindForm(), error.Message, "Verbindungsfreigabe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        return item;

        void Restore()
        {
            restoring = true;
            item.Checked = engine.DirectAllowed(scope);
            restoring = false;
        }
    }
}
