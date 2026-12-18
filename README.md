# Multi Server Manager [RM]

Windows-Manager für Enshrouded, RuneScape: Dragonwilds, Conan Exiles, Minecraft Java und Soulmask. Oberfläche auf Deutsch und Englisch.

## Einstieg

1. Starte die **Multi Server Manager.exe** aus dem Ordner **publish**. Die vorhandene Enshrouded-Installation verwendet weiterhin **manager_config.json** aus demselben Ordner.
2. Klicke neben der Serverauswahl auf **+**, wähle das Spiel und klicke **Neu installieren**. Der Manager legt den Ordner unter **publish\servers** an und lädt die Serverdateien. Über **Vorhandenen Ordner wählen** bindest du einen bereits installierten Server ein.
3. Passe die Einstellungen an und speichere sie. Vorhandene Spielkonfigurationen werden aus ihrem jeweiligen Serverordner gelesen. Profile und ihre Startparameter stehen in **server_profiles.json** neben der EXE.
4. Über **Übersicht** startest, stoppst oder überwachst du das ausgewählte Profil. Andere Profile können parallel laufen, wenn ihre Ports frei sind.

Beende eine zuvor geöffnete Ausgabe des Managers über das Symbol im Infobereich, bevor du die neue EXE im selben Ordner startest. Die Einzelinstanz gilt pro Konfigurationsordner.

## Spielserver aktualisieren

Wähle am Server-PC das Profil, stoppe den Server und klicke in der **Übersicht** neben **Starten** auf **Server aktualisieren**. Der Manager sichert vorhandene Spielstände vor dem Update. Fortschritt und Ergebnis siehst du im Protokoll oder in der Statuszeile. Der Server bleibt aus, bis du ihn startest.

- **Dragonwilds, Conan Exiles, Soulmask und Enshrouded** erhalten Updates über SteamCMD. Bei Conan gilt die im Profil gespeicherte Edition. Für Enshrouded muss SteamCMD unter **Einstellungen → Pfade** eingerichtet sein.
- **Minecraft Java** zeigt die neueste stabile Minecraft-Version für den gewählten Servertyp vor der Bestätigung an. Prüfe vorher die Kompatibilität deiner Mods und Plugins. Für eine bestimmte Version nutze **Einstellungen → Installieren / aktualisieren**.
- Bei einem **eigenen Server** ohne bekannten Updateweg ist der Knopf ausgeblendet.

| Spiel | Installation und Einstellungen |
| --- | --- |
| Enshrouded | Vorhandene Seiten für SteamCMD, Spielregeln, Gruppen, Spieler, JSON und Backups. |
| RuneScape: Dragonwilds | SteamCMD 4019830. Besitzer-ID aus dem Spiel, Servername, aktive Welt, Admin- und Weltpasswort, Plattformen, Speicherintervall und Spielport (UDP). Unter **Welten** siehst du alle Welten mit Schwierigkeit und Speicherzeit, aktivierst eine davon oder importierst eine im Spiel erstellte Welt. Schwierigkeit und Weltregeln stehen in der Welt selbst. Unter Public suchst du nach dem Weltnamen. |
| Conan Exiles | SteamCMD 443030 mit Enhanced oder Legacy. Gut 50 Einstellungen in Abschnitten: Server, Zugang, PvP, Erfahrung, Ernten, Herstellen, Überleben, Kampf, Bauen, Tag und Nacht, Purge, Gefolge, Chat und Ports. Dazu ein Editor für Engine.ini, Game.ini, ServerSettings.ini und modlist.txt. |
| Minecraft Java | Servertyp Vanilla, Paper, Fabric, NeoForge oder Forge für eine gewählte Version; der Manager lädt und installiert ihn. Vorhandene JARs und win_args.txt können gestartet werden. Bei der Installation richtet der Manager passend zur Minecraft-Version ein portables Eclipse Temurin ein. Java-Version, JAR oder win_args.txt, RAM, die wichtigsten server.properties in Abschnitten, EULA und Serverkonsole sind im Profil erreichbar. |
| Soulmask | SteamCMD 3017310 für Windows. Name, Karte, PvE/PvP, Slots, Passwörter, Mods, Speicher- und Backup-Intervall, Clan-Größe und Ports als Startparameter. Rund 40 Spielregeln aus GameXishu.json (Erfahrung, Ernte, Tiere, Bauen, Überfälle …); die Datei entsteht beim ersten Serverstart. |
| Eigener Server | Windows-EXE, Startargumente, optionaler Stoppbefehl und relative Pfade zu einer Konfigurationsdatei und dem Weltordner. |

