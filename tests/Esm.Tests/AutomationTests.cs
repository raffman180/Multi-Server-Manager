using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Esm.Core;

namespace Esm.Tests;

public class ProfileAutomationTests
{
    static readonly DateTime Start = new(2026, 12, 1, 10, 0, 0);

    [Fact]
    public void BackupIsDueOneIntervalAfterStartOrTheLastBackup()
    {
        var p = new GameProfile { Game = ProfileGame.Dragonwilds, AutoBackup = true, BackupIntervalMinutes = 30 };
        var a = new ProfileAutomation();
        Assert.False(a.BackupDue(p, Start.AddMinutes(29), true, Start));
        Assert.True(a.BackupDue(p, Start.AddMinutes(30), true, Start));
        Assert.False(a.BackupDue(p, Start.AddMinutes(30), false, Start));   // a stopped world does not change

        a.LastBackupAt = Start.AddMinutes(30);
        Assert.False(a.BackupDue(p, Start.AddMinutes(59), true, Start));
        Assert.True(a.BackupDue(p, Start.AddMinutes(60), true, Start));

        p.AutoBackup = false;
        Assert.False(a.BackupDue(p, Start.AddHours(5), true, Start));
    }

    [Fact]
    public void BackupIntervalHasAFiveMinuteFloor()
    {
        var p = new GameProfile { AutoBackup = true, BackupIntervalMinutes = 1 };
        Assert.Equal(TimeSpan.FromMinutes(5), ProfileAutomation.BackupInterval(p));
    }

    [Fact]
    public void CrashRestartStopsAfterThreeCrashesInFifteenMinutes()
    {
        var a = new ProfileAutomation();
        Assert.True(a.AllowCrashRestart(Start));
        Assert.True(a.AllowCrashRestart(Start.AddMinutes(2)));
        Assert.True(a.AllowCrashRestart(Start.AddMinutes(4)));
        Assert.False(a.AllowCrashRestart(Start.AddMinutes(6)));
        Assert.True(a.AllowCrashRestart(Start.AddMinutes(16)));   // the first crash left the window
    }

    [Fact]
    public void DailyRestartUsesTheProfileTime()
    {
        var p = new GameProfile { DailyRestart = true, DailyRestartTime = "05:00" };
        var a = new ProfileAutomation();
        Assert.Equal(new DateTime(2026, 12, 2, 5, 0, 0), a.NextRestart(p, Start));
        p.DailyRestart = false;
        Assert.Null(a.NextRestart(p, Start));
    }

    [Theory]
    [InlineData("5:00", "05:00")]
    [InlineData("23:59", "23:59")]
    [InlineData("24:00", null)]
    [InlineData("abc", null)]
    public void RestartTimeIsNormalised(string input, string? expected) => Assert.Equal(expected, ProfileAutomation.ValidateTime(input));

    [Theory]
    [InlineData("[2026.12.12-22.17.27:123][ 42]LogPersistence: [DedicatedServer] operator ()() : Save completed SUCCESSFULLY (slot: RMTestWelt)", true)]
    [InlineData("[22:17:27] [Server thread/INFO]: Saved the game", true)]
    [InlineData("LogPersistence: [DedicatedServer] SaveGameInternal started", false)]
    public void SaveMarkersAreRecognised(string line, bool expected) => Assert.Equal(expected, ProfileServer.IsSaveCompleted(line));
}

public class JsonSettingTests
{
    const string Xishu = "{\r\n\t\"0\":\t{\r\n\t\t\"ExpRatio\":\t1.0000000,\r\n\t\t\"Damage\":\t0.699999988\r\n\t},\r\n\t\"1\":\t{\r\n\t\t\"ExpRatio\":\t2\r\n\t}\r\n}";
    static readonly GameField Exp = new("ExpRatio", "Erfahrung", "Experience", "1", FieldKind.Decimal, File: "GameXishu.json", Min: 0.1, Max: 10);

    [Fact]
    public void ReadsTheFirstPresetAndShowsFloatsReadably()
    {
        Assert.Equal("1", GameConfig.ReadField(Exp, Xishu));
        Assert.Equal("0.7", GameConfig.ReadJson(Xishu, "Damage"));
    }

    [Fact]
    public void WritesEveryPresetAndKeepsTheFormatting()
    {
        var updated = GameConfig.SetField(Exp, Xishu, "1.5");
        Assert.Equal(2, Regex.Matches(updated, "\"ExpRatio\":\t1.5").Count);
        Assert.Contains("\"Damage\":\t0.699999988", updated);
        Assert.Contains("\r\n\t\t", updated);
    }

    [Fact]
    public void RefusesMissingKeysAndNonNumbers()
    {
        Assert.Throws<InvalidOperationException>(() => GameConfig.SetJson(Xishu, "Missing", "1"));
        Assert.Throws<ArgumentException>(() => GameConfig.SetJson(Xishu, "ExpRatio", "\"x\""));
    }

