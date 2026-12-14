using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Esm.App.ViewModels;
using Esm.App.Views;
using Esm.Core;

namespace Esm.App.Services;

/// <summary>
/// Check mode (--shots): renders every page at the two reference sizes to PNG, then exits.
/// With --shots-live it also starts the server from the UI, captures it online and stops it cleanly.
/// </summary>
internal static class ShotRunner
{
    static readonly string[] Pages = ["dashboard", "players", "settings", "rules", "groups", "backups", "json", "help"];

    public static async Task RunAsync(MainWindow w, MainViewModel vm, string dir, bool live, bool profileLive = false, bool modsLive = false)
    {
        Directory.CreateDirectory(dir);
        var log = new List<string>();
        void Note(string text) { log.Add($"{DateTime.Now:HH:mm:ss} {text}"); File.WriteAllLines(Path.Combine(dir, "shots-log.txt"), log); }

        async Task Settle(int ms = 600)
        {
            await Task.Delay(ms);
            await w.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }

        async Task Shot(string name, int ms = 600)
        {
            await Settle(ms);
            Save(w, Path.Combine(dir, name + ".png"));
            Note("shot " + name);
        }

        async Task ScrollShots(string name)
        {
            await Settle();
            if (FindVisibleScroll(w) is not { } scroll || scroll.ScrollableHeight <= 0) return;
            var steps = (int)Math.Ceiling(scroll.ScrollableHeight / (scroll.ViewportHeight * 0.85));
            for (var i = 1; i <= steps; i++)
            {
                scroll.ScrollToVerticalOffset(Math.Min(scroll.ScrollableHeight, i * scroll.ViewportHeight * 0.85));
                await Shot($"{name}-{i}", 400);
            }
            scroll.ScrollToTop();
        }

        w.WindowState = WindowState.Normal;
        foreach (var (wd, ht) in new[] { (1280, 800), (1100, 720) })
        {
            w.Width = wd;
            w.Height = ht;
            foreach (var p in Pages)
            {
                vm.NavigateCommand.Execute(p);
                await Shot($"{wd}x{ht}_{p}");
            }
        }

        w.Width = 1280;
        w.Height = 800;

        foreach (var profile in w.SelectableProfiles)
        {
            w.ShowProfile(profile);
            w.Width = 1100;
            w.Height = 720;
            foreach (var page in new[] { "dashboard", "settings", "config", "backups" })
            {
                profile.Page = page;
                await Shot($"profile-{profile.Profile.Game}-{page}");
            }
            // the long settings page, section by section
            profile.Page = "settings";
            await Settle();
            if (FindVisibleScroll(w) is { } scroll && scroll.ScrollableHeight > 0)
            {
                var steps = (int)Math.Ceiling(scroll.ScrollableHeight / (scroll.ViewportHeight * 0.85));
                for (var i = 1; i <= steps; i++)
                {
                    scroll.ScrollToVerticalOffset(Math.Min(scroll.ScrollableHeight, i * scroll.ViewportHeight * 0.85));
                    await Shot($"profile-{profile.Profile.Game}-settings-{i}", 400);
                }
                scroll.ScrollToTop();
            }
            profile.FieldFilter = profile.Profile.Game switch { ProfileGame.ConanExiles => "XP", ProfileGame.Soulmask => "Tier", _ => "port" };
            await Shot($"profile-{profile.Profile.Game}-search");
            profile.FieldFilter = "zzzz";
            await Shot($"profile-{profile.Profile.Game}-search-none");
            profile.FieldFilter = "";

            if (profile.HasModsPage)
            {
                var tag = $"{profile.Profile.Game}-{profile.Profile.Name.Replace(' ', '_')}";
                profile.Page = "mods";
                await Shot($"mods-{tag}-1", 1500);
                if (modsLive) await ModsLiveAsync(w, profile, tag, Shot, Note);
                await ScrollShots($"mods-{tag}-scroll");
            }
        }
        if (profileLive)
        {
            foreach (var profile in w.SelectableProfiles.Where(p => p.Profile.Game == ProfileGame.Dragonwilds))
            {
                try { await ProfileLiveAsync(w, profile, Shot, Note); }
                finally
                {
                    // never leave a test server behind, even when a check fails
                    foreach (var (pid, name) in ProfileServer.ProcessesInFolder(profile.Profile.Folder))
                    {
                        Note($"cleanup: ending {name} {pid}");
                        try { using var left = Process.GetProcessById(pid); left.Kill(entireProcessTree: true); left.WaitForExit(15000); }
                        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
                    }
                }
            }
        }
        w.SelectLegacyProfile();
        w.Width = 1280;
        w.Height = 800;

        // the lower half of the long pages
        foreach (var p in new[] { "settings", "rules", "groups" })
        {
            vm.NavigateCommand.Execute(p);
            await Settle();
            if (FindVisibleScroll(w) is { } sv)
            {
                sv.ScrollToVerticalOffset(sv.ScrollableHeight * 0.55);
                await Shot($"1280x800_{p}_mid");
                sv.ScrollToEnd();
                await Shot($"1280x800_{p}_end");
                sv.ScrollToTop();
            }
        }

        // a dialog over the window
        vm.NavigateCommand.Execute("groups");
        var pending = w.ConfirmAsync("Gruppe entfernen", "Gruppe „Guest“ entfernen? Wer ihr Passwort benutzt, kommt danach nicht mehr auf den Server.",
            "Entfernen", "Abbrechen", danger: true);
        await Shot("1280x800_dialog", 900);
        w.CloseDialogs();
        await pending;

        // English
        vm.Language = "English";
        foreach (var p in new[] { "dashboard", "settings", "rules" })
        {
            vm.NavigateCommand.Execute(p);
            await Shot("en_" + p);
        }
        vm.Language = "Deutsch";

        if (!live) return;

        vm.NavigateCommand.Execute("dashboard");
        Note("live: start");
        vm.StartCommand.Execute(null);
        await Shot("live_1_starting", 2500);
        var until = DateTime.Now.AddMinutes(4);
        while (vm.State != ServerState.Online && DateTime.Now < until) await Task.Delay(1000);
        Note("live: state " + vm.State);
        await Shot("live_2_online", 4000);
        for (var i = 0; i < 5; i++)
        {
            Note($"res cpu={vm.ServerCpuText} ram={vm.ServerRamText}");
            await Task.Delay(2000);
        }
        vm.NavigateCommand.Execute("players");
        await Shot("live_3_players");
        vm.NavigateCommand.Execute("settings");
        vm.ServerName = vm.ServerName + " ";   // a server setting while running → "applies after restart"
        vm.ServerName = vm.ServerName.TrimEnd();
        vm.NavigateCommand.Execute("dashboard");
        await Shot("live_4_pending", 1200);
        Note("live: stop");
        var stopping = vm.Server.StopAsync();
        await Shot("live_5_stopping", 400);
        await stopping;
        await Shot("live_6_stopped", 1500);
        Note("live: done, state " + vm.State);
    }