Die Einstellungsseite jedes Profils hat eine Suche. Spieleinstellungen änderst du bei gestopptem Server; sie gelten ab dem nächsten Start.

## Mods

Die Seite **Mods** gibt es für Minecraft, Conan Exiles und Soulmask. Dragonwilds und Enshrouded haben keine offiziellen Server-Mods.

- **Minecraft:** Mods (Fabric, NeoForge, Forge) oder Plugins (Paper) mit Name und Version aus der Datei, ein- und ausschalten, entfernen (Papierkorb), eigene .jar-Dateien hinzufügen. Der **Mod-Browser** sucht auf Modrinth nur Mods, die zu Servertyp und Minecraft-Version passen, und installiert benötigte Mods mit. Updates werden über die Prüfsumme der Datei gefunden.
- **Conan Exiles:** Workshop-Link oder ID eingeben; SteamCMD lädt den Mod, der Manager kopiert die .pak-Dateien nach ConanSandbox\Mods und schreibt modlist.txt. Reihenfolge = Ladereihenfolge. Auf Wunsch werden die Mods vor jedem Start aktualisiert.
- **Soulmask:** Workshop-Mods als Liste; der Server lädt sie beim Start selbst (Startparameter -mod).
- Der Workshop-Browser zeigt beliebte Mods und Suchergebnisse aus dem öffentlichen Steam Workshop. Bei Conan zeigt Steam die Liste nur nach Anmeldung (Altersabfrage); dort öffnet der Manager den Workshop im Browser, und du fügst den Link ein.

## Stoppen, Automatik und Sicherungen

- **Stoppen:** Der Manager meldet „gestoppt“ erst, wenn der Serverprozess wirklich beendet ist. Läuft er weiter, zeigt die Übersicht das mit PID an und bietet „Weiter warten“ oder „Hart beenden“.
- **Dragonwilds** speichert beim Beenden nicht. Der Manager wartet deshalb vor dem Stoppen auf die nächste automatische Speicherung (abschaltbar, in der Übersicht überspringbar). Der Server läuft im versteckten Konsolenfenster des Managers und wird mit Strg+C sauber beendet. Seine Ausgabe steht nur im Protokoll des Managers; taucht das Konsolenfenster doch auf, blendet der Manager es wieder aus.
- **Übernahme:** Läuft ein Server aus dem Profilordner schon, wenn der Manager startet, übernimmt der Manager ihn.
- **Automatik pro Profil:** täglicher Neustart zur eingestellten Uhrzeit, Neustart nach Absturz (höchstens dreimal in 15 Minuten) und automatische Sicherungen mit Abstand, Anzahl und Höchstalter. Ein von dir gestoppter Server bleibt aus. Stopp, Neustart und Sicherung laufen nie gleichzeitig.
- **Sicherungen bei laufendem Server:** Dragonwilds direkt nach einer Speicherung des Spiels, Minecraft mit save-off/save-all/save-on, Conan und Soulmask als stimmige Kopie der Datenbank (Soulmask vorher mit saveworld). Eigene Server werden für die Sicherung kurz gestoppt. Manuelle Sicherungen bleiben beim Aufräumen immer erhalten.

