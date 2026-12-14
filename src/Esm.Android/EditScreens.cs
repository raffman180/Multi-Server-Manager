using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Android.Content.Res;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using Esm.Core;

namespace Esm.Mobile;

/// <summary>Form rows in the app's look.</summary>
static class F
{
    public static void Section(LinearLayout body, string title, string? hint = null)
    {
        body.AddView(Ui.Heading(title));
        if (!string.IsNullOrEmpty(hint)) body.AddView(Ui.Muted(hint), Ui.Lp(bottom: 8));
    }

    static LinearLayout Box(LinearLayout parent)
    {
        var c = Ui.Card(16, 12);
        parent.AddView(c, Ui.Lp(bottom: 8));
        return c;
    }

    static void Labels(LinearLayout into, string label, string? help)
    {
        into.AddView(Ui.Text(label, 15.5f));
        if (!string.IsNullOrEmpty(help)) into.AddView(Ui.Muted(help, 13), Ui.Lp(top: 2));
    }

    public static Switch Toggle(LinearLayout parent, string label, string? help, bool value, Action<bool> set, bool enabled = true)
    {
        var box = Box(parent);
        var row = Ui.Row();
        var texts = Ui.Column();
        Labels(texts, label, help);
        row.AddView(texts, Ui.Lp(0, Ui.Wrap, 1, right: 10));
        var sw = new Switch(Ui.Ctx) { Checked = value };
        int[][] states = [[Android.Resource.Attribute.StateChecked], []];
        sw.ThumbTintList = new ColorStateList(states, [Pal.Ember.ToArgb(), Pal.Muted.ToArgb()]);
        sw.TrackTintList = new ColorStateList(states, [Color.Argb(120, 232, 119, 46).ToArgb(), Pal.Line.ToArgb()]);
        sw.CheckedChange += (_, e) => set(e.IsChecked);
        row.AddView(sw);
        if (enabled)
        {
            row.Clickable = true;
            row.Click += (_, _) => sw.Toggle();
        }
        Ui.Enable(sw, enabled);
        box.AddView(row);
        return sw;
    }

    public static EditText Text(LinearLayout parent, string label, string? help, string value, Action<string> set,
        bool secret = false, bool number = false, string? hint = null, bool enabled = true)
    {
        var box = Box(parent);
        Labels(box, label, help);
        var e = Ui.Input(hint ?? "", value, secret: secret, number: number);
        e.TextChanged += (_, _) => set(e.Text ?? "");
        Ui.Enable(e, enabled);
        box.AddView(secret ? Ui.SecretInput(e) : e, Ui.Lp(top: 8));
        return e;
    }

    public static Button Choice(LinearLayout parent, string label, string? help, IReadOnlyList<string> values, Func<string, string> display,
        string value, Action<string> set, bool enabled = true)
    {
        var box = Box(parent);
        Labels(box, label, help);
        var current = value;
        Button? b = null;
        b = Ui.Button(display(current) + "   ▾", () =>
        {
            var list = values.Contains(current) ? values.ToList() : values.Prepend(current).ToList();
            Android.App.AlertDialog? dialog = null;
            dialog = new Android.App.AlertDialog.Builder(Ui.Ctx)
                .SetTitle(label)!
                .SetSingleChoiceItems(list.Select(display).ToArray(), list.IndexOf(current), (_, e) =>
                {
                    current = list[e.Which];
                    b!.Text = display(current) + "   ▾";
                    set(current);
                    dialog?.Dismiss();
                })!
                .SetNegativeButton(Tr.T("Abbrechen", "Cancel"), (_, _) => { })!
                .Create();
            dialog!.Show();
        });
        b.Gravity = GravityFlags.Start | GravityFlags.CenterVertical;
        Ui.Enable(b, enabled);
        box.AddView(b, Ui.Lp(top: 8));
        return b;
    }

    /// <summary>Reads a number typed with a comma or a dot.</summary>
    public static bool TryNumber(string text, out double value) =>
        double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    public static bool IsTime(string text) =>
        TimeSpan.TryParseExact(text.Trim(), [@"hh\:mm", @"h\:mm"], CultureInfo.InvariantCulture, out var t) && t < TimeSpan.FromDays(1);
}

/// <summary>A page with form rows and a save bar at the bottom.</summary>
abstract class EditScreen(MainActivity a, string title, string subtitle) : Screen(a)
{
    protected LinearLayout Body = null!;
    Button _save = null!;
    TextView _status = null!;
    bool _saving;
    protected bool Dirty { get; private set; }

