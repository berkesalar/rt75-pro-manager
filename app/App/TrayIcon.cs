using System.Drawing;
using System.Windows.Forms;

namespace Rt75.App;

/// <summary>The icon next to the clock. Its menu is made anew each time it opens.</summary>
sealed class TrayIcon : IDisposable
{
    readonly NotifyIcon icon;

    public TrayIcon(MainWindow window, Action quit)
    {
        var menu = new ContextMenuStrip();
        menu.Opening += (_, e) =>
        {
            menu.Items.Clear();
            var open = menu.Items.Add("Open", null, (_, _) => window.Reveal());
            open.Font = new Font(open.Font, FontStyle.Bold);
            var presets = new ToolStripMenuItem("Presets");
            foreach (string name in window.PresetNames)
                presets.DropDownItems.Add(name.Replace("&", "&&"), null, (_, _) => window.UsePreset(name));
            presets.Enabled = presets.DropDownItems.Count > 0;
            menu.Items.Add(presets);
            menu.Items.Add(window.IsPaused ? "Resume" : "Pause", null, (_, _) => window.TogglePause());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quit", null, (_, _) => quit());
            e.Cancel = false;       // it starts out cancelled because the menu was empty
        };
        icon = new()
        {
            Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!), Text = Rows.AppName, ContextMenuStrip = menu, Visible = true
        };
        window.LinkChanged += () => icon.Text = $"{Rows.AppName}\n{LinkBadge.Describe(window.LinkNow)}".Trim();
        icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) window.Reveal(); };
        icon.BalloonTipClicked += (_, _) => window.Reveal();
    }

    public void SayStillRunning() =>
        icon.ShowBalloonTip(5000, "Still running", "The lighting keeps going. Right-click this icon and choose Quit to stop it.", ToolTipIcon.None);

    public void Dispose()
    {
        icon.Visible = false;
        icon.Dispose();
    }
}
