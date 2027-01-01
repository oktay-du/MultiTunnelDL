using System;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using MultiTunnelDL.Core;

class Window
{
    [STAThread]
    static int Main()
    {
        OfflineTestGuard.Seal();
        Application.EnableVisualStyles();
        var type = Assembly.LoadFrom(System.IO.Path.Combine(AppContext.BaseDirectory, "MultiTunnelDL.dll"))
            .GetType("SettingsNavigator", true);
        using var owner = new Form { Width = 1050, Height = 720 };
        using var nav = (Control)Activator.CreateInstance(type, true);
        nav.Dock = DockStyle.Fill;
        owner.Controls.Add(nav);
        object Call(string name, params object[] args) =>
            type.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(nav, args);
        var draft = new TextBox { Text = "original" };
        var embedded = new Form { Text = "test" };
        Call("Add", "General", "Download", (Func<Control>)(() => draft));
        Call("Add", "Support", "Version", (Func<Control>)(() => embedded));
        Call("Add", "Support", "Failure", (Func<Control>)(() => throw new InvalidOperationException()));
        Call("Rebuild");
        owner.Show();
        Application.DoEvents();
        void Check(bool ok, string label)
        {
            if (!ok) throw new Exception(label);
            Console.WriteLine("PASS UI " + label);
        }
        var tree = (TreeView)nav.Controls.Find("settingsTree", true).Single();
        var search = (TextBox)nav.Controls.Find("settingsSearch", true).Single();
        Check(tree.Nodes.Count == 2 && !(bool)Call("Back"), "groups and empty history");
        Call("SelectPage", "Download");
        Check(draft.Visible, "first editor visible");
        draft.Text = "draft";
        search.Text = "support vers";
        Check(tree.Nodes.Count == 1 && tree.Nodes[0].Nodes.Count == 1, "multi-term filter");
        Call("SelectPage", "Version");
        Application.DoEvents();
        Check(embedded.Visible && !embedded.TopLevel && !draft.Visible && Application.OpenForms.Cast<Form>()
            .Count(f => f.TopLevel && f.Visible) == 1, "one top-level window");
        Check((bool)Call("Back") && draft.Visible && draft.Text == "draft" && search.Text == "", "preserve draft");
        search.Text = "no-such-entry";
        Check(tree.Nodes.Count == 1 && tree.Nodes[0].FirstNode == null, "no search matches");
        search.Clear();
        Call("SelectPage", "unknown");
        Check(draft.Visible, "invalid selection ignored");
        Call("SelectPage", "Failure");
        Check(!draft.Visible && (bool)Call("Back") && draft.Visible, "recover after failed editor");
        ((Button)nav.Controls.Find("allSettings", true).Single()).PerformClick();
        Application.DoEvents();
        Check(!draft.Visible && tree.SelectedNode == null, "overview");
        owner.Close();
        OfflineTestGuard.Verify();
        return 0;
    }
}
