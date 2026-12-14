using System.Globalization;

namespace Esm.Core;

/// <summary>
/// Daily restart at a fixed time. Checked every 15 s: warns 5 minutes ahead (log only – Enshrouded has
/// no chat command), restarts only inside the first 2 minutes of the slot, once per day, and skips a
/// server that has run for less than 10 minutes.
/// </summary>
public sealed class DailyRestart
{
    public static readonly TimeSpan Warning = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan MinUptime = TimeSpan.FromMinutes(10);

    public DateOnly? DoneDate { get; private set; }
    public DateOnly? WarnedDate { get; private set; }

    public static bool TryParseTime(string? text, out TimeOnly time)
    {
        time = default;
        var parts = (text ?? "").Trim().Replace('.', ':').Split(':');
        if (parts.Length is < 1 or > 2) return false;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var h) || h is < 0 or > 23) return false;
        var m = 0;
        if (parts.Length == 2 && (parts[1].Length != 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out m) || m > 59))
            return false;
        time = new TimeOnly(h, m);
        return true;
    }

    /// <summary>The next restart moment after now (today or tomorrow, respecting "already done today").</summary>
    public DateTime? Next(ManagerSettings s, DateTime now) => Next(s.DailyRestartEnabled, s.DailyRestartTime, now);

    public DateTime? Next(bool enabled, string? time, DateTime now)
    {
        if (!enabled || !TryParseTime(time, out var t)) return null;
        var today = now.Date + t.ToTimeSpan();
        var doneToday = DoneDate == DateOnly.FromDateTime(now);
        return now < today + Window && !doneToday ? today : today.AddDays(1);
    }

    public enum Action { None, Warn, Restart, SkipYoung }

    /// <summary>Decides what to do at this tick. Marks warn/done so each happens once per day.</summary>
    public Action Tick(ManagerSettings s, DateTime now, bool serverOnline, DateTime? startedAt) =>
        Tick(s.DailyRestartEnabled, s.DailyRestartTime, now, serverOnline, startedAt);

    public Action Tick(bool enabled, string? time, DateTime now, bool serverOnline, DateTime? startedAt)
    {
        if (!enabled || !TryParseTime(time, out var t)) return Action.None;
        var date = DateOnly.FromDateTime(now);
        var slot = now.Date + t.ToTimeSpan();
        if (DoneDate == date) return Action.None;

        if (now >= slot - Warning && now < slot)
        {
            if (WarnedDate == date || !serverOnline) return Action.None;
            WarnedDate = date;
            return Action.Warn;
        }
        if (now >= slot && now < slot + Window)
        {
            DoneDate = date;
            if (!serverOnline) return Action.None;
            if (startedAt is { } st && now - st < MinUptime) return Action.SkipYoung;
            return Action.Restart;
        }
        return Action.None;
    }
}
