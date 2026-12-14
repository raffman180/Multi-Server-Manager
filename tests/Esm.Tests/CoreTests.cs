using System.IO.Compression;
using System.Text.Json.Nodes;
using Esm.Core;
using Microsoft.Win32;

namespace Esm.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "esm_test_" + Guid.NewGuid().ToString("N")[..8]);
    public TempDir() => Directory.CreateDirectory(Path);
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose() { try { Directory.Delete(Path, true); } catch { } }
}

public class GameDataTests
{
    [Theory]
    [InlineData("Jörg Server", "Jörg Server [RM]")]
    [InlineData("Jörg Server [RM]", "Jörg Server [RM]")]
    [InlineData("Jörg Server RM", "Jörg Server [RM]")]
    [InlineData("  ", "Enshrouded Server [RM]")]
    [InlineData("[RM]", "Enshrouded Server [RM]")]
    public void FinalServerName_AddsWatermarkOnce(string raw, string expected) =>
        Assert.Equal(expected, GameData.FinalServerName(raw));

    [Fact]
    public void DefaultUserGroups_HaveFourGroupsWithRandomPasswords()
    {
        var a = GameData.DefaultUserGroups();
        var b = GameData.DefaultUserGroups();
        Assert.Equal(["Admin", "Friend", "Guest", "Visitor"], a.Select(g => g!["name"]!.GetValue<string>()));
        Assert.NotEqual(a[0]!["password"]!.GetValue<string>(), b[0]!["password"]!.GetValue<string>());
        Assert.True(a[0]!["canKickBan"]!.GetValue<bool>());
        Assert.False(a[1]!["canKickBan"]!.GetValue<bool>());
    }

    [Fact]
    public void Labels_CoverEveryDefaultSetting() =>
        Assert.All(GameData.DefaultGameSettings().Select(kv => kv.Key), k => Assert.True(GameData.SettingLabels.ContainsKey(k), k));
}

public class ManagerSettingsTests
{
    [Fact]
    public void Load_ReadsPythonConfig_WithStringNumbersAndUmlauts()
    {
        using var t = new TempDir();
        var path = t.File(ManagerSettings.FileName);
        File.WriteAllText(path, """
        {
            "Language": "Deutsch",
            "ServerName": "Jörg Server",
            "MaxPlayers": "12",
            "BackupIntervalMinutes": "30",
            "QueryPort": 15637,
            "AutoUpdateGame": true,
            "DailyRestartEnabled": true,
            "DailyRestartTime": "05:00",
            "Tags": ["German", "English"],
            "SomethingFromTheFuture": {"x": 1}
        }
        """);

        var s = ManagerSettings.Load(path);

        Assert.Equal("Jörg Server", s.ServerName);
        Assert.Equal(12, s.MaxPlayers);
        Assert.Equal(30, s.BackupIntervalMinutes);
        Assert.True(s.AutoUpdateGame);
        Assert.True(s.DailyRestartEnabled);
        Assert.Equal(["German", "English"], s.Tags);
        Assert.True(s.CloseToTray); // new key gets its default
    }

