using System.Text.Json.Nodes;

namespace Esm.Core;

/// <summary>
/// The manager's own settings (manager_config.json next to the exe).
/// Same keys and meaning as the Python manager, so its config carries over; unknown keys are kept.
/// </summary>
public sealed class ManagerSettings
{
    public const string FileName = "manager_config.json";

    public string Language { get; set; } = "Deutsch";
    public string ServerName { get; set; } = "My Enshrouded Server";
    public int MaxPlayers { get; set; } = 16;
    public int BackupIntervalMinutes { get; set; } = 60;
    public int MaxBackups { get; set; } = 20;
    public int MaxBackupDays { get; set; } = 14;
    public bool AutoUpdateGame { get; set; }
    public bool AutoRestartOnCrash { get; set; } = true;
    public bool DailyRestartEnabled { get; set; }
    public string DailyRestartTime { get; set; } = "05:00";
    public bool AutoStartServer { get; set; }
    public bool CloseToTray { get; set; } = true;
    public string SteamCmdPath { get; set; } = "";
    public string InstallDir { get; set; } = "";
    public string ExePath { get; set; } = "";
    public string PublicIP { get; set; } = "";
    public string BindIP { get; set; } = "0.0.0.0";
    public int QueryPort { get; set; } = GameData.DefaultQueryPort;
    public bool EnableVoiceChat { get; set; }
    public string VoiceChatMode { get; set; } = "Proximity";
    public bool EnableTextChat { get; set; }
    public string GamePreset { get; set; } = "Default";
    public JsonObject GameSettings { get; set; } = GameData.DefaultGameSettings();
    public JsonArray UserGroups { get; set; } = GameData.DefaultUserGroups();
    public List<string> Tags { get; set; } = [];

    // ---- remote access in the home network (this PC runs the server and lets others in)
    public bool RemoteEnabled { get; set; }
    public string RemoteKey { get; set; } = "";
    public int RemotePort { get; set; } = Remote.RemoteDefaults.Port;
    /// <summary>Address the remote listener binds to. Hidden; checks use 127.0.0.1.</summary>
    public string RemoteBind { get; set; } = "0.0.0.0";

    /// <summary>Remote access also from outside the home network (needs a TCP port forward in the router).</summary>
    public bool RemoteInternet { get; set; }

    /// <summary>Further access keys, one per person, each with a role (the main key is <see cref="RemoteKey"/>).</summary>
    public List<Remote.RemoteAccess> RemoteAccess { get; set; } = [];

    // ---- this PC only controls a manager on another PC
    public bool ClientMode { get; set; }
    public string ClientHost { get; set; } = "";
    public string ClientKey { get; set; } = "";

    /// <summary>Keys that belong to one PC and never travel over remote access.</summary>
    public static readonly string[] MachineKeys =
    [
        "Language", "CloseToTray", "SteamCmdPath", "InstallDir", "ExePath",
        "RemoteEnabled", "RemoteKey", "RemotePort", "RemoteBind", "RemoteInternet", "RemoteAccess", "ClientMode", "ClientHost", "ClientKey",
    ];

    /// <summary>Keys this version does not know (kept on save).</summary>
    JsonObject _raw = new();

    public bool German => Language != "English";

    public static ManagerSettings Load(string path) => JsonFiles.TryRead(path) is { } o ? FromJson(o) : new ManagerSettings();

    public static ManagerSettings FromJson(JsonObject source)
    {
        var s = new ManagerSettings();
        var o = (JsonObject)source.DeepClone();
        s._raw = o;
        s.Language = JsonFiles.GetString(o, "Language", s.Language);
        s.ServerName = JsonFiles.GetString(o, "ServerName", s.ServerName);
        s.MaxPlayers = Math.Clamp(JsonFiles.GetInt(o, "MaxPlayers", s.MaxPlayers), 1, GameData.MaxSlots);
        s.BackupIntervalMinutes = Math.Max(0, JsonFiles.GetInt(o, "BackupIntervalMinutes", s.BackupIntervalMinutes));
        s.MaxBackups = Math.Max(0, JsonFiles.GetInt(o, "MaxBackups", s.MaxBackups));
        s.MaxBackupDays = Math.Max(0, JsonFiles.GetInt(o, "MaxBackupDays", s.MaxBackupDays));
        s.AutoUpdateGame = JsonFiles.GetBool(o, "AutoUpdateGame", s.AutoUpdateGame);
        s.AutoRestartOnCrash = JsonFiles.GetBool(o, "AutoRestartOnCrash", s.AutoRestartOnCrash);
        s.DailyRestartEnabled = JsonFiles.GetBool(o, "DailyRestartEnabled", s.DailyRestartEnabled);
        s.DailyRestartTime = JsonFiles.GetString(o, "DailyRestartTime", s.DailyRestartTime);
        s.AutoStartServer = JsonFiles.GetBool(o, "AutoStartServer", s.AutoStartServer);
        s.CloseToTray = JsonFiles.GetBool(o, "CloseToTray", s.CloseToTray);
        s.SteamCmdPath = JsonFiles.GetString(o, "SteamCmdPath", s.SteamCmdPath);
        s.InstallDir = JsonFiles.GetString(o, "InstallDir", s.InstallDir);
        s.ExePath = JsonFiles.GetString(o, "ExePath", s.ExePath);
        s.PublicIP = JsonFiles.GetString(o, "PublicIP", s.PublicIP);
        s.BindIP = JsonFiles.GetString(o, "BindIP", s.BindIP);
        s.QueryPort = JsonFiles.GetInt(o, "QueryPort", s.QueryPort);
        s.EnableVoiceChat = JsonFiles.GetBool(o, "EnableVoiceChat", s.EnableVoiceChat);
        s.VoiceChatMode = JsonFiles.GetString(o, "VoiceChatMode", s.VoiceChatMode);
        s.EnableTextChat = JsonFiles.GetBool(o, "EnableTextChat", s.EnableTextChat);
        s.GamePreset = JsonFiles.GetString(o, "GamePreset", s.GamePreset);
        if (o["GameSettings"] is JsonObject gs && gs.Count > 0) s.GameSettings = (JsonObject)gs.DeepClone();
        if (o["UserGroups"] is JsonArray ug && ug.Count > 0) s.UserGroups = (JsonArray)ug.DeepClone();
        if (o["Tags"] is JsonArray tags)
            s.Tags = tags.Select(t => t?.GetValue<string>() ?? "").Where(t => t.Length > 0).ToList();
        s.RemoteEnabled = JsonFiles.GetBool(o, "RemoteEnabled", s.RemoteEnabled);
        s.RemoteKey = JsonFiles.GetString(o, "RemoteKey", s.RemoteKey);
        s.RemotePort = Math.Clamp(JsonFiles.GetInt(o, "RemotePort", s.RemotePort), 1, 65535);
        s.RemoteBind = JsonFiles.GetString(o, "RemoteBind", s.RemoteBind);
        s.RemoteInternet = JsonFiles.GetBool(o, "RemoteInternet", s.RemoteInternet);
        if (o["RemoteAccess"] is JsonArray ra)
            s.RemoteAccess = ra.OfType<JsonObject>()
                .Select(a => new Remote.RemoteAccess(
                    JsonFiles.GetString(a, "id", "") is { Length: > 0 } id ? id : Remote.RemoteAccess.NewId(),
                    JsonFiles.GetString(a, "name", ""),
                    JsonFiles.GetString(a, "key", ""),
                    Remote.RemoteAccess.ParseRole(JsonFiles.GetString(a, "role", "full"))))
                .Where(a => a.Id != Remote.RemoteAccess.OwnerId)
                .ToList();
        s.ClientMode = JsonFiles.GetBool(o, "ClientMode", s.ClientMode);
        s.ClientHost = JsonFiles.GetString(o, "ClientHost", s.ClientHost);
        s.ClientKey = JsonFiles.GetString(o, "ClientKey", s.ClientKey);
        return s;
    }

