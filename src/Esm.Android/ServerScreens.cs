using System.Text.Json.Nodes;
using Android.Graphics;
using Android.Views;
using Android.Widget;

namespace Esm.Mobile;

/// <summary>Shared look of a server page: status card, buttons, menu rows.</summary>
abstract class ServerScreen(MainActivity a) : Screen(a)
{
    protected LinearLayout Body = null!;
    protected TextView Title = null!;
    protected TextView Subtitle = null!;
    protected View StateDot = null!;
    protected TextView StateLabel = null!;
    protected LinearLayout Facts = null!;
    protected TextView Note = null!;
    protected bool Working;

    protected View BuildFrame(string title, string subtitle)
    {
        var root = Ui.Column();
        root.AddView(Header(title, subtitle, back: true, out Title, out Subtitle));
        Body = Ui.Column();

        var card = Ui.Card(18, 16);
        var row = Ui.Row();
        StateDot = Ui.Dot(Pal.Ash, 16);
        row.AddView(StateDot);
        StateLabel = Ui.Text("", 22, Pal.Text, true);
        row.AddView(StateLabel, Ui.Lp(0, Ui.Wrap, 1, left: 12));
        card.AddView(row);
        Facts = Ui.Column();
        card.AddView(Facts, Ui.Lp(top: 10));
        Note = Ui.Text("", 14, Pal.Muted);
        Note.Visibility = ViewStates.Gone;
        card.AddView(Note, Ui.Lp(top: 10));
        Body.AddView(card, Ui.Lp(bottom: 14));

        root.AddView(Ui.Scroll(Body, padTop: 4), Ui.Lp(Ui.Match, 0, 1));
        return root;
    }

    protected void SetState(string text, Color color)
    {
        StateLabel.Text = text;
        StateLabel.SetTextColor(color == Pal.Ash ? Pal.Muted : color);
        ((Android.Graphics.Drawables.GradientDrawable)StateDot.Background!).SetColor(color);
    }

    protected void SetFacts(params (string Label, string? Value)[] facts)
    {
        Facts.RemoveAllViews();
        foreach (var (label, value) in facts)
        {
            if (string.IsNullOrEmpty(value)) continue;
            var r = Ui.Row();
            r.AddView(Ui.Muted(label, 14), Ui.Lp(Ui.Dp(120), Ui.Wrap));
            var v = Ui.Text(value, 14.5f);
            r.AddView(v, Ui.Lp(0, Ui.Wrap, 1));
            Facts.AddView(r, Ui.Lp(top: 4));
        }
    }

    protected void SetNote(string? text, bool warn = false)
    {
        Note.Text = text ?? "";
        Note.SetTextColor(warn ? Pal.Flame : Pal.Muted);
        Note.Visibility = string.IsNullOrEmpty(text) ? ViewStates.Gone : ViewStates.Visible;
    }

    /// <summary>Two buttons side by side.</summary>
    protected LinearLayout Pair(Button left, Button right)
    {
        var r = Ui.Row();
        r.AddView(left, Ui.Lp(0, Ui.Wrap, 1, right: 5));
        r.AddView(right, Ui.Lp(0, Ui.Wrap, 1, left: 5));
        return r;
    }

    protected void MenuRow(LinearLayout parent, string title, string? sub, Action open)
    {
        var row = Ui.Row();
        row.Background = Ui.Pressable(Pal.Surface, 14);
        row.SetPadding(Ui.Dp(16), Ui.Dp(14), Ui.Dp(12), Ui.Dp(14));
        row.Clickable = true;
        var texts = Ui.Column();
        texts.AddView(Ui.Text(title, 16, Pal.Text, true));
        if (!string.IsNullOrEmpty(sub)) texts.AddView(Ui.Muted(sub));
        row.AddView(texts, Ui.Lp(0, Ui.Wrap, 1));
        row.AddView(Ui.Text("›", 24, Pal.Ash));
        row.Click += (_, _) => open();
        parent.AddView(row, Ui.Lp(bottom: 8));
    }

