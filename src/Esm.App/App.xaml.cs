using System.Windows;
using System.Windows.Threading;
using Esm.App.Services;
using Esm.App.ViewModels;
using Esm.App.Views;

namespace Esm.App;

public partial class App : Application
{
    Mutex? _single;
    EventWaitHandle? _showSignal;
    TrayIcon? _tray;
    MainViewModel? _vm;
    MainWindow? _window;
    bool _exiting;
    bool _exitPending;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var opt = AppOptions.Parse(e.Args);

        // one manager per folder: a second start just brings the first one to the front
        _single = new Mutex(true, @"Local\" + opt.InstanceId, out var first);
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\" + opt.InstanceId + "_show");
        if (!first)
        {
            _showSignal.Set();
            Shutdown();
            return;
        }
        ThreadPool.RegisterWaitForSingleObject(_showSignal, (_, _) => Dispatcher.BeginInvoke(ShowWindow), null, -1, false);

        DispatcherUnhandledException += OnUnhandled;
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        _vm = new MainViewModel(opt, Dispatcher);
        _vm.ShowRequested += ShowWindow;
        _vm.RestartRequested += RestartApp;
        _window = new MainWindow(_vm);
        _vm.BeforeClientMode = _window.StopAdditionalOnExit;
        _window.Closing += OnWindowClosing;
        _tray = new TrayIcon(_vm, () => _ = ExitAsync());

        if (opt.Minimized)
        {
            _window.WindowState = WindowState.Minimized;
            _window.Show();
            if (_vm.S.CloseToTray) _window.Hide();
        }
        else _window.Show();

        if (opt.ShotsDir is { } shots)
        {
            _ = RunShotsAsync(shots, opt.ShotsLive, opt.ShotsHost, opt.ShotsProfileLive, opt.ShotsModsLive);
            return;
        }
        _ = _vm.InitializeAsync();
    }

    async Task RunShotsAsync(string dir, bool live, bool host, bool profileLive, bool modsLive)
    {
        try
        {
            await _vm!.InitializeAsync();
            if (_vm.IsClient) await ShotRunner.RunClientAsync(_window!, _vm, dir, live);
            else if (host) await ShotRunner.RunHostAsync(_window!, _vm, dir);
            else await ShotRunner.RunAsync(_window!, _vm, dir, live, profileLive, modsLive);
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(dir, "shots-error.txt"), ex.ToString());
        }
        await _vm!.FlushSaveAsync();
        _vm.Server.Closing = true;
        _vm.ShutdownRemote();
        _exiting = true;
        _tray?.Dispose();
        _tray = null;
        _window?.Close();
        Shutdown();
    }

    void ShowWindow()
    {
        if (_window is null) return;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        _window.Topmost = true;  // reliably come to the front
        _window.Topmost = false;
        _window.Focus();
    }

    void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_exiting || _vm is null) return;
        e.Cancel = true;
        Dispatcher.BeginInvoke(() =>
        {
            if (_exiting || _vm is null) return;
            if (_vm.S.CloseToTray && _vm.IsLocal)
            {
                _vm.FlushSave();
                _window!.Hide();
                _tray?.ShowHiddenHint();
            }
            else _ = ExitAsync();
        });
    }

    /// <summary>Exit the manager. With a running server: stop it (saves) or leave it running.</summary>
    public async Task ExitAsync()
    {
        if (_exitPending || _exiting) return;
        _exitPending = true;
        try
        {
            if (_window is { } window && (window.ProfilesRunning || window.ProfilesBusy))
            {
                ShowWindow();
                if (!await window.StopAdditionalOnExit()) return;
            }
            await ExitCoreAsync();
        }
        finally { _exitPending = false; }
    }

    async Task ExitCoreAsync()
    {
        if (_vm is null || _exiting) return;
        if (_vm.UpdateGameCommand.IsRunning)
        {
            ShowWindow();
            await _window!.InfoAsync(Loc.T("Update läuft", "Update in progress"),
                Loc.T("Bitte warte, bis das Serverupdate abgeschlossen ist.", "Please wait for the server update to finish."));
            return;
        }
        if (_vm.IsClient) await _vm.FlushSaveAsync(); // the server keeps running on the server PC
        else _vm.FlushSave();
        if (_vm.IsLocal && (_vm.Server.IsRunning || _vm.Server.IsBusy))
        {
            ShowWindow();
            var choice = await _window!.AskExitAsync();
            if (choice == ExitChoice.Cancel) return;
            _vm.Server.Closing = true;
            if (choice == ExitChoice.StopServer)
            {
                _window.ShowBusy(Loc.T("Server wird gespeichert und beendet …", "Saving and stopping the server …"));
                await _vm.Server.StopAsync();
            }
        }
        _vm.Server.Closing = true;
        _exiting = true;
        _tray?.Dispose();
        _tray = null;
        _window?.Close();
        Shutdown();
    }

    /// <summary>Starts a fresh copy of the manager (same folder and options) and ends this one.</summary>
    void RestartApp()
    {
        if (_vm is null || _exiting || _exitPending) return;
        _exiting = true;
        _vm.Server.Closing = true;
        _vm.ShutdownRemote();
        _tray?.Dispose();
        _tray = null;
        try { _single?.ReleaseMutex(); } catch (ApplicationException) { /* not owned */ }
        _single?.Dispose();
        _single = null;
        var psi = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        foreach (var a in Environment.GetCommandLineArgs().Skip(1))
            if (!a.Equals(Esm.Core.WindowsAutostart.Argument, StringComparison.OrdinalIgnoreCase) && !a.Equals("--minimized", StringComparison.OrdinalIgnoreCase))
                psi.ArgumentList.Add(a);
        System.Diagnostics.Process.Start(psi);
        _window?.Close();
        Shutdown();
    }

    void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            var path = Path.Combine(_vm?.ConfigPath is { } c ? Path.GetDirectoryName(c)! : AppContext.BaseDirectory, "error.log");
            File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {e.Exception}\n\n");
            _vm?.AddConsole(Esm.Core.LogKind.Error, Loc.T("Interner Fehler (Details in error.log): ", "Internal error (details in error.log): ") + e.Exception.Message);
        }
        catch { /* never crash while reporting a crash */ }
        e.Handled = true; // keep watching the server
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _vm?.ShutdownRemote();
        _vm?.Server.Dispose();
        _single?.Dispose();
        base.OnExit(e);
    }
}

public enum ExitChoice { Cancel, StopServer, KeepServer }
