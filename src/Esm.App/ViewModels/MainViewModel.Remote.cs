using System.Collections.ObjectModel;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Esm.App.Services;
using Esm.Core;
using Esm.Core.Remote;

namespace Esm.App.ViewModels;

/// <summary>
/// Remote access in the home network. On the server PC ("host") the manager lets other PCs in;
/// on another PC ("client") the same window controls the server PC's manager.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>This PC only controls the manager on the server PC.</summary>
    public bool IsClient { get; }
    public bool IsLocal => !IsClient;

    readonly ServerController? _localServer;
    readonly RemoteServerProxy? _proxy;
    readonly ManagerSettings? _clientCfg;

    /// <summary>The app restarts itself (used when switching between "server PC" and "remote" mode).</summary>
    public event Action? RestartRequested;
    internal Func<Task<bool>>? BeforeClientMode { get; set; }

    static bool IsRemoteFailure(Exception e) =>
        e is IOException or TimeoutException or RemoteRequestException or SocketException or ObjectDisposedException or InvalidOperationException;

    static string RemoteFailureText(Exception e) => e switch
    {
        RemoteRequestException r => r.Message,
        TimeoutException => Loc.T("Der Server-PC antwortet nicht.", "The server PC does not answer."),
        _ => Loc.T("Keine Verbindung zum Server-PC.", "Not connected to the server PC."),
    };

    /// <summary>Runs a command; on a remote PC connection problems become a log line instead of an error.</summary>
    async Task RemoteSafeAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception e) when (IsClient && IsRemoteFailure(e))
        {
            AddConsole(LogKind.Error, RemoteFailureText(e));
        }
    }

    Task<JsonNode?> RequestAsync(string op, JsonObject? args = null) =>
        _peer is { IsClosed: false } p ? p.RequestAsync(op, args) : throw new IOException("not connected");

    /// <summary>
    /// Settings without the keys that belong to one PC (paths, language, access keys).
    /// For "start &amp; stop" access the group passwords are masked: such a PC never learns them.
    /// </summary>
    JsonObject SettingsForWire(bool full = true)
    {
        var j = S.ToJson();
        foreach (var k in ManagerSettings.MachineKeys) j.Remove(k);
        if (!full && j["UserGroups"] is JsonArray groups)
            foreach (var g in groups.OfType<JsonObject>())
                if (g["password"] is JsonValue pw && pw.TryGetValue<string>(out var text) && text.Length > 0)
                    g["password"] = "••••••••";
        return j;
    }

    static bool IsFull(RpcPeer p) => p.Access?.Role == RemoteRole.Full;

    // ===================================================================== host: this PC runs the server

    RemoteHost? _host;
    string _lastStateSent = "";

    [ObservableProperty] private string _remoteHostStatus = "";
    [ObservableProperty] private bool _remoteHostError;
    [ObservableProperty] private string _remoteClientsText = "";
    [ObservableProperty] private int _remoteClientCount;
    [ObservableProperty] private bool? _remoteFirewallOk;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(RemoteKeyShown))] private bool _showRemoteKey;

    public bool RemoteEnabled
    {
        get => S.RemoteEnabled;
        set
        {
            if (!Set(S.RemoteEnabled, value, v => S.RemoteEnabled = v, server: false)) return;
            ApplyRemoteHostSetting(quiet: false);
            OnPropertyChanged(nameof(ShowInternetRows));
        }
    }

    public string RemoteKeyShown => ShowRemoteKey ? AccessKey.Format(S.RemoteKey) : "••••-••••-••••-••••";

    public string OwnLanAddresses
    {
        get
        {
            var ips = Lan.OwnAddresses();
            return (ips.Count > 0 ? string.Join(" · ", ips) + "  ·  " : "") + Environment.MachineName;
        }
    }

    /// <summary>Starts or stops the listener to match the setting.</summary>
    void ApplyRemoteHostSetting(bool quiet)
    {
        StopRemoteHost();
        if (IsClient) return;
        if (!S.RemoteEnabled)
        {
            RemoteHostStatus = Loc.T("Aus. Andere PCs können diesen Manager nicht steuern.", "Off. Other PCs cannot control this manager.");
            RemoteHostError = false;
            UpdateRemoteClients();
            return;
        }
        if (!AccessKey.IsValid(S.RemoteKey))
        {
            S.RemoteKey = AccessKey.Generate();
            MarkDirty(server: false);
            OnPropertyChanged(nameof(RemoteKeyShown));
        }
        var bind = IPAddress.TryParse(S.RemoteBind, out var b) ? b : IPAddress.Any;
        var host = new RemoteHost(AllAccess(), bind, S.RemotePort, a => _ui.InvokeAsync(a).Task, HostSnapshot, HostHandleAsync)
        {
            AllowInternet = S.RemoteInternet,
        };
        host.Notice += (kind, de, en) => _ui.BeginInvoke(() => AddConsole(kind, Loc.T(de, en)));
        host.ClientsChanged += () => _ui.BeginInvoke(UpdateRemoteClients);
        try
        {
            host.Start();
            _host = host;
            RemoteHostError = false;
            UpdateDiscoveryReply();
            if (!quiet)
                AddConsole(LogKind.System, Loc.T($"Fernzugriff an: andere PCs im Heimnetz können sich mit dem Zugangsschlüssel verbinden (Port {S.RemotePort}).",
                                                 $"Remote access on: other PCs in the home network can connect with the access key (port {S.RemotePort})."));
        }
        catch (SocketException e)
        {
            host.Dispose();
            RemoteHostError = true;
            AddConsole(LogKind.Warning, Loc.T($"Fernzugriff konnte Port {S.RemotePort} nicht öffnen: ", $"Remote access could not open port {S.RemotePort}: ") + e.Message);
        }
        UpdateRemoteClients();
        _ = RefreshRemoteFirewallAsync();
    }

    /// <summary>The main key (full access) plus one key per person.</summary>
    List<RemoteAccess> AllAccess() =>
        [new RemoteAccess(RemoteAccess.OwnerId, Loc.T("Hauptschlüssel", "Main key"), S.RemoteKey, RemoteRole.Full), .. S.RemoteAccess];

    void StopRemoteHost()
    {
        _host?.Dispose();
        _host = null;
        _lastStateSent = "";
    }

    void UpdateRemoteClients()
    {
        var clients = _host?.Clients ?? [];
        RemoteClientCount = clients.Count;
        RemoteClientsText = clients.Count == 0
            ? Loc.T("Gerade ist kein anderer PC verbunden.", "No other PC is connected right now.")
            : string.Join("\n", clients.Select(c =>
                $"{c.Name} · {c.Address}{(c.FromInternet ? " (Internet)" : "")} · {Loc.T("Zugang", "access")} „{c.Access?.Name}“ · {Loc.T("seit", "since")} {c.ConnectedAt:HH:mm}"));
        if (_host is not null)
            RemoteHostStatus = clients.Count == 0
                ? Loc.T("Bereit. Wartet auf andere PCs im Heimnetz.", "Ready. Waiting for other PCs in the home network.")
                : Loc.T($"Bereit. {clients.Count} PC verbunden.", $"Ready. {clients.Count} PC connected.");
        else if (S.RemoteEnabled && RemoteHostError)
            RemoteHostStatus = Loc.T($"Port {S.RemotePort} ist belegt – läuft der Manager zweimal?", $"Port {S.RemotePort} is in use – is the manager running twice?");
        OnPropertyChanged(nameof(RemoteBadgeText));
        OnPropertyChanged(nameof(RemoteBadgeVisible));
        OnPropertyChanged(nameof(RemoteBadgeLive));
    }

    void UpdateDiscoveryReply()
    {
        if (_host is null) return;
        _host.DiscoveryReply = new JsonObject
        {
            ["app"] = "ESM",
            ["v"] = 1,
            ["name"] = S.FinalServerName,
            ["machine"] = Environment.MachineName,
            ["port"] = S.RemotePort,
            ["version"] = AppVersion,
        }.ToJsonString();
    }

    async Task RefreshRemoteFirewallAsync()
    {
        if (IsClient || !S.RemoteEnabled) return;
        var port = S.RemotePort;
        RemoteFirewallOk = await Task.Run(() => Firewall.RemoteRuleExists(port));
        InternetFirewallOk = await Task.Run(() => Firewall.InternetRuleExists(port));
    }

    // ---- internet

    [ObservableProperty] private bool? _internetFirewallOk;

    public bool RemoteInternet
    {
        get => S.RemoteInternet;
        set
        {
            if (!Set(S.RemoteInternet, value, v => S.RemoteInternet = v, server: false)) return;
            if (_host is not null) _host.AllowInternet = value;
            OnPropertyChanged(nameof(RemoteInternetAddress));
            OnPropertyChanged(nameof(ShowInternetRows));
            AddConsole(LogKind.System, value
                ? Loc.T($"Fernzugriff übers Internet an. Im Router muss TCP {S.RemotePort} an diesen PC weitergeleitet sein.",
                        $"Remote access over the internet on. The router must forward TCP {S.RemotePort} to this PC.")
                : Loc.T("Fernzugriff übers Internet aus. Nur noch PCs im Heimnetz können sich verbinden.",
                        "Remote access over the internet off. Only PCs in the home network can connect now."));
            _ = RefreshRemoteFirewallAsync();
        }
    }

    public bool ShowInternetRows => S.RemoteEnabled && S.RemoteInternet;

    /// <summary>What people outside type: public IP (or DynDNS name) and the remote port.</summary>
    public string RemoteInternetAddress => S.PublicIP.Trim() is { Length: > 0 } ip
        ? $"{ip}:{S.RemotePort}"
        : Loc.T($"<öffentliche IP oder DynDNS-Name>:{S.RemotePort}", $"<public IP or DynDNS name>:{S.RemotePort}");

    [RelayCommand]
    private async Task AddInternetFirewallRuleAsync()
    {
        if (IsClient) return;
        if (!Firewall.AddInternetRule(S.RemotePort, ExePath))
        {
            AddConsole(LogKind.Warning, Loc.T("Firewall-Freigabe fürs Internet abgebrochen.", "Firewall rule for the internet cancelled."));
            return;
        }
        await Task.Delay(1500);
        await RefreshRemoteFirewallAsync();
        AddConsole(InternetFirewallOk == true ? LogKind.System : LogKind.Warning,
            InternetFirewallOk == true
                ? Loc.T($"Firewall-Regel fürs Internet angelegt (TCP {S.RemotePort}).", $"Firewall rule for the internet created (TCP {S.RemotePort}).")
                : Loc.T("Firewall-Regel nicht gefunden – wurde die Abfrage bestätigt?", "Firewall rule not found – was the prompt confirmed?"));
    }

    // ---- one key per person

    public ObservableCollection<AccessItem> RemoteAccessItems { get; } = [];

    void LoadAccessItems()
    {
        RemoteAccessItems.Clear();
        foreach (var a in S.RemoteAccess) RemoteAccessItems.Add(NewAccessItem(a));
    }

    AccessItem NewAccessItem(RemoteAccess a) => new(a, OnAccessItemsChanged, i => _ = RemoveAccessAsync(i), CopyKeyText);

    void OnAccessItemsChanged()
    {
        S.RemoteAccess = RemoteAccessItems.Select(i => i.ToAccess()).ToList();
        MarkDirty(server: false);
        _host?.SetAccess(AllAccess());
    }

    [RelayCommand]
    private void AddRemoteAccess()
    {
        var n = RemoteAccessItems.Count + 1;
        var item = NewAccessItem(new RemoteAccess(RemoteAccess.NewId(), Loc.T($"Person {n}", $"Person {n}"), AccessKey.Generate(), RemoteRole.Operator));
        item.ShowKey = true;
        RemoteAccessItems.Add(item);
        OnAccessItemsChanged();
        AddConsole(LogKind.System, Loc.T($"Neuer Zugang „{item.Name}“ (nur Starten & Stoppen) angelegt.", $"New access “{item.Name}” (start & stop only) created."));
    }

    async Task RemoveAccessAsync(AccessItem item)
    {
        if (Dialogs is not null && !await Dialogs.ConfirmAsync(Loc.T("Zugang entfernen", "Remove access"),
                Loc.T($"Zugang „{item.Name}“ entfernen? Wer diesen Schlüssel benutzt, wird sofort getrennt und kommt nicht mehr hinein.",
                      $"Remove access “{item.Name}”? Whoever uses this key is disconnected right away and cannot get back in."),
                Loc.T("Entfernen", "Remove"), Loc.T("Abbrechen", "Cancel"), danger: true))
            return;
        RemoteAccessItems.Remove(item);
        OnAccessItemsChanged();
        AddConsole(LogKind.System, Loc.T($"Zugang „{item.Name}“ entfernt.", $"Access “{item.Name}” removed."));
    }

    void CopyKeyText(string key)
    {
        try
        {
            System.Windows.Clipboard.SetText(AccessKey.Format(key));
            ShowSaved(Loc.T("Zugangsschlüssel kopiert", "Access key copied"), SaveKind.Manual);
        }
        catch (Exception e) { ShowSaved(e.Message, SaveKind.Error); }
    }

    [RelayCommand]
    private async Task AddRemoteFirewallRuleAsync()
    {
        if (IsClient) return;
        if (!Firewall.AddRemoteRule(S.RemotePort, ExePath))
        {
            AddConsole(LogKind.Warning, Loc.T("Firewall-Freigabe für den Fernzugriff abgebrochen.", "Firewall rule for remote access cancelled."));
            return;
        }
        await Task.Delay(1500);
        await RefreshRemoteFirewallAsync();
        AddConsole(RemoteFirewallOk == true ? LogKind.System : LogKind.Warning,
            RemoteFirewallOk == true
                ? Loc.T($"Firewall-Regel für den Fernzugriff angelegt (TCP/UDP {S.RemotePort}, nur lokales Netz).", $"Firewall rule for remote access created (TCP/UDP {S.RemotePort}, local network only).")
                : Loc.T("Firewall-Regel nicht gefunden – wurde die Abfrage bestätigt?", "Firewall rule not found – was the prompt confirmed?"));
    }

    [RelayCommand]
    private void ToggleRemoteKey() => ShowRemoteKey = !ShowRemoteKey;

    [RelayCommand]
    private void CopyRemoteKey() => CopyKeyText(S.RemoteKey);

    [RelayCommand]
    private async Task NewRemoteKeyAsync()
    {
        if (Dialogs is not null && !await Dialogs.ConfirmAsync(Loc.T("Neuer Zugangsschlüssel", "New access key"),
                Loc.T("Einen neuen Schlüssel erzeugen? Verbundene PCs werden getrennt und brauchen danach den neuen Schlüssel.",
                      "Create a new key? Connected PCs are disconnected and need the new key afterwards."),
                Loc.T("Neu erzeugen", "Create"), Loc.T("Abbrechen", "Cancel"), danger: true))
            return;
        S.RemoteKey = AccessKey.Generate();
        ShowRemoteKey = true;
        OnPropertyChanged(nameof(RemoteKeyShown));
        SaveNow(manual: false);
        AddConsole(LogKind.System, Loc.T("Neuer Hauptschlüssel für den Fernzugriff erzeugt.", "Created a new main key for remote access."));
        _host?.SetAccess(AllAccess());
    }

    // ---- what goes to the connected PCs (all on the UI thread)

    JsonObject HostSnapshot(RpcPeer peer)
    {
        var full = IsFull(peer);
        var o = Wire.State(State, Server.StartedAt, _lastBackup, PendingServerChanges);
        o["settings"] = SettingsForWire(full);
        o["console"] = LogLines(Console.Skip(Math.Max(0, Console.Count - 400)));
        o["info"] = HostInfo();
        o["res"] = ResJson(IsRunning ? _lastRes : null);
        o["backups"] = full ? Wire.Backups(Backups.List(S.BackupDir)) : new JsonArray();
        o["players"] = Wire.Players(Players.Select(p => new OnlinePlayer(p.Name, p.Since)));
        o["profiles"] = RemoteProfiles();
        return o;
    }

    /// <summary>The other servers of this manager (Dragonwilds, Minecraft, …); set by the main window, which owns them.</summary>
    public Func<IReadOnlyList<ProfileViewModel>>? ProfileSource { get; set; }

    JsonArray RemoteProfiles() =>
        new((ProfileSource?.Invoke() ?? []).Select(p => (JsonNode?)p.RemoteSummary()).ToArray());

    ProfileViewModel FindProfile(JsonObject? a)
    {
        var id = Wire.Str(a?["id"]);
        return (ProfileSource?.Invoke() ?? []).FirstOrDefault(p => p.RemoteId == id)
            ?? throw new InvalidOperationException(Loc.T("Diesen Server gibt es auf dem Server-PC nicht (mehr).", "This server does not exist on the server PC (any more)."));
    }

    async Task<JsonNode?> HandleProfileRequestAsync(RpcPeer peer, string op, JsonObject? a)
    {
        if (op == "p.list") return RemoteProfiles();
        var profile = FindProfile(a);
        return op switch
        {
            "p.get" => profile.RemoteSummary(),
            "p.log" => profile.RemoteLog((int)(Wire.Num(a?["lines"]) ?? 250)),
            "p.fields" => profile.RemoteFields(withSecrets: IsFull(peer)),
            "p.save" => profile.RemoteSave(a ?? [], peer.Name),
            "p.mods" => profile.RemoteMods(),
            _ => await profile.RemoteCommandAsync(op, a, peer.Name),
        };
    }

    static JsonObject LogLines(IEnumerable<ConsoleLine> lines) => new()
    {
        ["lines"] = new JsonArray(lines.Select(l => (JsonNode?)new JsonObject { ["t"] = Wire.Time(l.Time), ["k"] = l.Kind.ToString(), ["x"] = l.Text }).ToArray()),
    };

    JsonObject HostInfo() => new()
    {
        ["setup"] = IsSetupComplete,
        ["firewall"] = FirewallRuleExists,
        ["machine"] = Environment.MachineName,
        ["version"] = AppVersion,
    };

    ResView? _lastRes;

    static JsonObject? ResJson(ResView? r) => r is null ? null : new JsonObject
    {
        ["cpu"] = r.Cpu,
        ["ram"] = r.Ram,
        ["peakCpu"] = r.PeakCpu,
        ["peakRam"] = r.PeakRam,
        ["total"] = r.Total,
        ["cores"] = r.Cores,
    };

    static ResView? ParseRes(JsonNode? n) => n is JsonObject o
        ? new ResView(Wire.Num(o["cpu"]), (long)(Wire.Num(o["ram"]) ?? 0), Wire.Num(o["peakCpu"]) ?? 0, (long)(Wire.Num(o["peakRam"]) ?? 0),
                      (long)(Wire.Num(o["total"]) ?? 0), (int)(Wire.Num(o["cores"]) ?? 1))
        : null;

    bool HostHasClients => _host?.HasClients == true;

    void HostSendState()
    {
        if (!HostHasClients) return;
        var st = Wire.State(State, Server.StartedAt, _lastBackup, PendingServerChanges);
        var json = st.ToJsonString();
        if (json == _lastStateSent) return;
        _lastStateSent = json;
        _host!.Broadcast("state", st);
    }

    void HostSendLog(IReadOnlyCollection<ConsoleLine> lines)
    {
        if (lines.Count > 0 && HostHasClients) _host!.Broadcast("log", LogLines(lines));
    }

    void HostSendRes(ResView? r)
    {
        _lastRes = r;
        if (HostHasClients) _host!.Broadcast("res", ResJson(r) ?? new JsonObject());
    }

    void HostSendBackups(List<Backups.Entry> list)
    {
        if (HostHasClients) _host!.Broadcast("backups", new JsonObject { ["list"] = Wire.Backups(list) }, to: IsFull);
    }

    void HostSendInfo()
    {
        if (HostHasClients) _host!.Broadcast("info", HostInfo());
    }

    void HostSendSettings(RpcPeer? except)
    {
        if (!HostHasClients) return;
        _host!.Broadcast("settings", new JsonObject { ["s"] = SettingsForWire(full: true) }, except, IsFull);
        _host.Broadcast("settings", new JsonObject { ["s"] = SettingsForWire(full: false) }, except, p => !IsFull(p));
    }

    // ---- requests from the connected PCs

    Task<JsonNode?> HostHandleAsync(RpcPeer peer, string op, JsonObject? a) =>
        _ui.InvokeAsync(() => HostHandleOnUiAsync(peer, op, a)).Task.Unwrap();

    async Task<JsonNode?> HostHandleOnUiAsync(RpcPeer peer, string op, JsonObject? a)
    {
        switch (op)
        {
            case "ping":
                return "pong";
            case "settings.save":
                ApplyRemoteSettings(a?["s"] as JsonObject ?? throw new ArgumentException("settings missing"), peer);
                return Wire.Time(DateTime.Now);
            case "start":
                if (!IsSetupComplete)
                    throw new InvalidOperationException(Loc.T("Der Server ist auf dem Server-PC noch nicht eingerichtet.", "The server is not set up on the server PC yet."));
                FlushSave();
                AddConsole(LogKind.System, Loc.T($"Start angefordert von {peer.Name}.", $"Start requested by {peer.Name}."));
                return await Server.StartAsync(unattended: false, new PeerPrompts(peer));
            case "stop":
                AddConsole(LogKind.System, Loc.T($"Stopp angefordert von {peer.Name}.", $"Stop requested by {peer.Name}."));
                await Server.StopAsync();
                return true;
            case "restart":
                FlushSave();
                AddConsole(LogKind.System, Loc.T($"Neustart angefordert von {peer.Name}.", $"Restart requested by {peer.Name}."));
                await Server.RestartAsync();
                return true;
            case "backup.now":
                return await Server.BackupNowAsync("manual");
            case "backup.list":
                return Wire.Backups(Backups.List(S.BackupDir));
            case "backup.restore":
            {
                var path = CheckBackupPath(a);
                var ok = await Server.RestoreAsync(path);
                RefreshBackups();
                UpdateInfoTexts();
                return ok;
            }
            case "backup.delete":
            {
                var path = CheckBackupPath(a);
                File.Delete(path);
                AddConsole(LogKind.Backup, Loc.T($"Backup gelöscht ({peer.Name}): {Path.GetFileName(path)}", $"Backup deleted ({peer.Name}): {Path.GetFileName(path)}"));
                RefreshBackups();
                UpdateInfoTexts();
                return true;
            }
            case "players":
                return Wire.Players(await Server.QueryPlayersAsync());
            case "json.load":
            {
                var (text, status) = BuildJsonPreview();
                return new JsonObject { ["text"] = text, ["status"] = status };
            }
            case "json.save":
            {
                var (ok, status) = SaveJsonText(Wire.Str(a?["text"]));
                if (ok) JsonText = "";
                return new JsonObject { ["ok"] = ok, ["status"] = status };
            }
            default:
                if (op.StartsWith("p.", StringComparison.Ordinal)) return await HandleProfileRequestAsync(peer, op, a);
                throw new InvalidOperationException($"unknown request {op}");
        }
    }

    /// <summary>Only files that are listed backups of this server may be restored or deleted remotely.</summary>
    string CheckBackupPath(JsonObject? a)
    {
        var p = Wire.Str(a?["p"]);
        if (!Backups.Contains(S.BackupDir, p))
            throw new InvalidOperationException(Loc.T("Dieses Backup gibt es nicht (mehr).", "This backup does not exist (any more)."));
        return Path.GetFullPath(p);
    }

    /// <summary>Settings sent by another PC: everything except the keys that belong to this PC.</summary>
    void ApplyRemoteSettings(JsonObject incoming, RpcPeer from)
    {
        var mine = S.ToJson();
        foreach (var k in ManagerSettings.MachineKeys)
        {
            incoming.Remove(k);
            if (mine[k] is { } v) incoming[k] = v.DeepClone();
        }
        var before = ServerConfig.Build(S, null).ToJsonString();
        _saveTimer.Stop();
        S = ManagerSettings.FromJson(incoming);
        ReloadFromSettings();
        UpdateSetupState();
        if (IsRunning && ServerConfig.Build(S, null).ToJsonString() != before) PendingServerChanges = true;
        try
        {
            S.Save(ConfigPath);
            IsDirty = false;
            ShowSaved(Loc.T($"Gespeichert von {from.Name}", $"Saved by {from.Name}") + $" · {DateTime.Now:HH:mm:ss}", SaveKind.Auto);
        }
        catch (Exception e)
        {
            ShowSaved(Loc.T("Speichern fehlgeschlagen: ", "Saving failed: ") + e.Message, SaveKind.Error);
            throw;
        }
        UpdateInfoTexts();
        UpdateDiscoveryReply();
        HostSendSettings(except: from);
        HostSendState();
    }

    /// <summary>The start questions of the server PC, asked on the PC that pressed Start.</summary>
    sealed class PeerPrompts(RpcPeer peer) : IStartPrompts
    {
        public Task<bool> ConfirmStopForeignAsync(IReadOnlyList<int> pids) =>
            AskAsync(new JsonObject { ["kind"] = "foreign", ["pids"] = new JsonArray(pids.Select(p => (JsonNode?)p).ToArray()) });

        public Task<bool> ConfirmNoAdminPasswordAsync() => AskAsync(new JsonObject { ["kind"] = "noAdmin" });

        async Task<bool> AskAsync(JsonObject a)
        {
            try { return Wire.Bool(await peer.RequestAsync("prompt", a, TimeSpan.FromMinutes(5))) ?? false; }
            catch (Exception e) when (e is IOException or TimeoutException or RemoteRequestException) { return false; }
        }
    }

    // ===================================================================== client: this PC controls the server PC

    RpcPeer? _peer;
    RemoteRole _remoteRole = RemoteRole.Full;
    string _remoteAccessName = "";
    ResView? _remoteRes;
    bool? _remoteSetup;
    CancellationTokenSource? _connectCts;
    bool _wasConnected;
    Task? _pushTask;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowConnectPanel), nameof(RemoteBadgeText), nameof(RemoteBadgeDetail), nameof(RemoteBadgeLive), nameof(RemoteConnectionText))]
    private bool _remoteConnected;

    [ObservableProperty] private bool _remoteConnecting;
    [ObservableProperty] private string _remoteStatus = "";
    [ObservableProperty] private bool _remoteStatusIsError;
    [ObservableProperty] private string _clientHostInput = "";
    [ObservableProperty] private string _clientKeyInput = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(RemoteBadgeText), nameof(RemoteBadgeDetail), nameof(RemoteConnectionText))] private string _remoteMachine = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(FoundNothing))] private bool _searching;
    [ObservableProperty] private FoundManager? _selectedManager;

    public ObservableCollection<FoundManager> FoundManagers { get; } = [];
    public bool FoundNothing => !Searching && FoundManagers.Count == 0;
    public bool ShowConnectPanel => IsClient && !RemoteConnected;

    /// <summary>Settings, rules, groups, backups and JSON may be used (always on the server PC; remotely with full access).</summary>
    public bool CanManage => !IsClient || _remoteRole == RemoteRole.Full;

    static readonly HashSet<string> ManagePages = ["rules", "groups", "backups", "json"];

    /// <summary>Pages a "start &amp; stop" access does not get.</summary>
    bool PageAllowed(string page) => CanManage || !ManagePages.Contains(page);

    public string RemoteConnectionText => !RemoteConnected
        ? Loc.T("Nicht verbunden.", "Not connected.")
        : CanManage
            ? Loc.T($"Verbunden mit {RemoteMachine} ({_clientCfg?.ClientHost}), Zugang „{_remoteAccessName}“. Alle Änderungen landen direkt auf dem Server-PC.",
                    $"Connected to {RemoteMachine} ({_clientCfg?.ClientHost}), access “{_remoteAccessName}”. Every change goes straight to the server PC.")
            : Loc.T($"Verbunden mit {RemoteMachine} ({_clientCfg?.ClientHost}), Zugang „{_remoteAccessName}“: nur Starten, Stoppen und Zusehen. Einstellungen ändert der Besitzer des Servers.",
                    $"Connected to {RemoteMachine} ({_clientCfg?.ClientHost}), access “{_remoteAccessName}”: start, stop and watch only. The server's owner changes the settings.");

    // ---- the small line in the rail

    public bool RemoteBadgeVisible => IsClient || _host is not null;

    /// <summary>Second line under the badge: the server PC's name while connected.</summary>
    public string RemoteBadgeDetail => IsClient && RemoteConnected
        ? (CanManage ? RemoteMachine : $"{RemoteMachine} · {Loc.T("Start/Stopp", "start/stop")}")
        : "";
    public bool RemoteBadgeLive => IsClient ? RemoteConnected : RemoteClientCount > 0;

    public string RemoteBadgeText => IsClient
        ? (RemoteConnected ? Loc.T("Verbunden mit", "Connected to") : Loc.T("Nicht verbunden", "Not connected"))
        : RemoteClientCount switch
        {
            0 => Loc.T("Fernzugriff bereit", "Remote access ready"),
            1 => Loc.T("1 PC verbunden", "1 PC connected"),
            var n => Loc.T($"{n} PCs verbunden", $"{n} PCs connected"),
        };

    partial void OnSelectedManagerChanged(FoundManager? value)
    {
        if (value is not null) ClientHostInput = value.Port == RemoteDefaults.Port ? value.Address : $"{value.Address}:{value.Port}";
    }

    void StartClient()
    {
        ClientHostInput = _clientCfg!.ClientHost;
        ClientKeyInput = AccessKey.Format(_clientCfg.ClientKey);
        _ = SearchManagersAsync();
        if (ClientHostInput.Length > 0 && AccessKey.IsValid(ClientKeyInput)) _ = ConnectLoopAsync();
        else RemoteStatus = Loc.T("Wähle den Server-PC aus und gib den Zugangsschlüssel ein.", "Pick the server PC and enter the access key.");
    }

    [RelayCommand]
    private async Task SearchManagersAsync()
    {
        if (!IsClient || Searching) return;
        Searching = true;
        try
        {
            var list = await Discovery.SearchAsync(RemoteDefaults.Port, TimeSpan.FromSeconds(1.5), _clientCfg!.RemoteBind);
            FoundManagers.Clear();
            foreach (var m in list) FoundManagers.Add(m);
            if (ClientHostInput.Length == 0 && list.Count == 1) SelectedManager = list[0];
        }
        catch (Exception e) when (e is SocketException or InvalidOperationException)
        {
            FoundManagers.Clear();
        }
        finally
        {
            Searching = false;
            OnPropertyChanged(nameof(FoundNothing));
        }
    }

    [RelayCommand]
    private void Connect()
    {
        if (!IsClient) return;
        var host = ClientHostInput.Trim();
        if (host.Length == 0)
        {
            RemoteStatus = Loc.T("Adresse fehlt: wähle oben einen Server-PC oder tippe seine IP ein.", "Address missing: pick a server PC above or type its IP.");
            RemoteStatusIsError = true;
            return;
        }
        if (!AccessKey.IsValid(ClientKeyInput))
        {
            RemoteStatus = Loc.T("Der Zugangsschlüssel hat 16 Zeichen, z. B. ABCD-EFGH-JKLM-NPQR. Du findest ihn am Server-PC unter Einstellungen → Fernzugriff.",
                                 "The access key has 16 characters, e.g. ABCD-EFGH-JKLM-NPQR. You find it on the server PC under Settings → Remote access.");
            RemoteStatusIsError = true;
            return;
        }
        _clientCfg!.ClientHost = host;
        _clientCfg.ClientKey = AccessKey.Format(ClientKeyInput);
        ClientKeyInput = _clientCfg.ClientKey;
        SaveClientConfig();
        _wasConnected = false;
        _ = ConnectLoopAsync();
    }

    [RelayCommand]
    private void Disconnect()
    {
        if (!IsClient) return;
        _connectCts?.Cancel();
        _peer?.Close();
        RemoteStatus = Loc.T("Getrennt. Mit „Verbinden“ geht es weiter.", "Disconnected. Press “Connect” to continue.");
        RemoteStatusIsError = false;
    }

    async Task ConnectLoopAsync()
    {
        _connectCts?.Cancel();
        _peer?.Close();
        var cts = _connectCts = new CancellationTokenSource();
        var host = _clientCfg!.ClientHost;
        while (!cts.IsCancellationRequested)
        {
            RemoteConnecting = true;
            RemoteStatusIsError = false;
            RemoteStatus = _wasConnected
                ? Loc.T($"Verbindung unterbrochen – verbinde neu mit {host} …", $"Connection lost – reconnecting to {host} …")
                : Loc.T($"Verbinde mit {host} …", $"Connecting to {host} …");
            try
            {
                var conn = await RemoteClient.ConnectAsync(host, RemoteDefaults.Port, _clientCfg.ClientKey, AppVersion, cts.Token);
                if (cts.IsCancellationRequested)
                {
                    conn.Peer.Close();
                    break;
                }
                var closed = new TaskCompletionSource();
                conn.Peer.Closed += _ => closed.TrySetResult();
                AttachConnection(conn);
                _ = conn.Peer.RunAsync();
                await closed.Task;
                DetachConnection();
                _wasConnected = true;
                if (cts.IsCancellationRequested) break;
                continue; // reconnect right away
            }
            catch (RemoteConnectException e) when (e.Failure == ConnectFailure.WrongKey)
            {
                RemoteConnecting = false;
                RemoteStatusIsError = true;
                RemoteStatus = Loc.T("Der Zugangsschlüssel passt nicht. Den aktuellen findest du am Server-PC unter Einstellungen → Fernzugriff. Nach mehreren falschen Versuchen ist dieser PC dort 5 Minuten gesperrt.",
                                     "The access key does not match. You find the current one on the server PC under Settings → Remote access. After several wrong tries this PC is locked out there for 5 minutes.");
                return;
            }
            catch (RemoteConnectException e)
            {
                RemoteStatusIsError = true;
                RemoteStatus = (e.Failure switch
                {
                    ConnectFailure.Unreachable => Loc.T($"{host} antwortet nicht. Läuft der Manager dort, ist der Fernzugriff an und die Firewall freigegeben? Von außerhalb zusätzlich: „Auch übers Internet“ an und TCP {RemoteDefaults.Port} im Router weitergeleitet?",
                                                        $"{host} does not answer. Is the manager running there, remote access on and the firewall open? From outside also: “Also over the internet” on and TCP {RemoteDefaults.Port} forwarded in the router?"),
                    ConnectFailure.NotAManager => Loc.T($"{host} ist kein passender Manager (andere Version?).", $"{host} is not a matching manager (other version?)."),
                    _ => Loc.T($"{host} antwortet nicht rechtzeitig.", $"{host} does not answer in time."),
                }) + " " + Loc.T("Neuer Versuch in 5 Sekunden …", "Trying again in 5 seconds …");
            }
            catch (OperationCanceledException)
            {
                break;
            }
            try { await Task.Delay(TimeSpan.FromSeconds(5), cts.Token); }
            catch (OperationCanceledException) { break; }
        }
        RemoteConnecting = false;
    }

    void AttachConnection(RemoteConnection conn)
    {
        _peer = conn.Peer;
        _peer.OnEvent = (op, a) => _ui.BeginInvoke(() => OnHostEvent(op, a));
        _peer.OnRequest = (op, a) => _ui.InvokeAsync(() => OnHostRequestAsync(op, a)).Task.Unwrap();
        _proxy!.Attach(_peer);
        var w = conn.Welcome;
        _remoteRole = RemoteAccess.ParseRole(Wire.Str(w["role"], "full"));
        _remoteAccessName = Wire.Str(w["access"]);
        OnPropertyChanged(nameof(CanManage));
        OnPropertyChanged(nameof(RemoteBadgeDetail));
        if (!PageAllowed(CurrentPage)) CurrentPage = "dashboard";
        ApplyInfo(w["info"] as JsonObject);
        ApplyHostSettings(w["settings"] as JsonObject, force: true);
        Console.Clear();
        if (w["console"]?["lines"] is JsonArray lines)
            foreach (var l in lines.OfType<JsonObject>()) Console.Add(ParseLine(l));
        _remoteRes = ParseRes(w["res"]);
        ShowBackups(Wire.Backups(w["backups"]));
        Players.Clear();
        foreach (var p in Wire.Players(w["players"]).OrderBy(p => p.Name.Length == 0).ThenBy(p => p.Since)) Players.Add(new PlayerItem(p.Name, p.Since));
        PlayerCount = Players.Count;
        if (!_proxy.ApplyState(w)) OnServerState(_proxy.State);
        PendingServerChanges = _proxy.PendingChanges;
        RemoteConnected = true;
        RemoteConnecting = false;
        RemoteStatus = "";
        RemoteStatusIsError = false;
        UpdateInfoTexts();
        UpdateResources();
        JsonText = "";
        ConsoleAppended?.Invoke();
    }

    void DetachConnection()
    {
        _peer = null;
        _proxy!.MarkDisconnected();
        RemoteConnected = false;
        _remoteRes = null;
        Players.Clear();
        PlayerCount = 0;
        UpdateResources();
        AddConsole(LogKind.Warning, Loc.T("Verbindung zum Server-PC getrennt.", "Disconnected from the server PC."));
    }

    static ConsoleLine ParseLine(JsonObject l) =>
        new(Wire.Time(l["t"]) ?? DateTime.Now, Enum.TryParse<LogKind>(Wire.Str(l["k"]), out var k) ? k : LogKind.System, Wire.Str(l["x"]));

    void OnHostEvent(string op, JsonObject? a)
    {
        if (!IsClient) return;
        switch (op)
        {
            case "state":
                _proxy!.ApplyState(a);
                PendingServerChanges = _proxy.PendingChanges;
                UpdateInfoTexts();
                break;
            case "log":
                if (a?["lines"] is JsonArray lines)
                {
                    foreach (var l in lines.OfType<JsonObject>()) Console.Add(ParseLine(l));
                    TrimConsole();
                    ConsoleAppended?.Invoke();
                }
                break;
            case "res":
                _remoteRes = a is { Count: > 0 } ? ParseRes(a) : null;
                UpdateResources();
                break;
            case "settings":
                ApplyHostSettings(a?["s"] as JsonObject, force: false);
                break;
            case "info":
                ApplyInfo(a);
                break;
            case "backups":
                ShowBackups(Wire.Backups(a?["list"]));
                UpdateInfoTexts();
                break;
        }
    }

    async Task<JsonNode?> OnHostRequestAsync(string op, JsonObject? a)
    {
        if (op != "prompt") throw new InvalidOperationException($"unknown request {op}");
        IStartPrompts prompts = this;
        RequestShow();
        return Wire.Str(a?["kind"]) switch
        {
            "foreign" => await prompts.ConfirmStopForeignAsync((a?["pids"] as JsonArray)?.Select(p => (int)(Wire.Num(p) ?? 0)).ToList() ?? []),
            "noAdmin" => await prompts.ConfirmNoAdminPasswordAsync(),
            _ => false,
        };
    }

    void ApplyHostSettings(JsonObject? s, bool force)
    {
        if (s is null || (!force && IsDirty)) return; // own edits not sent yet win; they reach the server PC in a moment
        _saveTimer.Stop();
        var language = _clientCfg!.Language;
        S = ManagerSettings.FromJson(s);
        S.Language = language;
        IsDirty = false;
        ReloadFromSettings();
        UpdateInfoTexts();
    }

    void ApplyInfo(JsonObject? a)
    {
        if (a is null) return;
        _remoteSetup = Wire.Bool(a["setup"]);
        FirewallRuleExists = Wire.Bool(a["firewall"]);
        RemoteMachine = Wire.Str(a["machine"], RemoteMachine);
        UpdateSetupState();
    }

    void SaveClientConfig()
    {
        try { _clientCfg!.Save(ConfigPath); }
        catch (Exception e) { ShowSaved(Loc.T("Speichern fehlgeschlagen: ", "Saving failed: ") + e.Message, SaveKind.Error); }
    }

    /// <summary>On the remote PC: language stays here, everything else goes to the server PC.</summary>
    void SaveClient(bool manual)
    {
        _clientCfg!.Language = S.Language;
        SaveClientConfig();
        IsDirty = false;
        if (!CanManage)
        {
            // start & stop access: nothing to send, the language stays on this PC
            ShowSaved(Loc.T("Gespeichert", "Saved") + $" · {DateTime.Now:HH:mm:ss}", manual ? SaveKind.Manual : SaveKind.Auto);
            return;
        }
        if (_peer is not { IsClosed: false } peer)
        {
            ShowSaved(Loc.T("Nicht verbunden – nur die Sprache wurde hier gespeichert.", "Not connected – only the language was saved here."), SaveKind.Error);
            return;
        }
        _pushTask = PushSettingsAsync(peer, manual);
    }

    async Task PushSettingsAsync(RpcPeer peer, bool manual)
    {
        try
        {
            await peer.RequestAsync("settings.save", new JsonObject { ["s"] = SettingsForWire() });
            var what = manual ? Loc.T("Auf dem Server-PC gespeichert", "Saved on the server PC") : Loc.T("Automatisch auf dem Server-PC gespeichert", "Saved on the server PC automatically");
            ShowSaved($"{what} · {DateTime.Now:HH:mm:ss}", manual ? SaveKind.Manual : SaveKind.Auto);
        }
        catch (Exception e) when (IsRemoteFailure(e))
        {
            IsDirty = true;
            ShowSaved(Loc.T("Nicht gespeichert: ", "Not saved: ") + RemoteFailureText(e), SaveKind.Error);
        }
    }

    /// <summary>Before exit: also waits (briefly) until the server PC confirmed the last settings.</summary>
    public async Task FlushSaveAsync()
    {
        FlushSave();
        if (_pushTask is { IsCompleted: false } t) await Task.WhenAny(t, Task.Delay(3000));
    }

    async Task RequestBackupsAsync()
    {
        try
        {
            ShowBackups(Wire.Backups(await RequestAsync("backup.list")));
        }
        catch (Exception e) when (IsRemoteFailure(e)) { }
    }

    // ===================================================================== switching between the two modes

    [RelayCommand]
    private async Task SwitchToClientMode()
    {
        if (IsClient || IsRunning || Server.IsBusy) return;
        if (BeforeClientMode is { } confirm && !await confirm()) return;
        if (IsRunning || Server.IsBusy) return;
        FlushSave();
        S.ClientMode = true;
        try { S.Save(ConfigPath); }
        catch (Exception e)
        {
            ShowSaved(Loc.T("Speichern fehlgeschlagen: ", "Saving failed: ") + e.Message, SaveKind.Error);
            return;
        }
        RestartRequested?.Invoke();
    }

    [RelayCommand]
    private async Task SwitchToLocalModeAsync()
    {
        if (!IsClient) return;
        if (Dialogs is not null && !await Dialogs.ConfirmAsync(Loc.T("Diesen PC als Server nutzen", "Use this PC as the server"),
                Loc.T("Der Manager startet neu und richtet den Enshrouded-Server auf diesem PC ein. Der Server-PC bleibt unverändert; zurück geht es jederzeit über „Mit anderem PC verbinden“.",
                      "The manager restarts and sets up the Enshrouded server on this PC. The server PC stays as it is; you can switch back any time via “Connect to another PC”."),
                Loc.T("Neu starten", "Restart"), Loc.T("Abbrechen", "Cancel")))
            return;
        await FlushSaveAsync();
        _connectCts?.Cancel();
        _peer?.Close();
        _clientCfg!.ClientMode = false;
        SaveClientConfig();
        RestartRequested?.Invoke();
    }

    /// <summary>On exit: close the listener or the connection.</summary>
    public void ShutdownRemote()
    {
        _connectCts?.Cancel();
        _peer?.Close();
        StopRemoteHost();
    }
}
