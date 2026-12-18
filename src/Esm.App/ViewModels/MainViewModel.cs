using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Esm.App.Services;
using Esm.Core;
using Esm.Core.Remote;

namespace Esm.App.ViewModels;

public enum SaveKind { None, Auto, Manual, Error }

/// <summary>Dialogs the view model needs from the window.</summary>
public interface IDialogs
{
    Task<bool> ConfirmAsync(string title, string text, string yes, string no, bool danger = false);
    Task InfoAsync(string title, string text);
}

/// <summary>Everything the window shows and does. One view model on purpose: all pages share settings and autosave.</summary>
public sealed partial class MainViewModel : ObservableObject, IStartPrompts
{
    readonly AppOptions _opt;
    readonly Dispatcher _ui;
    readonly DailyRestart _daily = new();
    readonly WindowsAutostart _autostart;
    readonly DispatcherTimer _clock;
    readonly DispatcherTimer _saveTimer;
    readonly ProcessSampler _sampler = new();
    int _ticks;
    bool _playersBusy;

    public MainViewModel(AppOptions opt, Dispatcher ui)
    {
        _opt = opt;
        _ui = ui;
        _autostart = new WindowsAutostart(opt.RunKey);
        ConfigPath = Path.Combine(opt.ConfigDir, ManagerSettings.FileName);
        FirstRun = !File.Exists(ConfigPath);
        var cfg = ManagerSettings.Load(ConfigPath);
        if (FirstRun) cfg.Language = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de" ? "Deutsch" : "English";
        IsClient = cfg.ClientMode;
        if (IsClient)
        {
            // this PC only controls the manager on the server PC; its settings arrive after connecting
            _clientCfg = cfg;
            S = new ManagerSettings { Language = cfg.Language };
            FirstRun = false;
            Server = _proxy = new RemoteServerProxy();
        }
        else
        {
            S = cfg;
            Server = _localServer = new ServerController(() => S);
        }
        Loc.I.German = S.German;
        Loc.I.Changed += OnLanguageChanged;

        Server.Log += e => _ui.BeginInvoke(() => AddConsole(e.Kind, e.Text, e.Time));
        Server.ServerOutput += text => _ui.BeginInvoke(() => AddServerOutput(text));
        Server.StateChanged += s => _ui.BeginInvoke(() => OnServerState(s));
        Server.PlayersChanged += () => _ui.BeginInvoke(() => { if (State == ServerState.Online) _ = RefreshPlayersAsync(); });
        Server.BackupCreated += _ => _ui.BeginInvoke(() => { RefreshBackups(); UpdateInfoTexts(); });

        Tags = new(GameData.ServerTags.Select(t => new TagItem(t, OnTagsChanged)));
        BuildRuleSections();
        BuildGroups();
        LoadTags();

        _clock = new DispatcherTimer(DispatcherPriority.Background, ui) { Interval = TimeSpan.FromSeconds(1) };
        _clock.Tick += (_, _) => OnClock();
        _saveTimer = new DispatcherTimer(DispatcherPriority.Background, ui) { Interval = TimeSpan.FromMilliseconds(700) };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SaveNow(manual: false); };
    }

    public string ConfigPath { get; }
    public bool FirstRun { get; private set; }
    public ManagerSettings S { get; private set; }
    public IServerControl Server { get; }
    public Loc L => Loc.I;
    public IDialogs? Dialogs { get; set; }
    public string AppVersion => typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "";
    public string ExePath => Environment.ProcessPath ?? "";

    /// <summary>Asked by the window to bring itself to front (e.g. from the tray).</summary>
    public event Action? ShowRequested;

    // ================================================================ startup

    public async Task InitializeAsync()
    {
        if (IsClient)
        {
            UpdateInfoTexts();
            UpdateResources();
            _clock.Start();
            StartClient();
            return;
        }
        if (FirstRun)
        {
            AddConsole(LogKind.System, Loc.T("Erster Start: suche SteamCMD und den Server …", "First start: looking for SteamCMD and the server …"));
            await AutoDetectAsync(quiet: true);
            SaveNow(manual: false);
        }
        if (_autostart.RepairIfMoved(ExePath))
            AddConsole(LogKind.System, Loc.T("Windows-Autostart zeigt jetzt auf diesen Ordner.", "Windows autostart now points to this folder."));
        OnPropertyChanged(nameof(WindowsAutostart));
        OnPropertyChanged(nameof(AutostartOtherTarget));

        RefreshBackups();
        UpdateInfoTexts();
        UpdateSetupState();
        _clock.Start();
        _ = RefreshFirewallStatusAsync();
        LoadAccessItems();
        ApplyRemoteHostSetting(quiet: true);

        if (_localServer!.AdoptRunning() is null && S.AutoStartServer && IsSetupComplete)
        {
            var delay = _opt.LaunchedByWindows ? 45 : 3;
            AddConsole(LogKind.System, Loc.T($"Automatischer Start in {delay} Sekunden …", $"Automatic start in {delay} seconds …"));
            await Task.Delay(TimeSpan.FromSeconds(delay));
            if (!Server.IsRunning && !Server.IsBusy && !Server.Closing) await Server.StartAsync(unattended: true);
        }
    }

    // ================================================================ status

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOffline), nameof(IsRunning), nameof(IsOnline), nameof(StatusText), nameof(CanEditFiles))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand), nameof(RestartCommand), nameof(RestoreBackupCommand),
        nameof(SaveJsonCommand), nameof(InstallServerCommand), nameof(UpdateGameCommand), nameof(RefreshPlayersCommand))]
    private ServerState _state = ServerState.Offline;

    public bool IsOffline => State == ServerState.Offline;
    public bool IsRunning => State is ServerState.Starting or ServerState.Online or ServerState.Stopping;
    public bool IsOnline => State == ServerState.Online;
    public bool CanEditFiles => State == ServerState.Offline;

    public string StatusText => State switch
    {
        ServerState.Offline => Loc.T("Aus", "Offline"),
        ServerState.Updating => Loc.T("Update läuft", "Updating"),
        ServerState.Starting => Loc.T("Startet", "Starting"),
        ServerState.Online => Loc.T("Online", "Online"),
        ServerState.Stopping => Loc.T("Speichert", "Saving"),
        _ => "",
    };

    /// <summary>The line under the flame.</summary>
    public string FireCaption => State switch
    {
        ServerState.Online => PlayerCount switch
        {
            0 => Loc.T("Niemand am Feuer", "Nobody at the fire"),
            1 => Loc.T("1 Spieler am Feuer", "1 player at the fire"),
            var n => Loc.T($"{n} Spieler am Feuer", $"{n} players at the fire"),
        },
        ServerState.Starting => Loc.T("Die Welt lädt", "Loading the world"),
        ServerState.Updating => Loc.T("SteamCMD prüft Updates", "SteamCMD checks for updates"),
        ServerState.Stopping => Loc.T("Welt wird gesichert", "Saving the world"),
        _ => Loc.T("Kalte Asche", "Cold ashes"),
    };

    partial void OnPlayerCountChanged(int value)
    {
        OnPropertyChanged(nameof(FireCaption));
        PlayersNote = !IsOnline ? Loc.T("Server aus", "server off") : value == 0 ? Loc.T("niemand online", "nobody online") : Loc.T("online", "online");
    }

    partial void OnStateChanged(ServerState value) => OnPropertyChanged(nameof(FireCaption));

    [ObservableProperty] private string _uptimeText = "–";
    [ObservableProperty] private string _uptimeNote = "";
    [ObservableProperty] private string _playersNote = "";
    [ObservableProperty] private string _nextRestartText = "";
    [ObservableProperty] private string _nextRestartNote = "";
    [ObservableProperty] private string _lastBackupText = "";
    [ObservableProperty] private string _connectAddress = "";
    [ObservableProperty] private int _playerCount;

    /// <summary>Server settings were changed while it runs: they apply after the next restart.</summary>
    [ObservableProperty] private bool _pendingServerChanges;

    void OnServerState(ServerState s)
    {
        State = s;
        if (s is ServerState.Starting or ServerState.Offline) PendingServerChanges = false; // offline: applies at the next start anyway
        if (s == ServerState.Offline) { Players.Clear(); PlayerCount = 0; }
        if (s == ServerState.Online) _ = RefreshPlayersAsync();
        UpdateResources();
        UpdateInfoTexts();
        HostSendState();
        TrayChanged?.Invoke();
    }

    /// <summary>Raised when the tray icon text/menu should update.</summary>
    public event Action? TrayChanged;

    void OnClock()
    {
        _ticks++;
        UptimeText = Server.StartedAt is { } st && IsRunning ? FormatUptime(DateTime.Now - st) : "–";
        if (_ticks % 2 == 0) UpdateResources();
        if (_ticks % 15 == 0)
        {
            if (!IsClient) CheckDailyRestart();
            UpdateInfoTexts();
            if (IsOnline) _ = RefreshPlayersAsync(); // also refreshes the "online since" texts
        }
    }

    void CheckDailyRestart()
    {
        switch (_daily.Tick(S, DateTime.Now, IsOnline, Server.StartedAt))
        {
            case DailyRestart.Action.Warn:
                AddConsole(LogKind.Warning, Loc.T($"Täglicher Neustart in 5 Minuten ({S.DailyRestartTime} Uhr).",
                                                  $"Daily restart in 5 minutes ({S.DailyRestartTime})."));
                break;
            case DailyRestart.Action.SkipYoung:
                AddConsole(LogKind.System, Loc.T("Täglicher Neustart übersprungen: Server läuft erst seit wenigen Minuten.",
                                                 "Daily restart skipped: the server only started a few minutes ago."));
                break;
            case DailyRestart.Action.Restart:
                AddConsole(LogKind.System, Loc.T("Täglicher Neustart …", "Daily restart …"));
                _ = Server.RestartAsync();
                break;
        }
    }

    void UpdateInfoTexts()
    {
        var next = _daily.Next(S, DateTime.Now);
        NextRestartText = next is { } n ? n.ToString("HH:mm") : "–";
        NextRestartNote = next is { } m
            ? (m.Date == DateTime.Today ? Loc.T("heute", "today") : Loc.T("morgen", "tomorrow"))
            : Loc.T("täglicher Neustart aus", "daily restart off");
        UptimeNote = Server.StartedAt is { } st && IsRunning ? Loc.T($"seit {st:HH:mm} Uhr", $"since {st:HH:mm}") : Loc.T("Server aus", "server off");
        PlayersNote = !IsOnline ? Loc.T("Server aus", "server off") : PlayerCount == 0 ? Loc.T("niemand online", "nobody online") : Loc.T("online", "online");
        var last = IsClient ? Server.LastBackup : Server.LastBackup ?? Backups.List(S.BackupDir).FirstOrDefault()?.Time;
        _lastBackup = last;
        LastBackupText = last is { } l ? FormatAgo(DateTime.Now - l) : Loc.T("noch keins", "none yet");
        var ip = S.PublicIP.Trim();
        ConnectAddress = ip.Length > 0 ? $"{ip}:{S.QueryPort}" : Loc.T($"Query-Port UDP {S.QueryPort}", $"query port UDP {S.QueryPort}");
        HasPublicAddress = ip.Length > 0;
        BackupScheduleText = S.BackupIntervalMinutes <= 0
            ? Loc.T("Automatische Backups sind aus. Einschalten unter Einstellungen → Backups.", "Automatic backups are off. Turn them on under Settings → Backups.")
            : Loc.T($"Alle {S.BackupIntervalMinutes} Minuten wird der Spielstand gesichert, solange der Server läuft. Behalten werden höchstens {S.MaxBackups} Stück"
                    + (S.MaxBackupDays > 0 ? $", höchstens {S.MaxBackupDays} Tage alt." : "."),
                    $"The savegame is backed up every {S.BackupIntervalMinutes} minutes while the server runs. At most {S.MaxBackups} are kept"
                    + (S.MaxBackupDays > 0 ? $", at most {S.MaxBackupDays} days old." : "."));
        OnPropertyChanged(nameof(DailyRestartInfo));
        OnPropertyChanged(nameof(FireCaption));
        UpdateAttention();
        HostSendState();
    }

    DateTime? _lastBackup;
    [ObservableProperty] private bool _hasPublicAddress;
    [ObservableProperty] private string _backupScheduleText = "";

    /// <summary>Short uptime for the tile: 02:14:33, or 3d 04h after a day.</summary>
    static string FormatUptime(TimeSpan t) => t.TotalDays >= 1 ? $"{(int)t.TotalDays}d {t.Hours:00}h" : $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";

    [RelayCommand]
    private void CopyAddress()
    {
        if (!HasPublicAddress) return;
        try
        {
            System.Windows.Clipboard.SetText(ConnectAddress);
            ShowSaved(Loc.T($"Adresse kopiert: {ConnectAddress}", $"Address copied: {ConnectAddress}"), SaveKind.Manual);
        }
        catch (Exception e) { ShowSaved(e.Message, SaveKind.Error); }
    }

    // ---- CPU and RAM of the server process alone

    [ObservableProperty] private string _serverCpuText = "–";
    [ObservableProperty] private double _serverCpuFraction;
    [ObservableProperty] private string _serverCpuTip = "";
    [ObservableProperty] private string _serverRamText = "–";
    [ObservableProperty] private double _serverRamFraction;
    [ObservableProperty] private string _serverRamTip = "";

    static System.Globalization.CultureInfo Num => System.Globalization.CultureInfo.GetCultureInfo(Loc.I.German ? "de-DE" : "en-US");

    static string Gb(long bytes) => (bytes / 1073741824.0).ToString(bytes >= 10L * 1073741824 ? "0" : "0.0", Num) + " GB";

    static string Pct(double p) => p.ToString(p < 10 ? "0.0" : "0", Num) + (Loc.I.German ? " %" : "%");

    /// <summary>CPU/RAM of the server process; measured here, or received from the server PC.</summary>
    public sealed record ResView(double? Cpu, long Ram, double PeakCpu, long PeakRam, long Total, int Cores);

    void UpdateResources()
    {
        if (IsClient)
        {
            ShowResources(IsRunning ? _remoteRes : null);
            return;
        }
        var sample = IsRunning ? _sampler.Sample(_localServer!.Pid) : _sampler.Sample(null);
        var view = sample is { } r
            ? new ResView(r.CpuPercent, r.WorkingSetBytes, _sampler.PeakCpuPercent, _sampler.PeakWorkingSetBytes, ProcessSampler.TotalMemoryBytes, ProcessSampler.LogicalCores)
            : null;
        ShowResources(view);
        HostSendRes(view);
    }

    void ShowResources(ResView? r)
    {
        if (r is null)
        {
            ServerCpuText = ServerRamText = "–";
            ServerCpuFraction = ServerRamFraction = 0;
            ServerCpuTip = ServerRamTip = Loc.T("Der Server läuft nicht.", "The server is not running.");
            return;
        }
        if (r.Cpu is { } cpu)
        {
            ServerCpuText = Pct(cpu);
            ServerCpuFraction = cpu / 100.0;
        }
        else ServerCpuText = "…";
        var pc = IsClient ? Loc.T("im Server-PC", "in the server PC") : Loc.T("im PC", "in this PC");
        ServerCpuTip = Loc.T($"Anteil an allen {r.Cores} logischen Kernen, wie im Task-Manager. Spitze seit dem Start: {Pct(r.PeakCpu)}",
                             $"Share of all {r.Cores} logical cores, as in Task Manager. Peak since start: {Pct(r.PeakCpu)}");
        ServerRamText = Gb(r.Ram);
        ServerRamFraction = r.Total > 0 ? (double)r.Ram / r.Total : 0;
        ServerRamTip = Loc.T($"Arbeitsspeicher des Serverprozesses von {Gb(r.Total)} {pc}. Spitze seit dem Start: {Gb(r.PeakRam)}",
                             $"Memory of the server process out of {Gb(r.Total)} {pc}. Peak since start: {Gb(r.PeakRam)}");
    }

    public static string FormatDuration(TimeSpan t) =>
        t.TotalDays >= 1 ? $"{(int)t.TotalDays}d {t.Hours:00}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";

    static string FormatAgo(TimeSpan t) =>
        t.TotalMinutes < 1 ? Loc.T("gerade eben", "just now")
        : t.TotalHours < 1 ? Loc.T($"vor {(int)t.TotalMinutes} Min.", $"{(int)t.TotalMinutes} min ago")
        : t.TotalDays < 1 ? Loc.T($"vor {(int)t.TotalHours} Std.", $"{(int)t.TotalHours} h ago")
        : Loc.T($"vor {(int)t.TotalDays} Tagen", $"{(int)t.TotalDays} days ago");

    // ================================================================ console

    const int MaxConsoleLines = 2000;
    public ObservableCollection<ConsoleLine> Console { get; } = [];
    [ObservableProperty] private bool _showServerLines = true;

    /// <summary>Raised after lines were added (the view scrolls to the end).</summary>
    public event Action? ConsoleAppended;

    public void AddConsole(LogKind kind, string text, DateTime? time = null)
    {
        var line = new ConsoleLine(time ?? DateTime.Now, kind, text);
        Console.Add(line);
        TrimConsole();
        ConsoleAppended?.Invoke();
        HostSendLog([line]);
    }

    void AddServerOutput(string chunk)
    {
        var added = new List<ConsoleLine>();
        foreach (var raw in chunk.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0) continue;
            var c = new ConsoleLine(DateTime.Now, LogKind.Server, line);
            Console.Add(c);
            added.Add(c);
        }
        TrimConsole();
        ConsoleAppended?.Invoke();
        HostSendLog(added);
    }

    void TrimConsole()
    {
        while (Console.Count > MaxConsoleLines) Console.RemoveAt(0);
    }

    [RelayCommand]
    private void ClearConsole() => Console.Clear();

    // ================================================================ server commands

    [RelayCommand(CanExecute = nameof(IsOffline))]
    private async Task StartAsync()
    {
        if (!IsSetupComplete)
        {
            if (IsClient)
            {
                AddConsole(LogKind.Warning, Loc.T("Der Server ist auf dem Server-PC noch nicht eingerichtet.", "The server is not set up on the server PC yet."));
                return;
            }
            AddConsole(LogKind.Warning, Loc.T("Erst den Server einrichten (Einstellungen → Pfade).", "Set up the server first (Settings → Paths)."));
            Navigate("settings");
            return;
        }
        FlushSave();
        bool started;
        try { started = await Server.StartAsync(unattended: false, prompts: this); }
        catch (Exception e) when (IsClient && IsRemoteFailure(e))
        {
            AddConsole(LogKind.Error, RemoteFailureText(e));
            return;
        }
        if (!started && CanManage && !S.HasAdminPassword && !Server.IsRunning && !Server.IsBusy)
            Navigate("groups");
    }

    bool CanStop() => State is ServerState.Starting or ServerState.Online;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private Task StopAsync() => RemoteSafeAsync(Server.StopAsync);

    [RelayCommand(CanExecute = nameof(CanStop))]
    private Task RestartAsync()
    {
        FlushSave();
        return RemoteSafeAsync(Server.RestartAsync);
    }

    [ObservableProperty] private string _currentPage = "dashboard";

    [RelayCommand]
    private void Navigate(string? page)
    {
        if (string.IsNullOrEmpty(page) || !PageAllowed(page)) return;
        CurrentPage = page;
        if (page == "json" && JsonText.Length == 0) _ = LoadJsonAsync();
        if (page == "backups") RefreshBackups();
        if (page == "players" && IsOnline) _ = RefreshPlayersAsync();
    }

    // ---- the one tile that says what needs attention (risk = shroud violet)
    [ObservableProperty] private string _attentionLabel = "";
    [ObservableProperty] private string _attentionValue = "";
    [ObservableProperty] private string _attentionNote = "";
    [ObservableProperty] private bool _attentionIsRisk;
    [ObservableProperty] private string _attentionPage = "backups";

    void UpdateAttention()
    {
        var backupValue = _lastBackup is { } lb ? (lb.Date == DateTime.Today ? lb.ToString("HH:mm") : lb.ToString(Loc.I.German ? "dd.MM." : "MM-dd")) : "–";
        (string label, string value, string note, bool risk, string page) a =
            !IsSetupComplete ? (Loc.T("Einrichtung", "Setup"), Loc.T("offen", "open"), Loc.T("Server fehlt noch", "server missing"), true, "dashboard")
            : !S.HasAdminPassword ? (Loc.T("Admin-Passwort", "Admin password"), Loc.T("fehlt", "missing"), Loc.T("jeder kann Admin werden", "anyone can become admin"), true, "groups")
            : PendingServerChanges ? (Loc.T("Änderungen", "Changes"), Loc.T("warten", "pending"), Loc.T("gelten nach Neustart", "apply after restart"), true, "dashboard")
            : FirewallRuleExists == false ? (Loc.T("Firewall", "Firewall"), Loc.T("zu", "closed"), Loc.T($"UDP {S.QueryPort} nicht freigegeben", $"UDP {S.QueryPort} not allowed"), true, "settings")
            : (Loc.T("Letztes Backup", "Last backup"), backupValue, LastBackupText, false, "backups");
        AttentionLabel = a.label;
        AttentionValue = a.value;
        AttentionNote = a.note;
        AttentionIsRisk = a.risk;
        AttentionPage = a.page;
    }

    partial void OnPendingServerChangesChanged(bool value)
    {
        UpdateAttention();
        HostSendState();
    }
    partial void OnIsSetupCompleteChanged(bool value) => UpdateAttention();
    partial void OnFirewallRuleExistsChanged(bool? value) => UpdateAttention();

    async Task<bool> IStartPrompts.ConfirmStopForeignAsync(IReadOnlyList<int> pids)
    {
        if (Dialogs is null) return false;
        return await Dialogs.ConfirmAsync(
            Loc.T("Server läuft bereits", "Server already running"),
            Loc.T($"Ein Enshrouded-Server läuft schon ohne diesen Manager (PID {string.Join(", ", pids)}), vermutlich aus einer anderen Installation.\n\nSauber beenden (die Welt wird gespeichert) und diesen Server starten?",
                  $"An Enshrouded server is already running outside this manager (PID {string.Join(", ", pids)}), probably from another install.\n\nStop it cleanly (the world is saved) and start this server?"),
            Loc.T("Beenden und starten", "Stop and start"), Loc.T("Abbrechen", "Cancel"));
    }

    async Task<bool> IStartPrompts.ConfirmNoAdminPasswordAsync()
    {
        if (Dialogs is null) return false;
        return await Dialogs.ConfirmAsync(
            Loc.T("Kein Admin-Passwort", "No admin password"),
            Loc.T("Keine Gruppe mit Kick/Bann-Recht hat ein Passwort. Dann kann jeder, der den Server findet, Admin werden.\n\nTrotzdem starten?",
                  "No group with kick/ban rights has a password. Then anyone who finds the server can become admin.\n\nStart anyway?"),
            Loc.T("Trotzdem starten", "Start anyway"), Loc.T("Passwort setzen", "Set a password"), danger: true);
    }

    // ================================================================ settings (wrapped, autosaved)

    bool Set<T>(T current, T value, Action<T> apply, bool server = true, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(current, value)) return false;
        apply(value);
        OnPropertyChanged(name);
        MarkDirty(server);
        return true;
    }

    public string Language
    {
        get => S.Language;
        set
        {
            if (Set(S.Language, value, v => S.Language = v, server: false)) Loc.I.German = S.German;
        }
    }

    public string[] Languages { get; } = ["Deutsch", "English"];

    public string ServerName
    {
        get => S.ServerName;
        set { if (Set(S.ServerName, value, v => S.ServerName = v)) OnPropertyChanged(nameof(FinalServerName)); }
    }

    public string FinalServerName => S.FinalServerName;

    public int MaxPlayers { get => S.MaxPlayers; set => Set(S.MaxPlayers, Math.Clamp(value, 1, GameData.MaxSlots), v => S.MaxPlayers = v); }
    public int QueryPort { get => S.QueryPort; set { if (Set(S.QueryPort, Math.Clamp(value, 1, 65535), v => S.QueryPort = v)) { UpdateInfoTexts(); _ = RefreshFirewallStatusAsync(); } } }
    public string BindIP { get => S.BindIP; set => Set(S.BindIP, value.Trim(), v => S.BindIP = v); }
    public string PublicIP { get => S.PublicIP; set { if (Set(S.PublicIP, value.Trim(), v => S.PublicIP = v, server: false)) { UpdateInfoTexts(); OnPropertyChanged(nameof(RemoteInternetAddress)); } } }
    public bool EnableTextChat { get => S.EnableTextChat; set => Set(S.EnableTextChat, value, v => S.EnableTextChat = v); }
    public bool EnableVoiceChat { get => S.EnableVoiceChat; set => Set(S.EnableVoiceChat, value, v => S.EnableVoiceChat = v); }
    public string VoiceChatMode { get => S.VoiceChatMode; set => Set(S.VoiceChatMode, value, v => S.VoiceChatMode = v); }
    public string[] VoiceChatModes { get; } = ["Proximity", "Global"];

    public int BackupIntervalMinutes { get => S.BackupIntervalMinutes; set { if (Set(S.BackupIntervalMinutes, Math.Max(0, value), v => S.BackupIntervalMinutes = v, server: false)) UpdateInfoTexts(); } }
    public int MaxBackups { get => S.MaxBackups; set { if (Set(S.MaxBackups, Math.Max(0, value), v => S.MaxBackups = v, server: false)) UpdateInfoTexts(); } }
    public int MaxBackupDays { get => S.MaxBackupDays; set { if (Set(S.MaxBackupDays, Math.Max(0, value), v => S.MaxBackupDays = v, server: false)) UpdateInfoTexts(); } }

    public bool AutoUpdateGame { get => S.AutoUpdateGame; set => Set(S.AutoUpdateGame, value, v => S.AutoUpdateGame = v, server: false); }
    public bool AutoRestartOnCrash { get => S.AutoRestartOnCrash; set => Set(S.AutoRestartOnCrash, value, v => S.AutoRestartOnCrash = v, server: false); }
    public bool AutoStartServer { get => S.AutoStartServer; set => Set(S.AutoStartServer, value, v => S.AutoStartServer = v, server: false); }
    public bool CloseToTray { get => S.CloseToTray; set => Set(S.CloseToTray, value, v => S.CloseToTray = v, server: false); }

    public bool DailyRestartEnabled
    {
        get => S.DailyRestartEnabled;
        set { if (Set(S.DailyRestartEnabled, value, v => S.DailyRestartEnabled = v, server: false)) UpdateInfoTexts(); }
    }

    public string DailyRestartTime
    {
        get => S.DailyRestartTime;
        set
        {
            var ok = DailyRestart.TryParseTime(value, out var t);
            DailyRestartTimeInvalid = !ok;
            if (ok && Set(S.DailyRestartTime, t.ToString("HH:mm"), v => S.DailyRestartTime = v, server: false)) UpdateInfoTexts();
        }
    }

    [ObservableProperty] private bool _dailyRestartTimeInvalid;

    public string DailyRestartInfo => DailyRestartTimeInvalid
        ? Loc.T("Uhrzeit als HH:MM eingeben, z. B. 05:00.", "Enter the time as HH:MM, e.g. 05:00.")
        : S.DailyRestartEnabled ? Loc.T("Nächster Neustart: ", "Next restart: ") + NextRestartNote + " " + NextRestartText
        : Loc.T("Aus.", "Off.");

    /// <summary>Windows autostart: the registry is the truth, not the config.</summary>
    public bool WindowsAutostart
    {
        get => _autostart.PointsTo(ExePath);
        set
        {
            try
            {
                _autostart.Set(value, ExePath);
                ShowSaved(Loc.T(value ? "Windows-Autostart eingeschaltet" : "Windows-Autostart ausgeschaltet",
                                value ? "Windows autostart turned on" : "Windows autostart turned off"), SaveKind.Manual);
            }
            catch (Exception e)
            {
                ShowSaved(Loc.T("Autostart konnte nicht geändert werden: ", "Could not change autostart: ") + e.Message, SaveKind.Error);
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(AutostartOtherTarget));
        }
    }

    /// <summary>Set when the Windows autostart entry starts another program (e.g. the older Python manager).</summary>
    public string? AutostartOtherTarget => _autostart.IsEnabled && !_autostart.PointsTo(ExePath) ? _autostart.TargetExe() : null;

    public string SteamCmdPath { get => S.SteamCmdPath; set { if (Set(S.SteamCmdPath, value.Trim(), v => S.SteamCmdPath = v, server: false)) UpdateSetupState(); } }
    public string InstallDir { get => S.InstallDir; set { if (Set(S.InstallDir, value.Trim(), v => S.InstallDir = v, server: false)) { UpdateSetupState(); RefreshBackups(); } } }
    public string ServerExePath { get => S.ExePath; set { if (Set(S.ExePath, value.Trim(), v => S.ExePath = v, server: false)) UpdateSetupState(); } }

    // ---- tags
    public ObservableCollection<TagItem> Tags { get; }
    bool _loadingTags;

    void LoadTags()
    {
        _loadingTags = true;
        foreach (var t in Tags) t.IsOn = S.Tags.Contains(t.Name);
        _loadingTags = false;
    }

    void OnTagsChanged()
    {
        if (_loadingTags) return;
        S.Tags = Tags.Where(t => t.IsOn).Select(t => t.Name).ToList();
        MarkDirty(server: true);
    }

    // ================================================================ autosave + save bar

    [ObservableProperty] private string _saveStatus = "";
    [ObservableProperty] private SaveKind _saveKind;
    [ObservableProperty] private bool _isDirty;

    void MarkDirty(bool server)
    {
        IsDirty = true;
        if (server && IsRunning) PendingServerChanges = true;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>Saves pending changes right away (before start/restart/exit).</summary>
    public void FlushSave()
    {
        if (!IsDirty) return;
        _saveTimer.Stop();
        SaveNow(manual: false);
    }

    [RelayCommand]
    private void Save() => SaveNow(manual: true);

    public bool SaveNow(bool manual)
    {
        _saveTimer.Stop();
        if (IsClient)
        {
            SaveClient(manual);
            return true;
        }
        try
        {
            S.Save(ConfigPath);
            IsDirty = false;
            FirstRun = false;
            var what = manual ? Loc.T("Alle Einstellungen gespeichert", "All settings saved") : Loc.T("Automatisch gespeichert", "Saved automatically");
            ShowSaved($"{what} · {DateTime.Now:HH:mm:ss}", manual ? SaveKind.Manual : SaveKind.Auto);
            UpdateDiscoveryReply();
            HostSendSettings(except: null);
            return true;
        }
        catch (Exception e)
        {
            ShowSaved(Loc.T("Speichern fehlgeschlagen: ", "Saving failed: ") + e.Message, SaveKind.Error);
            return false;
        }
    }

    void ShowSaved(string text, SaveKind kind)
    {
        SaveStatus = text;
        SaveKind = kind;
        SavedFlash?.Invoke();
    }

    /// <summary>Raised after every save attempt (the view can animate the confirmation).</summary>
    public event Action? SavedFlash;

    [RelayCommand]
    private Task ApplyAndRestartAsync()
    {
        FlushSave();
        return RemoteSafeAsync(Server.RestartAsync);
    }

    // ================================================================ game rules

    public ObservableCollection<RuleSection> RuleSections { get; } = [];
    public string[] Presets => GameData.Presets;

    public string GamePreset
    {
        get => S.GamePreset;
        set { if (Set(S.GamePreset, value, v => S.GamePreset = v)) OnPropertyChanged(nameof(PresetDescription)); OnPropertyChanged(nameof(IsCustomPreset)); }
    }

    [RelayCommand]
    private void SetPreset(string? preset)
    {
        if (preset is not null) GamePreset = preset;
    }

    public bool IsCustomPreset => S.GamePreset == "Custom";
    public string PresetDescription => GameData.PresetDescriptions.TryGetValue(S.GamePreset, out var d) ? d.Get(Loc.I.German) : "";

    [ObservableProperty] private string _ruleFilter = "";
    partial void OnRuleFilterChanged(string value) => ApplyRuleFilter();

    [ObservableProperty] private bool _ruleFilterEmpty;

    void ApplyRuleFilter()
    {
        var f = (RuleFilter ?? "").Trim();
        foreach (var sec in RuleSections)
        {
            foreach (var r in sec.Rules) r.IsVisible = r.Matches(f);
            sec.IsVisible = sec.Rules.Any(r => r.IsVisible);
        }
        RuleFilterEmpty = RuleSections.All(s => !s.IsVisible);
    }

    public int ChangedRuleCount => RuleSections.Sum(s => s.Rules.Count(r => r.IsChanged));

    void BuildRuleSections()
    {
        // make sure every known key exists (older configs may lack new ones)
        foreach (var (k, v) in GameData.DefaultGameSettings())
            if (!S.GameSettings.ContainsKey(k)) S.GameSettings[k] = v?.DeepClone();
        var items = S.GameSettings.Select(kv => new RuleItem(kv.Key, S.GameSettings, OnRuleChanged)).ToList();
        RuleSections.Clear();
        foreach (var (id, name) in GameData.Sections)
        {
            var list = items.Where(r => r.Section == id).ToList();
            if (list.Count > 0) RuleSections.Add(new RuleSection(id, name.Get(Loc.I.German), list));
        }
        OnPropertyChanged(nameof(ChangedRuleCount));
        ApplyRuleFilter();
    }

    void OnRuleChanged(RuleItem item)
    {
        if (!IsCustomPreset)
        {
            S.GamePreset = "Custom";
            OnPropertyChanged(nameof(GamePreset));
            OnPropertyChanged(nameof(IsCustomPreset));
            OnPropertyChanged(nameof(PresetDescription));
            AddConsole(LogKind.System, Loc.T("Spielregeln auf „Custom“ gestellt, damit der Server deine Werte übernimmt.",
                                             "Game rules switched to “Custom” so the server uses your values."));
        }
        OnPropertyChanged(nameof(ChangedRuleCount));
        MarkDirty(server: true);
    }

    [RelayCommand]
    private async Task ResetRulesAsync()
    {
        if (Dialogs is not null && !await Dialogs.ConfirmAsync(Loc.T("Spielregeln zurücksetzen", "Reset game rules"),
                Loc.T("Alle Werte auf die Standardwerte des Spiels setzen?", "Set all values back to the game's defaults?"),
                Loc.T("Zurücksetzen", "Reset"), Loc.T("Abbrechen", "Cancel")))
            return;
        S.GameSettings = GameData.DefaultGameSettings();
        BuildRuleSections();
        MarkDirty(server: true);
    }

    // ================================================================ groups

    public ObservableCollection<GroupItem> Groups { get; } = [];

    void BuildGroups()
    {
        Groups.Clear();
        foreach (var g in S.UserGroups.OfType<JsonObject>()) Groups.Add(new GroupItem(g, OnGroupChanged));
        OnPropertyChanged(nameof(HasAdminPassword));
    }

    void OnGroupChanged()
    {
        OnPropertyChanged(nameof(HasAdminPassword));
        UpdateAttention();
        MarkDirty(server: true);
    }

    public bool HasAdminPassword => S.HasAdminPassword;

    [RelayCommand]
    private void AddGroup()
    {
        var n = 1;
        while (Groups.Any(g => g.Name == $"Group{n}")) n++;
        var json = new JsonObject
        {
            ["name"] = $"Group{n}",
            ["password"] = "",
            ["canKickBan"] = false,
            ["canAccessInventories"] = false,
            ["canEditWorld"] = false,
            ["canEditBase"] = false,
            ["canExtendBase"] = false,
            ["reservedSlots"] = 0,
        };
        S.UserGroups.Add(json);
        Groups.Add(new GroupItem(json, OnGroupChanged));
        MarkDirty(server: true);
    }

    [RelayCommand]
    private async Task RemoveGroupAsync(GroupItem? g)
    {
        if (g is null) return;
        if (Dialogs is not null && !await Dialogs.ConfirmAsync(Loc.T("Gruppe entfernen", "Remove group"),
                Loc.T($"Gruppe „{g.Name}“ entfernen? Wer ihr Passwort benutzt, kommt danach nicht mehr auf den Server.",
                      $"Remove group “{g.Name}”? Anyone using its password can no longer join."),
                Loc.T("Entfernen", "Remove"), Loc.T("Abbrechen", "Cancel"), danger: true))
            return;
        S.UserGroups.Remove(g.Json);
        Groups.Remove(g);
        OnGroupChanged();
    }

    [RelayCommand]
    private static void GeneratePassword(GroupItem? g)
    {
        if (g is null) return;
        const string chars = "abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        g.Password = new string(System.Security.Cryptography.RandomNumberGenerator.GetItems<char>(chars, 12));
        g.ShowPassword = true;
    }

    [RelayCommand]
    private void CopyPassword(GroupItem? g)
    {
        if (g is null || g.Password.Length == 0) return;
        try
        {
            System.Windows.Clipboard.SetText(g.Password);
            ShowSaved(Loc.T($"Passwort von „{g.Name}“ kopiert", $"Copied the password of “{g.Name}”"), SaveKind.Manual);
        }
        catch (Exception e) { ShowSaved(e.Message, SaveKind.Error); }
    }

    // ================================================================ players

    public ObservableCollection<PlayerItem> Players { get; } = [];

    [RelayCommand(CanExecute = nameof(IsOnline))]
    private Task RefreshPlayersAsync() => RefreshPlayersCoreAsync();

    async Task RefreshPlayersCoreAsync()
    {
        if (_playersBusy) return;
        _playersBusy = true;
        try
        {
            List<OnlinePlayer> list;
            try { list = await Server.QueryPlayersAsync(); }
            catch (Exception e) when (IsClient && IsRemoteFailure(e)) { return; }
            Players.Clear();
            foreach (var p in list.OrderBy(p => p.Name.Length == 0).ThenBy(p => p.Since)) Players.Add(new PlayerItem(p.Name, p.Since));
            PlayerCount = Players.Count;
            TrayChanged?.Invoke();
        }
        finally { _playersBusy = false; }
    }

    // ================================================================ backups

    public ObservableCollection<BackupItem> BackupList { get; } = [];
    [ObservableProperty] private string _backupFolderSize = "";

    public void RefreshBackups()
    {
        if (IsClient)
        {
            _ = RequestBackupsAsync();
            return;
        }
        var list = Backups.List(S.BackupDir);
        ShowBackups(list);
        HostSendBackups(list);
    }

    void ShowBackups(IEnumerable<Backups.Entry> list)
    {
        BackupList.Clear();
        foreach (var b in list) BackupList.Add(new BackupItem(b.Path, b.Time, b.Bytes, b.IsSafety));
        var total = BackupList.Sum(b => b.Bytes);
        BackupFolderSize = total > 0 ? $"{total / 1048576.0:0.0} MB" : "";
    }

    [RelayCommand]
    private Task BackupNowAsync() => RemoteSafeAsync(() => Server.BackupNowAsync("manual"));

    [RelayCommand(CanExecute = nameof(IsOffline))]
    private async Task RestoreBackupAsync(BackupItem? b)
    {
        if (b is null || Dialogs is null) return;
        if (!await Dialogs.ConfirmAsync(Loc.T("Backup wiederherstellen", "Restore backup"),
                Loc.T($"Den Spielstand durch das Backup vom {b.TimeText} ersetzen?\n\nVorher wird automatisch ein Sicherheits-Backup des aktuellen Stands angelegt.",
                      $"Replace the savegame with the backup from {b.TimeText}?\n\nA safety backup of the current state is made first."),
                Loc.T("Wiederherstellen", "Restore"), Loc.T("Abbrechen", "Cancel"), danger: true))
            return;
        await RemoteSafeAsync(() => Server.RestoreAsync(b.Path));
        RefreshBackups();
    }

    [RelayCommand]
    private async Task DeleteBackupAsync(BackupItem? b)
    {
        if (b is null || Dialogs is null) return;
        if (!await Dialogs.ConfirmAsync(Loc.T("Backup löschen", "Delete backup"),
                Loc.T($"„{b.Name}“ endgültig löschen?", $"Delete “{b.Name}” permanently?"),
                Loc.T("Löschen", "Delete"), Loc.T("Abbrechen", "Cancel"), danger: true))
            return;
        if (IsClient)
        {
            await RemoteSafeAsync(() => RequestAsync("backup.delete", new JsonObject { ["p"] = b.Path }));
            return;
        }
        try { File.Delete(b.Path); }
        catch (Exception e) { AddConsole(LogKind.Error, Loc.T("Löschen fehlgeschlagen: ", "Delete failed: ") + e.Message); }
        RefreshBackups();
        UpdateInfoTexts();
    }

    [RelayCommand]
    private void OpenBackupFolder() => OpenFolder(S.BackupDir);

    [RelayCommand]
    private void OpenServerFolder() => OpenFolder(S.InstallDir);

    void OpenFolder(string dir)
    {
        if (IsClient || string.IsNullOrWhiteSpace(dir)) return;
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }

    // ================================================================ JSON expert view

    [ObservableProperty] private string _jsonText = "";
    [ObservableProperty] private string _jsonStatus = "";
    [ObservableProperty] private bool _jsonError;

    [RelayCommand]
    private async Task LoadJsonAsync()
    {
        if (IsClient)
        {
            try
            {
                var r = await RequestAsync("json.load");
                JsonText = Wire.Str(r?["text"]);
                JsonStatus = Wire.Str(r?["status"]);
                JsonError = false;
            }
            catch (Exception e) when (IsRemoteFailure(e))
            {
                JsonError = true;
                JsonStatus = RemoteFailureText(e);
            }
            return;
        }
        (JsonText, JsonStatus) = BuildJsonPreview();
        JsonError = false;
    }

    (string Text, string Status) BuildJsonPreview()
    {
        var existing = JsonFiles.TryRead(S.ServerJsonPath);
        return (JsonFiles.Serialize(ServerConfig.Build(S, existing)), existing is null
            ? Loc.T("Vorschau: so schreibt der Manager die Datei beim nächsten Start.", "Preview: this is what the manager writes at the next start.")
            : Loc.T("Inhalt beim nächsten Start (aktuelle Datei plus deine Einstellungen).", "Content at the next start (current file plus your settings)."));
    }

    [RelayCommand(CanExecute = nameof(IsOffline))]
    private async Task SaveJsonAsync()
    {
        if (IsClient)
        {
            try
            {
                FlushSave();
                var r = await RequestAsync("json.save", new JsonObject { ["text"] = JsonText });
                JsonError = Wire.Bool(r?["ok"]) != true;
                JsonStatus = Wire.Str(r?["status"]);
            }
            catch (Exception e) when (IsRemoteFailure(e))
            {
                JsonError = true;
                JsonStatus = RemoteFailureText(e);
            }
            return;
        }
        (var ok, JsonStatus) = SaveJsonText(JsonText);
        JsonError = !ok;
    }

    /// <summary>Writes the server JSON and takes it over into the settings (here or for a remote PC).</summary>
    (bool Ok, string Status) SaveJsonText(string text)
    {
        if (!IsOffline) return (false, Loc.T("Erst den Server stoppen.", "Stop the server first."));
        JsonObject data;
        try { data = JsonFiles.Parse(text); }
        catch (Exception e)
        {
            return (false, Loc.T("Kein gültiges JSON: ", "Not valid JSON: ") + e.Message);
        }
        try
        {
            JsonFiles.WriteAtomic(S.ServerJsonPath, data);
            ServerConfig.Import(S, data);
            ReloadFromSettings();
            SaveNow(manual: true);
            return (true, Loc.T($"{GameData.ServerJsonName} gespeichert und in die Einstellungen übernommen.",
                                $"{GameData.ServerJsonName} saved and taken over into the settings."));
        }
        catch (Exception e)
        {
            return (false, Loc.T("Speichern fehlgeschlagen: ", "Saving failed: ") + e.Message);
        }
    }

    [RelayCommand]
    private void FormatJson()
    {
        try
        {
            JsonText = JsonFiles.Serialize(JsonFiles.Parse(JsonText));
            JsonError = false;
            JsonStatus = Loc.T("Formatiert.", "Formatted.");
        }
        catch (JsonException e)
        {
            JsonError = true;
            JsonStatus = Loc.T("Kein gültiges JSON: ", "Not valid JSON: ") + e.Message;
        }
    }

    /// <summary>After an import: rebuild everything that mirrors the settings.</summary>
    void ReloadFromSettings()
    {
        BuildRuleSections();
        BuildGroups();
        LoadTags();
        OnPropertyChanged(string.Empty);
    }

    // ================================================================ setup: paths, SteamCMD, install, firewall

    [ObservableProperty] private bool _isSetupComplete;
    [ObservableProperty] private bool _steamCmdFound;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowGameUpdate))] private bool _serverFound;
    [ObservableProperty] private bool _setupBusy;
    [ObservableProperty] private string _setupStatus = "";

    void UpdateSetupState()
    {
        if (IsClient)
        {
            IsSetupComplete = SteamCmdFound = ServerFound = _remoteSetup ?? true;
            return;
        }
        SteamCmdFound = File.Exists(S.SteamCmdPath);
        ServerFound = File.Exists(S.ExePath);
        IsSetupComplete = ServerFound;
        HostSendInfo();
    }

    [RelayCommand]
    private Task AutoDetectAsync() => AutoDetectAsync(quiet: false);

    async Task AutoDetectAsync(bool quiet)
    {
        if (IsClient) return;
        SetupBusy = true;
        try
        {
            var (cmd, install) = await Task.Run(() => (PathDetector.FindSteamCmd(), PathDetector.FindServerInstall()));
            if (cmd is not null && !File.Exists(S.SteamCmdPath)) SteamCmdPath = cmd;
            if (install is not null && !File.Exists(S.ExePath))
            {
                InstallDir = install;
                ServerExePath = Path.Combine(install, GameData.ServerExeName);
                if (JsonFiles.TryRead(S.ServerJsonPath) is { } existing)
                {
                    ServerConfig.Import(S, existing);
                    ReloadFromSettings();
                    AddConsole(LogKind.System, Loc.T("Vorhandene Server-Einstellungen übernommen.", "Took over the existing server settings."));
                }
            }
            UpdateSetupState();
            var msg = (cmd, install) switch
            {
                (not null, not null) => Loc.T("SteamCMD und Server gefunden.", "Found SteamCMD and the server."),
                (null, not null) => Loc.T("Server gefunden, SteamCMD nicht (nur für Updates nötig).", "Found the server, not SteamCMD (only needed for updates)."),
                (not null, null) => Loc.T("SteamCMD gefunden, aber noch kein Server installiert.", "Found SteamCMD, but no server is installed yet."),
                _ => Loc.T("Nichts gefunden. Lade SteamCMD herunter und installiere den Server.", "Nothing found. Download SteamCMD and install the server."),
            };
            SetupStatus = msg;
            if (!quiet || install is not null) AddConsole(LogKind.System, msg);
        }
        finally { SetupBusy = false; }
    }

    [RelayCommand]
    private async Task DownloadSteamCmdAsync(string? folder)
    {
        if (IsClient) return;
        folder ??= @"C:\steamcmd";
        SetupBusy = true;
        SetupStatus = Loc.T("Lade SteamCMD herunter …", "Downloading SteamCMD …");
        try
        {
            SteamCmdPath = await SteamCmd.DownloadAsync(folder);
            SetupStatus = Loc.T("SteamCMD ist bereit.", "SteamCMD is ready.");
            AddConsole(LogKind.System, Loc.T($"SteamCMD heruntergeladen nach {folder}.", $"Downloaded SteamCMD to {folder}."));
        }
        catch (Exception e)
        {
            SetupStatus = Loc.T("Download fehlgeschlagen: ", "Download failed: ") + e.Message;
            AddConsole(LogKind.Error, SetupStatus);
        }
        finally { SetupBusy = false; }
    }

    bool CanInstall() => IsOffline && !SetupBusy && !IsClient;
    public bool ShowGameUpdate => ServerFound && IsLocal;

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task UpdateGameAsync()
    {
        if (!ShowGameUpdate || !CanInstall() || _localServer is null) return;
        SetupBusy = true;
        try
        {
            var output = new Progress<string>(line => AddConsole(LogKind.System, line));
            SetupStatus = await _localServer.UpdateGameAsync(output);
            AddConsole(LogKind.System, SetupStatus);
        }
        catch (Exception ex)
        {
            SetupStatus = ex.Message;
            AddConsole(LogKind.Error, SetupStatus);
        }
        finally
        {
            SetupBusy = false;
            UpdateSetupState();
        }
    }

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task InstallServerAsync()
    {
        if (!File.Exists(S.SteamCmdPath))
        {
            SetupStatus = Loc.T("Zuerst SteamCMD herunterladen oder auswählen.", "Download or select SteamCMD first.");
            return;
        }
        var target = S.InstallDir.Trim().Length > 0 ? S.InstallDir.Trim() : @"C:\EnshroudedServer";
        InstallDir = target;
        SetupBusy = true;
        SetupStatus = Loc.T("SteamCMD lädt den Server (ein Fenster zeigt den Fortschritt) …", "SteamCMD is downloading the server (a window shows the progress) …");
        AddConsole(LogKind.System, SetupStatus);
        try
        {
            var rc = await SteamCmd.AppUpdateAsync(S.SteamCmdPath, target, showWindow: true);
            var exe = Path.Combine(target, GameData.ServerExeName);
            if (File.Exists(exe))
            {
                ServerExePath = exe;
                SetupStatus = Loc.T("Server ist installiert bzw. aktuell.", "The server is installed and up to date.");
                AddConsole(LogKind.System, SetupStatus);
            }
            else
            {
                SetupStatus = Loc.T($"SteamCMD endete mit Code {rc}, der Server fehlt noch. Bitte erneut versuchen.",
                                    $"SteamCMD ended with code {rc}, the server is still missing. Please try again.");
                AddConsole(LogKind.Error, SetupStatus);
            }
        }
        catch (Exception e)
        {
            SetupStatus = e.Message;
            AddConsole(LogKind.Error, e.Message);
        }
        finally
        {
            SetupBusy = false;
            UpdateSetupState();
            InstallServerCommand.NotifyCanExecuteChanged();
        }
    }

    partial void OnSetupBusyChanged(bool value)
    {
        InstallServerCommand.NotifyCanExecuteChanged();
        UpdateGameCommand.NotifyCanExecuteChanged();
    }

    [ObservableProperty] private bool? _firewallRuleExists;

    async Task RefreshFirewallStatusAsync()
    {
        if (IsClient) return; // comes from the server PC
        var port = S.QueryPort;
        FirewallRuleExists = await Task.Run(() => Firewall.RuleExists(port));
        HostSendInfo();
    }

    [RelayCommand]
    private async Task AddFirewallRuleAsync()
    {
        if (IsClient) return;
        var program = File.Exists(S.ExePath) ? S.ExePath : null;
        if (!Firewall.AddRule(S.QueryPort, program))
        {
            AddConsole(LogKind.Warning, Loc.T("Firewall-Freigabe abgebrochen.", "Firewall rule cancelled."));
            return;
        }
        await Task.Delay(1500);
        await RefreshFirewallStatusAsync();
        AddConsole(FirewallRuleExists == true ? LogKind.System : LogKind.Warning,
            FirewallRuleExists == true
                ? Loc.T($"Firewall-Regel für UDP {S.QueryPort} angelegt.", $"Firewall rule for UDP {S.QueryPort} created.")
                : Loc.T("Firewall-Regel nicht gefunden – wurde die Abfrage bestätigt?", "Firewall rule not found – was the prompt confirmed?"));
    }

    [RelayCommand]
    private async Task FetchPublicIpAsync()
    {
        try { PublicIP = await PublicIp.FetchAsync(); }
        catch (Exception e) { AddConsole(LogKind.Warning, Loc.T("Öffentliche IP nicht abrufbar: ", "Could not get the public IP: ") + e.Message); }
    }

    // ================================================================ language

    void OnLanguageChanged()
    {
        foreach (var s in RuleSections)
        {
            s.Title = GameData.Sections.First(x => x.Id == s.Id).Name.Get(Loc.I.German);
            foreach (var r in s.Rules) r.RefreshLanguage();
        }
        ApplyRuleFilter();
        var backups = BackupList.ToList();
        BackupList.Clear();
        foreach (var b in backups) BackupList.Add(b);
        var players = Players.ToList();
        Players.Clear();
        foreach (var p in players) Players.Add(p);
        UpdateInfoTexts();
        if (JsonText.Length > 0) JsonStatus = "";
        OnPropertyChanged(string.Empty);
        TrayChanged?.Invoke();
    }

    // ================================================================ shutdown

    public void RequestShow() => ShowRequested?.Invoke();
}