    [Fact]
    public void JsonTogglesUseZeroAndOne()
    {
        var toggle = new GameField("KaiQiPvP", "PvP", "PvP", "0", FieldKind.Toggle, File: "GameXishu.json");
        Assert.True(GameProfiles.Valid(toggle, "1"));
        Assert.True(GameProfiles.Valid(toggle, "0"));
        Assert.False(GameProfiles.Valid(toggle, "2"));
    }
}

public class DragonwildsSaveTests
{
    static byte[] Ansi(string s)
    {
        var b = Encoding.Latin1.GetBytes(s + "\0");
        return [.. BitConverter.GetBytes(b.Length), .. b];
    }

    static byte[] Wide(string s)
    {
        var b = Encoding.Unicode.GetBytes(s + "\0");
        return [.. BitConverter.GetBytes(-(b.Length / 2)), .. b];
    }

    /// <summary>A save file shaped like the server's: SAVE, INFO, then the CINF table with names, offsets and data.</summary>
    internal static byte[] Save(string worldName, int difficulty, bool friendlyFire, string password, int crossplay, DateTime savedUtc, bool wideName = false)
    {
        var fields = new List<(string Name, byte[] Data)>
        {
            ("VERSION", BitConverter.GetBytes(9)),
            ("WorldName", wideName ? Wide(worldName) : Ansi(worldName)),
            ("FriendlyFire", [(byte)(friendlyFire ? 1 : 0)]),
            ("SurvivalDifficulty", BitConverter.GetBytes(difficulty)),
            ("TimeOfSave", BitConverter.GetBytes(savedUtc.Ticks)),
            ("SessionPasswd", Ansi(password)),
            ("CrossplayEnabled", BitConverter.GetBytes(crossplay)),
            ("LastSavedBy", Ansi("++dominion+hotfix:1")),
        };
        var data = new List<byte>();
        var offsets = new List<int>();
        foreach (var (_, bytes) in fields) { offsets.Add(data.Count); data.AddRange(bytes); }
        var table = new List<byte>();
        table.AddRange(BitConverter.GetBytes(fields.Count));
        foreach (var (name, _) in fields) table.AddRange(Ansi(name));
        table.AddRange(BitConverter.GetBytes(fields.Count));
        foreach (var o in offsets) table.AddRange(BitConverter.GetBytes(o));
        table.AddRange(BitConverter.GetBytes(data.Count));
        table.AddRange(data);
        var file = new List<byte>();
        file.AddRange("SAVE"u8.ToArray()); file.AddRange(BitConverter.GetBytes(0));
        file.AddRange("INFO"u8.ToArray()); file.AddRange(BitConverter.GetBytes(8)); file.AddRange(new byte[8]);
        file.AddRange("CINF"u8.ToArray()); file.AddRange(BitConverter.GetBytes(table.Count)); file.AddRange(table);
        file.AddRange(new byte[64]);   // the world itself follows
        return [.. file];
    }

    [Fact]
    public void ReadsWorldDetailsButNeverThePassword()
    {
        using var t = new TempDir();
        var saved = new DateTime(2026, 12, 12, 21, 17, 27, DateTimeKind.Utc);
        File.WriteAllBytes(t.File("Nebelwald.sav"), Save("Nebelwald", 1, true, "geheim123", 0, saved));
        var info = DragonwildsSaves.Read(t.File("Nebelwald.sav"));
        Assert.Equal("Nebelwald", info.Slot);
        Assert.Equal("Nebelwald", info.WorldName);
        Assert.Equal(DragonwildsSaves.Difficulty.Hard, info.Mode);
        Assert.True(info.FriendlyFire);
        Assert.True(info.HasPassword);
        Assert.False(info.Crossplay);
        Assert.Equal(saved.ToLocalTime(), info.SavedAt);
        Assert.Equal("++dominion+hotfix:1", info.GameVersion);
        Assert.DoesNotContain("geheim123", info.ToString());
    }

    [Fact]
    public void ReadsWideNamesAndSurvivesBrokenFiles()
    {
        using var t = new TempDir();
        File.WriteAllBytes(t.File("A.sav"), Save("Björns Welt", 2, false, "", 1, DateTime.UtcNow, wideName: true));
        File.WriteAllBytes(t.File("B.sav"), [1, 2, 3]);
        var worlds = DragonwildsSaves.List(t.Path);
        Assert.Equal(2, worlds.Count);
        var a = worlds.Single(w => w.Slot == "A");
        Assert.Equal("Björns Welt", a.WorldName);
        Assert.Equal(DragonwildsSaves.Difficulty.Creative, a.Mode);
        Assert.False(a.HasPassword);
        Assert.Null(worlds.Single(w => w.Slot == "B").WorldName);
    }

