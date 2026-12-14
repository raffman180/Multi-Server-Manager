namespace Esm.App.Services;

/// <summary>One help chapter. Lines starting with "• " are shown as bullets.</summary>
public sealed record HelpSection(string Title, IReadOnlyList<string> Lines);

/// <summary>The guide on the Help page, German and English.</summary>
public static class HelpText
{
    public static IReadOnlyList<HelpSection> Sections(bool german) => german ? De : En;

    static readonly HelpSection[] De =
    [
        new("Server einrichten",
        [
            "Fehlt der Server noch, zeigt die Übersicht die drei Schritte der Einrichtung.",
            "• SteamCMD herunterladen, oder unter Einstellungen → Pfade eine vorhandene steamcmd.exe auswählen.",
            "• Server installieren: SteamCMD lädt den Dedicated Server (Steam-App 2278520, etwa 10 GB).",
            "• „Pfade suchen“ findet einen schon installierten Server und übernimmt dessen Einstellungen.",
            "Danach unter Gruppen mindestens für Admin ein eigenes Passwort setzen und in der Übersicht auf Starten klicken. Beim ersten Start erzeugt der Server die Welt, das dauert 1 bis 3 Minuten. „Online“ erscheint erst, wenn der Server Anfragen beantwortet.",
        ]),
        new("Port-Freigabe",
        [
            "Enshrouded braucht nur einen Port: den Query-Port, Standard UDP 15637.",
            "• Im Router UDP 15637 an die IP dieses PCs weiterleiten.",
            "• Einstellungen → Netzwerk → „Firewall freigeben“. Windows fragt einmal nach Admin-Rechten.",
            "Ohne Router-Freigabe können nur Spieler aus dem eigenen Netzwerk beitreten.",
        ]),
        new("Beitreten",
        [
            "• Im Spiel: Spielen → Beitreten → nach dem Servernamen suchen. Der Name endet automatisch auf [RM].",
            "• Oder „Search by IPv4 / Domain“ mit Adresse und Port, zum Beispiel name.duckdns.org:15637.",
            "• Danach das Passwort der gewünschten Gruppe eingeben. Das Passwort entscheidet, in welche Gruppe man kommt.",
        ]),
        new("Fernzugriff vom Gaming-PC",
        [
            "Der Manager auf dem Server-PC lässt sich von einem anderen PC im Heimnetz steuern, mit derselben Oberfläche.",
            "• Am Server-PC: Einstellungen → Fernzugriff → „Fernzugriff erlauben“ einschalten und „Firewall freigeben“ klicken. Den Zugangsschlüssel notieren.",
            "• Am anderen PC: die EXE in einen eigenen Ordner kopieren und starten. In der Einrichtung „Verbinden …“ wählen, den Server-PC aus der Liste nehmen und den Schlüssel eingeben.",
            "Danach verbindet sich der Manager bei jedem Start von selbst. Einstellungen, Spielregeln, Gruppen, Backups, JSON, Start und Stopp wirken direkt auf dem Server-PC; die Spieler, das Protokoll und CPU/RAM kommen live von dort. Pfade, Firewall und Windows-Autostart bleiben am Server-PC.",
            "Nur im Heimnetz: Verbindungen von außerhalb werden abgelehnt, alles ist verschlüsselt, und nach mehreren falschen Schlüsseln wird eine Adresse 5 Minuten gesperrt. Port 15640 deshalb nicht im Router freigeben.",
        ]),
        new("Gruppen und Rechte",
        [
            "Jede Gruppe hat ein eigenes Passwort und eigene Rechte. Für Admin und Freunde unterschiedliche Passwörter nehmen.",
            "• Kicken/Bannen: Spieler vom Server entfernen.",
            "• Truhen öffnen: fremde Truhen und Inventare benutzen.",
            "• Terrain ändern: Gelände abbauen und formen.",
            "• In Basis bauen: innerhalb fremder Basen bauen.",
            "• Basis erweitern: den Bereich eines Flammenaltars vergrößern.",
            "• Reservierte Plätze: bleiben für diese Gruppe frei, auch wenn der Server voll ist.",
        ]),
        new("Spielregeln",
        [
            "Presets: Default, Relaxed, Hard, Survival oder Custom. Nur bei Custom benutzt der Server die einzelnen Werte.",
            "Wer einen Wert ändert, stellt das Preset automatisch auf Custom.",
            "• Faktoren: 1 = normal, 2 = doppelt, 0,5 = halb.",
            "• Zeiten wie Tag- und Nachtlänge werden in Minuten angegeben.",
            "• Werte außerhalb des erlaubten Bereichs setzt der Manager auf die nächste Grenze.",
        ]),
        new("Wichtig",
        [
            "• Der Server schreibt enshrouded_server.json beim Beenden neu, der Manager bei jedem Start. Änderungen deshalb hier im Manager machen.",
            "• Stoppen speichert die Welt sauber (Strg+C an den Server). Den Server nicht im Task-Manager beenden, sonst geht ungespeicherter Fortschritt verloren.",
            "• Höchstens 16 Spieler. Der Server braucht etwa 6 bis 16 GB RAM, je nach Spielerzahl.",
        ]),
        new("Was der Manager zusätzlich kann",
        [
            "• Speichern: Jede Änderung wird nach einem Moment automatisch gespeichert. Die Leiste unten bestätigt das mit Uhrzeit; Strg+S speichert sofort.",
            "• Auto-Update: prüft bei jedem Start per SteamCMD auf Updates.",
            "• Absturz-Neustart: startet den Server nach einem Absturz neu.",
            "• Täglicher Neustart: zur eingestellten Uhrzeit, mit Warnung im Log 5 Minuten vorher.",
            "• Auto-Start und Windows-Autostart: zusammen läuft der Server nach einem PC-Neustart wieder, sobald sich jemand anmeldet.",
            "• Infobereich: Das Schließen-Kreuz legt den Manager neben die Uhr, der Server läuft weiter. Beenden über das Symbol dort.",
            "• Übernahme: Läuft der Server schon, wenn der Manager öffnet, übernimmt er ihn einfach.",
            "• Verbrauch: Unter der Flamme stehen CPU und RAM nur des Serverprozesses, nicht des ganzen PCs. CPU zählt wie im Task-Manager alle Kerne zusammen; die Spitze seit dem Start steht im Tooltip.",
            "• Backups: ZIP vom Savegame-Ordner im eingestellten Abstand, aufgeräumt nach Anzahl und Alter. Vor jedem Wiederherstellen entsteht ein Sicherheits-Backup.",
        ]),
    ];