    public override View Build()
    {
        var root = Ui.Column();
        root.AddView(Header(title, subtitle, back: true, out _, out _));
        Body = Ui.Column();
        Fill(Body);
        root.AddView(Ui.Scroll(Body, padTop: 4, padBottom: 24), Ui.Lp(Ui.Match, 0, 1));
        var bar = Ui.Row();
        bar.SetBackgroundColor(Pal.Surface);
        bar.SetPadding(Ui.Dp(18), Ui.Dp(10), Ui.Dp(14), Ui.Dp(10));
        _status = Ui.Muted("");
        bar.AddView(_status, Ui.Lp(0, Ui.Wrap, 1, right: 10));
        _save = Ui.Button(Tr.T("Speichern", "Save"), () => _ = SaveClicked(), Ui.Kind.Primary);
        bar.AddView(_save, Ui.Lp(Ui.Wrap, Ui.Wrap));
        root.AddView(bar);
        Status(Tr.T("Keine Änderungen", "No changes"), false);
        UpdateBar();
        return root;
    }

    protected abstract void Fill(LinearLayout body);

    /// <summary>Null when saved, otherwise what went wrong.</summary>
    protected abstract Task<string?> SaveAsync();

    protected void Touch()
    {
        if (!Dirty) Status(Tr.T("Ungespeicherte Änderungen", "Unsaved changes"), false);
        Dirty = true;
        UpdateBar();
    }

    /// <summary>Builds the form again from the current data and forgets the changes.</summary>
    protected void Rebuild(bool keepDirty = false)
    {
        if (View is null) return;
        Body.RemoveAllViews();
        Fill(Body);
        if (!keepDirty)
        {
            Dirty = false;
            UpdateBar();
        }
    }

    void UpdateBar() => Ui.Enable(_save, Dirty && !_saving);

    protected void Status(string text, bool error)
    {
        _status.Text = text;
        _status.SetTextColor(error ? Pal.Bad : Pal.Muted);
    }

    async Task SaveClicked()
    {
        _saving = true;
        UpdateBar();
        Status(Tr.T("Speichert …", "Saving …"), false);
        try
        {
            if (await SaveAsync() is { } error) Status(error, true);
            else
            {
                Dirty = false;
                Status(Tr.T($"Gespeichert · {DateTime.Now:HH:mm:ss}", $"Saved · {DateTime.Now:HH:mm:ss}"), false);
                _status.SetTextColor(Pal.Text);
            }
        }
        catch (Exception e)
        {
            Status(Ui.Error(e), true);
        }
        finally
        {
            _saving = false;
            UpdateBar();
        }
    }

    public override bool HandleBack()
    {
        if (!Dirty) return false;
        _ = AskDiscard();
        return true;
    }

    async Task AskDiscard()
    {
        if (!await Ui.ConfirmAsync(Tr.T("Änderungen verwerfen?", "Discard changes?"),
                Tr.T("Du hast Änderungen, die noch nicht gespeichert sind.", "You have changes that are not saved yet."),
                Tr.T("Verwerfen", "Discard"), danger: true)) return;
        Dirty = false;
        A.Back();
    }
}

/// <summary>Base for the three Enshrouded pages that edit the manager's settings object.</summary>
abstract class EnshroudedEditScreen(MainActivity a, string title) : EditScreen(a, title, "Enshrouded")
{
    protected JsonObject Cfg = [];
    protected readonly Dictionary<string, string> Numbers = [];

    protected override void Fill(LinearLayout body)
    {
        Cfg = (JsonObject)S.Settings.DeepClone();
        Numbers.Clear();
        FillSettings(body);
    }

    protected abstract void FillSettings(LinearLayout body);

    protected string Str(string key, string fallback = "") => J.Str(Cfg[key], fallback);
    protected bool Bool(string key) => J.Bool(Cfg[key]);
    protected string Num(string key) => J.Num(Cfg[key]) is { } d ? J.Number(d) : "";

    protected void Set(string key, JsonNode? value)
    {
        Cfg[key] = value;
        Touch();
    }

    protected void Toggle(LinearLayout body, string key, string label, string? help = null) =>
        F.Toggle(body, label, help, Bool(key), v => Set(key, v));

    protected void Number(LinearLayout body, string key, string label, string? help)
    {
        F.Text(body, label, help, Num(key), v =>
        {
            Numbers[key] = v;
            Touch();
        }, number: true);
    }

