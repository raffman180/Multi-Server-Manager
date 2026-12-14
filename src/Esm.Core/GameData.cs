using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Esm.Core;

/// <summary>A text in both UI languages.</summary>
public readonly record struct L(string De, string En)
{
    public string Get(bool german) => german ? De : En;
}

/// <summary>Facts about the Enshrouded dedicated server (game version 1.0.2.0, official readme).</summary>
public static class GameData
{
    public const string AppId = "2278520";
    public const string ServerExeName = "enshrouded_server.exe";
    public const string ServerProcessName = "enshrouded_server";
    public const string ServerJsonName = "enshrouded_server.json";
    public const string Watermark = "[RM]";
    public const int MaxSlots = 16;
    public const int DefaultQueryPort = 15637;
    public const long NanosPerMinute = 60_000_000_000L;
    public const string SteamCmdDownloadUrl = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip";

    /// <summary>Default gameSettings, in the order the server writes them.</summary>
    public static JsonObject DefaultGameSettings() => new()
    {
        ["playerHealthFactor"] = 1,
        ["playerManaFactor"] = 1,
        ["playerStaminaFactor"] = 1,
        ["playerBodyHeatFactor"] = 1,
        ["playerDivingTimeFactor"] = 1,
        ["enableDurability"] = true,
        ["enableStarvingDebuff"] = false,
        ["foodBuffDurationFactor"] = 1,
        ["fromHungerToStarving"] = 600000000000L,
        ["shroudTimeFactor"] = 1,
        ["tombstoneMode"] = "AddBackpackMaterials",
        ["enableGliderTurbulences"] = true,
        ["weatherFrequency"] = "Normal",
        ["miningDamageFactor"] = 1,
        ["plantGrowthSpeedFactor"] = 1,
        ["resourceDropStackAmountFactor"] = 1,
        ["factoryProductionSpeedFactor"] = 1,
        ["perkUpgradeRecyclingFactor"] = 0.5,
        ["perkCostFactor"] = 1,
        ["experienceCombatFactor"] = 1,
        ["experienceMiningFactor"] = 1,
        ["experienceExplorationQuestsFactor"] = 1,
        ["randomSpawnerAmount"] = "Automatic",
        ["aggroPoolAmount"] = "Normal",
        ["enemyDamageFactor"] = 1,
        ["enemyHealthFactor"] = 1,
        ["enemyStaminaFactor"] = 1,
        ["enemyPerceptionRangeFactor"] = 1,
        ["bossDamageFactor"] = 1,
        ["bossHealthFactor"] = 1,
        ["threatBonus"] = 1,
        ["pacifyAllEnemies"] = false,
        ["tamingStartleRepercussion"] = "LoseSomeProgress",
        ["dayTimeDuration"] = 1800000000000L,
        ["nightTimeDuration"] = 720000000000L,
        ["curseModifier"] = "Normal",
        ["flameLevelFogRemoval"] = 11,
    };

    /// <summary>Keys stored in nanoseconds; the UI shows minutes.</summary>
    public static readonly HashSet<string> DurationKeys = ["fromHungerToStarving", "dayTimeDuration", "nightTimeDuration"];

    /// <summary>Known choices for text settings (the UI stays editable for future values).</summary>
    public static readonly Dictionary<string, string[]> EnumChoices = new()
    {
        ["tombstoneMode"] = ["AddBackpackMaterials", "Everything", "NoTombstone"],
        ["weatherFrequency"] = ["Disabled", "Rare", "Normal", "Often"],
        ["randomSpawnerAmount"] = ["Few", "Normal", "Automatic", "Many", "Extreme"],
        ["aggroPoolAmount"] = ["Few", "Normal", "Many", "Extreme"],
        ["tamingStartleRepercussion"] = ["KeepProgress", "LoseSomeProgress", "LoseAllProgress"],
        ["curseModifier"] = ["Easy", "Normal", "Hard"],
    };

    public sealed record SettingInfo(L Label, string Section);