    /// <summary>Runs one request with the buttons locked; shows errors as a toast.</summary>
    protected async Task Act(Func<Task> work, string? done = null)
    {
        if (Working) return;
        Working = true;
        Refresh();
        try
        {
            await work();
            if (done is not null) Ui.Toast(done);
        }
        catch (Exception e)
        {
            Ui.Toast(Ui.Error(e));
        }
        finally
        {
            Working = false;
            Refresh();
        }
    }

    protected abstract void Refresh();

    protected static string Cpu(JsonNode? cpu) => J.Num(cpu) is { } c ? $"{c:0.#} %" : "—";
}

/// <summary>The Enshrouded server of the manager.</summary>
sealed class EnshroudedScreen(MainActivity a) : ServerScreen(a)
{
    Button _start = null!, _stop = null!, _restart = null!, _backup = null!;

    public override View Build()
    {
        var root = BuildFrame(S.EnshroudedName, "Enshrouded");
        _start = Ui.Button(Tr.T("Starten", "Start"), () => _ = Act(StartAsync), Ui.Kind.Primary);
        _stop = Ui.Button(Tr.T("Stoppen", "Stop"), () => _ = Act(StopAsync), Ui.Kind.Danger);
        _restart = Ui.Button(Tr.T("Neustart", "Restart"), () => _ = Act(RestartAsync));
        _backup = Ui.Button(Tr.T("Jetzt sichern", "Back up now"), () => _ = Act(async () =>
        {
            var file = J.Str(await S.Ask("backup.now", null, 600));
            Ui.Toast(file.Length > 0 ? Tr.T("Backup erstellt.", "Backup created.") : Tr.T("Kein Backup erstellt (noch kein Spielstand?).", "No backup created (no savegame yet?)."));
        }));
        Body.AddView(Pair(_start, _stop), Ui.Lp(bottom: 10));
        Body.AddView(S.Full ? Pair(_restart, _backup) : _restart, Ui.Lp(bottom: 6));

        Body.AddView(Ui.Heading(Tr.T("Mehr", "More")));
        MenuRow(Body, Tr.T("Protokoll", "Log"), Tr.T("Live-Ausgabe des Servers", "Live output of the server"),
            () => A.Show(new LogScreen(A, S.EnshroudedName, null)));
        MenuRow(Body, Tr.T("Spieler", "Players"), Tr.T("Wer gerade online ist", "Who is online right now"), () => A.Show(new PlayersScreen(A)));
        if (S.Full)
        {
            MenuRow(Body, Tr.T("Einstellungen", "Settings"), Tr.T("Name, Chat, Tags, Automatik, Backups", "Name, chat, tags, automation, backups"),
                () => A.Show(new EnshroudedSettingsScreen(A)));
            MenuRow(Body, Tr.T("Spielregeln", "Game rules"), Tr.T("Voreinstellung und eigene Regeln", "Preset and custom rules"),
                () => A.Show(new GameRulesScreen(A)));
            MenuRow(Body, Tr.T("Gruppen & Passwörter", "Groups & passwords"), Tr.T("Wer mit welchem Passwort was darf", "Who may do what with which password"),
                () => A.Show(new GroupsScreen(A)));
            MenuRow(Body, Tr.T("Backups", "Backups"), Tr.T("Wiederherstellen und löschen", "Restore and delete"), () => A.Show(new BackupsScreen(A)));
        }
        return root;
    }

    async Task StartAsync()
    {
        var ok = await S.Ask("start", null, 1800);
        if (ok is JsonValue v && v.TryGetValue<bool>(out var b) && !b)
            Ui.Toast(Tr.T("Der Server wurde nicht gestartet. Details stehen im Protokoll.", "The server was not started. See the log for details."));
    }

    async Task StopAsync()
    {
        if (!await Ui.ConfirmAsync(Tr.T("Server stoppen?", "Stop the server?"),
                Tr.T("Die Welt wird gespeichert, dann fährt der Server herunter. Alle Spieler werden getrennt.",
                     "The world is saved, then the server shuts down. All players are disconnected."),
                Tr.T("Stoppen", "Stop"), danger: true)) return;
        await S.Ask("stop", null, 600);
    }