    /// <summary>Writes the typed whole numbers back; null when all are fine.</summary>
    protected string? ApplyNumbers(Dictionary<string, (int Min, int Max, string Label)> ranges)
    {
        foreach (var (key, text) in Numbers)
        {
            var (min, max, label) = ranges[key];
            if (!F.TryNumber(text, out var d) || d != Math.Floor(d) || d < min || d > max)
                return Tr.T($"„{label}“: bitte eine ganze Zahl von {min} bis {max}.", $"“{label}”: please a whole number from {min} to {max}.");
            Cfg[key] = (int)d;
        }
        return null;
    }

    protected async Task SendAsync()
    {
        await S.Ask("settings.save", new JsonObject { ["s"] = Cfg.DeepClone() }, 30);
        S.ReplaceSettings(Cfg);
        Numbers.Clear();
    }

    public override void Shown()
    {
        S.Changed += OnChanged;
    }

    public override void Hidden()
    {
        S.Changed -= OnChanged;
        base.Hidden();
    }

    void OnChanged(string what)
    {
        // someone else saved: show their values unless this page has unsaved changes
        if (what == "settings" && !Dirty) Rebuild();
    }
}

sealed class EnshroudedSettingsScreen(MainActivity a) : EnshroudedEditScreen(a, Tr.T("Einstellungen", "Settings"))
{
    static readonly Dictionary<string, (int, int, string)> Ranges = new()
    {
        ["MaxPlayers"] = (1, GameData.MaxSlots, Tr.T("Max. Spieler", "Max. players")),
        ["BackupIntervalMinutes"] = (0, 10080, Tr.T("Backup-Abstand", "Backup interval")),
        ["MaxBackups"] = (0, 1000, Tr.T("Backups behalten", "Backups to keep")),
        ["MaxBackupDays"] = (0, 3650, Tr.T("Höchstens Tage alt", "Max. age in days")),
    };

    protected override void FillSettings(LinearLayout body)
    {
        F.Section(body, "Server");
        F.Text(body, Tr.T("Servername", "Server name"), Tr.T("„[RM]“ wird automatisch angehängt.", "“[RM]” is added automatically."),
            Str("ServerName"), v => Set("ServerName", v));
        Number(body, "MaxPlayers", Tr.T("Max. Spieler", "Max. players"), $"1–{GameData.MaxSlots}");

        F.Section(body, "Chat");
        Toggle(body, "EnableTextChat", Tr.T("Text-Chat", "Text chat"));
        Toggle(body, "EnableVoiceChat", Tr.T("Sprach-Chat", "Voice chat"));
        F.Choice(body, Tr.T("Sprach-Chat-Modus", "Voice chat mode"), null, ["Proximity", "Global"],
            v => v switch { "Proximity" => Tr.T("In der Nähe", "Proximity"), "Global" => Tr.T("Alle hören alle", "Global"), _ => v },
            Str("VoiceChatMode", "Proximity"), v => Set("VoiceChatMode", v));

        F.Section(body, "Tags", Tr.T("Damit Spieler deinen Server im Server-Browser finden.", "So players find your server in the server browser."));
        var tags = (Cfg["Tags"] as JsonArray)?.Select(t => J.Str(t)).ToHashSet() ?? [];
        foreach (var tag in GameData.ServerTags)
            F.Toggle(body, tag, null, tags.Contains(tag), on =>
            {
                if (on) tags.Add(tag); else tags.Remove(tag);
                Set("Tags", new JsonArray(GameData.ServerTags.Where(tags.Contains).Select(t => (JsonNode?)t).ToArray()));
            });

        F.Section(body, Tr.T("Automatik", "Automation"));
        Toggle(body, "AutoStartServer", Tr.T("Server mit dem Manager starten", "Start the server with the manager"),
            Tr.T("Startet den Server, sobald der Manager am Server-PC öffnet.", "Starts the server as soon as the manager opens on the server PC."));
        Toggle(body, "AutoRestartOnCrash", Tr.T("Nach Absturz neu starten", "Restart after a crash"));
        Toggle(body, "DailyRestartEnabled", Tr.T("Täglicher Neustart", "Daily restart"));
        F.Text(body, Tr.T("Uhrzeit für den Neustart", "Time of the restart"), "HH:mm", Str("DailyRestartTime", "05:00"),
            v => Set("DailyRestartTime", v.Trim()), hint: "05:00");
        Toggle(body, "AutoUpdateGame", Tr.T("Vor dem Start aktualisieren", "Update before starting"),
            Tr.T("Holt Enshrouded-Updates per SteamCMD, bevor der Server startet.", "Gets Enshrouded updates with SteamCMD before the server starts."));

        F.Section(body, "Backups");
        Number(body, "BackupIntervalMinutes", Tr.T("Automatisch sichern alle … Minuten", "Back up automatically every … minutes"), Tr.T("0 = aus", "0 = off"));
        Number(body, "MaxBackups", Tr.T("Backups behalten", "Backups to keep"), Tr.T("Ältere werden gelöscht. 0 = alle behalten.", "Older ones are deleted. 0 = keep all."));
        Number(body, "MaxBackupDays", Tr.T("Höchstens Tage alt", "Max. age in days"), Tr.T("0 = egal", "0 = any age"));

        body.AddView(Ui.Muted(Tr.T("Pfade, Netzwerk, Firewall und Fernzugriff stellst du direkt am Server-PC ein.",
                                   "Paths, network, firewall and remote access are set directly on the server PC.")), Ui.Lp(top: 14));
    }