    [Fact]
    public void Save_KeepsUnknownKeys_AndRoundTrips()
    {
        using var t = new TempDir();
        var path = t.File(ManagerSettings.FileName);
        File.WriteAllText(path, """{"ServerName":"A","SomethingFromTheFuture":{"x":1}}""");
        var s = ManagerSettings.Load(path);
        s.ServerName = "Jörg Server";
        s.MaxPlayers = 99; // will be clamped on load

        s.Save(path);
        var raw = File.ReadAllText(path);
        var again = ManagerSettings.Load(path);

        Assert.Contains("SomethingFromTheFuture", raw);
        Assert.Contains("Jörg", raw); // no \u00fc escapes
        Assert.Equal("Jörg Server", again.ServerName);
        Assert.Equal(GameData.MaxSlots, again.MaxPlayers);
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void Load_MissingOrBrokenFile_GivesDefaults()
    {
        using var t = new TempDir();
        File.WriteAllText(t.File("broken.json"), "{ not json");
        Assert.Equal("My Enshrouded Server", ManagerSettings.Load(t.File("missing.json")).ServerName);
        Assert.Equal("My Enshrouded Server", ManagerSettings.Load(t.File("broken.json")).ServerName);
    }

    [Fact]
    public void HasAdminPassword_NeedsAKickBanGroupWithPassword()
    {
        var s = new ManagerSettings();
        Assert.True(s.HasAdminPassword);
        foreach (var g in s.UserGroups.OfType<JsonObject>()) if (g["canKickBan"]!.GetValue<bool>()) g["password"] = "";
        Assert.False(s.HasAdminPassword);
    }
}

public class ServerConfigTests
{
    [Fact]
    public void Build_MergesIntoExisting_KeepsUnknownAndBans_DropsOldPassword()
    {
        var s = new ManagerSettings { ServerName = "Jörg Server", MaxPlayers = 8, EnableTextChat = true, Tags = ["German"] };
        var existing = JsonFiles.Parse("""
        {"name":"old","password":"x","bannedAccounts":["123"],"futureKey":true,"saveDirectory":"./mysaves"}
        """);

        var j = ServerConfig.Build(s, existing);

        Assert.Equal("Jörg Server [RM]", j["name"]!.GetValue<string>());
        Assert.Equal(8, j["slotCount"]!.GetValue<int>());
        Assert.True(j["enableTextChat"]!.GetValue<bool>());
        Assert.False(j.ContainsKey("password"));
        Assert.True(j["futureKey"]!.GetValue<bool>());
        Assert.Equal("123", j["bannedAccounts"]![0]!.GetValue<string>());
        Assert.Equal("./mysaves", j["saveDirectory"]!.GetValue<string>());
        Assert.Equal(4, j["userGroups"]!.AsArray().Count);
    }

    [Fact]
    public void Import_TakesNameWithoutWatermark_AndGroups()
    {
        var s = new ManagerSettings();
        var data = ServerConfig.Build(new ManagerSettings { ServerName = "Burg", MaxPlayers = 4, GamePreset = "Relaxed" }, null);

        ServerConfig.Import(s, data);

        Assert.Equal("Burg", s.ServerName);
        Assert.Equal(4, s.MaxPlayers);
        Assert.Equal("Relaxed", s.GamePreset);
    }
}

public class GameRulesTests
{
    [Theory]
    [InlineData("dayTimeDuration", "30", 1800000000000L)]
    [InlineData("dayTimeDuration", "500", 3600000000000L)] // clamped to 60 min
    [InlineData("fromHungerToStarving", "7,5", 450000000000L)]
    public void Duration_ParsesMinutesToNanoseconds(string key, string text, long expected)
    {
        Assert.True(GameRules.TryParse(key, text, GameRules.Kind.Duration, out var v));
        Assert.Equal(expected, v!.GetValue<long>());
    }

    [Fact]
    public void Duration_DisplaysMinutes() =>
        Assert.Equal("12", GameRules.ToDisplay("nightTimeDuration", JsonValue.Create(720000000000L)));

    [Theory]
    [InlineData("enemyDamageFactor", "1.5", 1.5)]
    [InlineData("enemyDamageFactor", "9", 5)]   // clamped
    [InlineData("perkUpgradeRecyclingFactor", "0,25", 0.25)]
    public void Number_ParsesAndClamps(string key, string text, double expected)
    {
        Assert.True(GameRules.TryParse(key, text, GameRules.Kind.Number, out var v));
        Assert.Equal(expected, JsonFiles.GetNumber(v));
    }

    [Fact]
    public void Number_RejectsGarbage() =>
        Assert.False(GameRules.TryParse("enemyDamageFactor", "abc", GameRules.Kind.Number, out _));

    [Fact]
    public void KindOf_DetectsTypes()
    {
        var d = GameData.DefaultGameSettings();
        Assert.Equal(GameRules.Kind.Bool, GameRules.KindOf("enableDurability", d["enableDurability"]));
        Assert.Equal(GameRules.Kind.Number, GameRules.KindOf("threatBonus", d["threatBonus"]));
        Assert.Equal(GameRules.Kind.Duration, GameRules.KindOf("dayTimeDuration", d["dayTimeDuration"]));
        Assert.Equal(GameRules.Kind.Choice, GameRules.KindOf("curseModifier", d["curseModifier"]));
    }