    public static readonly Dictionary<string, SettingInfo> SettingLabels = new()
    {
        ["playerHealthFactor"] = new(new("Spieler Leben", "Player health"), "player"),
        ["playerManaFactor"] = new(new("Spieler Mana", "Player mana"), "player"),
        ["playerStaminaFactor"] = new(new("Spieler Ausdauer", "Player stamina"), "player"),
        ["playerBodyHeatFactor"] = new(new("Körperwärme", "Body heat"), "player"),
        ["playerDivingTimeFactor"] = new(new("Tauchzeit", "Diving time"), "player"),
        ["enableDurability"] = new(new("Waffen nutzen sich ab", "Weapon durability"), "survival"),
        ["enableStarvingDebuff"] = new(new("Verhungern-Debuff", "Starving debuff"), "survival"),
        ["foodBuffDurationFactor"] = new(new("Dauer Nahrungs-Buffs", "Food buff duration"), "survival"),
        ["fromHungerToStarving"] = new(new("Hunger → Verhungern (Min)", "Hunger → starving (min)"), "survival"),
        ["shroudTimeFactor"] = new(new("Zeit im Nebel (Shroud)", "Time in the Shroud"), "survival"),
        ["tombstoneMode"] = new(new("Grabstein bei Tod", "Tombstone on death"), "survival"),
        ["enableGliderTurbulences"] = new(new("Gleiter-Turbulenzen", "Glider turbulence"), "survival"),
        ["weatherFrequency"] = new(new("Wetter-Häufigkeit", "Weather frequency"), "world"),
        ["miningDamageFactor"] = new(new("Abbau-Schaden", "Mining damage"), "resources"),
        ["plantGrowthSpeedFactor"] = new(new("Pflanzen-Wachstum", "Plant growth speed"), "resources"),
        ["resourceDropStackAmountFactor"] = new(new("Ressourcen-Menge", "Resource drop amount"), "resources"),
        ["factoryProductionSpeedFactor"] = new(new("Produktions-Tempo", "Production speed"), "resources"),
        ["perkUpgradeRecyclingFactor"] = new(new("Runen beim Zerlegen", "Runes from salvaging"), "resources"),
        ["perkCostFactor"] = new(new("Waffen-Upgrade Kosten", "Weapon upgrade cost"), "resources"),
        ["experienceCombatFactor"] = new(new("EP Kampf", "XP combat"), "xp"),
        ["experienceMiningFactor"] = new(new("EP Abbau", "XP mining"), "xp"),
        ["experienceExplorationQuestsFactor"] = new(new("EP Erkunden & Quests", "XP exploration & quests"), "xp"),
        ["randomSpawnerAmount"] = new(new("Gegner-Anzahl", "Enemy amount"), "enemies"),
        ["aggroPoolAmount"] = new(new("Gleichzeitige Angreifer", "Simultaneous attackers"), "enemies"),
        ["enemyDamageFactor"] = new(new("Gegner Schaden", "Enemy damage"), "enemies"),
        ["enemyHealthFactor"] = new(new("Gegner Leben", "Enemy health"), "enemies"),
        ["enemyStaminaFactor"] = new(new("Gegner Ausdauer", "Enemy stamina"), "enemies"),
        ["enemyPerceptionRangeFactor"] = new(new("Gegner Wahrnehmung", "Enemy perception"), "enemies"),
        ["bossDamageFactor"] = new(new("Boss Schaden", "Boss damage"), "enemies"),
        ["bossHealthFactor"] = new(new("Boss Leben", "Boss health"), "enemies"),
        ["threatBonus"] = new(new("Angriffs-Häufigkeit", "Enemy attack frequency"), "enemies"),
        ["pacifyAllEnemies"] = new(new("Alle Gegner friedlich", "Pacify all enemies"), "enemies"),
        ["tamingStartleRepercussion"] = new(new("Zähmen: Erschrecken", "Taming startle penalty"), "enemies"),
        ["dayTimeDuration"] = new(new("Tag-Länge (Min)", "Day length (min)"), "world"),
        ["nightTimeDuration"] = new(new("Nacht-Länge (Min)", "Night length (min)"), "world"),
        ["curseModifier"] = new(new("Nebel-Fluch (Easy = aus)", "Shroud curse (Easy = off)"), "enemies"),
        ["flameLevelFogRemoval"] = new(new("Flammenstufe für Altar im Nebel", "Flame level for altar in Shroud"), "world"),
    };

