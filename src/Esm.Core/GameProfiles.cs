using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Esm.Core;

public enum ProfileGame { Dragonwilds, ConanExiles, MinecraftJava, Soulmask, Custom }
public enum FieldKind { Text, Secret, Integer, Decimal, Toggle, Choice }

/// <param name="Group">Section on the settings page (server, access, world, save, network, xp, …).</param>
public sealed record GameField(string Key, string De, string En, string Default, FieldKind Kind = FieldKind.Text,
    string? File = null, string? Section = null, double Min = 0, double Max = 0, string[]? Choices = null,
    string Group = "server", string? HelpDe = null, string? HelpEn = null, bool Hidden = false)
{
    public bool IsJson => File?.EndsWith(".json", StringComparison.OrdinalIgnoreCase) == true;
}

public sealed record GameDefinition(string Name, string? SteamId, string[] Executables, string? LogPath,
    string? WorldPath, string[] Files, GameField[] Fields, string? Guide);

public sealed record GameProfile
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public ProfileGame Game { get; init; }
    public bool InstallPending { get; init; }
    public string Name { get; set; } = "";
    public string Folder { get; set; } = "";
    public string Executable { get; set; } = "";
    public string Arguments { get; set; } = "";
    public string Java { get; set; } = "java.exe";
    public string Jar { get; set; } = "server.jar";
    public bool UseJavaArgsFile { get; set; }
    public int MemoryMb { get; set; } = 4096;
    public string MinecraftVersion { get; set; } = "";
    public string CustomConfig { get; set; } = "";
    public string CustomWorld { get; set; } = "";
    public string StopCommand { get; set; } = "";
    public Dictionary<string, string> Startup { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Minecraft: Vanilla, Paper, Fabric, NeoForge or Forge. Empty = recognised from the server files.</summary>
    public string ServerType { get; set; } = "";
    /// <summary>Conan Exiles: fetch Workshop mod updates with SteamCMD before every start.</summary>
    public bool UpdateModsOnStart { get; set; } = true;

    // Automation (per profile). Defaults keep existing profiles unchanged: everything off.
    public bool DailyRestart { get; set; }
    public string DailyRestartTime { get; set; } = "05:00";
    public bool RestartOnCrash { get; set; }
    public bool AutoBackup { get; set; }
    public int BackupIntervalMinutes { get; set; } = 60;
    public int BackupKeep { get; set; } = 20;
    public int BackupKeepDays { get; set; } = 14;
    /// <summary>Dragonwilds does not save when it shuts down: wait for its next autosave before stopping.</summary>
    public bool WaitForSaveOnStop { get; set; } = true;

    public GameDefinition Definition => GameProfiles.Definition(Game);
}

public static class GameProfiles
{
    const string DragonIni = @"RSDragonwilds\Saved\Config\WindowsServer\DedicatedServer.ini";
    const string DragonEngine = @"RSDragonwilds\Saved\Config\WindowsServer\Engine.ini";
    const string DragonSection = "/Script/Dominion.DedicatedServerSettings";
    const string ConanConfig = @"ConanSandbox\Saved\Config\WindowsServer\";
    const string ConanEngine = ConanConfig + "Engine.ini";
    const string ConanSettings = ConanConfig + "ServerSettings.ini";
    const string ConanGame = ConanConfig + "Game.ini";
    const string Minecraft = "server.properties";
    const string SoulmaskConfig = @"WS\Saved\Config\WindowsServer\";
    public const string SoulmaskGameplay = @"WS\Saved\GameplaySettings\GameXishu.json";

