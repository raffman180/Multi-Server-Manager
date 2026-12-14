using Esm.App.ViewModels;
using Esm.Core;
using Forms = System.Windows.Forms;

namespace Esm.App.Services;

/// <summary>Notification-area icon: shows the server state, opens the window, start/stop/exit from the menu.</summary>
public sealed class TrayIcon : IDisposable
{
    readonly Forms.NotifyIcon _icon;
    readonly MainViewModel _vm;
    readonly Forms.ToolStripMenuItem _open, _start, _stop, _restart, _exit;
    bool _hintShown;

    public TrayIcon(MainViewModel vm, Action exit)
    {
        _vm = vm;
        var ico = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"))!.Stream;
        _open = new Forms.ToolStripMenuItem("", null, (_, _) => vm.RequestShow());
        _start = new Forms.ToolStripMenuItem("", null, (_, _) => vm.StartCommand.Execute(null));
        _stop = new Forms.ToolStripMenuItem("", null, (_, _) => vm.StopCommand.Execute(null));
        _restart = new Forms.ToolStripMenuItem("", null, (_, _) => vm.RestartCommand.Execute(null));
        _exit = new Forms.ToolStripMenuItem("", null, (_, _) => exit());
        _open.Font = new System.Drawing.Font(_open.Font, System.Drawing.FontStyle.Bold);
        var menu = new Forms.ContextMenuStrip();
        menu.Items.AddRange([_open, new Forms.ToolStripSeparator(), _start, _stop, _restart, new Forms.ToolStripSeparator(), _exit]);
        _icon = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(ico),
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) vm.RequestShow(); };
        vm.TrayChanged += Update;
        Update();
    }

    public void Update()
    {
        _open.Text = Loc.T("Manager öffnen", "Open manager");
        _start.Text = Loc.T("Server starten", "Start server");
        _stop.Text = Loc.T("Server stoppen (speichert)", "Stop server (saves)");
        _restart.Text = Loc.T("Server neu starten", "Restart server");
        _exit.Text = Loc.T("Manager beenden …", "Exit manager …");
        _start.Enabled = _vm.State == ServerState.Offline;
        _stop.Enabled = _restart.Enabled = _vm.State is ServerState.Starting or ServerState.Online;
        var text = $"Enshrouded Server – {_vm.StatusText}";
        if (_vm.IsOnline) text += Loc.T($" · {_vm.PlayerCount} Spieler", $" · {_vm.PlayerCount} players");
        _icon.Text = text.Length > 63 ? text[..63] : text;
    }

    /// <summary>One-time hint when the window goes to the tray.</summary>
    public void ShowHiddenHint()
    {
        if (_hintShown) return;
        _hintShown = true;
        _icon.ShowBalloonTip(4000, "Multi Server Manager",
            Loc.T("Läuft weiter im Infobereich und überwacht den Server. Rechtsklick für Start, Stopp und Beenden.",
                  "Keeps running in the notification area and watches the server. Right-click for start, stop and exit."),
            Forms.ToolTipIcon.Info);
    }

    public void Dispose()
    {
        _vm.TrayChanged -= Update;
        _icon.Visible = false;
        _icon.Dispose();
    }
}