    // ===================================================================== extra profiles, live

    /// <summary>
    /// With a Dragonwilds TEST profile only: start, stop while waiting for the autosave, skip the wait, take over a
    /// server started outside the manager with its own console window and show the stuck stop. Ends every process it started.
    /// </summary>
    static async Task ProfileLiveAsync(MainWindow w, ProfileViewModel p, Func<string, int, Task> shot, Action<string> note)
    {
        w.ShowProfile(p);
        w.Width = 1280;
        w.Height = 800;
        p.Page = "dashboard";
        string Tail() => string.Join(" | ", p.LogText.Split('\n').TakeLast(3).Select(l => l.Trim()));
        async Task<bool> Until(Func<bool> condition, TimeSpan max)
        {
            var end = DateTime.Now + max;
            while (DateTime.Now < end) { if (condition()) return true; await Task.Delay(500); }
            return condition();
        }
        bool SessionUp() => p.LogText.Contains("UPDATE SESSION - complete", StringComparison.Ordinal);
        bool Saved() => p.LastSave.Length > 0 && char.IsDigit(p.LastSave[0]);

        // 1) stop waits for the next autosave
        note("profile live: start");
        await p.StartCommand.ExecuteAsync(null);
        note($"after start: running={p.Running} state={p.StateText} status='{p.Status}'");
        note("session up: " + await Until(SessionUp, TimeSpan.FromMinutes(3)));
        await shot("live-dw-1-running", 800);
        note("first save: " + await Until(Saved, TimeSpan.FromSeconds(100)) + " at " + p.LastSave);
        await Task.Delay(25000);   // a save from the last 20 seconds counts as fresh; stop later so the manager has to wait
        note("profile live: stop (should wait for the next save)");
        var stopping = p.StopCommand.ExecuteAsync(null);
        await Until(() => p.WaitingForSave, TimeSpan.FromSeconds(10));
        await shot("live-dw-2-waiting-for-save", 1500);
        var waitStart = DateTime.Now;
        await stopping;
        note($"stopped after waiting {(DateTime.Now - waitStart).TotalSeconds:F0}s: running={p.Running} stuck={p.Stuck} status='{p.Status}' log: {Tail()}");
        await shot("live-dw-3-stopped", 800);

        // 2) skip the wait
        note("profile live: start again");
        await p.StartCommand.ExecuteAsync(null);
        await Until(SessionUp, TimeSpan.FromMinutes(3));
        await Until(Saved, TimeSpan.FromSeconds(100));
        await Task.Delay(25000);
        var skipping = p.StopCommand.ExecuteAsync(null);
        note("skip: waiting shown " + await Until(() => p.WaitingForSave, TimeSpan.FromSeconds(10)));
        await Task.Delay(3000);
        p.SkipWaitCommand.Execute(null);
        var skipAt = DateTime.Now;
        await skipping;
        note($"skip: stopped {(DateTime.Now - skipAt).TotalSeconds:F1}s after skip: running={p.Running} status='{p.Status}' log: {Tail()}");

        // 3) a server started outside the manager with its own console window (like older versions did)
        var exe = Path.Combine(p.Profile.Folder, @"RSDragonwilds\Binaries\Win64\RSDragonwildsServer-Win64-Shipping.exe");
        var port = p.Profile.Startup.GetValueOrDefault("Port", "7787");
        using var foreign = Process.Start(new ProcessStartInfo(exe, $"-log -NewConsole -Port={port}") { WorkingDirectory = Path.GetDirectoryName(exe)!, UseShellExecute = false })!;
        note($"foreign server PID {foreign.Id}");
        await Task.Delay(6000);
        try
        {
            await p.StartCommand.ExecuteAsync(null);   // takes it over instead of starting a second one
            note($"takeover: running={p.Running} status='{p.Status}'");
            await shot("live-dw-4-adopted", 1000);
            await p.StopCommand.ExecuteAsync(null);
            note($"stop of foreign: stuck={p.Stuck} running={p.Running} status='{p.Status}'");
            await shot("live-dw-5-stuck", 800);
        }
        finally
        {
            if (!foreign.HasExited) { foreign.Kill(entireProcessTree: true); foreign.WaitForExit(15000); }
        }
        await Until(() => !p.Running, TimeSpan.FromSeconds(10));
        await Task.Delay(1500);
        await shot("live-dw-6-after-kill", 800);
        note($"after kill: running={p.Running} stuck={p.Stuck} state={p.StateText}");
    }