    static readonly Dictionary<ProfileGame, GameDefinition> Games = new()
    {
        [ProfileGame.Dragonwilds] = new("RuneScape: Dragonwilds", "4019830",
            [@"RSDragonwilds\Binaries\Win64\RSDragonwildsServer-Win64-Shipping.exe", "RSDragonwildsServer.exe", "RSDragonwilds.exe"],
            @"RSDragonwilds\Saved\Logs\RSDragonwilds.log", @"RSDragonwilds\Saved\SaveGames", [DragonIni, DragonEngine],
            [
                Dragon("ServerName", "Servername", "Server name", "Dragonwilds Server", group: "server",
                    "Name in der Serverliste im Spiel.", "Name shown in the in-game server list."),
                Dragon("OwnerId", "Besitzer-ID", "Owner ID", "", group: "server",
                    "Deine Spieler-ID aus den Spieleinstellungen (ganz unten). Der Besitzer verwaltet Server und Welt im Spiel.",
                    "Your Player ID from the in-game settings (at the bottom). The owner manages the server and world in-game."),
                Dragon("DefaultWorldName", "Aktive Welt", "Active world", "Ashenfall", group: "world",
                    "Welt, die der Server lädt. Gibt es keinen Spielstand mit diesem Namen, legt der Server eine neue Welt an.",
                    "World the server loads. If no save has this name, the server creates a new world."),
                Dragon("WorldPassword", "Weltpasswort", "World password", "", group: "access",
                    "Leer lassen für eine offene Welt. Ersetzt das Passwort, das in der Welt gespeichert ist.",
                    "Leave empty for an open world. Replaces the password stored in the world.", FieldKind.Secret),
                Dragon("AdminPassword", "Admin-Passwort", "Admin password", "", group: "access",
                    "Schaltet die Serververwaltung im Spiel frei (Kicken, Bannen, Admins).",
                    "Unlocks in-game server management (kick, ban, admins).", FieldKind.Secret),
                Dragon("PlatformPolicy", "Plattformen", "Platforms", "Crossplay", group: "access",
                    "Crossplay lässt alle Plattformen zu, sonst nur die gewählte.",
                    "Crossplay allows every platform, otherwise only the selected one.", FieldKind.Choice,
                    ["Crossplay", "PC", "PlayStation", "Xbox", "Nintendo"]),
                new("dom.StateSaveFrequencyMins", "Automatisch speichern alle … Minuten", "Autosave every … minutes", "5", FieldKind.Integer,
                    DragonEngine, "ConsoleVariables", 1, 60, Group: "save",
                    HelpDe: "Dragonwilds speichert die Welt nur in diesem Abstand und nicht beim Beenden. Kürzer = weniger Verlust nach einem Absturz.",
                    HelpEn: "Dragonwilds saves the world only at this interval, not when it shuts down. Shorter = less lost after a crash."),
                Dragon("bAllowSendingCrashDumps", "Absturzberichte an Jagex senden", "Send crash reports to Jagex", "True", group: "advanced",
                    null, null, FieldKind.Toggle),
                Port("Port", "Spielport (UDP)", "Game port (UDP)", "7777"),
            ], "https://dragonwilds.runescape.com/news/how-to-dedicated-servers"),

        [ProfileGame.ConanExiles] = new("Conan Exiles", "443030",
            [@"ConanSandbox\Binaries\Win64\ConanSandboxServer-Win64-Shipping.exe", "ConanSandboxServer.exe"],
            @"ConanSandbox\Saved\Logs\ConanSandbox.log", @"ConanSandbox\Saved",
            [ConanEngine, ConanSettings, ConanGame, @"ConanSandbox\Mods\modlist.txt"],
            [
                new("Edition", "Steam-Version", "Steam edition", "Enhanced", FieldKind.Choice, Choices: ["Enhanced", "Legacy"],
                    HelpDe: "Bestimmt, welche Serverversion SteamCMD installiert.", HelpEn: "Selects the server branch SteamCMD installs."),
                new("ServerName", "Servername", "Server name", "Conan Exiles Server", File: ConanEngine, Section: "OnlineSubsystem"),
                new("MaxPlayers", "Spielerlimit", "Player limit", "40", FieldKind.Integer, ConanGame, "/Script/Engine.GameSession", 1, 200),
                Conan("ServerMessageOfTheDay", "Nachricht des Tages", "Message of the day", "", FieldKind.Text, "server"),
                Conan("ServerCommunity", "Community-Typ", "Community type", "0", FieldKind.Integer, "server", 0, 5,
                    "0 keine · 1 Puristen · 2 Entspannt · 3 Hardcore · 4 Rollenspiel · 5 Experimentell",
                    "0 none · 1 purist · 2 relaxed · 3 hardcore · 4 role play · 5 experimental"),
                Conan("serverRegion", "Region", "Region", "0", FieldKind.Integer, "server", 0, 5,
                    "0 Europa · 1 Nordamerika · 2 Asien · 3 Australien · 4 Südamerika · 5 Japan",
                    "0 Europe · 1 North America · 2 Asia · 3 Australia · 4 South America · 5 Japan"),
                Conan("MaxNudity", "Nacktheit", "Nudity", "0", FieldKind.Integer, "server", 0, 2,
                    "0 keine · 1 teilweise · 2 vollständig", "0 none · 1 partial · 2 full"),
                new("ServerPassword", "Serverpasswort", "Server password", "", FieldKind.Secret, ConanEngine, "OnlineSubsystem", Group: "access",
                    HelpDe: "Leer lassen für einen offenen Server.", HelpEn: "Leave empty for an open server."),
                Conan("AdminPassword", "Admin-Passwort", "Admin password", "", FieldKind.Secret, "access"),
                Conan("IsBattlEyeEnabled", "BattlEye", "BattlEye", "False", FieldKind.Toggle, "access"),
                Conan("PVPEnabled", "PvP erlauben", "Allow PvP", "False", FieldKind.Toggle, "pvp"),
                Conan("RestrictPVPTime", "PvP nur zu festen Zeiten", "PvP only at set times", "False", FieldKind.Toggle, "pvp"),
                Conan("PVPBlitzServer", "Blitz-Modus", "Blitz mode", "False", FieldKind.Toggle, "pvp",
                    helpDe: "Schnellerer Fortschritt für kurze PvP-Runden.", helpEn: "Faster progression for short PvP rounds."),
                Conan("CanDamagePlayerOwnedStructures", "Gebäude von Spielern beschädigen", "Damage player structures", "True", FieldKind.Toggle, "pvp"),
                Mul("FriendlyFireDamageMultiplier", "Schaden an Clanmitgliedern", "Friendly fire damage", "pvp", "0.25"),
                Mul("PlayerXPRateMultiplier", "Erfahrung gesamt", "Overall experience", "xp"),
                Mul("PlayerXPTimeMultiplier", "Erfahrung über Zeit", "Experience over time", "xp"),
                Mul("PlayerXPKillMultiplier", "Erfahrung für Kills", "Experience from kills", "xp"),
                Mul("PlayerXPHarvestMultiplier", "Erfahrung beim Ernten", "Experience from harvesting", "xp"),
                Mul("PlayerXPCraftMultiplier", "Erfahrung beim Herstellen", "Experience from crafting", "xp"),
                Mul("HarvestAmountMultiplier", "Erntemenge", "Harvest amount", "gather"),
                Mul("ResourceRespawnSpeedMultiplier", "Nachwachsen von Ressourcen", "Resource respawn speed", "gather"),
                Mul("ItemConvertionMultiplier", "Herstellungszeit", "Crafting time", "craft",
                    helpDe: "Kleiner = schneller.", helpEn: "Lower = faster."),
                Mul("FuelBurnTimeMultiplier", "Brenndauer von Brennstoff", "Fuel burn time", "craft"),
                Mul("DurabilityMultiplier", "Haltbarkeit", "Durability", "craft"),
                Mul("ItemSpoilRateScale", "Verderben von Gegenständen", "Item spoil rate", "craft"),
                Mul("StaminaCostMultiplier", "Ausdauerverbrauch", "Stamina cost", "survival"),
                Mul("PlayerActiveHungerMultiplier", "Hunger (aktiv)", "Hunger (active)", "survival"),
                Mul("PlayerIdleHungerMultiplier", "Hunger (untätig)", "Hunger (idle)", "survival"),
                Mul("PlayerActiveThirstMultiplier", "Durst (aktiv)", "Thirst (active)", "survival"),
                Mul("PlayerIdleThirstMultiplier", "Durst (untätig)", "Thirst (idle)", "survival"),
                Conan("DropEquipmentOnDeath", "Ausrüstung beim Tod fallen lassen", "Drop equipment on death", "True", FieldKind.Toggle, "survival"),
                Conan("EverybodyCanLootCorpse", "Alle dürfen Leichen plündern", "Everybody can loot corpses", "True", FieldKind.Toggle, "survival"),
                Conan("LogoutCharactersRemainInTheWorld", "Ausgeloggte Figuren bleiben in der Welt", "Logged-out characters stay in the world", "True", FieldKind.Toggle, "survival"),
                Mul("PlayerDamageMultiplier", "Schaden von Spielern", "Player damage", "combat"),
                Mul("PlayerDamageTakenMultiplier", "Erlittener Schaden von Spielern", "Player damage taken", "combat"),
                Mul("NPCDamageMultiplier", "Schaden von NPCs", "NPC damage", "combat"),
                Mul("NPCDamageTakenMultiplier", "Erlittener Schaden von NPCs", "NPC damage taken", "combat"),
                Mul("NPCRespawnMultiplier", "Wiederbelebung von NPCs", "NPC respawn", "combat"),
                Conan("AvatarsDisabled", "Avatare abschalten", "Disable avatars", "False", FieldKind.Toggle, "combat"),
                Mul("BuildingDamageMultiplier", "Schaden an Gebäuden", "Building damage", "building"),
                Mul("BuildingDecayTimeMultiplier", "Zeit bis Gebäude verfallen", "Building decay time", "building"),
                Conan("DisableBuildingAbandonment", "Verfall von Gebäuden abschalten", "Disable building decay", "False", FieldKind.Toggle, "building"),
                Mul("LandClaimRadiusMultiplier", "Bauschutz-Radius", "Land claim radius", "building"),
                Conan("ContainersIgnoreOwnership", "Alle dürfen Kisten öffnen", "Everybody can open containers", "False", FieldKind.Toggle, "building"),
                Mul("ThrallConversionMultiplier", "Zeit zum Brechen von Sklaven", "Thrall conversion time", "followers"),
                Mul("DayCycleSpeedScale", "Tageszyklus", "Day cycle speed", "daynight"),
                Mul("DayTimeSpeedScale", "Tagesdauer-Tempo", "Daytime speed", "daynight"),
                Mul("NightTimeSpeedScale", "Nachtdauer-Tempo", "Nighttime speed", "daynight"),
                Mul("DawnDuskSpeedScale", "Dämmerungs-Tempo", "Dawn and dusk speed", "daynight"),
                Conan("EnablePurge", "Purge (Angriffswellen)", "Purge", "True", FieldKind.Toggle, "raids"),
                Conan("ChatHasGlobal", "Globaler Chat", "Global chat", "True", FieldKind.Toggle, "chat"),
                Conan("ChatLocalRadius", "Reichweite des lokalen Chats", "Local chat radius", "5000", FieldKind.Integer, "chat", 0, 1000000),
                Conan("ChatMaxMessageLength", "Maximale Nachrichtenlänge", "Maximum message length", "512", FieldKind.Integer, "chat", 1, 4096),
                Port("Port", "Spielport (UDP)", "Game port (UDP)", "7777", ConanEngine, "URL", 65534,
                    "Der Pinger nutzt zusätzlich diesen Port + 1.", "The pinger also uses this port + 1."),
                Port("GameServerQueryPort", "Query-Port (UDP)", "Query port (UDP)", "27015", ConanEngine, "OnlineSubsystemNull"),
            ], "https://www.conanexiles.com/dedicated-servers/"),

        [ProfileGame.MinecraftJava] = new("Minecraft Java", null, [], null, null, [Minecraft, "eula.txt"],
            [
                Prop("motd", "Beschreibung (MOTD)", "Description (MOTD)", "A Minecraft Server", FieldKind.Text, "server"),
                Prop("max-players", "Spielerlimit", "Player limit", "20", FieldKind.Integer, "server", 1, 100000),
                Prop("gamemode", "Spielmodus", "Game mode", "survival", FieldKind.Choice, "gameplay", choices: ["survival", "creative", "adventure", "spectator"]),
                Prop("force-gamemode", "Spielmodus beim Beitreten erzwingen", "Force game mode on join", "false", FieldKind.Toggle, "gameplay"),
                Prop("difficulty", "Schwierigkeit", "Difficulty", "easy", FieldKind.Choice, "gameplay", choices: ["peaceful", "easy", "normal", "hard"]),
                Prop("hardcore", "Hardcore", "Hardcore", "false", FieldKind.Toggle, "gameplay"),
                Prop("pvp", "PvP", "PvP", "true", FieldKind.Toggle, "gameplay"),
                Prop("spawn-monsters", "Monster erscheinen", "Spawn monsters", "true", FieldKind.Toggle, "gameplay"),
                Prop("allow-flight", "Fliegen erlauben", "Allow flight", "false", FieldKind.Toggle, "gameplay",
                    helpDe: "Nötig für manche Mods und Plugins, sonst werden Spieler gekickt.", helpEn: "Needed by some mods and plugins, or players get kicked."),
                Prop("spawn-protection", "Schutzradius um den Spawn", "Spawn protection radius", "16", FieldKind.Integer, "gameplay", 0, 1000),
                Prop("level-name", "Weltordner", "World folder", "world", FieldKind.Text, "world"),
                Prop("level-seed", "Seed für eine neue Welt", "Seed for a new world", "", FieldKind.Text, "world"),
                Prop("level-type", "Welttyp für eine neue Welt", "World type for a new world", "minecraft:normal", FieldKind.Choice, "world",
                    choices: ["minecraft:normal", "minecraft:flat", "minecraft:large_biomes", "minecraft:amplified"]),
                Prop("generate-structures", "Strukturen erzeugen", "Generate structures", "true", FieldKind.Toggle, "world"),
                Prop("allow-nether", "Nether erlauben", "Allow the Nether", "true", FieldKind.Toggle, "world"),
                Prop("max-world-size", "Maximale Weltgröße (Radius)", "Maximum world size (radius)", "29999984", FieldKind.Integer, "world", 1, 29999984),
                Prop("online-mode", "Konten verifizieren", "Verify accounts", "true", FieldKind.Toggle, "access",
                    helpDe: "Aus = auch nicht gekaufte Konten können beitreten. Nur hinter einem Proxy abschalten.",
                    helpEn: "Off = unverified accounts can join. Only turn off behind a proxy."),
                Prop("white-list", "Whitelist", "Whitelist", "false", FieldKind.Toggle, "access"),
                Prop("enforce-whitelist", "Whitelist sofort durchsetzen", "Enforce whitelist", "false", FieldKind.Toggle, "access"),
                Prop("enforce-secure-profile", "Signierte Chat-Profile verlangen", "Require signed chat profiles", "true", FieldKind.Toggle, "access"),
                Prop("op-permission-level", "Rechte-Stufe für Operatoren", "Operator permission level", "4", FieldKind.Integer, "access", 1, 4),
                Prop("player-idle-timeout", "Untätige Spieler kicken nach … Minuten", "Kick idle players after … minutes", "0", FieldKind.Integer, "access", 0, 100000,
                    "0 = nie", "0 = never"),
                Prop("hide-online-players", "Spielerliste in der Serverliste verbergen", "Hide player list in the server list", "false", FieldKind.Toggle, "access"),
                Prop("view-distance", "Sichtweite (Chunks)", "View distance (chunks)", "10", FieldKind.Integer, "performance", 3, 32),
                Prop("simulation-distance", "Simulationsdistanz (Chunks)", "Simulation distance (chunks)", "10", FieldKind.Integer, "performance", 3, 32),
                Prop("entity-broadcast-range-percentage", "Sichtweite für Kreaturen (%)", "Entity view range (%)", "100", FieldKind.Integer, "performance", 10, 1000),
                Prop("sync-chunk-writes", "Chunks synchron schreiben", "Synchronous chunk writes", "true", FieldKind.Toggle, "performance"),
                Port("server-port", "Spielport (TCP)", "Game port (TCP)", "25565", Minecraft),
                Prop("server-ip", "Bind-Adresse", "Bind address", "", FieldKind.Text, "network",
                    helpDe: "Leer lassen, außer der PC hat mehrere Netzwerkadressen.", helpEn: "Leave empty unless this PC has several network addresses."),
                Prop("enable-status", "In der Serverliste antworten", "Answer server list pings", "true", FieldKind.Toggle, "network"),
                Prop("enable-command-block", "Befehlsblöcke", "Command blocks", "false", FieldKind.Toggle, "advanced"),
                Prop("resource-pack", "Ressourcenpaket (URL)", "Resource pack (URL)", "", FieldKind.Text, "advanced"),
                Prop("require-resource-pack", "Ressourcenpaket verlangen", "Require resource pack", "false", FieldKind.Toggle, "advanced"),
            ], "https://www.minecraft.net/en-us/download/server"),

        [ProfileGame.Soulmask] = new("Soulmask", "3017310",
            [@"WS\Binaries\Win64\WSServer-Win64-Shipping.exe", "WSServer.exe"],
            @"WS\Saved\Logs\WS.log", @"WS\Saved\Worlds",
            [SoulmaskGameplay, SoulmaskConfig + "GameUserSettings.ini", SoulmaskConfig + "Game.ini", SoulmaskConfig + "Engine.ini"],
            [
                new("SteamServerName", "Servername", "Server name", "Soulmask Server"),
                new("MaxPlayers", "Spielerlimit", "Player limit", "20", FieldKind.Integer, Min: 1, Max: 70),
                new("Map", "Karte", "Map", "Level01_Main", FieldKind.Choice, Choices: ["Level01_Main", "DLC_Level01_Main"], Group: "world",
                    HelpDe: "Level01_Main = Hauptkarte · DLC_Level01_Main = Schiffsbruch-Insel (DLC).",
                    HelpEn: "Level01_Main = main map · DLC_Level01_Main = Shifting Sands (DLC)."),
                new("Mode", "Spielmodus", "Game mode", "pve", FieldKind.Choice, Choices: ["pve", "pvp"], Group: "world"),
                new("Mods", "Mods (Workshop-IDs, mit Komma)", "Mods (workshop IDs, comma separated)", "", Group: "world", Hidden: true),
                new("PSW", "Serverpasswort", "Server password", "", FieldKind.Secret, Group: "access",
                    HelpDe: "Leer lassen für einen offenen Server.", HelpEn: "Leave empty for an open server."),
                new("adminpsw", "Admin-Passwort", "Admin password", "", FieldKind.Secret, Group: "access"),
                new("GongHuiMaxMember", "Maximale Stammesgröße", "Maximum tribe size", "10", FieldKind.Integer, Min: 1, Max: 100, Group: "access"),
                new("saving", "Automatisch speichern alle … Sekunden", "Autosave every … seconds", "600", FieldKind.Integer, Min: 60, Max: 3600, Group: "save"),
                new("backup", "Eigene Sicherung des Spiels alle … Sekunden", "Game's own backup every … seconds", "900", FieldKind.Integer, Min: 300, Max: 86400, Group: "save"),
                Xishu("ExpRatio", "Erfahrung gesamt", "Overall experience", "1", "xp"),
                Xishu("ShaGuaiExpRatio", "Erfahrung für Kämpfe", "Experience from combat", "1", "xp"),
                Xishu("CaiJiExpRatio", "Erfahrung beim Sammeln", "Experience from gathering", "1", "xp"),
                Xishu("ZhiZuoExpRatio", "Erfahrung beim Herstellen", "Experience from crafting", "1", "xp"),
                Xishu("MJExpRatio", "Erfahrung der Maske", "Mask experience", "1", "xp"),
                Xishu("MaxLevel", "Höchststufe", "Maximum level", "60", "xp", FieldKind.Integer, 1, 200),
                Xishu("CaiJiDiaoLuoRatio", "Ertrag beim Sammeln", "Gathering yield", "1", "gather"),
                Xishu("FaMuDiaoLuoRatio", "Ertrag beim Holzfällen", "Wood yield", "1", "gather"),
                Xishu("CaiKuangDiaoLuoRatio", "Ertrag beim Bergbau", "Mining yield", "1", "gather"),
                Xishu("DongWuShiTiDiaoLuoRatio", "Beute von Tieren", "Animal loot", "1", "gather"),
                Xishu("BaoXiangDropRatio", "Inhalt von Truhen", "Chest loot", "1", "gather"),
                Xishu("ZhiZuoTimeRatio", "Herstellungszeit", "Crafting time", "1", "craft", helpDe: "Kleiner = schneller.", helpEn: "Lower = faster."),
                Xishu("NaiJiuXiShu", "Verschleiß", "Wear", "1", "craft", helpDe: "Kleiner = Gegenstände halten länger.", helpEn: "Lower = items last longer."),
                Xishu("ShiWuXiaoHaoRatio", "Hunger", "Hunger", "1", "survival"),
                Xishu("ShuiXiaoHaoRatio", "Durst", "Thirst", "1", "survival"),
                Xishu("ShengMingHuiFuRatio", "Lebensregeneration", "Health regeneration", "1", "survival"),
                Xishu("TiLiHuiFuRatio", "Ausdauerregeneration", "Stamina regeneration", "1", "survival"),
                Xishu("PlayerDeathCantDropItemKaiGuan", "Gegenstände beim Tod behalten", "Keep items on death", "0", "survival", FieldKind.Toggle),
                Xishu("DamageYeShengRatio", "Schaden an Wildtieren und Feinden", "Damage to wildlife and enemies", "1", "combat"),
                Xishu("BeDamageByYeShengRatio", "Erlittener Schaden durch Wildtiere und Feinde", "Damage taken from wildlife and enemies", "1", "combat"),
                Xishu("PVP_ShangHaiRatio_JinZhan", "PvP-Schaden Nahkampf", "PvP melee damage", "0.4", "pvp"),
                Xishu("PVP_ShangHaiRatio_YuanCheng", "PvP-Schaden Fernkampf", "PvP ranged damage", "0.4", "pvp"),
                Xishu("JianZhuFuLanKaiGuan", "Gebäude verfallen", "Buildings decay", "1", "building", FieldKind.Toggle),
                Xishu("JianZhuFuLanMul", "Verfallstempo", "Decay speed", "1", "building"),
                Xishu("GongJiJianZhuDamageRatio", "Schaden an Gebäuden", "Building damage", "1", "building"),
                Xishu("YunXuOtherDaKaiXiangZi", "Andere dürfen Truhen öffnen", "Others can open chests", "0", "building", FieldKind.Toggle),
                Xishu("RuQinKaiGuan", "Überfälle auf Basen", "Base raids", "1", "raids", FieldKind.Toggle),
                Xishu("RuQinBeginHour", "Überfälle ab (Uhr)", "Raids from (hour)", "0", "raids", FieldKind.Integer, 0, 24),
                Xishu("RuQinEndHour", "Überfälle bis (Uhr)", "Raids until (hour)", "24", "raids", FieldKind.Integer, 0, 24),
                Xishu("GeRenMaxZhaoMuCount", "Stammesleute pro Spieler", "Tribesmen per player", "6", "followers", FieldKind.Integer, 0, 100),
                Xishu("GongHuiMaxZhaoMuCount", "Stammesleute pro Stamm", "Tribesmen per tribe", "50", "followers", FieldKind.Integer, 0, 1000),
                Xishu("GeRenMaxDongWuCount", "Tiere pro Spieler", "Animals per player", "50", "followers", FieldKind.Integer, 0, 1000),
                Xishu("AddRenKeDuRatio", "Zähmen und Anerkennung", "Taming and recognition", "1", "followers"),
                Xishu("DongWuShengZhangRatio", "Wachstum von Tieren", "Animal growth", "50", "followers", max: 1000),
                Xishu("ZuoWuShengZhangRatio", "Wachstum von Pflanzen", "Crop growth", "1", "followers"),
                Xishu("GameWorldTimePower", "Tempo der Spielzeit", "Game time speed", "24", "daynight", FieldKind.Integer, 1, 240),
                Xishu("GameWorldDayTimePortion", "Anteil Tag", "Daytime share", "0.7", "daynight", max: 0.95,
                    helpDe: "0,7 = 70 % Tag, 30 % Nacht.", helpEn: "0.7 = 70 % day, 30 % night."),
                Port("Port", "Spielport (UDP)", "Game port (UDP)", "8777"),
                Port("QueryPort", "Query-Port (UDP)", "Query port (UDP)", "27015"),
                Port("EchoPort", "Lokaler Wartungsport (TCP)", "Local maintenance port (TCP)", "18888", helpDe:
                    "Darüber speichert und stoppt der Manager den Server. Nicht im Router freigeben.",
                    helpEn: "The manager saves and stops the server through it. Do not forward it in the router."),
            ], "https://soulmask.fandom.com/wiki/Private_Server"),

        [ProfileGame.Custom] = new("Custom", null, [], null, null, [], [], null),
    };

