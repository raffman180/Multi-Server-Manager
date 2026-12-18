using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Esm.App.Services;
using Esm.Core;

namespace Esm.App.ViewModels;

public sealed partial class GameFieldView(GameField schema, string original) : ObservableObject
{
    internal GameField Field { get; } = schema;
    internal string Original { get; } = original;
    public string Label => Loc.T(Field.De, Field.En);
    public FieldKind Kind => Field.Kind;
    public string[]? Choices => Field.Choices;
    public string Hint => Field.Kind is FieldKind.Integer or FieldKind.Decimal ? $"{Field.Min}–{Field.Max}" : "";
    public string Description
    {
        get
        {
            var help = Field.HelpDe is null ? "" : Loc.T(Field.HelpDe, Field.HelpEn ?? Field.HelpDe);
            return Hint.Length == 0 ? help : help.Length == 0 ? Hint : $"{help} ({Hint})";
        }
    }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Changed))] string _value = original;
    [ObservableProperty] bool _visible = true;
    public bool Changed => Value != Original;
    public bool Checked
    {
        get => Field.IsJson ? Value == "1" : bool.TryParse(Value, out var value) && value;
        set => Value = Field.IsJson ? (value ? "1" : "0") : Field.Section is null ? value.ToString().ToLowerInvariant() : value.ToString();
    }
    partial void OnValueChanged(string value) => OnPropertyChanged(nameof(Checked));
    internal bool Matches(string filter) => filter.Length == 0 ||
        Label.Contains(filter, StringComparison.CurrentCultureIgnoreCase) || Field.Key.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        Description.Contains(filter, StringComparison.CurrentCultureIgnoreCase);
    internal void UpdateLanguage()
    {
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(Description));
    }
}

/// <summary>One section on the settings page (Server, Access, Experience, …).</summary>
public sealed partial class FieldGroupView(string key) : ObservableObject
{
    public string Key { get; } = key;
    public string Title => Key switch
    {
        "server" => Loc.T("Server", "Server"),
        "access" => Loc.T("Zugang und Sicherheit", "Access and security"),
        "world" => Loc.T("Welt", "World"),
        "save" => Loc.T("Speichern", "Saving"),
        "network" => Loc.T("Netzwerk und Ports", "Network and ports"),
        "xp" => Loc.T("Erfahrung", "Experience"),
        "gather" => Loc.T("Ernten und Beute", "Harvesting and loot"),
        "craft" => Loc.T("Herstellen und Haltbarkeit", "Crafting and durability"),
        "survival" => Loc.T("Überleben", "Survival"),
        "combat" => Loc.T("Kampf", "Combat"),
        "pvp" => "PvP",
        "building" => Loc.T("Bauen", "Building"),
        "daynight" => Loc.T("Tag und Nacht", "Day and night"),
        "raids" => Loc.T("Überfälle und Purge", "Raids and purge"),
        "followers" => Loc.T("Gefolge, Tiere und Wachstum", "Followers, animals and growth"),
        "chat" => "Chat",
        "gameplay" => Loc.T("Spielregeln", "Gameplay"),
        "performance" => Loc.T("Leistung", "Performance"),
        "advanced" => Loc.T("Erweitert", "Advanced"),
        _ => Key,
    };
    public ObservableCollection<GameFieldView> Fields { get; } = [];
    [ObservableProperty] bool _visible = true;
    internal void UpdateLanguage() => OnPropertyChanged(nameof(Title));
}

/// <summary>A Dragonwilds world file in the server's save folder.</summary>
public sealed partial class WorldItem(DragonwildsSaves.WorldInfo info, bool active) : ObservableObject
{
    public DragonwildsSaves.WorldInfo Info { get; } = info;
    public string Name => Info.Slot;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(NotActive))] bool _active = active;
    public bool NotActive => !Active;
    public string Details
    {
        get
        {
            var parts = new List<string>();
            if (Info.Mode is { } mode)
                parts.Add(mode switch
                {
                    DragonwildsSaves.Difficulty.Normal => Loc.T("Normal", "Normal"),
                    DragonwildsSaves.Difficulty.Hard => Loc.T("Schwer", "Hard"),
                    DragonwildsSaves.Difficulty.Creative => Loc.T("Kreativ", "Creative"),
                    _ => Loc.T("Eigene Regeln", "Custom rules"),
                });
            if (Info.FriendlyFire is { } ff) parts.Add(ff ? Loc.T("Eigenbeschuss an", "Friendly fire on") : Loc.T("Eigenbeschuss aus", "Friendly fire off"));
            if (Info.HasPassword is { } pw) parts.Add(pw ? Loc.T("mit Passwort", "password set") : Loc.T("ohne Passwort", "no password"));
            if (Info.Crossplay is false) parts.Add(Loc.T("ohne Crossplay", "no crossplay"));
            var saved = Info.SavedAt ?? Info.Modified;
            parts.Add(Loc.T($"gespeichert {saved:dd.MM. HH:mm}", $"saved {saved:MMM d, HH:mm}"));
            parts.Add($"{Info.Bytes / 1024d:F0} KB");
            if (Info.WorldName is null) parts.Insert(0, Loc.T("Infos nicht lesbar", "details unreadable"));
            return string.Join(" · ", parts);
        }
    }
}

public sealed partial class ProfileViewModel : ObservableObject, IDisposable
{
    static readonly SemaphoreSlim SteamDownloadGate = new(1, 1);
    readonly ProfileServer _server = new();
    readonly string _managerFolder;
    readonly Action<GameProfile> _commit;
    readonly Func<string> _steamPath;
    readonly IDialogs _dialogs;
    readonly Dictionary<string, (string Original, string Text)> _raw = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> _loaded = new(StringComparer.OrdinalIgnoreCase);
    readonly Queue<string> _log = new();
    readonly ProfileAutomation _automation = new();
    string? _loadedDragonwildsWorld;
    /// <summary>True while the server should run: set by a start, cleared by a stop the user asked for.</summary>
    bool _wantRunning;
    DateTime? _crashRestartAt;
    DateTime? _backupDueSince;
    CancellationTokenSource? _skipWait;

    public ProfileViewModel(GameProfile profile, string managerFolder, Action<GameProfile> commit, Func<string> steamPath, IDialogs dialogs)
    {
        Profile = profile;
        _draft = Copy(profile);
        _memoryInput = profile.MemoryMb.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _managerFolder = managerFolder;
        _commit = commit;
        _steamPath = steamPath;
        _dialogs = dialogs;
        Refresh();
        TryAdopt();
    }

    public GameProfile Profile { get; private set; }
    public string Name => Profile.Name;
    public string Game => Profile.Game == ProfileGame.Custom ? Loc.T("Eigener Server", "Custom server") : Profile.Definition.Name;
    public bool IsDragonwilds => Profile.Game == ProfileGame.Dragonwilds;
    public bool IsMinecraft => Profile.Game == ProfileGame.MinecraftJava;
    public bool IsCustom => Profile.Game == ProfileGame.Custom;
    /// <summary>Games whose log confirms each save (Dragonwilds autosave, Minecraft save-all).</summary>
    public bool ShowsSaves => IsDragonwilds || IsMinecraft;
    public bool CanInstall => Profile.Definition.SteamId is not null || IsMinecraft;
    public bool ShowGameUpdate => CanInstall && !Profile.InstallPending;
    public bool HasGuide => Profile.Definition.Guide is not null;
    public bool CanEdit => !Busy && !Running;
    public bool CanEditAutomation => !Busy;
    public bool CanStart => CanEdit && !Profile.InstallPending;
    public bool CanRestore => CanEdit && SelectedBackup is not null;
    public bool CanStop => !Busy && Running;
    public bool CanBackup => !Busy && !Stuck && (!Running || !IsCustom);
    public bool ShowStopToEdit => Running && !IsCustom;
    public bool HasRunningProcess => _server.Running;
    public bool Installing => State == ServerState.Updating;
    public string StateText => Stuck && Running ? Loc.T("Läuft weiter", "Still running") : State switch
    {
        ServerState.Updating => ShowGameUpdate ? Loc.T("Update läuft", "Updating") : Loc.T("Installation läuft", "Installing"),
        ServerState.Starting => Loc.T("Wird gestartet", "Starting"),
        ServerState.Online => Loc.T("Prozess läuft", "Process running"),
        ServerState.Stopping => Loc.T("Wird gestoppt", "Stopping"),
        _ => Loc.T("Aus", "Stopped"),
    };