    [Fact]
    public void ImportCopiesAWorldAndRefusesToOverwriteUnasked()
    {
        using var t = new TempDir();
        var client = Directory.CreateDirectory(t.File("client")).FullName;
        var server = t.File("server");
        File.WriteAllBytes(Path.Combine(client, "Neu.sav"), Save("Neu", 0, false, "", 1, DateTime.UtcNow));
        File.WriteAllBytes(Path.Combine(client, "Kaputt.sav"), [1, 2, 3]);

        Assert.Equal("Neu", DragonwildsSaves.Import(Path.Combine(client, "Neu.sav"), server, overwrite: false));
        Assert.True(File.Exists(Path.Combine(server, "Neu.sav")));
        Assert.Throws<IOException>(() => DragonwildsSaves.Import(Path.Combine(client, "Neu.sav"), server, overwrite: false));
        DragonwildsSaves.Import(Path.Combine(client, "Neu.sav"), server, overwrite: true);
        Assert.Throws<InvalidDataException>(() => DragonwildsSaves.Import(Path.Combine(client, "Kaputt.sav"), server, overwrite: false));
        Assert.Empty(Directory.GetFiles(server, "*.tmp"));
    }
}

public class LiveBackupTests
{
    [Fact]
    public void SqliteDatabasesAreCopiedAsSnapshotsWhileOpen()
    {
        using var t = new TempDir();
        var world = Directory.CreateDirectory(t.File("Saved")).FullName;
        var db = Path.Combine(world, "game.db");
        SqliteSnapshot.Execute(db, "PRAGMA journal_mode=WAL; CREATE TABLE actors(id INTEGER); INSERT INTO actors VALUES (1),(2),(3);");
        File.WriteAllText(Path.Combine(world, "session.lock"), "x");
        File.WriteAllText(Path.Combine(world, "settings.ini"), "a=1");
        // The server keeps its files open for writing.
        using var held = new FileStream(Path.Combine(world, "settings.ini"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);

        var zip = ProfileBackups.CreateLive(world, t.File("backups"), "auto");
        Assert.NotNull(zip);
        Assert.EndsWith("_auto.zip", zip);
        using var archive = ZipFile.OpenRead(zip!);
        var names = archive.Entries.Select(e => e.FullName.Replace('\\', '/')).ToList();
        Assert.Contains(names, n => n.EndsWith("game.db"));
        Assert.Contains(names, n => n.EndsWith("settings.ini"));
        Assert.DoesNotContain(names, n => n.EndsWith("session.lock") || n.EndsWith("-wal") || n.EndsWith("-shm"));

        var restored = t.File("restored.db");
        archive.Entries.Single(e => e.FullName.EndsWith("game.db")).ExtractToFile(restored);
        Assert.Equal(3, SqliteSnapshot.Scalar(restored, "SELECT COUNT(*) FROM actors"));
        Assert.Empty(Directory.GetDirectories(t.File("backups"), ".live-*"));
    }

    [Fact]
    public void PruningRemovesOnlyAutomaticBackups()
    {
        using var t = new TempDir();
        var dir = Directory.CreateDirectory(t.File("b")).FullName;
        var now = DateTime.Now;
        void Make(string name, double hoursAgo)
        {
            var path = Path.Combine(dir, name);
            File.WriteAllText(path, "zip");
            File.SetLastWriteTime(path, now.AddHours(-hoursAgo));
        }
        Make("savegame_1_auto.zip", 1);
        Make("savegame_2_auto.zip", 2);
        Make("savegame_3_auto.zip", 3);
        Make("savegame_4_auto.zip", 24 * 20);
        Make("savegame_5_manual.zip", 24 * 30);
        Make("savegame_6_prerestore.zip", 5);

        Assert.Equal(2, ProfileBackups.PruneAutomatic(dir, keep: 2, keepDays: 14));
        var left = Directory.GetFiles(dir).Select(Path.GetFileName).Order().ToList();
        Assert.Equal(["savegame_1_auto.zip", "savegame_2_auto.zip", "savegame_5_manual.zip", "savegame_6_prerestore.zip"], left);
    }
}

public class ProcessTakeoverTests
{
    [Fact]
    public void NothingRunsFromAnEmptyFolder()
    {
        using var t = new TempDir();
        var profile = new GameProfile { Game = ProfileGame.Dragonwilds, Folder = t.Path };
        Assert.Empty(ProfileServer.FindRunning(profile));
        Assert.Empty(ProfileServer.ProcessesInFolder(t.Path));
    }

    [Fact]
    public void SoulmaskPassesOptionalArgumentsOnlyWhenSet()
    {
        using var t = new TempDir();
        var profile = new GameProfile { Game = ProfileGame.Soulmask, Folder = t.Path };
        var plain = ProfileServer.LaunchArguments(profile);
        Assert.DoesNotContain("-saving=", plain);
        Assert.DoesNotContain("-backup=", plain);
        Assert.DoesNotContain("-mod=", plain);
        profile.Startup["saving"] = "300";
        profile.Startup["Mods"] = "123, 456";
        var custom = ProfileServer.LaunchArguments(profile);
        Assert.Contains("-saving=300", custom);
        Assert.Contains("-mod=\"123,456\"", custom);
    }
}