    protected override async Task<string?> SaveAsync()
    {
        if (Str("ServerName").Trim().Length == 0) return Tr.T("Der Servername darf nicht leer sein.", "The server name must not be empty.");
        if (!F.IsTime(Str("DailyRestartTime"))) return Tr.T("Die Uhrzeit bitte als HH:mm, z. B. 05:00.", "Please enter the time as HH:mm, e.g. 05:00.");
        if (ApplyNumbers(Ranges) is { } error) return error;
        Cfg["DailyRestartTime"] = TimeSpan.ParseExact(Str("DailyRestartTime").Trim(), [@"hh\:mm", @"h\:mm"], CultureInfo.InvariantCulture).ToString(@"hh\:mm");
        await SendAsync();
        return null;
    }
}

sealed class GameRulesScreen(MainActivity a) : EnshroudedEditScreen(a, Tr.T("Spielregeln", "Game rules"))
{
    JsonObject _rules = [];
    readonly Dictionary<string, string> _typed = [];
    LinearLayout _rulesBox = null!;
    TextView _presetHelp = null!;

    static string PresetName(string p) => p switch
    {
        "Default" => Tr.T("Standard", "Default"),
        "Relaxed" => Tr.T("Entspannt", "Relaxed"),
        "Hard" => Tr.T("Schwer", "Hard"),
        "Survival" => Tr.T("Überleben", "Survival"),
        "Custom" => Tr.T("Eigene Regeln", "Custom"),
        _ => p,
    };

    protected override void FillSettings(LinearLayout body)
    {
        _typed.Clear();
        if (Cfg["GameSettings"] is JsonObject rules) _rules = rules;
        else Cfg["GameSettings"] = _rules = GameData.DefaultGameSettings();
        var preset = Str("GamePreset", "Default");

        F.Section(body, Tr.T("Voreinstellung", "Preset"));
        F.Choice(body, Tr.T("Schwierigkeit", "Difficulty"), null, GameData.Presets, PresetName, preset, v =>
        {
            Set("GamePreset", v);
            ShowRules();
        });
        _presetHelp = Ui.Muted("");
        body.AddView(_presetHelp, Ui.Lp(bottom: 4));
        _rulesBox = Ui.Column();
        body.AddView(_rulesBox);
        ShowRules();
    }

    void ShowRules()
    {
        var preset = Str("GamePreset", "Default");
        _presetHelp.Text = GameData.PresetDescriptions.TryGetValue(preset, out var d) ? d.Get(Tr.De) : "";
        _rulesBox.RemoveAllViews();
        if (preset != "Custom")
        {
            _rulesBox.AddView(Ui.Muted(Tr.T("Wähle „Eigene Regeln“, um jede Regel einzeln einzustellen.",
                                            "Choose “Custom” to set each rule yourself.")), Ui.Lp(top: 8));
            return;
        }
        var defaults = GameData.DefaultGameSettings();
        var keys = defaults.Select(p => p.Key).Concat(_rules.Select(p => p.Key)).Distinct().ToList();
        foreach (var (section, name) in GameData.Sections)
        {
            var inSection = keys.Where(k => (GameData.SettingLabels.TryGetValue(k, out var i) ? i.Section : "other") == section).ToList();
            if (inSection.Count == 0) continue;
            F.Section(_rulesBox, name.Get(Tr.De));
            foreach (var key in inSection) Rule(key, _rules[key] ?? defaults[key]);
        }
    }