    public string GameHint => Profile.Game switch
    {
        ProfileGame.Dragonwilds => Loc.T("Trage deine Spieler-ID als Besitzer-ID ein (Spieleinstellungen, ganz unten). Schwierigkeit und Weltregeln stehen in der Welt selbst, siehe „Welten“. Bis zu sechs Spieler.",
            "Enter your Player ID as the owner ID (bottom of the in-game settings). Difficulty and world rules live inside the world, see “Worlds”. Up to six players."),
        ProfileGame.ConanExiles => Loc.T("Ändere Einstellungen nur bei gestopptem Server: Conan schreibt seine Dateien beim Beenden teilweise zurück. Modliste: ConanSandbox\\Mods\\modlist.txt.",
            "Change settings only while the server is stopped: Conan writes parts of its files back when it shuts down. Mod list: ConanSandbox\\Mods\\modlist.txt."),
        ProfileGame.MinecraftJava => Loc.T("„Installieren / aktualisieren“ lädt den gewählten Servertyp und die passende Java-Version. Bei NeoForge und Forge steht der RAM in user_jvm_args.txt. Mods und Plugins verwaltest du unter „Mods“.",
            "“Install / update” downloads the chosen server type and the Java version it needs. For NeoForge and Forge, memory is set in user_jvm_args.txt. Manage mods and plugins under “Mods”."),
        ProfileGame.Soulmask => Loc.T("Name, Karte, Modus, Ports und Passwörter gehen als Startparameter an den Server. Die Spielregeln stehen in GameXishu.json, die beim ersten Start entsteht. Der Manager setzt jeden Wert in allen drei Voreinstellungen dieser Datei.",
            "Name, map, mode, ports and passwords are passed as launch arguments. Gameplay rules live in GameXishu.json, created on the first start. The manager sets each value in all three presets of that file."),
        _ => Loc.T("Wähle die Server-EXE. Der Stoppbefehl geht an die Standardeingabe. Ohne Stoppbefehl sendet der Manager Strg+C.",
            "Select the server executable. The stop command goes to standard input. Without one, the manager sends Ctrl+C."),
    };

    public string BackupHint => (IsMinecraft
        ? Loc.T("Die Sicherung umfasst den Ordner aus level-name. Separate Welten von Plugins oder Paper brauchen eine eigene Sicherung. ",
            "Backups include the level-name directory. Separate plugin or Paper worlds need a separate backup. ")
        : "") + LiveBackupText + " " + Loc.T("Wiederherstellen geht nur bei gestopptem Server; vorher wird der aktuelle Stand gesichert.",
            "Restoring needs a stopped server; the current state is backed up first.");

    /// <summary>How a backup works while this game's server is running.</summary>
    public string LiveBackupText => Profile.Game switch
    {
        ProfileGame.Dragonwilds => Loc.T("Bei laufendem Server: ohne Unterbrechung, direkt nach einer automatischen Speicherung des Spiels.",
            "While running: no interruption, right after one of the game's autosaves."),
        ProfileGame.MinecraftJava => Loc.T("Bei laufendem Server: ohne Unterbrechung (save-off, save-all, kopieren, save-on).",
            "While running: no interruption (save-off, save-all, copy, save-on)."),
        ProfileGame.ConanExiles => Loc.T("Bei laufendem Server: ohne Unterbrechung, die Datenbank game.db wird als stimmige Kopie gesichert.",
            "While running: no interruption, game.db is copied as a consistent snapshot."),
        ProfileGame.Soulmask => Loc.T("Bei laufendem Server: ohne Unterbrechung, erst saveworld, dann eine stimmige Kopie von world.db.",
            "While running: no interruption, saveworld first, then a consistent snapshot of world.db."),
        _ => Loc.T("Bei laufendem Server wird der Server für jede automatische Sicherung kurz gestoppt und neu gestartet; Spieler werden getrennt.",
            "While running, the server is stopped briefly for each automatic backup and started again; players are disconnected."),
    };

