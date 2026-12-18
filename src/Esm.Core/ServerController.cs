using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Esm.Core;

public enum ServerState { Offline, Updating, Starting, Online, Stopping }

public enum LogKind { System, Warning, Error, Backup, Server }

public sealed record LogEntry(DateTime Time, LogKind Kind, string Text);

/// <summary>Things the controller has to ask the UI about (dialogs). Unattended starts never ask.</summary>
public interface IStartPrompts
{
    /// <summary>A server started outside this manager is running. Stop it cleanly and start ours?</summary>
    Task<bool> ConfirmStopForeignAsync(IReadOnlyList<int> pids);

    /// <summary>No group with kick/ban rights has a password. Start anyway?</summary>
    Task<bool> ConfirmNoAdminPasswordAsync();
}

/// <summary>
/// Runs one Enshrouded server: start (with optional SteamCMD update), clean Ctrl+C stop, crash restart,
/// live log, ready detection, player tracking and timed backups. Thread-safe; events fire on worker threads.
/// </summary>
public sealed partial class ServerController : IServerControl
{
    [GeneratedRegex("Savegame deserialization took")]
    private static partial Regex ReReady();

    [GeneratedRegex(@"Player '([^']+)' logged in", RegexOptions.IgnoreCase)]
    private static partial Regex ReJoin();

    [GeneratedRegex(@"(?:Remove Entity for Player|Player) '([^']+)'(?: disconnected| logged out|$| left)", RegexOptions.IgnoreCase)]
    private static partial Regex ReLeave();

    readonly Func<ManagerSettings> _settings;
    readonly Lock _gate = new();
    Process? _proc;
    CancellationTokenSource? _runCts;
    volatile bool _stopRequested;
    volatile bool _pendingRestart;
    bool _adminPwConfirmed;
    DateTime? _logReadyAt;
    readonly Dictionary<string, DateTime> _logPlayers = new(StringComparer.Ordinal);

    public ServerController(Func<ManagerSettings> settings)
    {
        _settings = settings;
    }

    // ---- observable state ----
    public ServerState State { get; private set; } = ServerState.Offline;
    public DateTime? StartedAt { get; private set; }
    public int? Pid => _proc is { HasExited: false } p ? p.Id : null;
    public bool IsRunning => _proc is { HasExited: false };
    public bool IsBusy => State is ServerState.Updating or ServerState.Starting or ServerState.Stopping;
    public DateTime? LastBackup { get; private set; }

    /// <summary>Set while the app shuts down: no crash restarts any more.</summary>
    public bool Closing { get; set; }