    static GameField Dragon(string key, string de, string en, string value, string group, string? helpDe, string? helpEn,
        FieldKind kind = FieldKind.Text, string[]? choices = null)
        => new(key, de, en, value, kind, DragonIni, DragonSection, Choices: choices, Group: group, HelpDe: helpDe, HelpEn: helpEn);

    static GameField Conan(string key, string de, string en, string value, FieldKind kind, string group, double min = 0, double max = 0,
        string? helpDe = null, string? helpEn = null)
        => new(key, de, en, value, kind, ConanSettings, "ServerSettings", min, max, Group: group, HelpDe: helpDe, HelpEn: helpEn);

    static GameField Mul(string key, string de, string en, string group, string value = "1.0", double max = 20,
        string? helpDe = null, string? helpEn = null)
        => Conan(key, de, en, value, FieldKind.Decimal, group, 0, max, helpDe, helpEn);

    static GameField Prop(string key, string de, string en, string value, FieldKind kind, string group, double min = 0, double max = 0,
        string? helpDe = null, string? helpEn = null, string[]? choices = null)
        => new(key, de, en, value, kind, Minecraft, null, min, max, choices, group, helpDe, helpEn);

    static GameField Xishu(string key, string de, string en, string value, string group, FieldKind kind = FieldKind.Decimal,
        double min = 0, double max = 20, string? helpDe = null, string? helpEn = null)
        => new(key, de, en, value, kind, SoulmaskGameplay, null, min, max, Group: group, HelpDe: helpDe, HelpEn: helpEn);