    async Task RestartAsync()
    {
        if (!await Ui.ConfirmAsync(Tr.T("Server neu starten?", "Restart the server?"),
                Tr.T("Die Welt wird gespeichert, alle Spieler werden kurz getrennt.", "The world is saved, all players are briefly disconnected."),
                Tr.T("Neu starten", "Restart"))) return;
        await S.Ask("restart", null, 1800);
    }

    public override void Shown()
    {
        S.Changed += OnChanged;
        Refresh();
        Every(1000, () => { Refresh(); return Task.CompletedTask; });
        Every(10000, async () =>
        {
            if (S.State == "Online") S.Players = Session.ParsePlayers(await S.Ask("players", null, 20));
        });
    }

    public override void Hidden()
    {
        S.Changed -= OnChanged;
        base.Hidden();
    }

    void OnChanged(string what)
    {
        if (what is "settings") Title.Text = S.EnshroudedName;
        if (what is "state" or "res" or "info" or "backups" or "settings") Refresh();
    }

    protected override void Refresh()
    {
        if (!Live) return;
        var state = S.State;
        SetState(Ui.StateText(state), Pal.ForState(state));
        var res = S.Res;
        var running = state != "Offline";
        SetFacts(
            (Tr.T("Läuft seit", "Running for"), running ? J.Uptime(S.StartedAt) : null),
            (Tr.T("Spieler", "Players"), state == "Online" ? $"{S.Players.Count} / {J.Num(S.Settings["MaxPlayers"]) ?? 16}" : null),
            ("CPU", running && res is not null ? Cpu(res["cpu"]) : null),
            ("RAM", running && res is not null && J.Num(res["ram"]) is { } ram ? J.Bytes(ram) : null),
            (Tr.T("Letztes Backup", "Last backup"), S.LastBackup is { } lb ? lb.ToString(lb.Date == DateTime.Today ? "HH:mm" : "dd.MM. HH:mm") : null));
        SetNote(!S.EnshroudedReady ? Tr.T("Der Server ist auf dem Server-PC noch nicht eingerichtet.", "The server is not set up on the server PC yet.")
            : S.Pending && running ? Tr.T("Geänderte Einstellungen gelten nach dem nächsten Neustart.", "Changed settings apply after the next restart.") : null,
            warn: S.Pending || !S.EnshroudedReady);
        Ui.Enable(_start, !Working && state == "Offline" && S.EnshroudedReady);
        Ui.Enable(_stop, !Working && state is "Online" or "Starting");
        Ui.Enable(_restart, !Working && state == "Online");
        Ui.Enable(_backup, !Working && state is "Offline" or "Online");
    }
}

/// <summary>One of the other servers (Dragonwilds, Minecraft, Conan, Soulmask, own).</summary>
sealed class ProfileScreen(MainActivity a, string id) : ServerScreen(a)
{
    JsonObject _p = [];
    Button _start = null!, _stop = null!, _restart = null!, _backup = null!, _skip = null!;
    LinearLayout _menu = null!;
    bool _hasMods, _showsPlayers;