    public JsonObject ToJson()
    {
        var o = (JsonObject)_raw.DeepClone();
        o["Language"] = Language;
        o["ServerName"] = ServerName;
        o["MaxPlayers"] = MaxPlayers;
        o["BackupIntervalMinutes"] = BackupIntervalMinutes;
        o["MaxBackups"] = MaxBackups;
        o["MaxBackupDays"] = MaxBackupDays;
        o["AutoUpdateGame"] = AutoUpdateGame;
        o["AutoRestartOnCrash"] = AutoRestartOnCrash;
        o["DailyRestartEnabled"] = DailyRestartEnabled;
        o["DailyRestartTime"] = DailyRestartTime;
        o["AutoStartServer"] = AutoStartServer;
        o["CloseToTray"] = CloseToTray;
        o["SteamCmdPath"] = SteamCmdPath;
        o["InstallDir"] = InstallDir;
        o["ExePath"] = ExePath;
        o["PublicIP"] = PublicIP;
        o["BindIP"] = BindIP;
        o["QueryPort"] = QueryPort;
        o["EnableVoiceChat"] = EnableVoiceChat;
        o["VoiceChatMode"] = VoiceChatMode;
        o["EnableTextChat"] = EnableTextChat;
        o["GamePreset"] = GamePreset;
        o["GameSettings"] = GameSettings.DeepClone();
        o["UserGroups"] = UserGroups.DeepClone();
        o["Tags"] = new JsonArray(Tags.Select(t => (JsonNode?)JsonValue.Create(t)).ToArray());
        o["RemoteEnabled"] = RemoteEnabled;
        o["RemoteKey"] = RemoteKey;
        o["RemotePort"] = RemotePort;
        o["RemoteBind"] = RemoteBind;
        o["RemoteInternet"] = RemoteInternet;
        o["RemoteAccess"] = new JsonArray(RemoteAccess.Select(a => (JsonNode?)new JsonObject
        {
            ["id"] = a.Id, ["name"] = a.Name, ["key"] = a.Key, ["role"] = Remote.RemoteAccess.RoleId(a.Role),
        }).ToArray());
        o["ClientMode"] = ClientMode;
        o["ClientHost"] = ClientHost;
        o["ClientKey"] = ClientKey;
        return o;
    }

    public void Save(string path) => JsonFiles.WriteAtomic(path, ToJson());

    // ---- paths derived from the install folder ----
    public string ServerJsonPath => InstallDir.Trim() is { Length: > 0 } d ? Path.Combine(d, GameData.ServerJsonName) : "";
    public string BackupDir => InstallDir.Trim() is { Length: > 0 } d ? Path.Combine(d, "backups") : "";
    public string LogFilePath => InstallDir.Trim() is { Length: > 0 } d ? Path.Combine(d, "logs", "enshrouded_server.log") : "";

    public string SavegameDir
    {
        get
        {
            var d = InstallDir.Trim();
            if (d.Length == 0) return "";
            var rel = "./savegame";
            if (JsonFiles.TryRead(ServerJsonPath) is { } j) rel = JsonFiles.GetString(j, "saveDirectory", rel);
            return Path.GetFullPath(Path.Combine(d, rel));
        }
    }

    public string FinalServerName => GameData.FinalServerName(ServerName);

    /// <summary>True when at least one group that can kick/ban has a password.</summary>
    public bool HasAdminPassword => UserGroups.OfType<JsonObject>().Any(g =>
        JsonFiles.GetBool(g, "canKickBan", false) && JsonFiles.GetString(g, "password", "").Length > 0);
}