    void Rule(string key, JsonNode? value)
    {
        var label = GameData.SettingLabels.TryGetValue(key, out var info) ? info.Label.Get(Tr.De) : key;
        var duration = GameData.DurationKeys.Contains(key);
        var range = GameData.Ranges.TryGetValue(key, out var r) ? r : ((double, double)?)null;
        var help = range is { } rr ? $"{J.Number(rr.Item1)}–{J.Number(rr.Item2)}{(duration ? Tr.T(" Minuten", " minutes") : "")}" : duration ? Tr.T("Minuten", "minutes") : null;
        if (value is JsonValue v && v.TryGetValue<bool>(out var b))
        {
            F.Toggle(_rulesBox, label, null, b, on => { _rules[key] = on; Touch(); });
        }
        else if (value is JsonValue s && s.TryGetValue<string>(out var text))
        {
            var choices = GameData.EnumChoices.TryGetValue(key, out var c) ? c : [text];
            F.Choice(_rulesBox, label, null, choices, x => x, text, x => { _rules[key] = x; Touch(); });
        }
        else
        {
            var n = J.Num(value) ?? 0;
            var shown = duration ? n / GameData.NanosPerMinute : n;
            var current = _typed.TryGetValue(key, out var t) ? t : J.Number(shown);
            F.Text(_rulesBox, label, help, current, x => { _typed[key] = x; Touch(); }, number: true);
        }
    }

    protected override async Task<string?> SaveAsync()
    {
        foreach (var (key, text) in _typed)
        {
            var label = GameData.SettingLabels.TryGetValue(key, out var info) ? info.Label.Get(Tr.De) : key;
            if (!F.TryNumber(text, out var d)) return Tr.T($"„{label}“: bitte eine Zahl eingeben.", $"“{label}”: please enter a number.");
            if (GameData.Ranges.TryGetValue(key, out var r) && (d < r.Min || d > r.Max))
                return Tr.T($"„{label}“: erlaubt ist {J.Number(r.Min)} bis {J.Number(r.Max)}.", $"“{label}”: allowed is {J.Number(r.Min)} to {J.Number(r.Max)}.");
            _rules[key] = GameData.DurationKeys.Contains(key) ? JsonValue.Create((long)Math.Round(d * GameData.NanosPerMinute))
                : d == Math.Floor(d) ? JsonValue.Create((long)d) : JsonValue.Create(d);
        }
        await SendAsync();
        _typed.Clear();
        return null;
    }
}

sealed class GroupsScreen(MainActivity a) : EnshroudedEditScreen(a, Tr.T("Gruppen & Passwörter", "Groups & passwords"))
{
    JsonArray _groups = [];
    readonly Dictionary<JsonObject, string> _slots = [];

    protected override void FillSettings(LinearLayout body)
    {
        if (Cfg["UserGroups"] is JsonArray groups) _groups = groups;
        else Cfg["UserGroups"] = _groups = GameData.DefaultUserGroups();
        body.AddView(Ui.Muted(Tr.T("Wer beim Beitreten das Passwort einer Gruppe eingibt, bekommt deren Rechte. Jede Gruppe braucht ein eigenes Passwort.",
                                   "Whoever enters a group's password when joining gets its rights. Every group needs its own password.")), Ui.Lp(top: 4, bottom: 6));
        foreach (var g in _groups.OfType<JsonObject>().ToList()) Group(body, g);
        var add = Ui.Button(Tr.T("+ Gruppe hinzufügen", "+ Add group"), () =>
        {
            _groups.Add(new JsonObject
            {
                ["name"] = Tr.T("Neue Gruppe", "New group"),
                ["password"] = "Group" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant(),
                ["canKickBan"] = false, ["canAccessInventories"] = false, ["canEditWorld"] = false,
                ["canEditBase"] = false, ["canExtendBase"] = false, ["reservedSlots"] = 0,
            });
            Touch();
            Rebuild(keepDirty: true);
        });
        body.AddView(add, Ui.Lp(top: 10));
    }

    void Group(LinearLayout body, JsonObject g)
    {
        F.Section(body, J.Str(g["name"], "?"));
        F.Text(body, "Name", null, J.Str(g["name"]), v => { g["name"] = v.Trim(); Touch(); });
        F.Text(body, Tr.T("Passwort", "Password"), null, J.Str(g["password"]), v => { g["password"] = v; Touch(); }, secret: true);
        foreach (var (key, label) in GameData.GroupPermissions)
            F.Toggle(body, label.Get(Tr.De), null, J.Bool(g[key]), on => { g[key] = on; Touch(); });
        F.Text(body, Tr.T("Reservierte Plätze", "Reserved slots"), Tr.T("Plätze, die für diese Gruppe frei bleiben.", "Slots kept free for this group."),
            _slots.TryGetValue(g, out var typed) ? typed : J.Number(J.Num(g["reservedSlots"]) ?? 0), v => { _slots[g] = v; Touch(); }, number: true);
        if (_groups.Count > 1)
        {
            var remove = Ui.Button(Tr.T("Gruppe entfernen", "Remove group"), () => _ = RemoveAsync(g), Ui.Kind.Danger);
            body.AddView(remove, Ui.Lp(Ui.Wrap, Ui.Wrap, top: 2));
        }
    }