    // ===================================================================== remote access

    static Func<string, int, Task> Shooter(MainWindow w, string dir, Action<string> note) => async (name, ms) =>
    {
        await Task.Delay(ms);
        await w.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Save(w, Path.Combine(dir, name + ".png"));
        note("shot " + name);
    };

    /// <summary>
    /// Mods end to end in a test folder: Minecraft installs its server type and a Modrinth mod with dependencies,
    /// Soulmask adds Workshop IDs, Conan downloads a Workshop mod with SteamCMD into modlist.txt.
    /// </summary>
    static async Task ModsLiveAsync(MainWindow w, ProfileViewModel p, string tag, Func<string, int, Task> shot, Action<string> note)
    {
        async Task Run(System.Windows.Input.ICommand command, object? parameter = null)
        {
            if (command is CommunityToolkit.Mvvm.Input.IAsyncRelayCommand async) await async.ExecuteAsync(parameter);
            else command.Execute(parameter);
            note($"{tag}: {p.Status}");
        }

        if (p.IsMinecraft && p.Profile.InstallPending)
        {
            await Run(p.InstallCommand);
            note($"{tag}: installed jar={p.Profile.Jar} java={p.Profile.Java} type={p.Profile.ServerType} version={p.Profile.MinecraftVersion}");
            p.Page = "mods";
            await shot($"mods-{tag}-2-installed", 800);
        }
        if (p.CanSearchMods)
        {
            p.ModQuery = "";
            await Run(p.SearchModsCommand);
            note($"{tag}: popular {p.ModResults.Count}: {string.Join(" | ", p.ModResults.Take(5).Select(r => r.Title))} — {p.ModSearchInfo}");
            await shot($"mods-{tag}-3-popular", 1500);
            p.ModQuery = p.IsMinecraft ? (p.Loader == MinecraftLoader.Paper ? "luckperms" : "lithium") : p.IsSoulmask ? "storage" : "pippi";
            await Run(p.SearchModsCommand);
            note($"{tag}: search '{p.ModQuery}' {p.ModResults.Count}: {string.Join(" | ", p.ModResults.Take(5).Select(r => r.Title))}");
            await shot($"mods-{tag}-4-search", 1500);
        }
        if (p.IsMinecraft && p.ModResults.FirstOrDefault() is { } first && !p.ModsUnavailable)
        {
            await Run(p.InstallModCommand, first);
            note($"{tag}: mods now: {string.Join(" | ", p.Mods.Select(m => $"{m.Title} [{m.Details}]"))}");
            await Run(p.CheckModUpdatesCommand);
            await shot($"mods-{tag}-5-installed", 800);
            if (p.Mods.FirstOrDefault() is { } mod)
            {
                await Run(p.ToggleModCommand, mod);
                note($"{tag}: after toggle: {string.Join(" | ", p.Mods.Select(m => $"{m.Title} on={m.Enabled}"))}");
                await shot($"mods-{tag}-6-toggled", 600);
                await Run(p.ToggleModCommand, p.Mods.First(m => !m.Enabled));
            }
        }
        if (p.IsWorkshopGame)
        {
            p.WorkshopInput = p.IsSoulmask ? "https://steamcommunity.com/sharedfiles/filedetails/?id=3324057706, 3325034091" : "880454836";
            await Run(p.AddWorkshopCommand);
            await Task.Delay(2500);
            note($"{tag}: list now: {string.Join(" | ", p.Mods.Select(m => $"{m.Title} [{m.Details}]"))}");
            await shot($"mods-{tag}-5-added", 1200);
            if (p.IsSoulmask && p.Mods.Count > 1)
            {
                await Run(p.MoveModDownCommand, p.Mods[0]);
                note($"{tag}: after move: {string.Join(",", p.Mods.Select(m => m.WorkshopId))} launch: {ProfileServer.LaunchArguments(p.Profile)}");
            }
        }
    }