Bei Minecraft umfasst ein Backup den Ordner aus **level-name**. Separate Paper- oder Plugin-Welten brauchen eigene Backups.

## Fernzugriff

Ein anderer PC oder die Android-App kann den Manager fernsteuern (Einstellungen → Fernzugriff), standardmäßig nur im Heimnetz.

- **Zugänge:** Jede Person bekommt einen eigenen Schlüssel mit „Voller Zugriff“ oder „Nur Starten & Stoppen“. Ein Zugang lässt sich einzeln entfernen.
- **Internet:** „Auch über das Internet erlauben“ öffnet den Manager für Verbindungen von außen. Dafür muss im Router **TCP 15640** an den Server-PC weitergeleitet sein, und die Firewall-Regel fürs Internet muss angelegt werden. Die Verbindung ist verschlüsselt; nach 8 falschen Schlüsseln wird eine Adresse 5 Minuten gesperrt.

## Android-App

**MultiServerManager.apk** (Android 8 oder neuer) ist eine Fernbedienung für den Manager auf dem Server-PC. Sie zeigt alle Server – Enshrouded und die Profile – mit Status, Laufzeit, CPU/RAM und Live-Protokoll.

- **Steuern:** Starten, Stoppen und Neu starten. Dazu „Jetzt sichern“, die Spielerliste und „Nicht mehr aufs Speichern warten“.
- **Einstellen:** Mit vollem Zugriff alle Einstellungen eines Profils samt Automatik. Bei Enshrouded außerdem Name, Chat, Tags, Automatik, Backups, Spielregeln, Gruppen-Passwörter und Wiederherstellen. Installierte Mods lassen sich umschalten und aktualisieren.
- **Mit „Nur Starten & Stoppen“:** Server sehen, starten, stoppen und das Protokoll lesen.

**Einrichten:**
1. Am Server-PC „Fernzugriff erlauben“ einschalten.
2. Die APK aufs Handy laden und öffnen. Android fragt einmal, ob die Quelle **unbekannte Apps installieren** darf.
3. Die App findet den Server-PC im WLAN von selbst. Falls nicht, die Adresse eintippen.
4. Den Zugangsschlüssel eingeben.

Von unterwegs geht es wie beim PC nur mit „Auch über das Internet erlauben“. Neue Mods installieren, Server einrichten und Pfade ändern geht nur am Server-PC.

## Build

.NET 10 SDK installieren und **Build.bat** ausführen. Der Build prüft die Tests ohne produktive Spielserver und erzeugt eine eigenständige Windows-x64-EXE in **publish**.

Die Android-App baut **BuildAndroid.bat**. Sie braucht den .NET-Workload `android` (`dotnet workload install android`), das Android-SDK und ein JDK; beides bringen die Android-Werkzeuge von Visual Studio mit. Beim ersten Lauf entsteht ein eigener Signaturschlüssel in `%USERPROFILE%\.esm-android`. Diesen Schlüssel aufheben: Updates der App müssen mit demselben Schlüssel signiert sein.

## Server-Dokumentation

- [Jagex: Dedicated Servers für Dragonwilds](https://dragonwilds.runescape.com/news/how-to-dedicated-servers)
- [Funcom: Conan Exiles Dedicated Servers](https://www.conanexiles.com/dedicated-servers/)
- [Conan Exiles Dedicated Server: Steam-Versionen](https://steamdb.info/app/443030/depots/)
- [Eclipse Adoptium: Portables Temurin](https://adoptium.net/installation/archives)
- [Mojang: Minecraft Java Dedicated Server](https://www.minecraft.net/en-us/download/server)
- [Soulmask Wiki: Private Server](https://soulmask.fandom.com/wiki/Private_Server)
- [Modrinth API](https://docs.modrinth.com/api/)
- [Fabric](https://fabricmc.net/use/server/) · [NeoForge](https://neoforged.net/) · [Forge](https://files.minecraftforge.net/) · [Paper](https://papermc.io/downloads/paper)