    async Task RemoveAsync(JsonObject g)
    {
        if (!await Ui.ConfirmAsync(Tr.T("Gruppe entfernen?", "Remove the group?"),
                Tr.T($"„{J.Str(g["name"])}“ wird beim Speichern entfernt. Wer ihr Passwort nutzt, kommt dann nicht mehr auf den Server.",
                     $"“{J.Str(g["name"])}” is removed when you save. Whoever uses its password can no longer join."),
                Tr.T("Entfernen", "Remove"), danger: true)) return;
        _groups.Remove(g);
        _slots.Remove(g);
        Touch();
        Rebuild(keepDirty: true);
    }

    protected override async Task<string?> SaveAsync()
    {
        var list = _groups.OfType<JsonObject>().ToList();
        if (list.Any(g => J.Str(g["name"]).Trim().Length == 0)) return Tr.T("Jede Gruppe braucht einen Namen.", "Every group needs a name.");
        if (list.Select(g => J.Str(g["name"]).Trim().ToLowerInvariant()).Distinct().Count() != list.Count)
            return Tr.T("Zwei Gruppen haben denselben Namen.", "Two groups have the same name.");
        if (list.Any(g => J.Str(g["password"]).Length == 0)) return Tr.T("Jede Gruppe braucht ein Passwort.", "Every group needs a password.");
        if (list.Select(g => J.Str(g["password"])).Distinct().Count() != list.Count)
            return Tr.T("Zwei Gruppen haben dasselbe Passwort. Dann landen alle in derselben Gruppe.", "Two groups have the same password. Then everyone ends up in the same group.");
        foreach (var (g, text) in _slots)
        {
            if (!F.TryNumber(text, out var d) || d != Math.Floor(d) || d < 0 || d > GameData.MaxSlots)
                return Tr.T($"„{J.Str(g["name"])}“: reservierte Plätze 0 bis {GameData.MaxSlots}.", $"“{J.Str(g["name"])}”: reserved slots 0 to {GameData.MaxSlots}.");
            g["reservedSlots"] = (int)d;
        }
        await SendAsync();
        _slots.Clear();
        return null;
    }
}

/// <summary>Settings of one of the other servers, exactly as the profile page on the server PC shows them.</summary>
sealed class ProfileSettingsScreen(MainActivity a, string id, string name) : EditScreen(a, Tr.T("Einstellungen", "Settings"), name)
{
    JsonObject? _fields;
    string? _loadError;
    readonly Dictionary<string, JsonNode?> _values = [];
    JsonObject _auto = [];
    string? _name;

    protected override void Fill(LinearLayout body)
    {
        if (_fields is null)
        {
            body.AddView(Ui.Muted(_loadError ?? Tr.T("Lädt …", "Loading …")), Ui.Lp(top: 8));
            return;
        }
        _values.Clear();
        _name = null;
        _auto = (JsonObject)(_fields["auto"]?.DeepClone() ?? new JsonObject());
        var running = J.Bool(_fields["running"]);
        if (running)
        {
            var note = Ui.Card();
            note.AddView(Ui.Text(Tr.T("Der Server läuft", "The server is running"), 15, Pal.Flame, true));
            note.AddView(Ui.Muted(Tr.T("Spiel-Einstellungen kannst du erst ändern, wenn der Server aus ist. Die Automatik geht jederzeit.",
                                       "Game settings can only change while the server is off. Automation works any time.")), Ui.Lp(top: 4));
            body.AddView(note, Ui.Lp(top: 4, bottom: 4));
        }

        F.Section(body, Tr.T("Profil", "Profile"));
        F.Text(body, "Name", null, J.Str(_fields["name"]), v => { _name = v.Trim(); Touch(); });

        foreach (var group in (_fields["groups"] as JsonArray ?? []).OfType<JsonObject>())
        {
            F.Section(body, J.Str(group["title"]));
            foreach (var f in (group["fields"] as JsonArray ?? []).OfType<JsonObject>()) Field(body, f, !running);
        }

        F.Section(body, Tr.T("Automatik", "Automation"));
        AutoToggle(body, "DailyRestart", Tr.T("Täglicher Neustart", "Daily restart"));
        F.Text(body, Tr.T("Uhrzeit für den Neustart", "Time of the restart"), "HH:mm", J.Str(_auto["DailyRestartTime"], "05:00"),
            v => { _auto["DailyRestartTime"] = v.Trim(); Touch(); }, hint: "05:00");
        AutoToggle(body, "RestartOnCrash", Tr.T("Nach Absturz neu starten", "Restart after a crash"));
        AutoToggle(body, "AutoBackup", Tr.T("Automatisch sichern", "Back up automatically"));
        AutoNumber(body, "BackupIntervalMinutes", Tr.T("Sichern alle … Minuten", "Back up every … minutes"));
        AutoNumber(body, "BackupKeep", Tr.T("Backups behalten", "Backups to keep"));
        AutoNumber(body, "BackupKeepDays", Tr.T("Höchstens Tage alt", "Max. age in days"));
    }