    static async Task<bool> WaitFor(Func<bool> condition, TimeSpan timeout)
    {
        var until = DateTime.Now + timeout;
        while (!condition())
        {
            if (DateTime.Now > until) return false;
            await Task.Delay(250);
        }
        return true;
    }

    /// <summary>Server PC side: waits for a remote PC, captures the remote section, ends when the remote PC leaves.</summary>
    public static async Task RunHostAsync(MainWindow w, MainViewModel vm, string dir)
    {
        Directory.CreateDirectory(dir);
        var log = new List<string>();
        void Note(string text) { log.Add($"{DateTime.Now:HH:mm:ss} {text}"); File.WriteAllLines(Path.Combine(dir, "shots-log.txt"), log); }
        var shot = Shooter(w, dir, Note);
        w.WindowState = WindowState.Normal;
        w.Width = 1280;
        w.Height = 800;
        Note($"host: remote={vm.RemoteEnabled} status={vm.RemoteHostStatus}");
        vm.NavigateCommand.Execute("settings");
        await Task.Delay(600);
        if (FindVisibleScroll(w) is { } sv)
        {
            sv.ScrollToEnd();
            await shot("host_0_ready", 600);
        }
        var came = await WaitFor(() => vm.RemoteClientCount > 0, TimeSpan.FromSeconds(120));
        Note($"host: client came={came} text={vm.RemoteClientsText}");
        if (FindVisibleScroll(w) is { } sv2) sv2.ScrollToEnd();
        await shot("host_1_connected", 800);
        vm.NavigateCommand.Execute("dashboard");
        var seenOnline = false;
        var left = await WaitFor(() =>
        {
            seenOnline |= vm.State == ServerState.Online;
            return vm.RemoteClientCount == 0;
        }, TimeSpan.FromMinutes(9));
        Note($"host: client left={left} seenOnline={seenOnline} state={vm.State}");
        await shot("host_2_end", 800);
        foreach (var l in vm.Console.Where(l => l.Kind != LogKind.Server).TakeLast(40))
            Note($"host log [{l.Kind}] {l.Text}");
    }