    public override View Build()
    {
        _p = S.Profile(id) ?? new JsonObject { ["id"] = id };
        var root = BuildFrame(J.Str(_p["name"]), J.Str(_p["gameName"]));
        _start = Ui.Button(Tr.T("Starten", "Start"), () => _ = Act(() => Command("p.start", 60)), Ui.Kind.Primary);
        _stop = Ui.Button(Tr.T("Stoppen", "Stop"), () => _ = Act(async () =>
        {
            if (await Ui.ConfirmAsync(Tr.T("Server stoppen?", "Stop the server?"),
                    Tr.T("Der Server speichert und fährt herunter. Alle Spieler werden getrennt.", "The server saves and shuts down. All players are disconnected."),
                    Tr.T("Stoppen", "Stop"), danger: true))
                await Command("p.stop", 60);
        }), Ui.Kind.Danger);
        _restart = Ui.Button(Tr.T("Neustart", "Restart"), () => _ = Act(async () =>
        {
            if (await Ui.ConfirmAsync(Tr.T("Server neu starten?", "Restart the server?"),
                    Tr.T("Alle Spieler werden kurz getrennt.", "All players are briefly disconnected."), Tr.T("Neu starten", "Restart")))
                await Command("p.restart", 60);
        }));
        _backup = Ui.Button(Tr.T("Jetzt sichern", "Back up now"), () => _ = Act(() => Command("p.backup", 60),
            Tr.T("Sicherung läuft – das Ergebnis steht im Protokoll.", "Backup running – the result shows in the log.")));
        _skip = Ui.Button(Tr.T("Nicht mehr aufs Speichern warten", "Stop waiting for the save"), () => _ = Act(async () =>
        {
            if (await Ui.ConfirmAsync(Tr.T("Nicht mehr warten?", "Stop waiting?"),
                    Tr.T("Der Server wird sofort beendet. Was seit dem letzten Speichern passiert ist, kann verloren gehen.",
                         "The server is shut down right away. Progress since the last save may be lost."),
                    Tr.T("Sofort beenden", "Shut down now"), danger: true))
                await Command("p.skip", 30);
        }), Ui.Kind.Danger);
        _skip.Visibility = ViewStates.Gone;
        Body.AddView(Pair(_start, _stop), Ui.Lp(bottom: 10));
        Body.AddView(S.Full ? Pair(_restart, _backup) : _restart, Ui.Lp(bottom: 10));
        Body.AddView(_skip, Ui.Lp(bottom: 6));
        Body.AddView(Ui.Heading(Tr.T("Mehr", "More")));
        _menu = Ui.Column();
        Body.AddView(_menu);
        BuildMenu();
        return root;
    }

    void BuildMenu()
    {
        _menu.RemoveAllViews();
        _hasMods = J.Bool(_p["hasMods"]);
        _showsPlayers = J.Bool(_p["showsPlayers"]);
        MenuRow(_menu, Tr.T("Protokoll", "Log"), Tr.T("Ausgabe des Servers", "Output of the server"),
            () => A.Show(new LogScreen(A, J.Str(_p["name"]), id)));
        if (J.Bool(_p["showsPlayers"]))
            MenuRow(_menu, Tr.T("Spieler", "Players"), Tr.T("Wer gerade online ist", "Who is online right now"),
                () => A.Show(new PlayersScreen(A, id, J.Str(_p["name"]))));
        if (!S.Full) return;
        MenuRow(_menu, Tr.T("Einstellungen", "Settings"), Tr.T("Spiel-Einstellungen und Automatik", "Game settings and automation"),
            () => A.Show(new ProfileSettingsScreen(A, id, J.Str(_p["name"]))));
        if (_hasMods)
            MenuRow(_menu, "Mods", Tr.T("Ein-/ausschalten und aktualisieren", "Switch on/off and update"),
                () => A.Show(new ModsScreen(A, id, J.Str(_p["name"]))));
    }

    async Task Command(string op, int seconds)
    {
        if (await S.Ask(op, new JsonObject { ["id"] = id }, seconds) is JsonObject summary && summary["id"] is not null)
        {
            S.UpdateProfile(summary);
            _p = summary;
        }
    }

    public override void Shown()
    {
        Refresh();
        Every(2000, async () =>
        {
            if (await S.Ask("p.get", new JsonObject { ["id"] = id }, 20) is JsonObject summary)
            {
                S.UpdateProfile(summary);
                _p = summary;
                if (J.Bool(_p["hasMods"]) != _hasMods || J.Bool(_p["showsPlayers"]) != _showsPlayers) BuildMenu();
                Refresh();
            }
        });
        Every(1000, () => { Refresh(); return Task.CompletedTask; });
    }