    [ObservableProperty] GameProfile _draft;
    partial void OnDraftChanged(GameProfile value) => OnPropertyChanged(nameof(ServerTypeChoice));
    [ObservableProperty] string _memoryInput;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanEdit), nameof(CanStart), nameof(CanStop), nameof(CanRestore), nameof(CanEditAutomation), nameof(CanBackup),
        nameof(CanEditMods), nameof(CanAddModFiles))] bool _busy;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanEdit), nameof(CanStart), nameof(CanStop), nameof(CanRestore), nameof(CanBackup), nameof(ShowStopToEdit),
        nameof(CanEditMods), nameof(CanAddModFiles), nameof(ShowStopForMods))] bool _running;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanBackup), nameof(StateText))] bool _stuck;
    [ObservableProperty] string _stuckText = "";
    [ObservableProperty] bool _waitingForSave;
    [ObservableProperty] string _lastSave = "—";
    [ObservableProperty] string _automationText = "";
    [ObservableProperty] string _fieldFilter = "";
    [ObservableProperty] bool _noFieldMatch;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(StateText), nameof(Installing))] ServerState _state;
    [ObservableProperty] string _status = "";
    [ObservableProperty] bool _error;
    [ObservableProperty] string _logText = "";
    [ObservableProperty] string _uptime = "—";
    [ObservableProperty] string _cpu = "—";
    [ObservableProperty] string _ram = "—";
    [ObservableProperty] string _ports = "—";
    [ObservableProperty] string _worldForSearch = "—";
    [ObservableProperty] string _page = "dashboard";
    [ObservableProperty] string? _selectedFile;
    [ObservableProperty] string _fileText = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanRestore))] Backups.Entry? _selectedBackup;
    public ObservableCollection<string> Files { get; } = [];
    public ObservableCollection<GameFieldView> Fields { get; } = [];
    public ObservableCollection<FieldGroupView> FieldGroups { get; } = [];
    public ObservableCollection<WorldItem> Worlds { get; } = [];
    public ObservableCollection<Backups.Entry> BackupEntries { get; } = [];

    static GameProfile Copy(GameProfile profile) => profile with { Startup = new Dictionary<string, string>(profile.Startup) };

    partial void OnSelectedFileChanging(string? value)
    {
        if (SelectedFile is { } file && _raw.TryGetValue(file, out var old)) _raw[file] = (old.Original, FileText);
    }
    partial void OnSelectedFileChanged(string? value) => ReadRaw(value, force: false);

    [RelayCommand]
    void Navigate(string page) => Page = page;

    public void UpdateLanguage()
    {
        foreach (var field in Fields) field.UpdateLanguage();
        foreach (var group in FieldGroups) group.UpdateLanguage();
        RefreshWorlds();
        OnPropertyChanged(nameof(LiveBackupText));
        UpdateAutomationText();
        OnPropertyChanged(nameof(Game));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(GameHint));
        OnPropertyChanged(nameof(BackupHint));
        UpdatePorts();
    }

    void Report(string message, bool error = false)
    {
        Error = error;
        Status = message;
    }

    internal void ReportError(Exception error) => Report(error.Message, true);

    void Refresh()
    {
        try
        {
            RefreshFields();
            var selected = SelectedFile;
            Files.Clear();
            foreach (var file in GameProfiles.ConfigFiles(Profile)) Files.Add(file);
            SelectedFile = selected is not null && Files.Contains(selected) ? selected : Files.FirstOrDefault();
            RefreshBackups();
            UpdatePorts();
            if (Page == "mods") RefreshMods();
            else NotifyModState();
        }
        catch (Exception ex) { ReportError(ex); }
    }

    void RefreshFields(bool keepDrafts = false)
    {
        var edits = keepDrafts ? Fields.Where(f => f.Value != f.Original).ToDictionary(f => f.Field.Key, f => f.Value) : [];
        Fields.Clear();
        _loaded.Clear();
        foreach (var field in Profile.Definition.Fields)
        {
            var value = Profile.Startup.GetValueOrDefault(field.Key, field.Default);
            if (field.File is { } path)
            {
                if (!_loaded.TryGetValue(path, out var doc))
                    _loaded[path] = doc = GameConfig.ReadDocument(GameProfiles.LocalPath(Profile.Folder, path));
                value = GameConfig.ReadField(field, doc) ?? field.Default;
            }
            Fields.Add(new GameFieldView(field, value) { Value = edits.GetValueOrDefault(field.Key, value) });
        }
        FieldGroups.Clear();
        foreach (var group in Fields.Where(f => !f.Field.Hidden).GroupBy(f => f.Field.Group))
        {
            var view = new FieldGroupView(group.Key);
            foreach (var field in group) view.Fields.Add(field);
            FieldGroups.Add(view);
        }
        ApplyFilter();
        RefreshWorlds();
    }

    partial void OnFieldFilterChanged(string value) => ApplyFilter();

    void ApplyFilter()
    {
        var filter = FieldFilter.Trim();
        foreach (var group in FieldGroups)
        {
            foreach (var field in group.Fields) field.Visible = field.Matches(filter);
            group.Visible = group.Fields.Any(f => f.Visible);
        }
        NoFieldMatch = FieldGroups.Count > 0 && !FieldGroups.Any(g => g.Visible);
    }

    void UpdatePorts()
    {
        try
        {
            var ports = ProfileServer.Ports(Profile);
            Ports = ports.Count == 0 ? "—" : string.Join("  ·  ", ports.Select(p => $"{p.Port}/{p.Protocol.ToString().ToUpperInvariant()}"));
            if (IsDragonwilds) WorldForSearch = _loadedDragonwildsWorld ?? GameProfiles.Read(Profile, "DefaultWorldName");
            if (Profile.Game == ProfileGame.Soulmask)
                Ports += Loc.T(" (letzter Port lokal)", " (last port local)");
        }
        catch (ArgumentException) { Ports = Loc.T("Ports prüfen", "Check ports"); }
    }

    public void Tick(bool showMetrics)
    {
        if (Busy)
        {
            // Keep the log moving while a stop waits for a save or a backup runs (no Poll: the action owns the process).
            if (!Installing) foreach (var line in _server.Drain()) Append(line);
            if (showMetrics) LogText = string.Join(Environment.NewLine, _log);
            return;
        }
        var now = DateTime.Now;
        if (_server.Poll() is { } code) OnExited(code, now);
        Running = _server.Running;
        if (Running && _server.KeepConsoleHidden())
            Append(Loc.T("Das Konsolenfenster des Servers wurde ausgeblendet. Die Ausgabe steht hier im Protokoll.",
                "The server's console window was hidden. Its output is shown here in the log."));
        if (Running && State == ServerState.Offline) State = ServerState.Online;
        else if (!Running && State != ServerState.Offline) State = ServerState.Offline;   // crashed or ended outside the manager
        var saved = false;
        foreach (var line in _server.Drain())
        {
            Append(line);
            saved |= ProfileServer.IsSaveCompleted(line);
        }
        RunAutomation(now, saved);
        UpdatePlayers(now);
        if (!showMetrics) return;
        var text = string.Join(Environment.NewLine, _log);
        if (LogText != text) LogText = text;
        Uptime = _server.StartedAt is { } started ? (now - started).ToString(@"d\.hh\:mm\:ss") : "—";
        var sample = _server.Sample();
        Cpu = sample?.CpuPercent is { } cpu ? $"{cpu:F1} %" : "—";
        Ram = sample?.WorkingSetBytes is { } ram ? $"{ram / (1024d * 1024):F0} MiB" : "—";
        LastSave = _server.LastSaveAt is { } t ? t.ToString("HH:mm:ss") : Running ? Loc.T("noch nicht seit dem Start", "not since start") : "—";
        UpdateAutomationText();
    }

    void Append(string line)
    {
        if (IsDragonwilds && GameProfiles.DragonwildsWorldFromLog(line) is { } world)
            WorldForSearch = _loadedDragonwildsWorld = world;
        FeedPlayerLog(line);
        _log.Enqueue(line);
        while (_log.Count > 500) _log.Dequeue();
    }

    void EnsureOffline()
    {
        if (Running || _server.Running) throw new InvalidOperationException(Loc.T("Stoppe zuerst den Server.", "Stop the server first."));
        ProfileServer.EnsureOffline(Profile);
    }

    async Task RunAsync(Func<Task> work)
    {
        if (Busy) return;
        Busy = true;
        Report("");
        try { await work(); }
        catch (Exception ex) { ReportError(ex); }
        finally
        {
            Busy = false;
            Running = _server.Running;
            State = Running ? ServerState.Online : ServerState.Offline;
            Tick(showMetrics: true);
        }
    }

    [RelayCommand]
    Task Start() => RunAsync(() => StartCore(automatic: false));

    async Task StartCore(bool automatic)
    {
        if (_server.Running) return;
        if (Profile.InstallPending) throw new InvalidOperationException(Loc.T("Schließe zuerst die Serverinstallation ab.", "Finish installing the server first."));
        if (!automatic) RequireSavedSettings();
        if (TryAdopt()) return;
        if (IsMinecraft)
        {
            var eula = Path.Combine(Profile.Folder, "eula.txt");
            if (!string.Equals(GameConfig.Read(GameConfig.ReadDocument(eula), null, "eula"), "true", StringComparison.OrdinalIgnoreCase))
            {
                Report(Loc.T("Öffne die EULA und bestätige sie, um Minecraft zu starten.", "Open and accept the EULA before starting Minecraft."), true);
                Page = "settings";
                return;
            }
        }
        await UpdateModsBeforeStartAsync();
        State = ServerState.Starting;
        _loadedDragonwildsWorld = null;
        UpdatePorts();
        ResetPlayers();
        await Task.Run(() => _server.Start(Profile));
        _wantRunning = true;
        Stuck = false;
        Append(Loc.T($"Serverprozess gestartet (PID {_server.Pid}).", $"Server process started (PID {_server.Pid})."));
    }

    [RelayCommand]
    Task Stop() => RunAsync(StopCore);

    public Task StopOnExitAsync() => Stop();

    [RelayCommand]
    Task Restart() => RunAsync(async () =>
    {
        RequireSavedSettings();
        await StopCore();
        if (!Stuck && !_server.Running) await StartCore(automatic: false);
    });

    [RelayCommand]
    Task Install() => InstallOrUpdateAsync(update: false);

    [RelayCommand]
    Task UpdateGame() => InstallOrUpdateAsync(update: true);

    Task InstallOrUpdateAsync(bool update) => RunAsync(async () =>
    {
        if (update && !ShowGameUpdate) return;
        EnsureOffline();
        RequireSavedSettings();
        if (update)
        {
            var file = IsMinecraft ? GameProfiles.LocalPath(Profile.Folder, Profile.Jar)
                                   : GameProfiles.ExecutableFor(Profile with { Executable = "" });
            if (!File.Exists(file))
                throw new FileNotFoundException(Loc.T("Serverdatei fehlt. Wähle in den Einstellungen „Installieren / aktualisieren“.",
                    "Server file missing. Choose “Install / update” in Settings."));
            _wantRunning = false;
            _crashRestartAt = null;
        }
        var initialInstall = Profile.InstallPending;
        State = ServerState.Updating;

        if (Profile.Definition.SteamId is { } app)
        {
            await InstallSteamAsync(app, initialInstall, update);
            return;
        }

        if (!IsMinecraft) return;
        await InstallMinecraftAsync(initialInstall, update);
    });

    /// <summary>
    /// Installs the chosen server type (Vanilla, Paper, Fabric, NeoForge, Forge) for the chosen Minecraft version into the server folder.
    /// World, settings, EULA, mods and plugins stay; on an existing server a backup is made first.
    /// </summary>
    async Task InstallMinecraftAsync(bool initialInstall, bool update)
    {
        var loader = MinecraftLoaders.Of(Profile);
        Report(Loc.T("Minecraft-Version wird ermittelt …", "Looking up the Minecraft release …"));
        var release = await MinecraftDownload.ResolveAsync(update ? "" : Profile.MinecraftVersion);
        LoaderRelease? loaderRelease = loader == MinecraftLoader.Vanilla ? null : await MinecraftLoaders.ResolveAsync(loader, release.Version);
        var label = loaderRelease is null ? $"Minecraft {release.Version}" : $"{loader} {loaderRelease.LoaderVersion} · Minecraft {release.Version}";

        if (!initialInstall)
        {
            var current = MinecraftLoaders.Detect(Profile.Folder, Profile.Jar);
            var switching = current != loader;
            var warning = update ? Loc.T("Prüfe, ob deine Mods und Plugins die neue Version unterstützen. ",
                "Check that your mods and plugins support the new version. ") : "";
            if (!await _dialogs.ConfirmAsync(update ? Loc.T("Minecraft aktualisieren", "Update Minecraft") : Loc.T("Minecraft installieren", "Install Minecraft"),
                    warning + Loc.T($"{label} installieren? Welt, Einstellungen, Mods und Plugins bleiben; vorher wird gesichert." +
                          (switching ? $" Der Server wechselt von {current} zu {loader}: Mods oder Plugins für {current} laufen danach nicht mehr." : ""),
                        $"Install {label}? World, settings, mods and plugins stay; a backup is made first." +
                          (switching ? $" The server switches from {current} to {loader}: mods or plugins made for {current} stop working." : "")),
                    update ? Loc.T("Aktualisieren", "Update") : Loc.T("Installieren", "Install"), Loc.T("Abbrechen", "Cancel")))
            {
                Report(Loc.T("Abgebrochen.", "Cancelled."));
                return;
            }
            EnsureOffline();
            if (BackupPaths() is { } paths && Directory.Exists(paths.World))
            {
                Report(Loc.T("Sicherung vor der Installation …", "Backup before installing …"));
                await Task.Run(() => ProfileBackups.Create(paths.World, paths.Storage, "preupdate"));
                RefreshBackups();
            }
        }

        var java = Profile.Java;
        if (initialInstall || NeedsPortableJava(java, release.JavaMajor))
        {
            Report(Loc.T($"Java {release.JavaMajor} wird eingerichtet …", $"Setting up Java {release.JavaMajor} …"));
            java = await PortableJava.EnsureAsync(_managerFolder, release.JavaMajor);
        }

        EnsureOffline();
        var profile = Profile with { MinecraftVersion = release.Version, Java = java, ServerType = loader.ToString() };
        if (loaderRelease is null)
        {
            Report(Loc.T($"Minecraft {release.Version} wird geladen …", $"Downloading Minecraft {release.Version} …"));
            var jar = Profile.UseJavaArgsFile || MinecraftLoaders.Detect(Profile.Folder, Profile.Jar) != MinecraftLoader.Vanilla ||
                      !Profile.Jar.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ? "server.jar" : Profile.Jar;
            var target = GameProfiles.LocalPath(Profile.Folder, jar);
            var staged = target + ".new";
            if (File.Exists(staged)) File.Delete(staged);
            await MinecraftDownload.DownloadAsync(staged, release, resume: false);
            EnsureOffline();
            File.Move(staged, target, overwrite: true);
            profile = profile with { Jar = jar, UseJavaArgsFile = false };
        }
        else
        {
            Report(Loc.T($"{label} wird installiert …", $"Installing {label} …"));
            if (!loaderRelease.Stable)
                Append(Loc.T($"Hinweis: Für Minecraft {release.Version} gibt es von {loader} bisher nur eine Testversion ({loaderRelease.LoaderVersion}).",
                    $"Note: {loader} only has a test build for Minecraft {release.Version} so far ({loaderRelease.LoaderVersion})."));
            var (jar, argsFile) = await MinecraftLoaders.InstallAsync(loaderRelease, Profile.Folder, java, new Progress<string>(Append));
            if (argsFile) SetJvmMemory(Profile.Folder, Profile.MemoryMb);
            profile = profile with { Jar = jar, UseJavaArgsFile = argsFile };
        }

        if (initialInstall)
        {
            FinishInitialInstall(profile);
            Report(Loc.T($"{label} und Java {release.JavaMajor} sind installiert. Vor dem Start die Minecraft-EULA bestätigen.",
                $"{label} and Java {release.JavaMajor} are installed. Accept the Minecraft EULA before starting."));
        }
        else
        {
            CommitInstallProfile(profile);
            Refresh();
            Report(Loc.T($"{label} ist installiert.", $"{label} is installed."));
        }
    }

    /// <summary>"java.exe" from PATH, or a portable Java of another version, is replaced by the version Minecraft needs.</summary>
    static bool NeedsPortableJava(string java, int major)
    {
        if (string.IsNullOrWhiteSpace(java) || java.Equals("java.exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(java)) return true;
        var match = System.Text.RegularExpressions.Regex.Match(java, @"temurin-(\d+)[\\/]", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success && int.Parse(match.Groups[1].Value) != major;
    }

    /// <summary>NeoForge and Forge read the memory from user_jvm_args.txt. Sets -Xmx there unless someone set it already.</summary>
    static void SetJvmMemory(string folder, int megabytes)
    {
        var path = Path.Combine(folder, "user_jvm_args.txt");
        var text = File.Exists(path) ? File.ReadAllText(path) : "";
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"(?m)^\s*-Xmx")) return;
        GameConfig.WriteAtomic(path, text.TrimEnd() + (text.Length > 0 ? "\r\n" : "") + $"-Xmx{megabytes}M\r\n");
    }

    async Task InstallSteamAsync(string app, bool initialInstall, bool update)
    {
        var edition = Profile.Game == ProfileGame.ConanExiles ? GameProfiles.Read(Profile, "Edition") : null;
        var title = edition is null ? "SteamCMD" : $"SteamCMD · Conan Exiles {edition}";
        if (!initialInstall && !update && !await _dialogs.ConfirmAsync(title,
            Loc.T("SteamCMD installiert oder aktualisiert den Server im gewählten Ordner. Prüfe bei einem bestehenden Server vorher die Spielversion und das Backup.",
                "SteamCMD installs or updates the server in the selected folder. For an existing server, check the game version and backup first."),
            Loc.T("Fortfahren", "Continue"), Loc.T("Abbrechen", "Cancel"))) return;

        var steam = await EnsureSteamCmdAsync();

        if (!initialInstall && BackupPaths() is { } paths)
        {
            EnsureOffline();
            Report(Loc.T("Spielstände werden gesichert …", "Backing up saves …"));
            await Task.Run(() => ProfileBackups.Create(paths.World, paths.Storage, "preupdate"));
            RefreshBackups();
        }

        var branch = edition switch { "Legacy" => "conan-exiles-legacy", "Enhanced" => "public", _ => null };
        Report(update ? Loc.T($"SteamCMD sucht nach Updates für {Game} …", $"Checking for {Game} updates via SteamCMD …")
                      : Loc.T($"{Game} wird über SteamCMD installiert …", $"Installing {Game} with SteamCMD …"));
        string? steamError = null;
        var output = new Progress<string>(line =>
        {
            Append(line);
            if (line.StartsWith("ERROR!", StringComparison.OrdinalIgnoreCase)) steamError = line;
            if (Installing && line.StartsWith("Update state", StringComparison.OrdinalIgnoreCase)) Report(line);
        });
        string? result = null;
        if (update)
            result = await SteamCmd.UpdateInstalledAsync(steam, Profile.Folder, app, branch, EnsureOffline, output);
        else
        {
            var exitCode = await SteamCmd.AppUpdateAsync(steam, Profile.Folder, app, showWindow: false, branch: branch, output: output);
            if (exitCode != 0) throw new InvalidOperationException(steamError ?? $"SteamCMD: {exitCode}");
        }
        if (GameProfiles.ExecutableFor(Profile with { Executable = "" }) is not { } executable || !File.Exists(executable))
            throw new FileNotFoundException(Loc.T("SteamCMD hat keine startbare Serverdatei installiert.", "SteamCMD did not install a server executable."));

        if (result is not null)
        {
            Append(result);
            Report(result);
            return;
        }
        if (initialInstall) FinishInitialInstall(Profile);
        Report(initialInstall && Profile.Game == ProfileGame.Dragonwilds
            ? Loc.T("Installiert. Trage vor dem Start deine Spieler-ID als Besitzer-ID ein.",
                "Installed. Enter your Player ID as the owner ID before starting.")
            : Loc.T("Serverdateien installiert und geprüft.", "Server files installed and verified."));
    }

    /// <summary>The SteamCMD from the main settings, one found on this PC, or a fresh copy beside the manager.</summary>
    async Task<string> EnsureSteamCmdAsync()
    {
        Report(Loc.T("SteamCMD wird vorbereitet …", "Preparing SteamCMD …"));
        var steam = _steamPath();
        if (File.Exists(steam)) return steam;
        steam = PathDetector.FindSteamCmd() ?? Path.Combine(_managerFolder, "tools", "SteamCMD", "steamcmd.exe");
        await SteamDownloadGate.WaitAsync();
        try
        {
            if (!File.Exists(steam)) steam = await SteamCmd.DownloadAsync(Path.GetDirectoryName(steam)!);
        }
        finally { SteamDownloadGate.Release(); }
        return steam;
    }

    void FinishInitialInstall(GameProfile profile)
    {
        ProfileProvisioning.InitializeConfigs(profile);
        CommitInstallProfile(profile with { InstallPending = false });
        _raw.Clear();
        Refresh();
    }

    void CommitInstallProfile(GameProfile profile)
    {
        _commit(profile);
        Profile = profile;
        Draft = Copy(Profile);
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(ShowGameUpdate));
    }

    [RelayCommand]
    void OpenEula() => Open("https://www.minecraft.net/eula");

    [RelayCommand]
    Task AcceptEula() => RunAsync(async () =>
    {
        EnsureOffline();
        if (!await _dialogs.ConfirmAsync("Minecraft EULA",
            Loc.T("Hast du die Minecraft-EULA gelesen und stimmst du ihr zu?", "Have you read and do you accept the Minecraft EULA?"),
            Loc.T("Ich stimme zu", "I accept"), Loc.T("Abbrechen", "Cancel"))) return;
        var path = Path.Combine(Profile.Folder, "eula.txt");
        GameConfig.WriteAtomic(path, GameConfig.Set(GameConfig.ReadDocument(path), null, "eula", "true"));
        _raw.Remove("eula.txt");
        if (SelectedFile == "eula.txt") ReadRaw(SelectedFile, force: true);
        Report(Loc.T("EULA-Zustimmung in eula.txt gespeichert.", "EULA acceptance saved to eula.txt."));
    });

    [RelayCommand]
    void OpenGuide() { if (Profile.Definition.Guide is { } url) Open(url); }

    [RelayCommand]
    void OpenFolder() => Open(Profile.Folder);

    void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { ReportError(ex); }
    }

    void RequireSavedSettings()
    {
        var changed = Profile with { Startup = Draft.Startup } != Draft || Fields.Any(f => f.Value != f.Original) ||
            IsMinecraft && !Draft.UseJavaArgsFile && MemoryInput != Profile.MemoryMb.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (changed)
        {
            Page = "settings";
            throw new InvalidOperationException(Loc.T("Speichere zuerst die Änderungen in den Einstellungen.", "Save your changes in Settings first."));
        }
        var pendingFile = Files.FirstOrDefault(HasRawDraft);
        if (pendingFile is null) return;
        SelectedFile = pendingFile;
        Page = "config";
        throw new InvalidOperationException(Loc.T("Speichere deine Änderungen im Datei-Editor.", "Save your changes in the file editor."));
    }

    public void SaveCurrent()
    {
        if (Page == "settings") SaveSettings();
        else if (Page == "config") SaveRaw();
    }

    [RelayCommand]
    void SaveSettings()
    {
        if (!CanEditAutomation) return;
        try
        {
            ValidateAutomation(Draft);
            if (Running && OnlyAutomationChanged())
            {
                SaveAutomationOnly();
                return;
            }
            EnsureOffline();
            var updated = Copy(Draft);
            CopyAutomation(Draft, updated);
            updated.Name = updated.Name.Trim();
            if (updated.Name.Length == 0) throw new ArgumentException(Loc.T("Gib dem Profil einen Namen.", "Enter a profile name."));
            if (updated.Executable.Length > 0) _ = GameProfiles.ExecutableFor(updated);
            foreach (var file in GameProfiles.ConfigFiles(updated)) _ = GameProfiles.LocalPath(updated.Folder, file);
            if (IsCustom && updated.CustomWorld.Length > 0) _ = GameProfiles.WorldFolder(updated);
            if (IsMinecraft)
            {
                _ = GameProfiles.LocalPath(updated.Folder, updated.Jar);
                if (string.IsNullOrWhiteSpace(updated.Java)) throw new ArgumentException(Loc.T("Wähle eine Java-EXE.", "Select a Java executable."));
                if (!updated.UseJavaArgsFile)
                {
                    if (!int.TryParse(MemoryInput, out var ram) || ram is < 512 or > 262144)
                        throw new ArgumentException("RAM: 512–262144 MiB.");
                    updated.MemoryMb = ram;
                }
            }

            var docs = new Dictionary<string, string>();
            foreach (var field in Fields)
            {
                var def = field.Field;
                var value = def.Kind == FieldKind.Decimal ? field.Value.Trim().Replace(',', '.') : field.Value;
                // Dragonwilds needs its required keys in DedicatedServer.ini even when they still show the default.
                var initialize = def.File is { } relative && value.Length > 0 && Profile.Game == ProfileGame.Dragonwilds &&
                    relative == Profile.Definition.Files[0] && GameConfig.ReadField(def, _loaded[relative]) is null;
                if (value == field.Original && !initialize) continue;
                if (!GameProfiles.Valid(def, value)) throw new ArgumentException($"{field.Label} ({field.Hint})");
                if (IsMinecraft && def.Key == "level-name") _ = GameProfiles.LocalPath(updated.Folder, value);
                if (def.File is not { } file)
                    updated.Startup[def.Key] = value;
                else if (def.IsJson && _loaded[file].Length == 0)
                    throw new InvalidOperationException(Loc.T($"{Path.GetFileName(file)} gibt es noch nicht. Starte den Server einmal, dann lassen sich die Spielregeln ändern.",
                        $"{Path.GetFileName(file)} does not exist yet. Start the server once, then the gameplay rules can be changed."));
                else
                    docs[file] = GameConfig.SetField(def, docs.GetValueOrDefault(file, _loaded[file]), value);
            }
            foreach (var (rel, _) in docs)
            {
                var full = GameProfiles.LocalPath(Profile.Folder, rel);
                if (GameConfig.ReadDocument(full) != _loaded[rel])
                    throw new InvalidOperationException(Loc.T($"{rel} wurde auf dem Datenträger geändert. Lade die Einstellungen neu.",
                        $"{rel} changed on disk. Reload the settings."));
                if (HasRawDraft(rel)) throw new InvalidOperationException(Loc.T($"{rel} enthält ungespeicherte Änderungen im Datei-Editor.",
                    $"{rel} has unsaved changes in the file editor."));
            }

            var written = new List<(string Path, string OldText, bool Existed)>();
            try
            {
                foreach (var (rel, doc) in docs)
                {
                    var path = GameProfiles.LocalPath(Profile.Folder, rel);
                    var existed = File.Exists(path);
                    GameConfig.WriteAtomic(path, doc);
                    written.Add((path, _loaded[rel], existed));
                }
                _commit(updated);
            }
            catch
            {
                foreach (var (path, oldText, existed) in written.AsEnumerable().Reverse())
                    if (existed) GameConfig.WriteAtomic(path, oldText); else File.Delete(path);
                throw;
            }

            Profile = updated;
            Draft = Copy(Profile);
            MemoryInput = Profile.MemoryMb.ToString(System.Globalization.CultureInfo.InvariantCulture);
            foreach (var file in docs.Keys) _raw.Remove(file);
            if (SelectedFile is { } active && docs.ContainsKey(active)) ReadRaw(active, force: true);
            OnPropertyChanged(nameof(Name));
            Refresh();
            Report(Loc.T("Einstellungen gespeichert.", "Settings saved."));
        }
        catch (Exception ex) { ReportError(ex); }
    }

    [RelayCommand]
    void ReloadSettings()
    {
        try
        {
            Draft = Copy(Profile);
            MemoryInput = Profile.MemoryMb.ToString(System.Globalization.CultureInfo.InvariantCulture);
            RefreshFields();
            Report(Loc.T("Einstellungen neu geladen.", "Settings reloaded."));
        }
        catch (Exception ex) { ReportError(ex); }
    }

    bool HasRawDraft(string path) => _raw.TryGetValue(path, out var raw) &&
        raw.Original != (SelectedFile == path ? FileText : raw.Text);

    void ReadRaw(string? file, bool force)
    {
        try
        {
            if (file is null) { FileText = ""; return; }
            if (force || !_raw.ContainsKey(file))
            {
                var original = GameConfig.ReadDocument(GameProfiles.LocalPath(Profile.Folder, file));
                _raw[file] = (original, original);
            }
            FileText = _raw[file].Text;
        }
        catch (Exception ex) { FileText = ""; ReportError(ex); }
    }

    [RelayCommand]
    void ReloadRaw()
    {
        ReadRaw(SelectedFile, force: true);
    }

    [RelayCommand]
    void SaveRaw()
    {
        if (!CanEdit || SelectedFile is not { } file || !_raw.TryGetValue(file, out var snapshot)) return;
        try
        {
            EnsureOffline();
            var path = GameProfiles.LocalPath(Profile.Folder, file);
            if (snapshot.Original != GameConfig.ReadDocument(path))
                throw new InvalidOperationException(Loc.T("Diese Datei wurde auf dem Datenträger geändert. Lade sie neu.",
                    "This file changed on disk. Reload it."));
            if (Path.GetExtension(file).Equals(".json", StringComparison.OrdinalIgnoreCase))
                using (System.Text.Json.JsonDocument.Parse(FileText)) { }
            if (Fields.Any(f => f.Field.File == file && f.Value != f.Original))
                throw new InvalidOperationException(Loc.T("Speichere oder lade zuerst die Änderungen im Einstellungsformular neu.",
                    "Save or reload the settings form before editing this file."));
            if (snapshot.Original != FileText)
            {
                GameConfig.WriteAtomic(path, FileText);
                _raw[file] = (FileText, FileText);
            }
            RefreshFields(keepDrafts: true);
            RefreshBackups();
            UpdatePorts();
            Report(Loc.T("Datei gespeichert.", "File saved."));
        }
        catch (Exception ex) { ReportError(ex); }
    }

    (string World, string Storage)? BackupPaths() => GameProfiles.WorldFolder(Profile) is { } world
        ? (world, ProfileBackups.Storage(_managerFolder, Profile, world)) : null;

    (string World, string Storage) RequireBackupPaths() => BackupPaths() ??
        throw new InvalidOperationException(Loc.T("Lege zuerst einen Weltordner fest.", "Set the world folder first."));

    void RefreshBackups()
    {
        BackupEntries.Clear();
        if (BackupPaths() is not { } paths) return;
        foreach (var entry in Backups.List(paths.Storage)) BackupEntries.Add(entry);
        if (BackupEntries.FirstOrDefault() is { } newest && (_automation.LastBackupAt is null || newest.Time > _automation.LastBackupAt))
            _automation.LastBackupAt = newest.Time;
    }

    [RelayCommand]
    Task Backup() => RunAsync(async () =>
    {
        if (_server.Running && IsCustom)
            throw new InvalidOperationException(Loc.T("Stoppe den Server für eine Sicherung.", "Stop the server to create a backup."));
        if (!_server.Running) EnsureOffline();
        var result = await BackupCore("manual");
        Report(result is null ? Loc.T("Der Weltordner enthält keine Spielstände.", "The world folder has no saves.")
            : Path.GetFileName(result));
    });

    [RelayCommand]
    Task Restore() => RunAsync(async () =>
    {
        EnsureOffline();
        if (SelectedBackup is not { } entry) return;
        var (world, storage) = RequireBackupPaths();
        if (!await _dialogs.ConfirmAsync(Loc.T("Spielstand wiederherstellen", "Restore world"),
            Loc.T($"Spielstand durch {entry.Name} ersetzen? Der aktuelle Stand wird vorher gesichert.",
                $"Replace the world with {entry.Name}? The current save is backed up first."),
            Loc.T("Wiederherstellen", "Restore"), Loc.T("Abbrechen", "Cancel"), danger: true)) return;
        await Task.Run(() => ProfileBackups.Restore(world, storage, entry.Path));
        Refresh();
        Report(Loc.T("Spielstand wiederhergestellt.", "World restored."));
    });

    [RelayCommand]
    void OpenBackups()
    {
        try
        {
            var (_, storage) = RequireBackupPaths();
            Directory.CreateDirectory(storage);
            Open(storage);
        }
        catch (Exception ex) { ReportError(ex); }
    }

    // ===================================================================== stop, takeover, automation

    static TimeSpan StopTimeout(ProfileGame game) => game switch
    {
        ProfileGame.Dragonwilds => TimeSpan.FromSeconds(45),
        ProfileGame.Custom => TimeSpan.FromSeconds(45),
        _ => TimeSpan.FromSeconds(90),   // Conan, Soulmask and Minecraft save while shutting down
    };

    async Task StopCore() => await StopServerAsync(manual: true);

    /// <summary>
    /// Stops the server and reports "stopped" only once the real process has exited.
    /// <paramref name="manual"/>: the user asked for it, so the server stays off afterwards.
    /// </summary>
    async Task StopServerAsync(bool manual)
    {
        if (manual)
        {
            _wantRunning = false;
            _crashRestartAt = null;
        }
        if (!_server.Running)
        {
            _server.Poll();
            Stuck = false;
            return;
        }
        var pid = _server.Pid;
        State = ServerState.Stopping;
        if (IsDragonwilds && Profile.WaitForSaveOnStop) await WaitForDragonwildsSaveAsync();
        Report(Loc.T("Server wird gestoppt …", "Stopping the server …"));
        switch (await _server.StopAsync(Profile, StopTimeout(Profile.Game)))
        {
            case ProfileServer.StopOutcome.NotRunning:
            case ProfileServer.StopOutcome.Stopped:
                Stuck = false;
                Append(Loc.T($"Serverprozess (PID {pid}) beendet.", $"Server process (PID {pid}) exited."));
                Report(Loc.T("Server gestoppt.", "Server stopped."));
                break;
            case ProfileServer.StopOutcome.StillRunning:
                MarkStuck(Loc.T($"Der Serverprozess (PID {pid}) hat den Stopp angenommen, läuft aber nach {StopTimeout(Profile.Game).TotalSeconds:F0} Sekunden noch.",
                    $"The server process (PID {pid}) accepted the stop but is still running after {StopTimeout(Profile.Game).TotalSeconds:F0} seconds."));
                break;
            default:
                MarkStuck(Loc.T($"Der Manager konnte dem Serverprozess (PID {pid}) kein Stoppsignal senden. Das passiert bei Servern mit eigenem Konsolenfenster, die nicht dieser Manager gestartet hat.",
                    $"The manager could not send a stop signal to the server process (PID {pid}). This happens with servers that have their own console window and were not started by this manager."));
                break;
        }
    }

    void MarkStuck(string reason)
    {
        Stuck = true;
        var last = _server.LastSaveAt is { } t ? t.ToString("HH:mm:ss") : Loc.T("unbekannt", "unknown");
        StuckText = reason + " " + Loc.T($"Letzte bestätigte Speicherung: {last}.", $"Last confirmed save: {last}.");
        Append(reason);
        Report(Loc.T("Der Server läuft weiter.", "The server is still running."), true);
    }

    async Task WaitForDragonwildsSaveAsync()
    {
        var now = DateTime.Now;
        if (_server.LastSaveAt is { } last && now - last < TimeSpan.FromSeconds(20)) return;
        // A server that just started has nothing new to save.
        if (_server.SaveCount == 0 && _server.StartedAt is { } started && now - started < TimeSpan.FromSeconds(90)) return;
        var minutes = int.TryParse(GameProfiles.Read(Profile, "dom.StateSaveFrequencyMins"), out var m) && m > 0 ? m : 5;
        using var skip = new CancellationTokenSource();
        _skipWait = skip;
        WaitingForSave = true;
        Report(Loc.T($"Dragonwilds speichert beim Beenden nicht. Warte auf die nächste automatische Speicherung (spätestens in {minutes} min) …",
            $"Dragonwilds does not save on shutdown. Waiting for the next autosave (within {minutes} min) …"));
        Append(Loc.T("Warte vor dem Stoppen auf die nächste Speicherung …", "Waiting for the next save before stopping …"));
        bool saved;
        try { saved = await _server.WaitForSaveAsync(TimeSpan.FromMinutes(minutes) + TimeSpan.FromSeconds(30), skip.Token); }
        catch (OperationCanceledException)
        {
            Append(Loc.T("Warten übersprungen. Änderungen seit der letzten Speicherung gehen verloren.",
                "Wait skipped. Changes since the last save are lost."));
            return;
        }
        finally
        {
            WaitingForSave = false;
            _skipWait = null;
        }
        Append(saved ? Loc.T("Welt gespeichert. Server wird gestoppt.", "World saved. Stopping the server.")
            : Loc.T("Keine Speicherung gemeldet. Server wird trotzdem gestoppt.", "No save reported. Stopping the server anyway."));
    }

    [RelayCommand]
    void SkipWait() => _skipWait?.Cancel();

    [RelayCommand]
    Task WaitLonger() => RunAsync(async () =>
    {
        if (!_server.Running) { _server.Poll(); Stuck = false; return; }
        State = ServerState.Stopping;
        Report(Loc.T("Warte weitere 60 Sekunden auf das Ende des Serverprozesses …", "Waiting another 60 seconds for the server process to exit …"));
        if (await _server.WaitForExitAsync(TimeSpan.FromSeconds(60)))
        {
            Stuck = false;
            Report(Loc.T("Server gestoppt.", "Server stopped."));
        }
        else Report(Loc.T("Der Server läuft weiter.", "The server is still running."), true);
    });

    [RelayCommand]
    Task Kill() => RunAsync(async () =>
    {
        if (!_server.Running) { _server.Poll(); Stuck = false; return; }
        var pid = _server.Pid;
        var last = _server.LastSaveAt is { } t ? t.ToString("HH:mm:ss") : Loc.T("unbekannt", "unknown");
        if (!await _dialogs.ConfirmAsync(Loc.T("Server hart beenden", "Force stop server"),
            Loc.T($"Der Serverprozess (PID {pid}) wird sofort beendet, ohne zu speichern. Alles seit der letzten bestätigten Speicherung ({last}) geht verloren.",
                $"The server process (PID {pid}) ends immediately without saving. Everything since the last confirmed save ({last}) is lost."),
            Loc.T("Hart beenden", "Force stop"), Loc.T("Abbrechen", "Cancel"), danger: true)) return;
        _wantRunning = false;
        _crashRestartAt = null;
        var gone = await _server.KillAsync(TimeSpan.FromSeconds(15));
        Stuck = !gone;
        Append(gone ? Loc.T($"Serverprozess (PID {pid}) hart beendet.", $"Server process (PID {pid}) force stopped.")
            : Loc.T($"Serverprozess (PID {pid}) ließ sich nicht beenden.", $"Server process (PID {pid}) could not be ended."));
        Report(gone ? Loc.T("Server hart beendet.", "Server force stopped.")
            : Loc.T("Windows hat das Beenden verweigert. Beende den Prozess im Task-Manager.", "Windows refused to end it. End the process in Task Manager."), !gone);
    });

    /// <summary>Takes over a server of this profile that already runs (manager restarted, crash of the manager).</summary>
    bool TryAdopt()
    {
        if (_server.Running || Profile.InstallPending) return false;
        List<Process> found;
        try { found = ProfileServer.FindRunning(Profile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { return false; }
        if (found.Count == 0) return false;
        var process = found[0];
        foreach (var extra in found.Skip(1)) extra.Dispose();
        try { _server.Adopt(Profile, process); }
        catch (Exception ex)
        {
            process.Dispose();
            ReportError(ex);
            return false;
        }
        _wantRunning = true;
        Stuck = false;
        Running = true;
        State = ServerState.Online;
        RebuildPlayersAfterAdopt();
        Append(Loc.T($"Laufenden Server übernommen (PID {process.Id}).", $"Took over the running server (PID {process.Id})."));
        if (_server.HasOwnWindow)
            Append(Loc.T("Dieser Server wurde außerhalb des Managers mit eigenem Konsolenfenster gestartet. Stoppe ihn einmal und starte ihn hier, dann läuft er ohne Fenster und die Ausgabe erscheint nur im Manager.",
                "This server was started outside the manager with its own console window. Stop it once and start it here; then it runs without a window and its output shows only in the manager."));
        Report(found.Count > 1
            ? Loc.T($"{found.Count} Serverprozesse aus diesem Ordner laufen. Übernommen wurde PID {process.Id}; beende die anderen im Task-Manager.",
                $"{found.Count} server processes from this folder are running. Took over PID {process.Id}; end the others in Task Manager.")
            : Loc.T("Der Server lief schon und wird jetzt von diesem Manager gesteuert.", "The server was already running and is now controlled by this manager."),
            found.Count > 1);
        UpdatePorts();
        return true;
    }

    void OnExited(int code, DateTime now)
    {
        Append(Loc.T($"Serverprozess beendet (Code {code}).", $"Server process exited (code {code})."));
        Stuck = false;
        if (!_wantRunning) return;
        if (Profile.RestartOnCrash && _automation.AllowCrashRestart(now))
        {
            _crashRestartAt = now.AddSeconds(10);
            Report(Loc.T("Der Server wurde unerwartet beendet. Neustart in 10 Sekunden.", "The server exited unexpectedly. Restarting in 10 seconds."), true);
            return;
        }
        _wantRunning = false;
        Report(Profile.RestartOnCrash
            ? Loc.T("Der Server ist dreimal in 15 Minuten abgestürzt. Der automatische Neustart pausiert, bis du ihn startest.",
                "The server crashed three times in 15 minutes. Automatic restart pauses until you start it.")
            : Loc.T("Der Server wurde unerwartet beendet.", "The server exited unexpectedly."), true);
    }

    void RunAutomation(DateTime now, bool saved)
    {
        if (Busy || Stuck || Profile.InstallPending) return;
        if (_crashRestartAt is { } at)
        {
            if (now < at) return;
            _crashRestartAt = null;
            if (_wantRunning && !_server.Running)
            {
                Append(Loc.T("Neustart nach Absturz …", "Restarting after a crash …"));
                _ = RunAsync(() => StartCore(automatic: true));
            }
            return;
        }
        if (!_server.Running) return;
        switch (_automation.RestartTick(Profile, now, true, _server.StartedAt))
        {
            case DailyRestart.Action.Warn:
                Append(Loc.T("Täglicher Neustart in 5 Minuten.", "Daily restart in 5 minutes."));
                if (IsMinecraft) TrySend("say Server restart in 5 minutes.");
                break;
            case DailyRestart.Action.Restart:
                _ = RunAsync(DailyRestartAsync);
                return;
            case DailyRestart.Action.SkipYoung:
                Append(Loc.T("Täglicher Neustart übersprungen: Der Server läuft erst seit wenigen Minuten.",
                    "Daily restart skipped: the server started only minutes ago."));
                break;
        }
        if (!_automation.BackupDue(Profile, now, true, _server.StartedAt))
        {
            _backupDueSince = null;
            return;
        }
        if (IsDragonwilds && !saved)
        {
            // Back up right after the game's own save, so the copy is complete. Give up waiting after one save interval.
            _backupDueSince ??= now;
            var minutes = int.TryParse(GameProfiles.Read(Profile, "dom.StateSaveFrequencyMins"), out var m) && m > 0 ? m : 5;
            if (now - _backupDueSince < TimeSpan.FromMinutes(minutes + 1)) return;
        }
        _backupDueSince = null;
        _ = RunAsync(AutoBackupAsync);
    }

    void TrySend(string command)
    {
        try { _server.SendCommand(command); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
    }

    async Task DailyRestartAsync()
    {
        Append(Loc.T("Täglicher Neustart …", "Daily restart …"));
        await StopServerAsync(manual: false);
        if (Stuck || _server.Running) return;
        await StartCore(automatic: true);
        Report(Loc.T("Täglicher Neustart abgeschlossen.", "Daily restart finished."));
    }

    async Task AutoBackupAsync()
    {
        try
        {
            if (IsCustom && _server.Running)
            {
                Append(Loc.T("Automatische Sicherung: Server wird kurz gestoppt.", "Automatic backup: stopping the server briefly."));
                await StopServerAsync(manual: false);
                if (Stuck || _server.Running) return;
                try { await BackupCore("auto"); }
                finally { await StartCore(automatic: true); }
            }
            else await BackupCore("auto");
        }
        catch
        {
            // Try again in five minutes instead of every second.
            _automation.LastBackupAt = DateTime.Now - ProfileAutomation.BackupInterval(Profile) + TimeSpan.FromMinutes(5);
            throw;
        }
    }

    /// <summary>One backup, with the method this game supports while it runs. Never overlaps a stop or start (Busy gate).</summary>
    async Task<string?> BackupCore(string reason)
    {
        var (world, storage) = RequireBackupPaths();
        string? result;
        if (!_server.Running)
            result = await Task.Run(() => ProfileBackups.Create(world, storage, reason));
        else if (IsMinecraft)
        {
            _server.SendCommand("save-off");
            try
            {
                _server.SendCommand("save-all flush");
                if (!await _server.WaitForSaveAsync(TimeSpan.FromSeconds(60)))
                    Append(Loc.T("Minecraft hat das Speichern nicht bestätigt. Gesichert wird der Stand auf der Festplatte.",
                        "Minecraft did not confirm the save. Backing up what is on disk."));
                result = await Task.Run(() => ProfileBackups.CreateLive(world, storage, reason));
            }
            finally { if (_server.Running) TrySend("save-on"); }
        }
        else if (IsCustom)
            throw new InvalidOperationException(Loc.T("Stoppe den Server für eine Sicherung.", "Stop the server to create a backup."));
        else
        {
            if (Profile.Game == ProfileGame.Soulmask)
            {
                try { await _server.SaveWorldAsync(Profile); }
                catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or OperationCanceledException)
                {
                    Append(Loc.T("saveworld nicht erreichbar. Gesichert wird der letzte Stand der Datenbank.",
                        "saveworld unreachable. Backing up the database as it is."));
                }
            }
            result = await Task.Run(() => ProfileBackups.CreateLive(world, storage, reason));
        }
        _automation.LastBackupAt = DateTime.Now;
        if (reason == "auto")
        {
            var removed = await Task.Run(() => ProfileBackups.PruneAutomatic(storage, Profile.BackupKeep, Profile.BackupKeepDays));
            Append(result is null ? Loc.T("Automatische Sicherung: keine Spielstände gefunden.", "Automatic backup: no saves found.")
                : Loc.T($"Automatische Sicherung erstellt: {Path.GetFileName(result)}", $"Automatic backup created: {Path.GetFileName(result)}"));
        }
        RefreshBackups();
        return result;
    }

    void UpdateAutomationText()
    {
        var parts = new List<string>();
        if (_automation.NextRestart(Profile, DateTime.Now) is { } restart)
            parts.Add(Loc.T($"Neustart {restart:HH:mm}", $"restart {restart:HH:mm}"));
        if (Profile.AutoBackup)
            parts.Add(Running && _automation.NextBackup(Profile, _server.StartedAt) is { } next
                ? Loc.T($"Sicherung {next:HH:mm}", $"backup {next:HH:mm}")
                : Loc.T($"Sicherung alle {Profile.BackupIntervalMinutes} min", $"backup every {Profile.BackupIntervalMinutes} min"));
        if (Profile.RestartOnCrash) parts.Add(Loc.T("Absturz-Neustart", "crash restart"));
        var text = parts.Count == 0 ? Loc.T("Keine Automatik", "No automation") : string.Join(" · ", parts);
        if (AutomationText != text) AutomationText = text;
    }

    void ValidateAutomation(GameProfile p)
    {
        if (p.DailyRestart && ProfileAutomation.ValidateTime(p.DailyRestartTime) is null)
            throw new ArgumentException(Loc.T("Uhrzeit für den Neustart: HH:MM, zum Beispiel 05:00.", "Restart time: HH:MM, for example 05:00."));
        if (p.BackupIntervalMinutes is < 5 or > 1440) throw new ArgumentException(Loc.T("Sicherungsabstand: 5–1440 Minuten.", "Backup interval: 5–1440 minutes."));
        if (p.BackupKeep is < 1 or > 500) throw new ArgumentException(Loc.T("Anzahl Sicherungen: 1–500.", "Backups to keep: 1–500."));
        if (p.BackupKeepDays is < 0 or > 3650) throw new ArgumentException(Loc.T("Höchstalter: 0–3650 Tage.", "Maximum age: 0–3650 days."));
        if (p.AutoBackup && GameProfiles.WorldFolder(p) is null)
            throw new ArgumentException(Loc.T("Für automatische Sicherungen braucht das Profil einen Weltordner.", "Automatic backups need a world folder."));
    }

    static void CopyAutomation(GameProfile from, GameProfile to)
    {
        to.DailyRestart = from.DailyRestart;
        to.DailyRestartTime = ProfileAutomation.ValidateTime(from.DailyRestartTime) ?? from.DailyRestartTime;
        to.RestartOnCrash = from.RestartOnCrash;
        to.AutoBackup = from.AutoBackup;
        to.BackupIntervalMinutes = from.BackupIntervalMinutes;
        to.BackupKeep = from.BackupKeep;
        to.BackupKeepDays = from.BackupKeepDays;
        to.WaitForSaveOnStop = from.WaitForSaveOnStop;
    }

    bool OnlyAutomationChanged()
    {
        var other = Copy(Draft);
        CopyAutomation(Profile, other);
        return other with { Startup = Profile.Startup } == Profile &&
            Draft.Startup.Count == Profile.Startup.Count && Draft.Startup.All(kv => Profile.Startup.TryGetValue(kv.Key, out var v) && v == kv.Value) &&
            !Fields.Any(f => f.Changed) &&
            (!IsMinecraft || Draft.UseJavaArgsFile || MemoryInput == Profile.MemoryMb.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    void SaveAutomationOnly()
    {
        var updated = Copy(Profile);
        CopyAutomation(Draft, updated);
        _commit(updated);
        Profile = updated;
        Draft = Copy(Profile);
        UpdateAutomationText();
        Report(Loc.T("Automatik gespeichert. Sie gilt sofort.", "Automation saved. It applies right away."));
    }

    // ===================================================================== Dragonwilds worlds

    string? DragonwildsSaveFolder => IsDragonwilds ? GameProfiles.WorldFolder(Profile) : null;

    void RefreshWorlds()
    {
        Worlds.Clear();
        if (DragonwildsSaveFolder is not { } folder) return;
        var active = Fields.FirstOrDefault(f => f.Field.Key == "DefaultWorldName")?.Original ?? "";
        foreach (var info in DragonwildsSaves.List(folder))
            Worlds.Add(new WorldItem(info, string.Equals(info.Slot, active, StringComparison.OrdinalIgnoreCase)));
        OnPropertyChanged(nameof(HasWorlds));
    }

    public bool HasWorlds => Worlds.Count > 0;

    /// <summary>Where the game client keeps its own worlds (for the import dialog).</summary>
    public static string ClientSaveFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RSDragonwilds", "Saved", "SaveGames");

    [RelayCommand]
    void ActivateWorld(WorldItem? world)
    {
        if (world is null || !CanEdit) return;
        if (Fields.FirstOrDefault(f => f.Field.Key == "DefaultWorldName") is not { } field) return;
        field.Value = world.Name;
        SaveSettings();
        if (!Error) Report(Loc.T($"Aktive Welt: {world.Name}. Der Server lädt sie beim nächsten Start.",
            $"Active world: {world.Name}. The server loads it on the next start."));
    }

    public Task ImportWorld(string source) => RunAsync(async () =>
    {
        EnsureOffline();
        if (DragonwildsSaveFolder is not { } folder) return;
        var slot = Path.GetFileNameWithoutExtension(source);
        var target = Path.Combine(folder, slot + ".sav");
        var overwrite = false;
        if (File.Exists(target) && !string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
        {
            if (!await _dialogs.ConfirmAsync(Loc.T("Welt ersetzen", "Replace world"),
                Loc.T($"Auf dem Server gibt es schon eine Welt „{slot}“. Ersetzen? Vorher wird eine Sicherung erstellt.",
                    $"The server already has a world named “{slot}”. Replace it? A backup is created first."),
                Loc.T("Ersetzen", "Replace"), Loc.T("Abbrechen", "Cancel"), danger: true)) return;
            overwrite = true;
        }
        if (BackupPaths() is { } paths && Directory.Exists(paths.World))
            await Task.Run(() => ProfileBackups.Create(paths.World, paths.Storage, "preimport"));
        await Task.Run(() => DragonwildsSaves.Import(source, folder, overwrite));
        RefreshBackups();
        RefreshWorlds();
        Report(Loc.T($"Welt „{slot}“ importiert. Mit „Aktivieren“ lädt der Server sie beim nächsten Start.",
            $"World “{slot}” imported. Use “Activate” to load it on the next start."));
    });

    [RelayCommand]
    void Send(string? command)
    {
        if (!Running || !IsMinecraft || string.IsNullOrWhiteSpace(command)) return;
        try { _server.SendCommand(command.Trim()); }
        catch (Exception ex) { ReportError(ex); }
    }

    public void Dispose() => _server.Dispose();
}
