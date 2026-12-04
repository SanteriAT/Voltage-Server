using System.Windows;
using Forms = System.Windows.Forms;

namespace VoltageServer;

/// <summary>
/// The notification-area icon. Closing the window hides it here while the server keeps running;
/// "Exit Voltage Server" in the icon's menu stops the server and quits.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ToolStripMenuItem _status;
    private bool _toldAboutTray;

    public TrayIcon(Action open, Action pair, Action exit)
    {
        var menu = new Forms.ContextMenuStrip();
        _status = new Forms.ToolStripMenuItem("Starting…") { Enabled = false };
        menu.Items.Add(_status);
        menu.Items.Add(new Forms.ToolStripSeparator());
        var openItem = new Forms.ToolStripMenuItem("Open Voltage Server", null, (_, _) => open());
        openItem.Font = new System.Drawing.Font(openItem.Font, System.Drawing.FontStyle.Bold);
        menu.Items.Add(openItem);
        menu.Items.Add(new Forms.ToolStripMenuItem("Pair a phone…", null, (_, _) => pair()));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(new Forms.ToolStripMenuItem("Exit Voltage Server", null, (_, _) => exit()));

        _icon = new Forms.NotifyIcon
        {
            Icon = LoadIcon(),
            Text = "Voltage Server",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) open(); };
    }

    private static System.Drawing.Icon LoadIcon()
    {
        var info = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/VoltageServer.ico"));
        using var s = info!.Stream;
        // Small icon size for the notification area (follows display scaling).
        return new System.Drawing.Icon(s, Forms.SystemInformation.SmallIconSize);
    }

    /// <summary>Hover text and the first menu line, e.g. "Running · port 5443 · 3 phones".</summary>
    public void SetStatus(string status)
    {
        _status.Text = status;
        var tip = "Voltage Server · " + status;
        _icon.Text = tip.Length > 127 ? tip[..127] : tip;
    }

    /// <summary>Shown the first time the window goes to the tray in a session.</summary>
    public void NotifyHidden()
    {
        if (_toldAboutTray) return;
        _toldAboutTray = true;
        _icon.ShowBalloonTip(4000, "Voltage Server is still running",
            "Phones can still connect. Click the icon to open it again, or right-click it to exit.", Forms.ToolTipIcon.None);
    }

    /// <summary>Started minimized: say once where the server is.</summary>
    public void NotifyStartedHidden()
    {
        _toldAboutTray = true;
        _icon.ShowBalloonTip(4000, "Voltage Server is running",
            "It started minimized. Click the icon to open it, or right-click it to exit.", Forms.ToolTipIcon.None);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
