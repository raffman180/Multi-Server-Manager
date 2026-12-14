using System.Diagnostics;
using System.IO.Compression;
using Esm.Core;
using Xunit.Abstractions;

namespace Esm.Tests;

/// <summary>
/// Runs a separate Dragonwilds test copy (never the productive profile). Only when ESM_DW_TEST_DIR points to a
/// server folder whose DedicatedServer.ini is a test configuration. Every process it starts is stopped again.
/// </summary>
[Trait("Category", "RealServer")]
public class DragonwildsLiveTests(ITestOutputHelper output)
{
    static readonly string? Folder = Environment.GetEnvironmentVariable("ESM_DW_TEST_DIR");

    void Log(string text) => output.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {text}");

    static GameProfile TestProfile(string folder) => new()
    {
        Game = ProfileGame.Dragonwilds,
        Name = "Dragonwilds Test",
        Folder = folder,
        Startup = new(StringComparer.OrdinalIgnoreCase) { ["Port"] = "7787" },
    };

    static List<Process> FromFolder(string folder) => Process.GetProcesses().Where(p =>
    {
        try { return p.MainModule?.FileName?.StartsWith(folder, StringComparison.OrdinalIgnoreCase) == true; }
        catch { return false; }
    }).ToList();

    string LogFile => Path.Combine(Folder!, @"RSDragonwilds\Saved\Logs\RSDragonwilds.log");

    string ReadLog()
    {
        using var fs = new FileStream(LogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return new StreamReader(fs).ReadToEnd();
    }

    async Task WaitForLogAsync(string marker, TimeSpan max)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < max)
        {
            if (File.Exists(LogFile) && ReadLog().Contains(marker, StringComparison.Ordinal)) return;
            await Task.Delay(500);
        }
        throw new TimeoutException(marker);
    }

    void Cleanup()
    {
        foreach (var p in FromFolder(Folder!))
        {
            Log($"cleanup: killing {p.ProcessName} {p.Id}");
            try { p.Kill(true); p.WaitForExit(10000); } catch { }
        }
    }

    /// <summary>
    /// The full manager path: start in the hidden console, wait for an autosave, back up live, let a second manager
    /// instance take the server over, stop it there and require a clean engine shutdown with no process left.
    /// </summary>
    [Fact]
    public async Task Start_Save_LiveBackup_Adopt_Stop()
    {
        if (Folder is null) return;
        Assert.Empty(FromFolder(Folder));
        var profile = TestProfile(Folder);
        var storage = Path.Combine(Path.GetTempPath(), "esm-dw-backup-" + Guid.NewGuid().ToString("N"));
        using var first = new ProfileServer();
        using var second = new ProfileServer();
        try
        {
            first.Start(profile);
            Log($"started PID {first.Pid}");
            await Task.Delay(5000);   // the server renames the previous log first
            await WaitForLogAsync("UPDATE SESSION - complete", TimeSpan.FromMinutes(3));
            Log("session ready");

            // The test copy saves every minute (Engine.ini dom.StateSaveFrequencyMins=1).
            var saved = await first.WaitForSaveAsync(TimeSpan.FromSeconds(100));
            Log($"save seen: {saved} at {first.LastSaveAt:HH:mm:ss}");
            Assert.True(saved);

            var world = GameProfiles.WorldFolder(profile)!;
            var zip = ProfileBackups.CreateLive(world, storage, "auto");
            Assert.NotNull(zip);
            using (var archive = ZipFile.OpenRead(zip!))
            {
                var names = archive.Entries.Select(e => e.FullName).ToList();
                Log("backup: " + string.Join(", ", names));
                Assert.Contains(names, n => n.EndsWith("RMTestWelt.sav", StringComparison.OrdinalIgnoreCase));
            }

            var found = ProfileServer.FindRunning(profile);
            Log($"FindRunning: {string.Join(", ", found.Select(p => p.Id))}");
            Assert.Single(found);
            Assert.Equal(first.Pid, found[0].Id);
            second.Adopt(profile, found[0]);
            Assert.True(second.Adopted);
            Assert.True(second.Running);

            var sw = Stopwatch.StartNew();
            var outcome = await second.StopAsync(profile, TimeSpan.FromSeconds(45));
            Log($"stop outcome {outcome} after {sw.Elapsed.TotalSeconds:F1}s");
            Assert.Equal(ProfileServer.StopOutcome.Stopped, outcome);
            Assert.False(second.Running);

            await Task.Delay(2000);
            var left = FromFolder(Folder);
            Log("left: " + (left.Count == 0 ? "(none)" : string.Join(", ", left.Select(p => $"{p.ProcessName} {p.Id}"))));
            Assert.Empty(left);
            var log = ReadLog();
            Assert.Contains("LogExit: Exiting.", log);
            Assert.Contains("Log file closed", log);
        }
        finally
        {
            Cleanup();
            try { Directory.Delete(storage, true); } catch { }
        }
    }

    /// <summary>"Hart beenden": ends the server and its crash reporter.</summary>
    [Fact]
    public async Task Kill_EndsProcessTree()
    {
        if (Folder is null) return;
        Assert.Empty(FromFolder(Folder));
        var profile = TestProfile(Folder);
        using var server = new ProfileServer();
        try
        {
            server.Start(profile);
            await Task.Delay(5000);
            await WaitForLogAsync("UPDATE SESSION - complete", TimeSpan.FromMinutes(3));
            Assert.True(await server.KillAsync(TimeSpan.FromSeconds(15)));
            Assert.False(server.Running);
            await Task.Delay(2000);
            Assert.Empty(FromFolder(Folder));
        }
        finally { Cleanup(); }
    }
}