    protected override void Refresh()
    {
        if (!Live) return;
        var state = J.Str(_p["state"], "Offline");
        var running = J.Bool(_p["running"]);
        var trouble = J.Bool(_p["error"]) || J.Bool(_p["stuck"]);
        Title.Text = J.Str(_p["name"]);
        SetState(J.Str(_p["stateText"], Ui.StateText(state)), Pal.ForState(state, trouble));
        SetFacts(
            (Tr.T("Läuft seit", "Running for"), running ? J.Uptime(J.Time(_p["startedAt"])) : null),
            (Tr.T("Spieler", "Players"), J.ProfilePlayers(_p) ?? (running && J.Bool(_p["showsPlayers"]) ? Tr.T("wird ermittelt …", "checking …") : null)),
            ("CPU", running ? Cpu(_p["cpu"]) : null),
            ("RAM", running && J.Num(_p["ram"]) is { } ram ? J.Bytes(ram) : null),
            ("Ports", J.Str(_p["ports"])),
            (Tr.T("Gespeichert", "Saved"), J.Str(_p["lastSave"])),
            (Tr.T("Automatik", "Automation"), J.Str(_p["automation"])));
        var status = J.Str(_p["status"]);
        SetNote(J.Bool(_p["stuck"])
                ? Tr.T("Der Server reagiert nicht auf den Stopp. Beende ihn am Server-PC mit „Sofort beenden“.",
                       "The server does not react to the stop. End it on the server PC with “Kill now”.")
                : J.Bool(_p["installPending"]) ? Tr.T("Der Server ist noch nicht installiert. Das geht nur am Server-PC.", "The server is not installed yet. That only works on the server PC.")
                : status,
            warn: trouble || J.Bool(_p["installPending"]));
        _skip.Visibility = J.Bool(_p["waitingForSave"]) && S.Full ? ViewStates.Visible : ViewStates.Gone;
        Ui.Enable(_start, !Working && J.Bool(_p["canStart"]));
        Ui.Enable(_stop, !Working && J.Bool(_p["canStop"]));
        Ui.Enable(_restart, !Working && J.Bool(_p["canStop"]));
        Ui.Enable(_backup, !Working && J.Bool(_p["canBackup"]));
    }
}

/// <summary>The log: live from the manager for Enshrouded, fetched every two seconds for the other servers.</summary>
sealed class LogScreen(MainActivity a, string name, string? profileId) : Screen(a)
{
    TextView _text = null!;
    ScrollView _scroll = null!;
    List<string> _lines = [];

    public override View Build()
    {
        var root = Ui.Column();
        root.AddView(Header(Tr.T("Protokoll", "Log"), name, back: true, out _, out _));
        _text = Ui.Text("", 12.5f, Color.ParseColor("#D8D0C4"));
        _text.SetTypeface(Typeface.Monospace, TypefaceStyle.Normal);
        _text.SetTextIsSelectable(true);
        _text.SetLineSpacing(0, 1.05f);
        _scroll = new ScrollView(A) { FillViewport = true };
        _scroll.Background = Ui.Round(Pal.Console, 14, Pal.Line);
        _text.SetPadding(Ui.Dp(12), Ui.Dp(10), Ui.Dp(12), Ui.Dp(10));
        _scroll.AddView(_text, new ViewGroup.LayoutParams(Ui.Match, Ui.Wrap));
        root.AddView(_scroll, Ui.Lp(Ui.Match, 0, 1, left: 14, right: 14, bottom: 14, top: 4));
        return root;
    }

    public override void Shown()
    {
        if (profileId is null)
        {
            S.Changed += OnChanged;
            Show(S.Log);
        }
        else
        {
            Every(2000, async () =>
            {
                var o = await S.Ask("p.log", new JsonObject { ["id"] = profileId, ["lines"] = 400 }, 20);
                Show(o?["lines"] is JsonArray arr ? arr.Select(n => J.Str(n)).ToList() : []);
            });
        }
    }

    public override void Hidden()
    {
        S.Changed -= OnChanged;
        base.Hidden();
    }

    void OnChanged(string what)
    {
        if (what == "log") Show(S.Log);
    }

    void Show(List<string> lines)
    {
        if (!Live) return;
        if (_lines.Count == lines.Count && _lines.LastOrDefault() == lines.LastOrDefault() && _text.Length() > 0) return;
        _lines = lines.ToList();
        var atEnd = !_scroll.CanScrollVertically(1);
        _text.Text = _lines.Count == 0 ? Tr.T("Noch keine Ausgabe.", "No output yet.") : string.Join("\n", _lines.TakeLast(500));
        if (atEnd || _lines.Count < 40) _scroll.Post(() => _scroll.FullScroll(FocusSearchDirection.Down));
    }
}

