using System.Collections.Concurrent;
using Esm.Core;
using Xunit.Abstractions;

namespace Esm.Tests;

/// <summary>
/// Runs against the real installed server. Only when ESM_REAL_CONFIG points to a manager_config.json
/// (a copy is used; the original is never written). Fails fast if a server is already running.
/// </summary>
[Trait("Category", "RealServer")]
public class RealServerTests(ITestOutputHelper output)
{
    static readonly string? ConfigPath = Environment.GetEnvironmentVariable("ESM_REAL_CONFIG");
    readonly ConcurrentQueue<LogEntry> _log = new();
    readonly HashSet<int> _ourPids = [];
    int _lines;

    static async Task<bool> WaitFor(Func<bool> cond, TimeSpan timeout)
    {
        var end = DateTime.Now + timeout;
        while (DateTime.Now < end)
        {
            if (cond()) return true;
            await Task.Delay(250);
        }
        return cond();
    }

    ServerController NewController(ManagerSettings s, string tag)
    {
        var c = new ServerController(() => s) { CrashRestartDelay = TimeSpan.FromSeconds(2) };
        c.Log += e => { _log.Enqueue(e); output.WriteLine($"{e.Time:HH:mm:ss} [{tag}] {e.Kind}: {e.Text}"); };
        c.ServerOutput += text => Interlocked.Add(ref _lines, text.Count(ch => ch == '\n'));
        c.StateChanged += _ => { if (c.Pid is { } p) lock (_ourPids) _ourPids.Add(p); };
        return c;
    }

    [Fact]
    public async Task Start_Crash_Takeover_CleanStop()
    {
        if (ConfigPath is null || !File.Exists(ConfigPath)) { output.WriteLine("ESM_REAL_CONFIG not set – skipped"); return; }
        Assert.Empty(ProcessTools.FindServerPids());

        using var t = new TempDir();
        var copy = t.File(ManagerSettings.FileName);
        File.Copy(ConfigPath, copy);
        var s = ManagerSettings.Load(copy);
        s.AutoUpdateGame = false;
        s.BackupIntervalMinutes = 0;
        s.AutoRestartOnCrash = true;

        using var a = NewController(s, "A");
        using var b = NewController(s, "B");
        try
        {
            // 1) start and come online
            var t0 = DateTime.Now;
            Assert.True(await a.StartAsync(unattended: true));
            Assert.True(await WaitFor(() => a.State == ServerState.Online, TimeSpan.FromSeconds(120)), "not online");
            output.WriteLine($"online after {(DateTime.Now - t0).TotalSeconds:0.0} s, {_lines} log lines");
            Assert.True(_lines > 0, "no log lines were tailed");
            Assert.EndsWith("[RM]", A2s.QueryName(s.QueryPort));
            Assert.Equal(0, A2s.QueryPlayerCount(s.QueryPort));

            // 2) crash: kill it, the controller starts a new one by itself
            var firstPid = a.Pid!.Value;
            System.Diagnostics.Process.GetProcessById(firstPid).Kill();
            Assert.True(await WaitFor(() => a.Pid is { } p && p != firstPid, TimeSpan.FromSeconds(30)), "no crash restart");
            Assert.True(await WaitFor(() => a.State == ServerState.Online, TimeSpan.FromSeconds(120)), "not online after crash restart");
            Assert.Single(ProcessTools.FindServerPids());

            // 3) the manager closes but leaves the server running; a new manager takes it over
            var running = a.Pid!.Value;
            a.Closing = true;
            Assert.Equal(running, b.AdoptRunning());
            Assert.True(await WaitFor(() => b.State == ServerState.Online, TimeSpan.FromSeconds(60)), "takeover not online");

            // 4) clean stop via Ctrl+C from the new manager
            var t1 = DateTime.Now;
            await b.StopAsync();
            output.WriteLine($"stopped after {(DateTime.Now - t1).TotalSeconds:0.0} s");
            Assert.Equal(ServerState.Offline, b.State);
            Assert.Empty(ProcessTools.FindServerPids());
            Assert.DoesNotContain(_log, e => e.Kind == LogKind.Error);
            Assert.DoesNotContain(_log, e => e.Text.Contains("erzwinge") || e.Text.Contains("forcing"));
            Assert.DoesNotContain(_log, e => e.Text.Contains("Strg+C konnte nicht") || e.Text.Contains("Could not send Ctrl+C"));
        }
        finally
        {
            a.Closing = b.Closing = true;
            if (b.IsRunning) await b.StopAsync();
            if (a.IsRunning) await a.StopAsync();
            int[] pids;
            lock (_ourPids) pids = [.. _ourPids];
            foreach (var pid in pids.Intersect(ProcessTools.FindServerPids())) // never leave a test server behind
                try { System.Diagnostics.Process.GetProcessById(pid).Kill(); } catch { }
        }
    }
}
