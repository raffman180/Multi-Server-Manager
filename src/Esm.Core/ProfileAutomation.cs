namespace Esm.Core;

/// <summary>
/// Timing decisions for one extra server profile: daily restart, crash restart with loop protection, automatic backups.
/// Pure logic; the view model performs the actions and never runs two of them at once.
/// </summary>
public sealed class ProfileAutomation
{
    public static readonly TimeSpan CrashWindow = TimeSpan.FromMinutes(15);
    public const int MaxCrashRestarts = 3;
    public static readonly TimeSpan MinBackupInterval = TimeSpan.FromMinutes(5);

    readonly DailyRestart _daily = new();
    readonly Queue<DateTime> _crashRestarts = new();

    /// <summary>Time of the newest backup this profile has (manual or automatic).</summary>
    public DateTime? LastBackupAt { get; set; }

    public DateTime? NextRestart(GameProfile p, DateTime now) => _daily.Next(p.DailyRestart, p.DailyRestartTime, now);

    public DailyRestart.Action RestartTick(GameProfile p, DateTime now, bool online, DateTime? startedAt) =>
        _daily.Tick(p.DailyRestart, p.DailyRestartTime, now, online, startedAt);

    public static TimeSpan BackupInterval(GameProfile p) =>
        TimeSpan.FromMinutes(Math.Max(MinBackupInterval.TotalMinutes, p.BackupIntervalMinutes));

    public DateTime? NextBackup(GameProfile p, DateTime? startedAt)
    {
        if (!p.AutoBackup) return null;
        var basis = new[] { LastBackupAt, startedAt }.Max();
        return basis is { } b ? b + BackupInterval(p) : null;
    }

    /// <summary>Backups run only while the server runs: a stopped world does not change.</summary>
    public bool BackupDue(GameProfile p, DateTime now, bool online, DateTime? startedAt) =>
        p.AutoBackup && online && NextBackup(p, startedAt) is { } next && now >= next;

    /// <summary>True when one more crash restart is allowed (at most three within fifteen minutes).</summary>
    public bool AllowCrashRestart(DateTime now)
    {
        while (_crashRestarts.Count > 0 && now - _crashRestarts.Peek() > CrashWindow) _crashRestarts.Dequeue();
        if (_crashRestarts.Count >= MaxCrashRestarts) return false;
        _crashRestarts.Enqueue(now);
        return true;
    }

    public static string? ValidateTime(string? text) => DailyRestart.TryParseTime(text, out var t) ? t.ToString("HH\\:mm") : null;
}