    static GameField Port(string key, string de, string en, string value, string? file = null, string? section = null, int max = 65535,
        string? helpDe = null, string? helpEn = null)
        => new(key, de, en, value, FieldKind.Integer, file, section, 1, max, Group: "network", HelpDe: helpDe, HelpEn: helpEn);

    public static GameDefinition Definition(ProfileGame game) => Games[game];

    public static GameProfile WithDetectedMinecraftLauncher(GameProfile profile)
    {
        if (profile.Game != ProfileGame.MinecraftJava || !Directory.Exists(profile.Folder)) return profile;
        var loaderFiles = new[] { @"libraries\net\minecraftforge\forge", @"libraries\net\neoforged\neoforge" }
            .Select(root => LocalPath(profile.Folder, root)).Where(Directory.Exists)
            .SelectMany(root => Directory.EnumerateDirectories(root))
            .Select(version => Path.Combine(version, "win_args.txt")).Where(File.Exists).ToArray();
        if (loaderFiles.Length == 1)
            return profile with { Jar = Path.GetRelativePath(profile.Folder, loaderFiles[0]), UseJavaArgsFile = true };
        if (loaderFiles.Length > 1) return profile with { Jar = "" };
        var jars = Directory.EnumerateFiles(profile.Folder, "*.jar")
            .Where(file => !Path.GetFileNameWithoutExtension(file).EndsWith("-installer", StringComparison.OrdinalIgnoreCase)).ToArray();
        var launchers = jars.Where(file =>
        {
            var name = Path.GetFileName(file);
            return name.StartsWith("forge-", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("fabric-server-launch.jar", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("quilt-server-launch.jar", StringComparison.OrdinalIgnoreCase);
        }).ToArray();
        if (launchers.Length > 1) return profile with { Jar = "" };
        var candidate = launchers.Length == 1 ? launchers[0] : jars.Length == 1 ? jars[0] : null;
        return candidate is null ? profile : profile with { Jar = Path.GetFileName(candidate) };
    }

    public static string ProfilesFile(string folder) => Path.Combine(folder, "server_profiles.json");

    public static List<GameProfile> Load(string folder)
    {
        var path = ProfilesFile(folder);
        if (!File.Exists(path)) return [];
        var profiles = JsonSerializer.Deserialize<List<GameProfile>>(File.ReadAllText(path)) ?? throw new JsonException(path);
        if (profiles.Any(p => !Games.ContainsKey(p.Game) || p.Id == Guid.Empty || p.Startup is null) ||
            profiles.Select(p => p.Id).Distinct().Count() != profiles.Count)
            throw new JsonException("Invalid or duplicate server profiles.");
        return profiles;
    }

    public static void Save(string folder, IEnumerable<GameProfile> profiles) =>
        GameConfig.WriteAtomic(ProfilesFile(folder), JsonSerializer.Serialize(profiles,
            new JsonSerializerOptions(JsonFiles.WriteOptions) { IgnoreReadOnlyProperties = true }));

    public static string LocalPath(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root))
            throw new ArgumentException("Select an absolute server folder.");
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':'))
            throw new ArgumentException($"Expected a path inside the server folder: {relative}");
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var target = Path.GetFullPath(relative, root);
        var fromRoot = Path.GetRelativePath(root, target);
        if (fromRoot is "." or ".." || fromRoot.StartsWith(".." + Path.DirectorySeparatorChar) || Path.IsPathRooted(fromRoot))
            throw new ArgumentException($"Expected a path inside the server folder: {relative}");
        return target;
    }

    public static string[] ConfigFiles(GameProfile profile) =>
        profile.Game == ProfileGame.Custom && !string.IsNullOrWhiteSpace(profile.CustomConfig)
            ? [profile.CustomConfig] : profile.Definition.Files;

    public static string? WorldFolder(GameProfile profile)
    {
        var relative = profile.Game switch
        {
            ProfileGame.MinecraftJava => Read(profile, "level-name"),
            ProfileGame.Custom => profile.CustomWorld,
            _ => profile.Definition.WorldPath,
        };
        return string.IsNullOrWhiteSpace(relative) ? null : LocalPath(profile.Folder, relative);
    }

    public static string? ExecutableFor(GameProfile profile)
    {
        var executables = profile.Definition.Executables;
        if (string.IsNullOrWhiteSpace(profile.Executable))
            return executables.Select(name => LocalPath(profile.Folder, name)).FirstOrDefault(File.Exists);

        var selected = Path.IsPathFullyQualified(profile.Executable)
            ? Path.GetFullPath(profile.Executable) : LocalPath(profile.Folder, profile.Executable);
        if (profile.Game != ProfileGame.Dragonwilds) return selected;

        // The root bootstrapper starts a separate server process with its own console.
        var shipping = LocalPath(profile.Folder, executables[0]);
        return File.Exists(shipping) && executables.Skip(1).Any(name =>
            string.Equals(selected, LocalPath(profile.Folder, name), StringComparison.OrdinalIgnoreCase))
            ? shipping : selected;
    }

    public static string? DragonwildsWorldFromLog(string line)
    {
        if (!line.Contains("LogPersistence: [DedicatedServer]", StringComparison.Ordinal)) return null;
        const string marker = " WorldName[";
        var start = line.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0) return null;
        start += marker.Length;
        var end = line.IndexOf(']', start);
        if (end <= start) return null;
        var world = line[start..end];
        return world == "INVALID_WORLD_NAME" ? null : world;
    }

    public static string Read(GameProfile profile, string key)
    {
        var field = profile.Definition.Fields.Single(f => f.Key == key);
        if (field.File is null) return profile.Startup.GetValueOrDefault(key, field.Default);
        var path = LocalPath(profile.Folder, field.File);
        return GameConfig.ReadField(field, GameConfig.ReadDocument(path)) ?? field.Default;
    }

    public static bool Valid(GameField field, string value) =>
        value.IndexOfAny(['\r', '\n', '\0']) < 0 && (field.Kind switch
        {
            FieldKind.Integer => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) && i >= field.Min && i <= field.Max,
            FieldKind.Decimal => double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d) && d >= field.Min && d <= field.Max,
            FieldKind.Toggle => bool.TryParse(value, out _) || field.IsJson && value is "0" or "1",
            FieldKind.Text or FieldKind.Secret when field.File is null => !value.Contains('"'),
            FieldKind.Choice => field.Choices!.Contains(value),
            _ => true,
        });

    public static string QuoteArg(string value)
    {
        if (value.Length > 0 && !value.Any(c => char.IsWhiteSpace(c) || c == '"')) return value;
        return "\"" + Regex.Replace(value, "(\\\\*)(\"|$)", m => m.Length == 0 ? "" :
            new string('\\', m.Groups[1].Length * 2 + (m.Groups[2].Success && m.Groups[2].Value == "\"" ? 1 : 0)) + m.Groups[2].Value) + "\"";
    }
}

