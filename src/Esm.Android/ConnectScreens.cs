using System.Text.Json.Nodes;
using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using Esm.Core.Remote;

namespace Esm.Mobile;

/// <summary>Finds the manager in the home network or takes an address, and connects with the access key.</summary>
sealed class ConnectScreen(MainActivity a, bool autoConnect) : Screen(a)
{
    EditText _address = null!;
    EditText _key = null!;
    TextView _status = null!;
    LinearLayout _found = null!;
    TextView _foundHint = null!;
    Button _connect = null!;
    Button _search = null!;
    CancellationTokenSource? _cts;
    bool _first = true;
    bool _connecting;

    public override View Build()
    {
        var root = Ui.Column();

        var title = Ui.Row();
        title.AddView(Ui.Text("Multi Server Manager", 25, Pal.Text, true));
        title.AddView(Ui.Text("[RM]", 13, Pal.Ember, true), Ui.Lp(Ui.Wrap, Ui.Wrap, left: 8));
        root.AddView(title, Ui.Lp(top: 12));
        root.AddView(Ui.Muted(Tr.T("Fernbedienung für den Manager auf deinem Server-PC.",
                                   "Remote control for the manager on your server PC."), 15), Ui.Lp(top: 4));

        root.AddView(Ui.Heading(Tr.T("Im Heimnetz gefunden", "Found in your home network")));
        _found = Ui.Column();
        root.AddView(_found);
        _foundHint = Ui.Muted("");
        root.AddView(_foundHint, Ui.Lp(top: 2));
        _search = Ui.Button(Tr.T("Erneut suchen", "Search again"), () => _ = SearchAsync(), Ui.Kind.Flat);
        _search.SetPadding(0, Ui.Dp(8), Ui.Dp(8), Ui.Dp(8));
        root.AddView(_search, Ui.Lp(Ui.Wrap, Ui.Wrap));

        root.AddView(Ui.Heading(Tr.T("Verbinden", "Connect")));
        root.AddView(Ui.Muted(Tr.T("Adresse des Server-PCs", "Address of the server PC")), Ui.Lp(bottom: 6));
        _address = Ui.Input(Tr.T("z. B. 192.168.0.10 oder name.duckdns.org", "e.g. 192.168.0.10 or name.duckdns.org"), Prefs.Address, code: true);
        root.AddView(_address);
        root.AddView(Ui.Muted(Tr.T("Zugangsschlüssel", "Access key")), Ui.Lp(top: 14, bottom: 6));
        _key = Ui.Input("XXXX-XXXX-XXXX-XXXX", Prefs.Key, secret: true);
        root.AddView(Ui.SecretInput(_key));
        _connect = Ui.Button(Tr.T("Verbinden", "Connect"), () => _ = ConnectAsync(), Ui.Kind.Primary);
        root.AddView(_connect, Ui.Lp(top: 18));
        _status = Ui.Text("", 14, Pal.Muted);
        root.AddView(_status, Ui.Lp(top: 12));

        var help = Ui.Card();
        help.AddView(Ui.Text(Tr.T("So findest du den Schlüssel", "Where to find the key"), 15, Pal.Text, true));
        help.AddView(Ui.Muted(Tr.T(
            "Öffne am Server-PC den Multi Server Manager → Einstellungen → Fernzugriff. Schalte „Fernzugriff erlauben“ ein und tippe den Zugangsschlüssel hier ab. " +
            "Im Heimnetz findet die App den PC meist von selbst. Von unterwegs geht es nur, wenn am Server-PC der Zugriff über das Internet eingerichtet ist.",
            "On the server PC, open the Multi Server Manager → Settings → Remote access. Turn on “Allow remote access” and type the access key here. " +
            "In your home network the app usually finds the PC by itself. From outside it only works when internet access is set up on the server PC.")), Ui.Lp(top: 6));
        root.AddView(help, Ui.Lp(top: 26));

        return Ui.Scroll(root);
    }

    public override void Shown()
    {
        _ = SearchAsync();
        if (_first && autoConnect && Prefs.Address.Length > 0 && AccessKey.IsValid(Prefs.Key)) _ = ConnectAsync();
        _first = false;
    }

    public override void Hidden()
    {
        _cts?.Cancel();
        base.Hidden();
    }