/// <summary>Who is online: on the Enshrouded server (no profile id) or on a profile server.</summary>
sealed class PlayersScreen(MainActivity a, string? profileId = null, string? profileName = null) : Screen(a)
{
    LinearLayout _list = null!;
    bool _online, _known;
    int _count;
    List<(string Name, DateTime Since)> _players = [];

    public override View Build()
    {
        var root = Ui.Column();
        root.AddView(Header(Tr.T("Spieler", "Players"), profileName ?? S.EnshroudedName, back: true, out _, out _));
        _list = Ui.Column();
        root.AddView(Ui.Scroll(_list, padTop: 4), Ui.Lp(Ui.Match, 0, 1));
        return root;
    }

    public override void Shown() => Every(5000, async () =>
    {
        if (profileId is null)
        {
            if (S.State == "Online") S.Players = Session.ParsePlayers(await S.Ask("players", null, 20));
            _online = S.State == "Online";
            _known = true;
            _players = S.Players;
            _count = _players.Count;
        }
        else if (await S.Ask("p.get", new JsonObject { ["id"] = profileId }, 20) is JsonObject p && p["id"] is not null)
        {
            S.UpdateProfile(p);
            _online = J.Bool(p["running"]);
            _known = J.Num(p["players"]) is not null;
            _players = Session.ParsePlayers(p["playerList"]);
            _count = (int)(J.Num(p["players"]) ?? _players.Count);
        }
        Render();
    });

    void Render()
    {
        if (!Live) return;
        _list.RemoveAllViews();
        if (!_online)
        {
            _list.AddView(Ui.Muted(Tr.T("Der Server ist nicht online.", "The server is not online.")));
            return;
        }
        if (!_known)
        {
            _list.AddView(Ui.Muted(Tr.T("Die Spieler werden noch ermittelt …", "Still checking who is online …")));
            return;
        }
        if (_count == 0)
        {
            _list.AddView(Ui.Muted(Tr.T("Gerade ist niemand online.", "Nobody is online right now.")));
            return;
        }
        var unnamed = _count - _players.Count;
        if (unnamed > 0)
            _list.AddView(Ui.Muted(Tr.T($"{_count} Spieler online, davon {unnamed} ohne sichtbaren Namen.", $"{_count} players online, {unnamed} without a visible name.")), Ui.Lp(bottom: 8));
        foreach (var (name, since) in _players.OrderBy(p => p.Since))
        {
            var row = Ui.Row();
            row.Background = Ui.Round(Pal.Surface, 14);
            row.SetPadding(Ui.Dp(16), Ui.Dp(12), Ui.Dp(16), Ui.Dp(12));
            row.AddView(Ui.Dot(Pal.Flame, 9));
            row.AddView(Ui.Text(string.IsNullOrWhiteSpace(name) ? Tr.T("Unbekannter Spieler", "Unknown player") : name, 16), Ui.Lp(0, Ui.Wrap, 1, left: 12));
            row.AddView(Ui.Muted(Tr.T($"seit {J.Uptime(since)}", $"for {J.Uptime(since)}")));
            _list.AddView(row, Ui.Lp(bottom: 8));
        }
    }
}

/// <summary>The Enshrouded backups: restore (server must be off) and delete.</summary>
sealed class BackupsScreen(MainActivity a) : Screen(a)
{
    LinearLayout _list = null!;
    Button _now = null!;
    bool _working;

    public override View Build()
    {
        var root = Ui.Column();
        root.AddView(Header("Backups", S.EnshroudedName, back: true, out _, out _));
        var body = Ui.Column();
        _now = Ui.Button(Tr.T("Jetzt sichern", "Back up now"), () => _ = Run(async () =>
        {
            var file = J.Str(await S.Ask("backup.now", null, 600));
            Ui.Toast(file.Length > 0 ? Tr.T("Backup erstellt.", "Backup created.") : Tr.T("Kein Backup erstellt (noch kein Spielstand?).", "No backup created (no savegame yet?)."));
        }), Ui.Kind.Primary);
        body.AddView(_now, Ui.Lp(bottom: 6));
        body.AddView(Ui.Muted(Tr.T("Wiederherstellen geht nur, wenn der Server aus ist. Der aktuelle Spielstand wird vorher automatisch gesichert.",
                                   "Restoring only works while the server is off. The current savegame is backed up automatically first.")), Ui.Lp(bottom: 12));
        _list = Ui.Column();
        body.AddView(_list);
        root.AddView(Ui.Scroll(body, padTop: 4), Ui.Lp(Ui.Match, 0, 1));
        return root;
    }