    void AutoToggle(LinearLayout body, string key, string label) =>
        F.Toggle(body, label, null, J.Bool(_auto[key]), on => { _auto[key] = on; Touch(); });

    void AutoNumber(LinearLayout body, string key, string label) =>
        F.Text(body, label, null, J.Number(J.Num(_auto[key]) ?? 0), v => { _auto[key] = v.Trim(); Touch(); }, number: true);

    void Field(LinearLayout body, JsonObject f, bool enabled)
    {
        var key = J.Str(f["key"]);
        var label = J.Str(f["label"], key);
        var help = J.Str(f["help"]);
        var kind = J.Str(f["kind"], "Text");
        var value = J.Str(f["value"]);
        switch (kind)
        {
            case "Toggle":
                F.Toggle(body, label, help, J.Bool(f["checked"]), on => { _values[key] = on; Touch(); }, enabled);
                break;
            case "Choice":
                var choices = (f["choices"] as JsonArray ?? []).Select(c => J.Str(c)).ToList();
                F.Choice(body, label, help, choices, x => x, value, x => { _values[key] = x; Touch(); }, enabled);
                break;
            case "Integer" or "Decimal":
                var range = J.Num(f["min"]) is { } min && J.Num(f["max"]) is { } max ? $"{J.Number(min)}–{J.Number(max)}" : null;
                F.Text(body, label, string.Join(" · ", new[] { help, range }.Where(s => !string.IsNullOrEmpty(s))),
                    value, x => { _values[key] = x.Trim(); Touch(); }, number: true, enabled: enabled);
                break;
            default:
                F.Text(body, label, help, value, x => { _values[key] = x; Touch(); }, secret: kind == "Secret", enabled: enabled);
                break;
        }
    }

    public override void Shown() => _ = LoadAsync();

    async Task LoadAsync()
    {
        if (_fields is not null && Dirty) return;
        try
        {
            _fields = await S.Ask("p.fields", new JsonObject { ["id"] = id }, 30) as JsonObject;
            _loadError = null;
        }
        catch (Exception e)
        {
            _loadError = Ui.Error(e);
        }
        Rebuild();
    }

    protected override async Task<string?> SaveAsync()
    {
        if (_name is { Length: 0 }) return Tr.T("Der Name darf nicht leer sein.", "The name must not be empty.");
        if (!F.IsTime(J.Str(_auto["DailyRestartTime"]))) return Tr.T("Die Uhrzeit bitte als HH:mm, z. B. 05:00.", "Please enter the time as HH:mm, e.g. 05:00.");
        foreach (var key in new[] { "BackupIntervalMinutes", "BackupKeep", "BackupKeepDays" })
        {
            if (!F.TryNumber(J.Str(_auto[key]), out var d) || d < 0 || d != Math.Floor(d))
                return Tr.T("Die Backup-Werte bitte als ganze Zahlen ab 0.", "Please enter the backup values as whole numbers from 0.");
            _auto[key] = (int)d;
        }
        var values = new JsonObject();
        foreach (var (k, v) in _values) values[k] = v?.DeepClone();
        var answer = await S.Ask("p.save", new JsonObject { ["id"] = id, ["values"] = values, ["name"] = _name, ["auto"] = _auto.DeepClone() }, 60) as JsonObject;
        if (!J.Bool(answer?["ok"])) return J.Str(answer?["status"], Tr.T("Nicht gespeichert.", "Not saved."));
        _fields = await S.Ask("p.fields", new JsonObject { ["id"] = id }, 30) as JsonObject ?? _fields;
        A.RunOnUiThread(() => Rebuild());
        return null;
    }
}

/// <summary>The installed mods of a server: switch on/off, look for updates, update.</summary>
sealed class ModsScreen(MainActivity a, string id, string name) : Screen(a)
{
    LinearLayout _list = null!;
    TextView _summary = null!;
    Button _check = null!, _update = null!;
    JsonObject? _mods;
    bool _working;