    async Task SearchAsync()
    {
        Ui.Enable(_search, false);
        _foundHint.Text = Tr.T("Suche im WLAN …", "Searching the Wi-Fi …");
        var wifi = (Android.Net.Wifi.WifiManager?)A.ApplicationContext!.GetSystemService(Context.WifiService);
        var multicast = wifi?.CreateMulticastLock("esm-discovery");
        List<FoundManager> found;
        try
        {
            multicast?.SetReferenceCounted(false);
            multicast?.Acquire();
            found = await Task.Run(() => Discovery.SearchAsync(RemoteDefaults.Port, TimeSpan.FromSeconds(2.5)));
        }
        catch (Exception)
        {
            found = [];
        }
        finally
        {
            try { multicast?.Release(); } catch (Java.Lang.Exception) { }
        }
        if (View is null) return;
        _found.RemoveAllViews();
        foreach (var m in found.Where(m => !System.Net.IPAddress.IsLoopback(System.Net.IPAddress.Parse(m.Address))))
        {
            var card = Ui.Row();
            card.Background = Ui.Pressable(Pal.Surface, 14);
            card.SetPadding(Ui.Dp(16), Ui.Dp(12), Ui.Dp(12), Ui.Dp(12));
            card.Clickable = true;
            var texts = Ui.Column();
            texts.AddView(Ui.Text(m.Name, 16, Pal.Text, true));
            texts.AddView(Ui.Muted($"{m.Machine} · {m.Address}"));
            card.AddView(texts, Ui.Lp(0, Ui.Wrap, 1));
            card.AddView(Ui.Text("›", 24, Pal.Ash));
            card.Click += (_, _) =>
            {
                _address.Text = m.Port == RemoteDefaults.Port ? m.Address : $"{m.Address}:{m.Port}";
                if (AccessKey.IsValid(_key.Text)) _ = ConnectAsync();
                else
                {
                    _key.RequestFocus();
                    Status(Tr.T("Gib jetzt den Zugangsschlüssel ein.", "Now enter the access key."), false);
                }
            };
            _found.AddView(card, Ui.Lp(bottom: 8));
        }
        _foundHint.Text = found.Count > 0 ? "" : Tr.T(
            "Kein Manager gefunden. Ist dein Handy im selben WLAN wie der Server-PC und ist dort der Fernzugriff an? Du kannst die Adresse auch unten eintippen.",
            "No manager found. Is your phone on the same Wi-Fi as the server PC, and is remote access turned on there? You can also type the address below.");
        Ui.Enable(_search, true);
    }

    async Task ConnectAsync()
    {
        if (_connecting) return;
        var address = (_address.Text ?? "").Trim();
        var key = _key.Text ?? "";
        if (address.Length == 0)
        {
            Status(Tr.T("Gib die Adresse des Server-PCs ein.", "Enter the address of the server PC."), true);
            return;
        }
        if (!AccessKey.IsValid(key))
        {
            Status(Tr.T("Der Zugangsschlüssel hat 16 Zeichen, z. B. ABCD-EFGH-JKLM-NPQR.", "The access key has 16 characters, e.g. ABCD-EFGH-JKLM-NPQR."), true);
            return;
        }
        key = AccessKey.Format(key);
        _connecting = true;
        Ui.Enable(_connect, false);
        _connect.Text = Tr.T("Verbinde …", "Connecting …");
        Status("", false);
        _cts = new CancellationTokenSource();
        try
        {
            var session = await Session.ConnectAsync(A, address, key, _cts.Token);
            Prefs.Save(address, key);
            A.Attach(session);
            A.Show(new ListScreen(A), replace: true);
        }
        catch (RemoteConnectException e)
        {
            Status(e.Failure switch
            {
                ConnectFailure.WrongKey => Tr.T("Der Zugangsschlüssel passt nicht. Nach mehreren falschen Versuchen sperrt der Manager dieses Handy für 5 Minuten.",
                                                "The access key does not match. After several wrong tries the manager locks this phone out for 5 minutes."),
                ConnectFailure.Unreachable => Tr.T("Der Server-PC antwortet nicht. Läuft dort der Manager, ist der Fernzugriff an und ist dein Handy im selben WLAN?",
                                                   "The server PC does not answer. Is the manager running there, is remote access on, and is your phone on the same Wi-Fi?"),
                ConnectFailure.NotAManager => Tr.T("Unter dieser Adresse antwortet kein Multi Server Manager, oder dieses Handy ist nach zu vielen falschen Schlüsseln kurz gesperrt.",
                                                   "No Multi Server Manager answers at this address, or this phone is locked out for a while after too many wrong keys."),
                _ => Tr.T("Der Server-PC hat nicht rechtzeitig geantwortet.", "The server PC did not answer in time."),
            }, true);
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Status(Ui.Error(e), true);
        }
        finally
        {
            _connecting = false;
            Ui.Enable(_connect, true);
            _connect.Text = Tr.T("Verbinden", "Connect");
        }
    }

    void Status(string text, bool error)
    {
        _status.Text = text;
        _status.SetTextColor(error ? Pal.Bad : Pal.Muted);
    }
}

/// <summary>All servers of the manager: Enshrouded first, then the other profiles.</summary>
sealed class ListScreen(MainActivity a) : Screen(a)
{
    LinearLayout _list = null!;
    TextView _sub = null!;