    static readonly HelpSection[] En =
    [
        new("Setting up the server",
        [
            "While the server is missing, the overview shows the three setup steps.",
            "• Download SteamCMD, or pick an existing steamcmd.exe under Settings → Paths.",
            "• Install the server: SteamCMD downloads the dedicated server (Steam app 2278520, about 10 GB).",
            "• “Find paths” finds a server that is already installed and takes over its settings.",
            "Then set your own password for at least the Admin group under Groups and click Start on the overview. The first start generates the world, which takes 1 to 3 minutes. “Online” only shows once the server answers queries.",
        ]),
        new("Port forwarding",
        [
            "Enshrouded needs only one port: the query port, UDP 15637 by default.",
            "• In your router, forward UDP 15637 to this PC's IP.",
            "• Settings → Network → “Allow in firewall”. Windows asks for admin rights once.",
            "Without port forwarding only players on your own network can join.",
        ]),
        new("Joining",
        [
            "• In game: Play → Join → search for the server name. The name automatically ends with [RM].",
            "• Or use “Search by IPv4 / Domain” with address and port, for example name.duckdns.org:15637.",
            "• Then enter the password of the group you want. The password decides which group you join.",
        ]),
        new("Remote access from your gaming PC",
        [
            "The manager on the server PC can be controlled from another PC in your home network, with the same window.",
            "• On the server PC: Settings → Remote access → turn on “Allow remote access” and click “Allow in firewall”. Note the access key.",
            "• On the other PC: copy the EXE into a folder of its own and start it. In the setup choose “Connect …”, pick the server PC from the list and enter the key.",
            "From then on the manager connects by itself at every start. Settings, game rules, groups, backups, JSON, start and stop act directly on the server PC; players, the log and CPU/RAM come live from there. Paths, firewall and Windows autostart stay on the server PC.",
            "Home network only: connections from outside are refused, everything is encrypted, and after several wrong keys an address is locked out for 5 minutes. So do not forward port 15640 in your router.",
        ]),
        new("Groups and permissions",
        [
            "Every group has its own password and permissions. Use different passwords for admin and friends.",
            "• Kick/ban: remove players from the server.",
            "• Open chests: use other players' chests and inventories.",
            "• Edit terrain: dig and shape the terrain.",
            "• Build in base: build inside other players' bases.",
            "• Extend base: grow the area of a flame altar.",
            "• Reserved slots: kept free for this group even when the server is full.",
        ]),
        new("Game rules",
        [
            "Presets: Default, Relaxed, Hard, Survival or Custom. The server only uses the individual values with Custom.",
            "Changing a value switches the preset to Custom automatically.",
            "• Factors: 1 = normal, 2 = double, 0.5 = half.",
            "• Times such as day and night length are given in minutes.",
            "• Values outside the allowed range are set to the nearest limit.",
        ]),
        new("Important",
        [
            "• The server rewrites enshrouded_server.json when it shuts down, the manager on every start. So make your changes here in the manager.",
            "• Stop saves the world cleanly (Ctrl+C to the server). Don't end the server in Task Manager, or unsaved progress is lost.",
            "• At most 16 players. The server needs about 6 to 16 GB of RAM, depending on player count.",
        ]),
        new("What the manager adds",
        [
            "• Saving: every change is saved automatically after a moment. The bar at the bottom confirms it with the time; Ctrl+S saves at once.",
            "• Auto-update: checks for updates via SteamCMD on every start.",
            "• Crash restart: restarts the server after a crash.",
            "• Daily restart: at the time you set, with a warning in the log 5 minutes before.",
            "• Auto-start and Windows autostart: together the server comes back after a PC reboot as soon as someone signs in.",
            "• Notification area: the close button puts the manager next to the clock and the server keeps running. Exit from the icon there.",
            "• Takeover: if the server is already running when the manager opens, the manager simply takes it over.",
            "• Usage: under the flame you see CPU and RAM of the server process only, not of the whole PC. CPU counts all cores together like Task Manager; the peak since start is in the tooltip.",
            "• Backups: ZIP of the savegame folder at the interval you set, pruned by count and age. Every restore makes a safety backup first.",
        ]),
    ];
}
