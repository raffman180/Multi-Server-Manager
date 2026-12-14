using System.Text.Json.Nodes;
using Android.App;
using Esm.Core.Remote;

namespace Esm.Mobile;

/// <summary>
/// The open connection to a manager. It keeps what the manager pushes (Enshrouded state, log, CPU/RAM, settings)
/// and answers the few questions the manager may ask. Everything is handed to the UI thread.
/// </summary>
sealed class Session : IDisposable
{
    readonly Activity _ui;

    public RpcPeer Peer { get; }
    public string Address { get; }
    public string Key { get; }
    public bool Full { get; }
    public string AccessName { get; }
    public bool Closed { get; private set; }

    // the Enshrouded server of the manager
    public string State { get; private set; } = "Offline";
    public DateTime? StartedAt { get; private set; }
    public DateTime? LastBackup { get; private set; }
    public bool Pending { get; private set; }
    public JsonObject Settings { get; private set; } = [];
    public JsonObject Info { get; private set; } = [];
    public JsonObject? Res { get; private set; }
    public List<JsonObject> Backups { get; private set; } = [];
    public List<(string Name, DateTime Since)> Players { get; set; } = [];
    public List<string> Log { get; } = [];

    // the other servers (Dragonwilds, Minecraft, …)
    public List<JsonObject> Profiles { get; set; } = [];

    /// <summary>Raised on the UI thread with what changed: state, log, res, settings, info, backups, profiles, closed.</summary>
    public event Action<string>? Changed;

    public bool EnshroudedReady => J.Bool(Info["setup"]);
    public string Machine => J.Str(Info["machine"]);
    public string EnshroudedName => Esm.Core.GameData.FinalServerName(J.Str(Settings["ServerName"]));

    Session(Activity ui, RemoteConnection c, string key)
    {
        _ui = ui;
        Peer = c.Peer;
        Address = c.Address;
        Key = key;
        var w = c.Welcome;
        Full = J.Str(w["role"], "full") != "operator";
        AccessName = J.Str(w["access"]);
        ApplyState(w);
        if (w["settings"] is JsonObject s) Settings = (JsonObject)s.DeepClone();
        if (w["info"] is JsonObject i) Info = (JsonObject)i.DeepClone();
        Res = w["res"] is JsonObject r && r.Count > 0 ? (JsonObject)r.DeepClone() : null;
        AddLog(w["console"] as JsonObject);
        Backups = J.Objects(w["backups"]);
        Players = ParsePlayers(w["players"]);
        Profiles = J.Objects(w["profiles"]);
    }

    public static async Task<Session> ConnectAsync(Activity ui, string address, string key, CancellationToken ct)
    {
        var c = await RemoteClient.ConnectAsync(address, RemoteDefaults.Port, key, AppInfo.Version, ct, AppInfo.DeviceName);
        var s = new Session(ui, c, key);
        c.Peer.OnEvent = (op, a) => ui.RunOnUiThread(() => s.OnEvent(op, a));
        c.Peer.OnRequest = s.OnRequestAsync;
        c.Peer.Closed += _ => ui.RunOnUiThread(() =>
        {
            if (s.Closed) return;
            s.Closed = true;
            s.Changed?.Invoke("closed");
        });
        _ = Task.Run(c.Peer.RunAsync);
        return s;
    }

    public Task<JsonNode?> Ask(string op, JsonObject? args = null, int seconds = 30) =>
        Peer.RequestAsync(op, args, TimeSpan.FromSeconds(seconds));

    public async Task RefreshProfilesAsync()
    {
        Profiles = J.Objects(await Ask("p.list"));
        Changed?.Invoke("profiles");
    }

    public void ReplaceBackups(List<JsonObject> list)
    {
        Backups = list;
        Changed?.Invoke("backups");
    }

    /// <summary>After our own save: the manager sends the new settings to everyone except the sender.</summary>
    public void ReplaceSettings(JsonObject settings)
    {
        Settings = (JsonObject)settings.DeepClone();
        Changed?.Invoke("settings");
    }

    public JsonObject? Profile(string id) => Profiles.FirstOrDefault(p => J.Str(p["id"]) == id);

    public void UpdateProfile(JsonObject summary)
    {
        var id = J.Str(summary["id"]);
        var i = Profiles.FindIndex(p => J.Str(p["id"]) == id);
        if (i >= 0) Profiles[i] = summary; else Profiles.Add(summary);
    }

    void OnEvent(string op, JsonObject? a)
    {
        switch (op)
        {
            case "state": ApplyState(a); break;
            case "log": AddLog(a); break;
            case "res": Res = a is { Count: > 0 } ? (JsonObject)a.DeepClone() : null; break;
            case "settings": if (a?["s"] is JsonObject s) Settings = (JsonObject)s.DeepClone(); break;
            case "info": if (a is not null) Info = (JsonObject)a.DeepClone(); break;
            case "backups": Backups = J.Objects(a?["list"]); break;
            default: return;
        }
        Changed?.Invoke(op);
    }

    void ApplyState(JsonObject? o)
    {
        if (o is null) return;
        State = J.Str(o["state"], State);
        StartedAt = J.Time(o["startedAt"]);
        LastBackup = J.Time(o["lastBackup"]);
        Pending = J.Bool(o["pending"]);
    }

    void AddLog(JsonObject? o)
    {
        if (o?["lines"] is not JsonArray lines) return;
        foreach (var l in lines.OfType<JsonObject>())
        {
            var t = J.Time(l["t"]);
            Log.Add($"{t:HH:mm:ss}  {J.Str(l["x"])}");
        }
        if (Log.Count > 600) Log.RemoveRange(0, Log.Count - 600);
    }

    public static List<(string, DateTime)> ParsePlayers(JsonNode? n) =>
        n is JsonArray a ? a.OfType<JsonObject>().Select(o => (J.Str(o["n"]), J.Time(o["s"]) ?? DateTime.Now)).ToList() : [];

    /// <summary>Questions the manager asks while starting Enshrouded on our behalf.</summary>
    Task<JsonNode?> OnRequestAsync(string op, JsonObject? a)
    {
        if (op != "prompt") throw new InvalidOperationException("unknown request " + op);
        var tcs = new TaskCompletionSource<JsonNode?>();
        _ui.RunOnUiThread(async () =>
        {
            var foreign = J.Str(a?["kind"]) == "foreign";
            var ok = foreign
                ? await Ui.ConfirmAsync(Tr.T("Server läuft schon", "Server already running"),
                    Tr.T("Auf dem Server-PC läuft schon ein Enshrouded-Server, der nicht von diesem Manager gestartet wurde. Soll er sauber beendet werden?",
                         "An Enshrouded server that this manager did not start is already running on the server PC. Shut it down cleanly?"),
                    Tr.T("Beenden", "Shut down"), danger: true)
                : await Ui.ConfirmAsync(Tr.T("Kein Admin-Passwort", "No admin password"),
                    Tr.T("Die Gruppe „Admin“ hat kein Passwort. Jeder, der den Server findet, hätte volle Rechte. Trotzdem starten?",
                         "The “Admin” group has no password. Anyone who finds the server would have full rights. Start anyway?"),
                    Tr.T("Trotzdem starten", "Start anyway"), danger: true);
            tcs.TrySetResult(ok);
        });
        return tcs.Task;
    }

    public void Dispose()
    {
        Closed = true;
        Peer.Close();
    }
}