    public override View Build()
    {
        var root = Ui.Column();
        var disconnect = Ui.Button(Tr.T("Trennen", "Disconnect"), () => _ = DisconnectAsync(), Ui.Kind.Flat);
        root.AddView(Header(Tr.T("Deine Server", "Your servers"), "", back: false, out _, out _sub, disconnect));
        var body = Ui.Column();
        if (!S.Full)
        {
            var note = Ui.Card();
            note.AddView(Ui.Text(Tr.T("Eingeschränkter Zugang", "Limited access"), 15, Pal.Flame, true));
            note.AddView(Ui.Muted(Tr.T($"Mit dem Zugang „{S.AccessName}“ kannst du Server starten, stoppen und das Protokoll lesen. Einstellungen, Backups und Mods brauchen einen Vollzugang.",
                                       $"With the access “{S.AccessName}” you can start and stop servers and read the log. Settings, backups and mods need full access.")), Ui.Lp(top: 4));
            body.AddView(note, Ui.Lp(bottom: 12));
        }
        _list = Ui.Column();
        body.AddView(_list);
        root.AddView(Ui.Scroll(body, padTop: 6), Ui.Lp(Ui.Match, 0, 1));
        return root;
    }

    public override void Shown()
    {
        S.Changed += OnChanged;
        Render();
        Every(3000, S.RefreshProfilesAsync);
        Every(10000, async () =>
        {
            if (S.State != "Offline") S.Players = Session.ParsePlayers(await S.Ask("players", null, 20));
            Render();
        });
        Every(1000, () => { UpdateClock(); return Task.CompletedTask; });
    }

    public override void Hidden()
    {
        S.Changed -= OnChanged;
        base.Hidden();
    }

    void OnChanged(string what)
    {
        if (what is "state" or "profiles" or "settings" or "info" or "res") Render();
    }

    readonly List<(TextView View, Func<string> Text)> _clocks = [];

    void UpdateClock()
    {
        foreach (var (view, text) in _clocks) view.Text = text();
    }

    async Task DisconnectAsync()
    {
        if (await Ui.ConfirmAsync(Tr.T("Trennen?", "Disconnect?"),
                Tr.T("Die App trennt die Verbindung. Adresse und Schlüssel bleiben gespeichert, die Server laufen weiter.",
                     "The app disconnects. Address and key stay saved; the servers keep running."),
                Tr.T("Trennen", "Disconnect")))
            A.Disconnect(forgetKey: false);
    }

    void Render()
    {
        if (!Live) return;
        _sub.Text = Tr.T($"Verbunden mit {S.Machine}", $"Connected to {S.Machine}");
        _sub.Visibility = ViewStates.Visible;
        _list.RemoveAllViews();
        _clocks.Clear();

        if (S.EnshroudedReady || S.State != "Offline")
        {
            var players = S.State == "Online" ? S.Players.Count : 0;
            var line = () => string.Join(" · ", new[]
            {
                "Enshrouded",
                Ui.StateText(S.State),
                S.State == "Online" ? Tr.T($"{players} Spieler", $"{players} players") : null,
                S.StartedAt is not null && S.State != "Offline" ? J.Uptime(S.StartedAt) : null,
            }.Where(x => x is not null));
            AddCard(S.EnshroudedName, line, Pal.ForState(S.State), () => A.Show(new EnshroudedScreen(A)));
        }

        foreach (var p in S.Profiles)
        {
            var id = J.Str(p["id"]);
            var state = J.Str(p["state"], "Offline");
            var started = J.Time(p["startedAt"]);
            var running = J.Bool(p["running"]);
            var players = J.Num(p["players"]);
            var line = () => string.Join(" · ", new[]
            {
                J.Str(p["gameName"]),
                J.Str(p["stateText"], Ui.StateText(state)),
                running && J.Bool(p["showsPlayers"]) && players is { } n ? Tr.T($"{n:0} Spieler", $"{n:0} players") : null,
                running && started is not null ? J.Uptime(started) : null,
            }.Where(x => !string.IsNullOrEmpty(x)));
            AddCard(J.Str(p["name"]), line!, Pal.ForState(state, J.Bool(p["error"]) || J.Bool(p["stuck"])), () => A.Show(new ProfileScreen(A, id)));
        }

        if (_list.ChildCount == 0)
            _list.AddView(Ui.Muted(Tr.T("Auf dem Server-PC ist noch kein Server eingerichtet.", "No server is set up on the server PC yet.")));
    }

    void AddCard(string title, Func<string> line, Color dot, Action open)
    {
        var card = Ui.Row();
        card.Background = Ui.Pressable(Pal.Surface, 16);
        card.SetPadding(Ui.Dp(16), Ui.Dp(14), Ui.Dp(12), Ui.Dp(14));
        card.Clickable = true;
        card.AddView(Ui.Dot(dot, 12));
        var texts = Ui.Column();
        var name = Ui.Text(title, 17, Pal.Text, true);
        name.SetSingleLine(true);
        name.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        texts.AddView(name);
        var sub = Ui.Muted(line());
        texts.AddView(sub);
        _clocks.Add((sub, line));
        card.AddView(texts, Ui.Lp(0, Ui.Wrap, 1, left: 14));
        card.AddView(Ui.Text("›", 26, Pal.Ash));
        card.Click += (_, _) => open();
        _list.AddView(card, Ui.Lp(bottom: 10));
    }
}