    [Fact]
    public void Deviation_ShowsFactorAgainstDefault()
    {
        Assert.Equal("", GameRules.DeviationFromDefault("enemyDamageFactor", JsonValue.Create(1)));
        Assert.Equal("×2", GameRules.DeviationFromDefault("enemyDamageFactor", JsonValue.Create(2)));
    }
}

public class DailyRestartTests
{
    static ManagerSettings On(string time = "05:00") => new() { DailyRestartEnabled = true, DailyRestartTime = time };
    static DateTime At(int h, int m, int day = 13) => new(2026, 12, day, h, m, 0);

    [Theory]
    [InlineData("05:00", 5, 0)]
    [InlineData("5:30", 5, 30)]
    [InlineData("23.15", 23, 15)]
    [InlineData("7", 7, 0)]
    public void TryParseTime_AcceptsCommonForms(string text, int h, int m)
    {
        Assert.True(DailyRestart.TryParseTime(text, out var t));
        Assert.Equal(new TimeOnly(h, m), t);
    }

    [Theory]
    [InlineData("25:00")]
    [InlineData("abc")]
    [InlineData("")]
    public void TryParseTime_RejectsInvalid(string text) => Assert.False(DailyRestart.TryParseTime(text, out _));

    [Fact]
    public void Tick_WarnsOnceThenRestartsOnce()
    {
        var d = new DailyRestart();
        var s = On();
        var started = At(1, 0);

        Assert.Equal(DailyRestart.Action.None, d.Tick(s, At(4, 50), true, started));
        Assert.Equal(DailyRestart.Action.Warn, d.Tick(s, At(4, 56), true, started));
        Assert.Equal(DailyRestart.Action.None, d.Tick(s, At(4, 57), true, started));
        Assert.Equal(DailyRestart.Action.Restart, d.Tick(s, At(5, 0), true, started));
        Assert.Equal(DailyRestart.Action.None, d.Tick(s, At(5, 1), true, At(5, 0)));
        Assert.Equal(At(5, 0, 14), d.Next(s, At(5, 1)));
    }

    [Fact]
    public void Tick_SkipsYoungServer_AndLateTicks()
    {
        var d = new DailyRestart();
        Assert.Equal(DailyRestart.Action.SkipYoung, d.Tick(On(), At(5, 0), true, At(4, 55)));

        var late = new DailyRestart();
        Assert.Equal(DailyRestart.Action.None, late.Tick(On(), At(5, 3), true, At(1, 0))); // PC woke up too late
    }

    [Fact]
    public void Next_IsNullWhenOff() => Assert.Null(new DailyRestart().Next(new ManagerSettings(), At(3, 0)));
}

public class BackupsTests
{
    [Fact]
    public void CreatePruneRestore_RoundTrip()
    {
        using var t = new TempDir();
        var save = Path.Combine(t.Path, "savegame");
        var bak = Path.Combine(t.Path, "backups");
        Directory.CreateDirectory(Path.Combine(save, "sub"));
        File.WriteAllText(Path.Combine(save, "world.dat"), "v1");
        File.WriteAllText(Path.Combine(save, "sub", "äöü.txt"), "x");

        var zip = Backups.Create(save, bak, "manual");
        Assert.NotNull(zip);
        using (var z = ZipFile.OpenRead(zip!))
            Assert.Contains(z.Entries, e => e.FullName == "sub/äöü.txt");

        File.WriteAllText(Path.Combine(save, "world.dat"), "v2");
        Backups.Restore(zip!, save);
        Assert.Equal("v1", File.ReadAllText(Path.Combine(save, "world.dat")));
        Assert.False(Directory.Exists(save + "_restore_tmp"));
    }

    [Fact]
    public void Create_EmptyOrMissingSavegame_ReturnsNull()
    {
        using var t = new TempDir();
        Assert.Null(Backups.Create(Path.Combine(t.Path, "nope"), t.Path, "auto"));
        Directory.CreateDirectory(Path.Combine(t.Path, "empty"));
        Assert.Null(Backups.Create(Path.Combine(t.Path, "empty"), t.Path, "auto"));
    }

