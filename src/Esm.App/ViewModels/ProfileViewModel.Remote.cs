using System.Globalization;
using System.Text.Json.Nodes;
using Esm.App.Services;
using Esm.Core;
using Esm.Core.Remote;

namespace Esm.App.ViewModels;

/// <summary>
/// What a remote device (the phone app or another PC) sees of a server profile and may do with it.
/// Everything here runs on the UI thread of the server PC, like a click in the window would.
/// Actions that would open a confirmation dialog on the server PC (restore, force stop, install) are not offered remotely.
/// </summary>
public sealed partial class ProfileViewModel
{
    internal string RemoteId => Profile.Id.ToString("N");

    /// <summary>Status card for the server list: cheap, sent every few seconds.</summary>
    internal JsonObject RemoteSummary()
    {
        var sample = Running ? _server.Sample() : null;
        var players = ShowsPlayers ? Players : null;
        return new JsonObject
        {
            ["id"] = RemoteId,
            ["name"] = Name,
            ["game"] = Profile.Game.ToString(),
            ["gameName"] = Game,
            ["state"] = State.ToString(),
            ["stateText"] = StateText,
            ["running"] = Running,
            ["busy"] = Busy,
            ["stuck"] = Stuck,
            ["waitingForSave"] = WaitingForSave,
            ["installPending"] = Profile.InstallPending,
            ["startedAt"] = _server.StartedAt is { } started ? Wire.Time(started) : null,
            ["cpu"] = sample?.CpuPercent,
            ["ram"] = sample?.WorkingSetBytes,
            ["ports"] = Ports,
            ["lastSave"] = LastSave,
            ["automation"] = AutomationText,
            ["status"] = Status,
            ["error"] = Error,
            ["canStart"] = CanStart,
            ["canStop"] = CanStop,
            ["canBackup"] = CanBackup,
            ["hasMods"] = HasModsPage,
            ["showsPlayers"] = ShowsPlayers,
            ["players"] = players?.Count,
            ["maxPlayers"] = players?.Max,
            ["playerList"] = players is null ? null : Wire.Players(players.Known),
        };
    }

    /// <summary>The last lines of the server log.</summary>
    internal JsonObject RemoteLog(int lines = 250) => new()
    {
        ["lines"] = new JsonArray(_log.TakeLast(Math.Clamp(lines, 1, 500)).Select(l => (JsonNode?)l).ToArray()),
    };

    /// <summary>Every setting the settings page shows, grouped like there, plus the profile name and its automation.</summary>
    internal JsonObject RemoteFields(bool withSecrets)
    {
        var groups = new JsonArray();
        foreach (var group in FieldGroups)
        {
            var fields = new JsonArray();
            foreach (var f in group.Fields)
            {
                var secret = f.Kind == FieldKind.Secret;
                var o = new JsonObject
                {
                    ["key"] = f.Field.Key,
                    ["label"] = f.Label,
                    ["help"] = f.Description,
                    ["kind"] = f.Kind.ToString(),
                    ["value"] = secret && !withSecrets ? "" : f.Original,
                };
                if (f.Kind == FieldKind.Toggle) o["checked"] = new GameFieldView(f.Field, f.Original).Checked;
                if (f.Kind is FieldKind.Integer or FieldKind.Decimal) { o["min"] = f.Field.Min; o["max"] = f.Field.Max; }
                if (f.Choices is { } choices) o["choices"] = new JsonArray(choices.Select(c => (JsonNode?)c).ToArray());
                fields.Add(o);
            }
            groups.Add(new JsonObject { ["key"] = group.Key, ["title"] = group.Title, ["fields"] = fields });
        }
        return new JsonObject
        {
            ["name"] = Profile.Name,
            ["running"] = Running,
            ["groups"] = groups,
            ["auto"] = new JsonObject
            {
                ["DailyRestart"] = Profile.DailyRestart,
                ["DailyRestartTime"] = Profile.DailyRestartTime,
                ["RestartOnCrash"] = Profile.RestartOnCrash,
                ["AutoBackup"] = Profile.AutoBackup,
                ["BackupIntervalMinutes"] = Profile.BackupIntervalMinutes,
                ["BackupKeep"] = Profile.BackupKeep,
                ["BackupKeepDays"] = Profile.BackupKeepDays,
            },
        };
    }