    public override View Build()
    {
        var root = Ui.Column();
        root.AddView(Header("Mods", name, back: true, out _, out _));
        var body = Ui.Column();
        _summary = Ui.Muted(Tr.T("Lädt …", "Loading …"));
        body.AddView(_summary, Ui.Lp(bottom: 10));
        _check = Ui.Button(Tr.T("Nach Updates suchen", "Check for updates"), () => _ = Run("p.mods.check", 300));
        _update = Ui.Button(Tr.T("Alle aktualisieren", "Update all"), () => _ = Run("p.mods.update", 1800), Ui.Kind.Primary);
        var row = Ui.Row();
        row.AddView(_check, Ui.Lp(0, Ui.Wrap, 1, right: 5));
        row.AddView(_update, Ui.Lp(0, Ui.Wrap, 1, left: 5));
        body.AddView(row, Ui.Lp(bottom: 12));
        _list = Ui.Column();
        body.AddView(_list);
        body.AddView(Ui.Muted(Tr.T("Neue Mods suchst und installierst du im Mod-Browser des Managers am Server-PC.",
                                   "Find and install new mods in the manager's mod browser on the server PC.")), Ui.Lp(top: 12));
        root.AddView(Ui.Scroll(body, padTop: 4), Ui.Lp(Ui.Match, 0, 1));
        return root;
    }

    public override void Shown() => _ = Run("p.mods", 60);

    async Task Run(string op, int seconds, JsonObject? extra = null)
    {
        if (_working) return;
        _working = true;
        Render();
        try
        {
            var args = extra ?? new JsonObject();
            args["id"] = id;
            _mods = await S.Ask(op, args, seconds) as JsonObject ?? _mods;
        }
        catch (Exception e)
        {
            Ui.Toast(Ui.Error(e));
        }
        finally
        {
            _working = false;
            Render();
        }
    }

    void Render()
    {
        if (View is null) return;
        var canEdit = J.Bool(_mods?["canEdit"]);
        Ui.Enable(_check, !_working && _mods is not null);
        Ui.Enable(_update, !_working && canEdit);
        if (_mods is null) return;
        if (!J.Bool(_mods["available"]))
        {
            _summary.Text = Tr.T("Für diesen Server sind Mods gerade nicht verfügbar.", "Mods are not available for this server right now.");
            _list.RemoveAllViews();
            return;
        }
        _summary.Text = J.Str(_mods["summary"]) + (canEdit ? "" : "\n" + Tr.T("Zum Umschalten und Aktualisieren muss der Server aus sein.", "The server must be off to switch or update mods."));
        _list.RemoveAllViews();
        var list = (_mods["list"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        if (list.Count == 0) _list.AddView(Ui.Muted(Tr.T("Noch keine Mods installiert.", "No mods installed yet.")));
        foreach (var m in list)
        {
            var card = Ui.Card(16, 12);
            var head = Ui.Row();
            var texts = Ui.Column();
            texts.AddView(Ui.Text(J.Str(m["title"]), 16, Pal.Text, true));
            if (J.Str(m["details"]) is { Length: > 0 } details) texts.AddView(Ui.Muted(details, 13));
            head.AddView(texts, Ui.Lp(0, Ui.Wrap, 1, right: 8));
            var sw = new Switch(A) { Checked = J.Bool(m["enabled"]) };
            int[][] states = [[Android.Resource.Attribute.StateChecked], []];
            sw.ThumbTintList = new ColorStateList(states, [Pal.Ember.ToArgb(), Pal.Muted.ToArgb()]);
            sw.TrackTintList = new ColorStateList(states, [Color.Argb(120, 232, 119, 46).ToArgb(), Pal.Line.ToArgb()]);
            Ui.Enable(sw, !_working && canEdit && J.Bool(m["canToggle"]));
            var key = J.Str(m["key"]);
            sw.CheckedChange += (_, _) => _ = Run("p.mod.toggle", 120, new JsonObject { ["key"] = key });
            head.AddView(sw);
            card.AddView(head);
            if (J.Str(m["update"]) is { Length: > 0 } update) card.AddView(Ui.Text(update, 13.5f, Pal.Flame), Ui.Lp(top: 6));
            if (J.Str(m["warning"]) is { Length: > 0 } warning) card.AddView(Ui.Text(warning, 13.5f, Pal.Bad), Ui.Lp(top: 6));
            _list.AddView(card, Ui.Lp(bottom: 8));
        }
    }
}