    public override void Shown()
    {
        S.Changed += OnChanged;
        Render();
        _ = Run(async () => { S.ReplaceBackups(J.Objects(await S.Ask("backup.list"))); });
    }

    public override void Hidden()
    {
        S.Changed -= OnChanged;
        base.Hidden();
    }

    void OnChanged(string what)
    {
        if (what is "backups" or "state") Render();
    }

    async Task Run(Func<Task> work)
    {
        if (_working) return;
        _working = true;
        Render();
        try { await work(); }
        catch (Exception e) { Ui.Toast(Ui.Error(e)); }
        finally
        {
            _working = false;
            Render();
        }
    }

    void Render()
    {
        if (!Live) return;
        Ui.Enable(_now, !_working && S.State is "Offline" or "Online");
        _list.RemoveAllViews();
        if (S.Backups.Count == 0)
        {
            _list.AddView(Ui.Muted(Tr.T("Noch keine Backups.", "No backups yet.")));
            return;
        }
        foreach (var b in S.Backups.OrderByDescending(b => J.Time(b["t"])))
        {
            var path = J.Str(b["p"]);
            var when = J.Time(b["t"]);
            var file = path.Replace('\\', '/').Split('/').Last();
            var card = Ui.Card(16, 12);
            card.AddView(Ui.Text(when?.ToString("dd.MM.yyyy  HH:mm") ?? file, 16, Pal.Text, true));
            card.AddView(Ui.Muted($"{file} · {J.Bytes(J.Num(b["b"]) ?? 0)}"));
            var restore = Ui.Button(Tr.T("Wiederherstellen", "Restore"), () => _ = Run(async () =>
            {
                if (!await Ui.ConfirmAsync(Tr.T("Backup wiederherstellen?", "Restore this backup?"),
                        Tr.T($"Der Spielstand wird durch das Backup vom {when:dd.MM.yyyy HH:mm} ersetzt. Der aktuelle Stand wird vorher gesichert.",
                             $"The savegame is replaced by the backup from {when:yyyy-MM-dd HH:mm}. The current state is backed up first."),
                        Tr.T("Wiederherstellen", "Restore"), danger: true)) return;
                var ok = J.Bool(await S.Ask("backup.restore", new JsonObject { ["p"] = path }, 600));
                Ui.Toast(ok ? Tr.T("Backup wiederhergestellt.", "Backup restored.")
                            : Tr.T("Nicht wiederhergestellt. Ist der Server aus? Details stehen im Protokoll.", "Not restored. Is the server off? See the log for details."));
            }));
            var delete = Ui.Button(Tr.T("Löschen", "Delete"), () => _ = Run(async () =>
            {
                if (!await Ui.ConfirmAsync(Tr.T("Backup löschen?", "Delete this backup?"),
                        Tr.T("Das Backup wird endgültig gelöscht.", "The backup is deleted for good."), Tr.T("Löschen", "Delete"), danger: true)) return;
                await S.Ask("backup.delete", new JsonObject { ["p"] = path }, 60);
            }), Ui.Kind.Danger);
            Ui.Enable(restore, !_working && S.State == "Offline");
            Ui.Enable(delete, !_working);
            var row = Ui.Row();
            row.AddView(restore, Ui.Lp(0, Ui.Wrap, 1, right: 5));
            row.AddView(delete, Ui.Lp(0, Ui.Wrap, 1, left: 5));
            card.AddView(row, Ui.Lp(top: 10));
            _list.AddView(card, Ui.Lp(bottom: 10));
        }
    }
}