    /// <summary>
    /// Applies settings sent from a remote device and saves them like the Save button does.
    /// Game settings need the server to be stopped; automation can change while it runs.
    /// </summary>
    internal JsonObject RemoteSave(JsonObject a, string who)
    {
        if (Busy) throw new InvalidOperationException(Loc.T("Der Server ist gerade beschäftigt. Versuch es gleich noch einmal.", "The server is busy. Try again in a moment."));
        if (Fields.Any(f => f.Changed) || HasUnsavedDraft())
            throw new InvalidOperationException(Loc.T("Am Server-PC gibt es ungespeicherte Änderungen in diesem Profil. Speichere oder verwirf sie dort zuerst.",
                "This profile has unsaved changes on the server PC. Save or discard them there first."));

        var draft = Copy(Profile);
        try
        {
            if (a["values"] is JsonObject values)
                foreach (var (key, node) in values)
                {
                    var field = Fields.FirstOrDefault(f => f.Field.Key == key)
                        ?? throw new ArgumentException(Loc.T($"Unbekannte Einstellung „{key}“.", $"Unknown setting “{key}”."));
                    if (field.Kind == FieldKind.Toggle && node is JsonValue b && b.TryGetValue<bool>(out var on)) field.Checked = on;
                    else field.Value = Wire.Str(node);
                }
            if (Wire.Str(a["name"]) is { Length: > 0 } name) draft.Name = name;
            if (a["auto"] is JsonObject auto)
            {
                draft.DailyRestart = Flag(auto, "DailyRestart", draft.DailyRestart);
                draft.DailyRestartTime = Wire.Str(auto["DailyRestartTime"]) is { Length: > 0 } t ? t : draft.DailyRestartTime;
                draft.RestartOnCrash = Flag(auto, "RestartOnCrash", draft.RestartOnCrash);
                draft.AutoBackup = Flag(auto, "AutoBackup", draft.AutoBackup);
                draft.BackupIntervalMinutes = Number(auto, "BackupIntervalMinutes", draft.BackupIntervalMinutes);
                draft.BackupKeep = Number(auto, "BackupKeep", draft.BackupKeep);
                draft.BackupKeepDays = Number(auto, "BackupKeepDays", draft.BackupKeepDays);
            }
            Draft = draft;
            Report("");
            SaveSettings();
        }
        catch (Exception ex) { Report(ex.Message, true); }

        var ok = !Error;
        if (!ok)
        {
            // Nothing half-applied may stay behind on the server PC.
            foreach (var f in Fields) f.Value = f.Original;
            Draft = Copy(Profile);
        }
        else Append(Loc.T($"Einstellungen geändert von {who}.", $"Settings changed by {who}."));
        return new JsonObject { ["ok"] = ok, ["status"] = Status };

        static bool Flag(JsonObject o, string key, bool fallback) =>
            o[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;
        static int Number(JsonObject o, string key, int fallback) =>
            Wire.Num(o[key]) is { } d ? (int)Math.Round(d) : int.TryParse(Wire.Str(o[key]), NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : fallback;
    }

    bool HasUnsavedDraft()
    {
        var other = Copy(Draft);
        return other with { Startup = Profile.Startup } != Profile;
    }

    /// <summary>The installed mods with what the mods page shows.</summary>
    internal JsonObject RemoteMods()
    {
        if (!HasModsPage) return new JsonObject { ["available"] = false, ["list"] = new JsonArray() };
        if (Mods.Count == 0) RefreshMods();
        return new JsonObject
        {
            ["available"] = !ModsUnavailable,
            ["summary"] = ModsSummary,
            ["canEdit"] = CanEditMods,
            ["list"] = new JsonArray(Mods.Select(m => (JsonNode?)new JsonObject
            {
                ["key"] = ModKey(m),
                ["title"] = m.Title,
                ["details"] = m.Details,
                ["enabled"] = m.Enabled,
                ["canToggle"] = m.CanToggle,
                ["update"] = m.UpdateText,
                ["warning"] = m.Warning,
                ["url"] = m.Url,
            }).ToArray()),
        };
    }

    static string ModKey(ModItem m) => m.File?.JarName ?? m.WorkshopId?.ToString(CultureInfo.InvariantCulture) ?? m.Title;

    /// <summary>Start, stop and the other buttons. Long actions run on; the device follows them through the status.</summary>
    internal async Task<JsonObject> RemoteCommandAsync(string op, JsonObject? a, string who)
    {
        switch (op)
        {
            case "p.start":
                if (!CanStart) throw new InvalidOperationException(Running ? Loc.T("Der Server läuft schon.", "The server is already running.") : Busy ? Loc.T("Der Server ist gerade beschäftigt.", "The server is busy.") : Loc.T("Der Server ist noch nicht installiert.", "The server is not installed yet."));
                Append(Loc.T($"Start angefordert von {who}.", $"Start requested by {who}."));
                _ = StartCommand.ExecuteAsync(null);
                break;
            case "p.stop":
                if (!CanStop) throw new InvalidOperationException(Loc.T("Der Server läuft nicht oder ist beschäftigt.", "The server is not running or is busy."));
                Append(Loc.T($"Stopp angefordert von {who}.", $"Stop requested by {who}."));
                _ = StopCommand.ExecuteAsync(null);
                break;
            case "p.restart":
                if (!CanStop) throw new InvalidOperationException(Loc.T("Der Server läuft nicht oder ist beschäftigt.", "The server is not running or is busy."));
                Append(Loc.T($"Neustart angefordert von {who}.", $"Restart requested by {who}."));
                _ = RestartCommand.ExecuteAsync(null);
                break;
            case "p.backup":
                if (!CanBackup) throw new InvalidOperationException(Loc.T("Eine Sicherung ist gerade nicht möglich.", "A backup is not possible right now."));
                _ = BackupCommand.ExecuteAsync(null);
                break;
            case "p.skip":
                SkipWait();
                break;
            case "p.mod.toggle":
            {
                var key = Wire.Str(a?["key"]);
                if (Mods.Count == 0) RefreshMods();
                var mod = Mods.FirstOrDefault(m => ModKey(m) == key) ?? throw new InvalidOperationException(Loc.T("Diesen Mod gibt es nicht (mehr).", "This mod does not exist (any more)."));
                if (!mod.CanToggle || !CanEditMods) throw new InvalidOperationException(Loc.T("Dieser Mod lässt sich gerade nicht umschalten. Stoppe zuerst den Server.", "This mod cannot be switched right now. Stop the server first."));
                await ToggleModCommand.ExecuteAsync(mod);
                return RemoteMods();
            }
            case "p.mods.check":
                if (Mods.Count == 0) RefreshMods();
                await CheckModUpdatesCommand.ExecuteAsync(null);
                return RemoteMods();
            case "p.mods.update":
                if (!CanEditMods) throw new InvalidOperationException(Loc.T("Stoppe zuerst den Server.", "Stop the server first."));
                await UpdateAllModsCommand.ExecuteAsync(null);
                return RemoteMods();
            default:
                throw new InvalidOperationException($"unknown request {op}");
        }
        // Give a quick action a moment so the answer already shows the new state.
        await Task.Delay(300);
        return RemoteSummary();
    }
}