    [Fact]
    public void Prune_KeepsNewestAndSafetyBackups()
    {
        using var t = new TempDir();
        for (var i = 0; i < 5; i++)
        {
            var f = t.File($"savegame_2026120{i}_000000_auto.zip");
            File.WriteAllText(f, "z");
            File.SetLastWriteTime(f, DateTime.Now.AddHours(-10 + i));
        }
        var safety = t.File("savegame_20260101_000000_prerestore.zip");
        File.WriteAllText(safety, "z");
        File.SetLastWriteTime(safety, DateTime.Now.AddDays(-100));

        var deleted = Backups.Prune(t.Path, maxBackups: 2, maxDays: 14);

        Assert.Equal(3, deleted);
        Assert.True(File.Exists(safety));
        Assert.Equal(3, Backups.List(t.Path).Count);
    }
}

public class LogParsingTests
{
    [Fact]
    public void ParseLogLine_TracksJoinAndLeave()
    {
        using var c = new ServerController(() => new ManagerSettings());
        var changes = 0;
        c.PlayersChanged += () => changes++;

        c.ParseLogLine("[server] Player 'Jörg' logged in with Permissions:");
        c.ParseLogLine("[server] Player 'Anna' logged in with Permissions:");
        Assert.Equal(2, c.LogPlayers.Count);

        c.ParseLogLine("[server] Remove Entity for Player 'Jörg'");
        Assert.Equal(["Anna"], c.LogPlayers.Keys);
        Assert.Equal(3, changes);
    }
}

public class WindowsAutostartTests : IDisposable
{
    const string TestKey = @"Software\RM_EnshroudedManager_NetTest\Run";

    [Fact]
    public void Repair_MovesOnlyAnEntryWhoseExeIsGone()
    {
        var a = new WindowsAutostart(TestKey);
        a.Set(true, @"C:\gone\app.exe");
        Assert.Equal("\"C:\\gone\\app.exe\" --autostart", a.Current());
        Assert.Equal(@"C:\gone\app.exe", a.TargetExe());

        Assert.True(a.RepairIfMoved(@"C:\new\app.exe"));
        Assert.False(a.RepairIfMoved(@"C:\new\app.exe"));
        Assert.True(a.PointsTo(@"C:\new\app.exe"));

        a.Set(false, @"C:\new\app.exe");
        Assert.False(a.IsEnabled);
    }

    [Fact]
    public void Repair_LeavesAnEntryForAnotherExistingProgram()
    {
        var a = new WindowsAutostart(TestKey);
        var other = Environment.ProcessPath!; // an exe that exists
        a.Set(true, other);

        Assert.False(a.RepairIfMoved(@"C:\new\app.exe"));
        Assert.True(a.PointsTo(other));
        Assert.False(a.PointsTo(@"C:\new\app.exe"));
    }

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(@"Software\RM_EnshroudedManager_NetTest", throwOnMissingSubKey: false);
}

public class ProcessSamplerTests
{
    [Fact]
    public void Sample_NoPid_ReturnsNull()
    {
        using var s = new ProcessSampler();
        Assert.Null(s.Sample(null));
    }

    [Fact]
    public void Sample_MissingProcess_ReturnsNull()
    {
        using var s = new ProcessSampler();
        Assert.Null(s.Sample(int.MaxValue - 7));
    }

    [Fact]
    public void Sample_OwnProcess_FirstHasNoCpu_SecondMeasuresBusyWork()
    {
        using var s = new ProcessSampler();
        var pid = Environment.ProcessId;

        var first = s.Sample(pid);
        Assert.NotNull(first);
        Assert.Null(first!.Value.CpuPercent);
        Assert.True(first.Value.WorkingSetBytes > 1_000_000);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var x = 0.0;
        while (sw.ElapsedMilliseconds < 300) x += Math.Sqrt(sw.ElapsedTicks);
        Assert.True(x > 0);

        var second = s.Sample(pid)!.Value;
        Assert.NotNull(second.CpuPercent);
        Assert.InRange(second.CpuPercent!.Value, 0.01, 100);          // one busy thread, normalised to all cores
        Assert.Equal(second.CpuPercent, s.PeakCpuPercent);
        Assert.True(s.PeakWorkingSetBytes >= second.WorkingSetBytes);
    }

    [Fact]
    public void TotalMemory_IsPlausible() => Assert.True(ProcessSampler.TotalMemoryBytes > 512L * 1024 * 1024);
}