    /// <summary>Remote PC side: connect (wrong key first), every page, a setting, start/stop the server on the server PC.</summary>
    public static async Task RunClientAsync(MainWindow w, MainViewModel vm, string dir, bool live)
    {
        Directory.CreateDirectory(dir);
        var log = new List<string>();
        void Note(string text) { log.Add($"{DateTime.Now:HH:mm:ss} {text}"); File.WriteAllLines(Path.Combine(dir, "shots-log.txt"), log); }
        var shot = Shooter(w, dir, Note);
        w.WindowState = WindowState.Normal;
        w.Width = 1280;
        w.Height = 800;

        await WaitFor(() => !vm.Searching, TimeSpan.FromSeconds(6));
        Note($"client: found {vm.FoundManagers.Count}: {string.Join(" | ", vm.FoundManagers.Select(m => m.Display))}");
        Note($"client: status={vm.RemoteStatus}");
        if (vm.FoundManagers.Count > 0) vm.SelectedManager = vm.FoundManagers[0];
        Note($"client: address={vm.ClientHostInput}");
        await shot("client_0_connect", 600);

        vm.ClientKeyInput = "AAAA-BBBB-CCCC-DDDD";
        vm.ConnectCommand.Execute(null);
        await Task.Delay(300);
        var rejected = await WaitFor(() => !vm.RemoteConnecting && vm.RemoteStatusIsError, TimeSpan.FromSeconds(20));
        Note($"client: wrong key rejected={rejected} connected={vm.RemoteConnected} status={vm.RemoteStatus}");
        await shot("client_1_wrongkey", 300);

        vm.ClientKeyInput = Environment.GetEnvironmentVariable("ESM_TEST_KEY") ?? "";
        vm.ConnectCommand.Execute(null);
        var connected = await WaitFor(() => vm.RemoteConnected, TimeSpan.FromSeconds(20));
        Note($"client: connected={connected} machine={vm.RemoteMachine} state={vm.State} setup={vm.IsSetupComplete} server={vm.ServerName} badge={vm.RemoteBadgeText}");
        if (!connected) return;
        Note($"client: console lines={vm.Console.Count} backups={vm.BackupList.Count} res={vm.ServerCpuText}/{vm.ServerRamText}");

        foreach (var p in Pages)
        {
            vm.NavigateCommand.Execute(p);
            await shot("client_" + p, 700);
        }
        vm.NavigateCommand.Execute("settings");
        await Task.Delay(500);
        if (FindVisibleScroll(w) is { } sv)
        {
            sv.ScrollToEnd();
            await shot("client_settings_end", 600);
            sv.ScrollToTop();
        }

        // a setting changed here must land in the server PC's file
        var original = vm.ServerName;
        vm.ServerName = original + " RT";
        await Task.Delay(2500);
        Note($"client: save status={vm.SaveStatus}");
        var hostCfg = Environment.GetEnvironmentVariable("ESM_TEST_HOSTCFG");
        if (hostCfg is not null && File.Exists(hostCfg))
            Note($"client: host file has new name={ManagerSettings.Load(hostCfg).ServerName == original + " RT"}");
        await shot("client_2_saved", 200);
        vm.ServerName = original;
        await Task.Delay(2500);
        if (hostCfg is not null && File.Exists(hostCfg))
            Note($"client: host file name restored={ManagerSettings.Load(hostCfg).ServerName == original}");

        vm.NavigateCommand.Execute("json");
        await Task.Delay(2000);
        Note($"client: json chars={vm.JsonText.Length} error={vm.JsonError} status={vm.JsonStatus}");

        if (live)
        {
            vm.NavigateCommand.Execute("dashboard");
            Note("client: start");
            vm.StartCommand.Execute(null);
            await shot("client_live_1_starting", 2500);
            var online = await WaitFor(() => vm.State == ServerState.Online, TimeSpan.FromMinutes(4));
            Note($"client: online={online} state={vm.State}");
            await shot("client_live_2_online", 4000);
            for (var i = 0; i < 5; i++)
            {
                Note($"client: res cpu={vm.ServerCpuText} ram={vm.ServerRamText}");
                await Task.Delay(2000);
            }
            Note($"client: uptime={vm.UptimeText} players={vm.PlayerCount}");
            vm.NavigateCommand.Execute("players");
            await shot("client_live_3_players", 1500);
            vm.NavigateCommand.Execute("dashboard");
            Note("client: stop");
            vm.StopCommand.Execute(null);
            var stopped = await WaitFor(() => vm.State == ServerState.Offline, TimeSpan.FromMinutes(2));
            Note($"client: stopped={stopped} state={vm.State}");
            await shot("client_live_4_stopped", 1500);
        }

        vm.DisconnectCommand.Execute(null);
        await WaitFor(() => !vm.RemoteConnected, TimeSpan.FromSeconds(10));
        await shot("client_3_disconnected", 800);
        Note($"client: done connected={vm.RemoteConnected} status={vm.RemoteStatus}");
    }

    static System.Windows.Controls.ScrollViewer? FindVisibleScroll(DependencyObject d)
    {
        if (d is UIElement { IsVisible: false }) return null;
        if (d is System.Windows.Controls.ScrollViewer { ScrollableHeight: > 0 } sv && sv.TemplatedParent is null) return sv;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            if (FindVisibleScroll(VisualTreeHelper.GetChild(d, i)) is { } r) return r;
        return null;
    }

    static void Save(Window w, string path)
    {
        if (w.Content is not FrameworkElement root) return;
        var dpi = VisualTreeHelper.GetDpi(w);
        var width = root.ActualWidth;
        var height = root.ActualHeight;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(w.Background, null, new Rect(0, 0, width, height));
            dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, width, height));
        }
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(width * dpi.DpiScaleX), (int)Math.Ceiling(height * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