    /// <summary>Time to wait before the crash restart (tests shorten it).</summary>
    public TimeSpan CrashRestartDelay { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How long a clean stop may take before the process is killed.</summary>
    public TimeSpan StopTimeout { get; set; } = TimeSpan.FromSeconds(60);

    public event Action<ServerState>? StateChanged;
    public event Action<LogEntry>? Log;
    public event Action<string>? ServerOutput;
    public event Action? PlayersChanged;
    public event Action<string>? BackupCreated;

    public IReadOnlyDictionary<string, DateTime> LogPlayers
    {
        get { lock (_logPlayers) return new Dictionary<string, DateTime>(_logPlayers); }
    }

    void SetState(ServerState s)
    {
        if (State == s) return;
        State = s;
        StateChanged?.Invoke(s);
    }

    bool German => _settings().German;
    void Write(LogKind kind, string de, string en) => Log?.Invoke(new LogEntry(DateTime.Now, kind, German ? de : en));

    /// <summary>Manual dashboard update, independent of the update-on-start setting.</summary>
    public async Task<string> UpdateGameAsync(IProgress<string> output)
    {
        var s = _settings();
        var target = s.InstallDir.Trim();
        var steam = s.SteamCmdPath.Trim();
        var exe = Path.Combine(target, GameData.ServerExeName);
        if (!File.Exists(steam))
            throw new FileNotFoundException(Text.T("Wähle SteamCMD unter Einstellungen → Pfade.", "Select SteamCMD in Settings → Paths."));
        if (target.Length == 0 || !File.Exists(exe) || !string.Equals(Path.GetFullPath(exe), Path.GetFullPath(s.ExePath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(Text.T("Prüfe den Serverordner und die EXE unter Einstellungen → Pfade.",
                "Check the server folder and executable in Settings → Paths."));

        void EnsureOffline()
        {
            if (IsRunning || Closing || ProcessTools.FindServerPids().Count != 0)
                throw new InvalidOperationException(Text.T("Stoppe zuerst den Enshrouded-Server.", "Stop the Enshrouded server first."));
        }

        lock (_gate)
        {
            if (IsBusy) throw new InvalidOperationException(Text.T("Server beschäftigt.", "Server busy."));
            EnsureOffline();
            SetState(ServerState.Updating);
        }
        try
        {
            var world = s.SavegameDir;
            var storage = s.BackupDir;
            output.Report(Text.T("Spielstände werden gesichert …", "Backing up saves …"));
            if (await Task.Run(() => ProfileBackups.Create(world, storage, "preupdate")) is { } path)
                BackupCreated?.Invoke(path);
            var result = await SteamCmd.UpdateInstalledAsync(steam, target, GameData.AppId, null, EnsureOffline, output);
            if (!File.Exists(exe)) throw new FileNotFoundException(GameData.ServerExeName);
            return result;
        }
        finally { SetState(ServerState.Offline); }
    }

    // ---------------------------------------------------------------- start

    /// <summary>
    /// Starts the server. Unattended (auto-start, crash or daily restart): never asks, skips on problems.
    /// Returns true if a start (or update + start) was begun.
    /// </summary>
    public async Task<bool> StartAsync(bool unattended, IStartPrompts? prompts = null)
    {
        lock (_gate)
        {
            if (IsRunning || IsBusy || Closing) return false;
        }
        var s = _settings();
        var exe = s.ExePath.Trim();
        if (!File.Exists(exe))
        {
            Write(LogKind.Error, $"{GameData.ServerExeName} nicht gefunden – Start abgebrochen. Pfad in den Einstellungen prüfen.",
                                 $"{GameData.ServerExeName} not found – start cancelled. Check the path in Settings.");
            return false;
        }
        if (s.InstallDir.Trim().Length == 0) s.InstallDir = Path.GetDirectoryName(exe)!;

        var others = ProcessTools.FindServerPids().Where(p => p != Pid).ToList();
        if (others.Count > 0)
        {
            var list = string.Join(", ", others);
            if (unattended || prompts is null)
            {
                Write(LogKind.Warning, $"Es läuft bereits ein Enshrouded-Server ohne diesen Manager (PID {list}). Start übersprungen.",
                                       $"An Enshrouded server is already running outside this manager (PID {list}). Start skipped.");
                return false;
            }
            if (!await prompts.ConfirmStopForeignAsync(others)) return false;
            if (!await StopForeignAsync(others)) return false;
            await Task.Delay(2000);
        }

        if (!s.HasAdminPassword && !_adminPwConfirmed)
        {
            if (unattended || prompts is null)
            {
                Write(LogKind.Warning, "Kein Admin-Passwort gesetzt – automatischer Start abgebrochen. Bitte unter „Gruppen“ setzen.",
                                       "No admin password set – automatic start cancelled. Set one under “Groups”.");
                return false;
            }
            if (!await prompts.ConfirmNoAdminPasswordAsync()) return false;
            _adminPwConfirmed = true;
        }

        // A manual update may have started while a start prompt was open.
        if (IsRunning || IsBusy || Closing) return false;
        _stopRequested = false;
        if (s.AutoUpdateGame)
        {
            var cmd = s.SteamCmdPath.Trim();
            if (File.Exists(cmd) && Directory.Exists(s.InstallDir))
            {
                SetState(ServerState.Updating);
                Write(LogKind.System, "Suche per SteamCMD nach Updates …", "Checking for updates via SteamCMD …");
                int rc;
                try { rc = await SteamCmd.AppUpdateAsync(cmd, s.InstallDir, showWindow: false); }
                catch (Exception e) { rc = -1; Write(LogKind.Warning, "SteamCMD-Fehler: " + e.Message, "SteamCMD error: " + e.Message); }
                if (rc == 0) Write(LogKind.System, "Update-Prüfung fertig.", "Update check finished.");
                else Write(LogKind.Warning, $"SteamCMD meldet Code {rc}. Starte trotzdem.", $"SteamCMD returned code {rc}. Starting anyway.");
                if (Closing) { SetState(ServerState.Offline); return false; }
            }
            else
            {
                Write(LogKind.Warning, "Auto-Update ist an, aber der SteamCMD- oder Server-Pfad fehlt. Update übersprungen.",
                                       "Auto-update is on, but the SteamCMD or server path is missing. Update skipped.");
            }
        }
        return Launch(s);
    }

    bool Launch(ManagerSettings s)
    {
        string name;
        try
        {
            name = ServerConfig.Write(s)["name"]?.GetValue<string>() ?? s.FinalServerName;
        }
        catch (Exception e)
        {
            Write(LogKind.Error, $"{GameData.ServerJsonName} konnte nicht geschrieben werden: {e.Message}",
                                 $"Could not write {GameData.ServerJsonName}: {e.Message}");
            SetState(ServerState.Offline);
            return false;
        }

        Process proc;
        try
        {
            proc = Native.StartInHiddenConsole(s.ExePath.Trim(), s.InstallDir.Trim());
        }
        catch (Exception e)
        {
            Write(LogKind.Error, "Start fehlgeschlagen: " + e.Message, "Start failed: " + e.Message);
            SetState(ServerState.Offline);
            return false;
        }

        lock (_logPlayers) _logPlayers.Clear();
        _logReadyAt = null;
        PlayersChanged?.Invoke();
        var cts = new CancellationTokenSource();
        lock (_gate)
        {
            _proc = proc;
            _runCts = cts;
            StartedAt = DateTime.Now;
        }
        SetState(ServerState.Starting);
        Write(LogKind.System, $"Server „{name}“ gestartet (PID {proc.Id}). Warte auf die Welt …",
                              $"Server “{name}” started (PID {proc.Id}). Waiting for the world …");

        var startTime = DateTime.Now;
        _ = Task.Run(() => TailLogAsync(proc, s.LogFilePath, startTime, cts.Token));
        _ = Task.Run(() => ReadyProbeAsync(proc, s.QueryPort, QueryHost(s), cts.Token));
        _ = Task.Run(() => BackupLoopAsync(proc, cts.Token));
        _ = Task.Run(() => WatchAsync(proc));
        return true;
    }

    /// <summary>
    /// Takes over a server of this install that is already running (e.g. the manager was closed while the
    /// server kept running). Returns its PID, or null when there is none or it belongs to another install.
    /// </summary>
    public int? AdoptRunning()
    {
        var s = _settings();
        if (IsRunning || IsBusy || !File.Exists(s.ExePath)) return null;
        var exe = Path.GetFullPath(s.ExePath);
        foreach (var pid in ProcessTools.FindServerPids())
        {
            Process p;
            try
            {
                p = Process.GetProcessById(pid);
                if (!string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase)) { p.Dispose(); continue; }
            }
            catch { continue; }

            var cts = new CancellationTokenSource();
            DateTime started;
            try { started = p.StartTime; } catch { started = DateTime.Now; }
            lock (_logPlayers) _logPlayers.Clear();
            _logReadyAt = null;
            _stopRequested = false;
            lock (_gate)
            {
                _proc = p;
                _runCts = cts;
                StartedAt = started;
            }
            SetState(ServerState.Starting);
            Write(LogKind.System, $"Laufenden Server übernommen (PID {p.Id}).", $"Took over the running server (PID {p.Id}).");
            _ = Task.Run(() => TailLogAsync(p, s.LogFilePath, started, cts.Token));
            _ = Task.Run(() => ReadyProbeAsync(p, s.QueryPort, QueryHost(s), cts.Token));
            _ = Task.Run(() => BackupLoopAsync(p, cts.Token));
            _ = Task.Run(() => WatchAsync(p));
            return p.Id;
        }
        return null;
    }

    // ---------------------------------------------------------------- monitoring

    async Task TailLogAsync(Process proc, string path, DateTime start, CancellationToken ct)
    {
        try
        {
            // wait for the server to (re)create its log file
            while (!proc.HasExited && !ct.IsCancellationRequested &&
                   !(File.Exists(path) && File.GetLastWriteTime(path) >= start.AddSeconds(-2)))
                await Task.Delay(500, ct);

            long pos = 0;
            var pending = new StringBuilder();
            var decoder = Encoding.UTF8.GetDecoder();
            var bytes = new byte[64 * 1024];
            var chars = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
            while (true)
            {
                var alive = !proc.HasExited;
                try
                {
                    using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    if (fs.Length < pos) pos = 0; // rotated or truncated
                    fs.Seek(pos, SeekOrigin.Begin);
                    int n;
                    while ((n = fs.Read(bytes, 0, bytes.Length)) > 0)
                    {
                        pos += n;
                        var c = decoder.GetChars(bytes, 0, n, chars, 0);
                        pending.Append(chars, 0, c);
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }

                var text = pending.ToString();
                var lastNl = text.LastIndexOf('\n');
                if (lastNl >= 0)
                {
                    var complete = text[..(lastNl + 1)];
                    pending.Clear().Append(text[(lastNl + 1)..]);
                    ServerOutput?.Invoke(complete);
                    foreach (var line in complete.Split('\n'))
                        ParseLogLine(line.TrimEnd('\r'));
                }
                if (!alive || ct.IsCancellationRequested) break;
                await Task.Delay(500, CancellationToken.None);
            }
        }
        catch (OperationCanceledException) { }
    }

    internal void ParseLogLine(string line)
    {
        // The world is loaded; the query port follows a moment later (ReadyProbeAsync waits for it).
        if (State == ServerState.Starting && _logReadyAt is null && ReReady().IsMatch(line)) _logReadyAt = DateTime.Now;
        var m = ReJoin().Match(line);
        if (m.Success)
        {
            lock (_logPlayers) _logPlayers[m.Groups[1].Value] = DateTime.Now;
            PlayersChanged?.Invoke();
            return;
        }
        m = ReLeave().Match(line);
        if (m.Success && !line.Contains("logged in", StringComparison.OrdinalIgnoreCase))
        {
            bool removed;
            lock (_logPlayers) removed = _logPlayers.Remove(m.Groups[1].Value);
            if (removed) PlayersChanged?.Invoke();
        }
    }

    void MarkOnline()
    {
        lock (_gate)
        {
            if (State != ServerState.Starting || !IsRunning) return;
            SetState(ServerState.Online);
        }
        Write(LogKind.System, "Server ist hochgefahren und bereit für Spieler.", "Server is up and ready for players.");
    }

    /// <summary>Online = the server answers on its query port (what players need). If the query never answers
    /// (e.g. bound to one address only), the log's ready line counts after 30 s.</summary>
    async Task ReadyProbeAsync(Process proc, int port, string host, CancellationToken ct)
    {
        try
        {
            while (!proc.HasExited && State == ServerState.Starting && !ct.IsCancellationRequested)
            {
                if (A2s.QueryPlayerCount(port, host, timeoutMs: 1000) is not null) { MarkOnline(); break; }
                if (_logReadyAt is { } r && DateTime.Now - r > TimeSpan.FromSeconds(30)) { MarkOnline(); break; }
                await Task.Delay(_logReadyAt is null ? 2000 : 500, ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    async Task BackupLoopAsync(Process proc, CancellationToken ct)
    {
        try
        {
            var waited = TimeSpan.Zero;
            while (!proc.HasExited && !ct.IsCancellationRequested)
            {
                await Task.Delay(1000, ct);
                waited += TimeSpan.FromSeconds(1);
                var interval = _settings().BackupIntervalMinutes;
                if (interval <= 0) { waited = TimeSpan.Zero; continue; }
                if (waited < TimeSpan.FromMinutes(interval)) continue;
                waited = TimeSpan.Zero;
                if (!proc.HasExited) await BackupNowAsync("auto");
            }
        }
        catch (OperationCanceledException) { }
    }

    async Task WatchAsync(Process proc)
    {
        await proc.WaitForExitAsync();
        int code;
        try { code = proc.ExitCode; } catch { code = -1; }
        lock (_gate)
        {
            if (!ReferenceEquals(proc, _proc)) return;
            _runCts?.Cancel();
        }
        if (_stopRequested) return; // StopAsync finishes
        Write(LogKind.Warning, $"Server-Prozess unerwartet beendet (Code {code}).", $"Server process exited unexpectedly (code {code}).");
        Finish(silent: true);
        if (_settings().AutoRestartOnCrash && !Closing)
        {
            Write(LogKind.System, $"Automatischer Neustart in {CrashRestartDelay.TotalSeconds:0} Sekunden …",
                                  $"Automatic restart in {CrashRestartDelay.TotalSeconds:0} seconds …");
            await Task.Delay(CrashRestartDelay);
            if (!IsRunning && !IsBusy && !Closing) await StartAsync(unattended: true);
        }
    }

    // ---------------------------------------------------------------- stop / restart

    /// <summary>Clean stop: Ctrl+C, the server saves and exits; killed after StopTimeout.</summary>
    public async Task StopAsync()
    {
        Process? proc;
        lock (_gate)
        {
            proc = _proc;
            if (proc is null || proc.HasExited || State == ServerState.Stopping) return;
            _stopRequested = true;
        }
        SetState(ServerState.Stopping);
        Write(LogKind.System, "Fahre den Server sauber herunter (Strg+C) und speichere die Welt …",
                              "Shutting down cleanly (Ctrl+C) and saving the world …");
        try
        {
            var sent = await Task.Run(() => Native.SendCtrlC(proc.Id));
            if (!sent) Write(LogKind.Warning, "Strg+C konnte nicht gesendet werden.", "Could not send Ctrl+C.");
            using var timeout = new CancellationTokenSource(StopTimeout);
            try { await proc.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                Write(LogKind.Warning, "Server reagiert nicht, erzwinge das Beenden …", "Server not responding, forcing termination …");
                proc.Kill(entireProcessTree: true);
                await proc.WaitForExitAsync();
            }
        }
        catch (Exception e)
        {
            Write(LogKind.Error, "Fehler beim Beenden: " + e.Message, "Error during shutdown: " + e.Message);
            try { proc.Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
        Finish(silent: false);
        if (_pendingRestart)
        {
            _pendingRestart = false;
            Write(LogKind.System, "Starte den Server in 3 Sekunden neu …", "Restarting the server in 3 seconds …");
            await Task.Delay(3000);
            await StartAsync(unattended: true);
        }
    }

    public async Task RestartAsync()
    {
        if (!IsRunning || State == ServerState.Stopping) return;
        Write(LogKind.System, "Neustart eingeleitet …", "Restart initiated …");
        _pendingRestart = true;
        await StopAsync();
    }

    void Finish(bool silent)
    {
        lock (_gate)
        {
            _runCts?.Cancel();
            _runCts = null;
            _proc = null;
            StartedAt = null;
        }
        lock (_logPlayers) _logPlayers.Clear();
        PlayersChanged?.Invoke();
        SetState(ServerState.Offline);
        if (!silent) Write(LogKind.System, "Server gestoppt, Welt gespeichert.", "Server stopped, world saved.");
    }

    /// <summary>Stops servers this manager did not start (Ctrl+C, wait up to 60 s).</summary>
    public async Task<bool> StopForeignAsync(IReadOnlyList<int> pids)
    {
        SetState(ServerState.Stopping);
        Write(LogKind.System, "Beende den laufenden Server sauber (Strg+C) …", "Stopping the running server cleanly (Ctrl+C) …");
        foreach (var pid in pids) await Task.Run(() => Native.SendCtrlC(pid));
        for (var i = 0; i < 60 && ProcessTools.FindServerPids().Intersect(pids).Any(); i++)
            await Task.Delay(1000);
        var left = ProcessTools.FindServerPids().Intersect(pids).ToList();
        SetState(ServerState.Offline);
        if (left.Count > 0)
        {
            Write(LogKind.Error, $"Server (PID {string.Join(", ", left)}) hat sich nicht beendet. Bitte im Task-Manager prüfen.",
                                 $"Server (PID {string.Join(", ", left)}) did not exit. Please check Task Manager.");
            return false;
        }
        Write(LogKind.System, "Alter Server gestoppt, Welt gespeichert.", "Old server stopped, world saved.");
        return true;
    }

    // ---------------------------------------------------------------- backups

    readonly SemaphoreSlim _backupLock = new(1, 1);

    public async Task<string?> BackupNowAsync(string reason)
    {
        var s = _settings();
        await _backupLock.WaitAsync();
        try
        {
            if (reason == "auto")
                Write(LogKind.Backup, "Starte automatisches Backup …", "Starting automatic backup …");
            var path = await Task.Run(() => Backups.Create(s.SavegameDir, s.BackupDir, reason));
            if (path is null)
            {
                Write(LogKind.Warning, "Kein Spielstand gefunden – nichts zu sichern.", "No savegame found – nothing to back up.");
                return null;
            }
            var pruned = await Task.Run(() => Backups.Prune(s.BackupDir, s.MaxBackups, s.MaxBackupDays));
            LastBackup = DateTime.Now;
            Write(LogKind.Backup, $"Backup erstellt: {Path.GetFileName(path)}" + (pruned > 0 ? $" ({pruned} alte gelöscht)" : ""),
                                  $"Backup created: {Path.GetFileName(path)}" + (pruned > 0 ? $" ({pruned} old ones deleted)" : ""));
            BackupCreated?.Invoke(path);
            return path;
        }
        catch (Exception e)
        {
            Write(LogKind.Error, "Backup fehlgeschlagen: " + e.Message, "Backup failed: " + e.Message);
            return null;
        }
        finally
        {
            _backupLock.Release();
        }
    }

    /// <summary>Restores a backup (server must be stopped). Makes a safety backup first.</summary>
    public async Task<bool> RestoreAsync(string zipPath)
    {
        if (IsRunning || IsBusy) return false;
        var s = _settings();
        try
        {
            await _backupLock.WaitAsync();
            try
            {
                var safety = await Task.Run(() => Backups.Create(s.SavegameDir, s.BackupDir, "prerestore"));
                if (safety is not null)
                    Write(LogKind.Backup, $"Sicherheits-Backup erstellt: {Path.GetFileName(safety)}", $"Safety backup created: {Path.GetFileName(safety)}");
                await Task.Run(() => Backups.Restore(zipPath, s.SavegameDir));
            }
            finally { _backupLock.Release(); }
            Write(LogKind.Backup, $"Backup wiederhergestellt: {Path.GetFileName(zipPath)}", $"Backup restored: {Path.GetFileName(zipPath)}");
            BackupCreated?.Invoke(zipPath);
            return true;
        }
        catch (Exception e)
        {
            Write(LogKind.Error, "Wiederherstellen fehlgeschlagen: " + e.Message, "Restore failed: " + e.Message);
            return false;
        }
    }

    // ---------------------------------------------------------------- players

    /// <summary>Where to ask the server: localhost, unless it is bound to one specific address.</summary>
    public static string QueryHost(ManagerSettings s) =>
        System.Net.IPAddress.TryParse(s.BindIP.Trim(), out var ip) && !ip.Equals(System.Net.IPAddress.Any) ? ip.ToString() : "127.0.0.1";

    /// <summary>Players from A2S plus names seen in the log; unnamed slots fill up to the A2S count.</summary>
    public List<OnlinePlayer> QueryPlayers()
    {
        var s = _settings();
        var port = s.QueryPort;
        var host = QueryHost(s);
        var now = DateTime.Now;
        var result = A2s.QueryPlayers(port, host)
            .Where(p => p.Name.Length > 0)
            .Select(p => new OnlinePlayer(p.Name, now - p.Online))
            .ToList();
        var names = result.Select(r => r.Name).ToHashSet();
        foreach (var (name, joined) in LogPlayers)
            if (!names.Contains(name)) result.Add(new OnlinePlayer(name, joined));
        var count = A2s.QueryPlayerCount(port, host);
        while (count is { } c && result.Count < c) result.Add(new OnlinePlayer("", now));
        return result;
    }

    public Task<List<OnlinePlayer>> QueryPlayersAsync() => Task.Run(QueryPlayers);

    public void Dispose()
    {
        _runCts?.Cancel();
        _backupLock.Dispose();
    }
}

public static class ProcessTools
{
    /// <summary>PIDs of all running enshrouded_server.exe processes.</summary>
    public static List<int> FindServerPids()
    {
        var list = new List<int>();
        foreach (var p in Process.GetProcessesByName(GameData.ServerProcessName))
        {
            list.Add(p.Id);
            p.Dispose();
        }
        return list;
    }
}