    /// <summary>Official min/max from enshrouded_server_readme.txt (durations in minutes).</summary>
    public static readonly Dictionary<string, (double Min, double Max)> Ranges = new()
    {
        ["playerHealthFactor"] = (0.25, 4), ["playerManaFactor"] = (0.25, 4), ["playerStaminaFactor"] = (0.25, 4),
        ["playerBodyHeatFactor"] = (0.5, 2), ["playerDivingTimeFactor"] = (0.5, 2), ["foodBuffDurationFactor"] = (0.5, 2),
        ["fromHungerToStarving"] = (5, 20), ["shroudTimeFactor"] = (0.5, 2), ["miningDamageFactor"] = (0.5, 2),
        ["plantGrowthSpeedFactor"] = (0.25, 2), ["resourceDropStackAmountFactor"] = (0.25, 2),
        ["factoryProductionSpeedFactor"] = (0.25, 2), ["perkUpgradeRecyclingFactor"] = (0, 1), ["perkCostFactor"] = (0.25, 2),
        ["experienceCombatFactor"] = (0.25, 2), ["experienceMiningFactor"] = (0, 2), ["experienceExplorationQuestsFactor"] = (0.25, 2),
        ["enemyDamageFactor"] = (0.25, 5), ["enemyHealthFactor"] = (0.25, 4), ["enemyStaminaFactor"] = (0.5, 2),
        ["enemyPerceptionRangeFactor"] = (0.5, 2), ["bossDamageFactor"] = (0.2, 5), ["bossHealthFactor"] = (0.2, 5),
        ["threatBonus"] = (0.25, 4), ["dayTimeDuration"] = (2, 60), ["nightTimeDuration"] = (2, 60), ["flameLevelFogRemoval"] = (0, 20),
    };

    public static readonly string[] ServerTags =
    [
        "LookingForPlayers", "German", "English", "BaseBuilding", "Exploration", "Roleplay",
        "French", "Italian", "Spanish", "Polish", "Portuguese", "Russian", "Turkish", "Ukrainian",
        "Japanese", "Korean", "Chinese", "Taiwanese", "Thai",
    ];

    public static readonly (string Id, L Name)[] Sections =
    [
        ("player", new("Spieler", "Player")),
        ("survival", new("Überleben", "Survival")),
        ("resources", new("Ressourcen & Bauen", "Resources & Crafting")),
        ("xp", new("Erfahrung", "Experience")),
        ("enemies", new("Gegner", "Enemies")),
        ("world", new("Welt & Zeit", "World & Time")),
        ("other", new("Sonstiges", "Other")),
    ];

    public static readonly string[] Presets = ["Default", "Relaxed", "Hard", "Survival", "Custom"];

    public static readonly Dictionary<string, L> PresetDescriptions = new()
    {
        ["Default"] = new("Das normale Enshrouded-Erlebnis, wie vom Entwickler gedacht.",
                          "The standard Enshrouded experience intended by the developers."),
        ["Relaxed"] = new("Entspannter: weniger Gegnerdruck, mehr Ressourcen, ideal für Bauen & Erkunden.",
                          "More relaxed: less enemy pressure, more resources – great for building & exploring."),
        ["Hard"] = new("Stärkere Gegner und härteres Überleben für erfahrene Gruppen.",
                       "Tougher enemies and harsher survival for experienced groups."),
        ["Survival"] = new("Volles Überleben: Verhungern, weniger Ressourcen, harte Kämpfe.",
                           "Full survival: starvation, fewer resources, hard fights."),
        ["Custom"] = new("Eigene Regeln: alle Werte unten werden vom Server übernommen.",
                         "Custom rules: the server uses all values below."),
    };

    public static readonly (string Key, L Label)[] GroupPermissions =
    [
        ("canKickBan", new("Kicken/Bannen", "Kick/Ban")),
        ("canAccessInventories", new("Truhen öffnen", "Open chests")),
        ("canEditWorld", new("Terrain ändern", "Edit terrain")),
        ("canEditBase", new("In Basis bauen", "Build in base")),
        ("canExtendBase", new("Basis erweitern", "Extend base")),
    ];

    /// <summary>The four official groups, each with a random password (like the server does).</summary>
    public static JsonArray DefaultUserGroups()
    {
        static JsonObject G(string name, bool kick, bool inv, bool world, bool @base, bool extend) => new()
        {
            ["name"] = name,
            ["password"] = name + Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant(),
            ["canKickBan"] = kick,
            ["canAccessInventories"] = inv,
            ["canEditWorld"] = world,
            ["canEditBase"] = @base,
            ["canExtendBase"] = extend,
            ["reservedSlots"] = 0,
        };
        return
        [
            G("Admin", true, true, true, true, true),
            G("Friend", false, true, true, true, false),
            G("Guest", false, false, true, false, false),
            G("Visitor", false, false, false, false, false),
        ];
    }

    /// <summary>Server name as shown in the server browser: always ends with the watermark.</summary>
    public static string FinalServerName(string? raw)
    {
        var text = string.IsNullOrWhiteSpace(raw) ? "Enshrouded Server" : raw.Trim();
        var clean = text.Replace(Watermark, "").Replace(" RM", "").Trim();
        if (clean.Length == 0) clean = "Enshrouded Server";
        return $"{clean} {Watermark}";
    }
}
