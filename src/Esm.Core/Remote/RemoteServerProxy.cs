using System.Text.Json.Nodes;

namespace Esm.Core.Remote;

/// <summary>Small helpers for the JSON that travels between the managers. Times travel as UTC.</summary>
public static class Wire
{
    public static JsonNode? Time(DateTime? t) => t is { } v ? JsonValue.Create(v.ToUniversalTime()) : null;

    public static DateTime? Time(JsonNode? n)
    {
        try { return n is null ? null : n.GetValue<DateTime>().ToLocalTime(); }
        catch (Exception e) when (e is FormatException or InvalidOperationException) { return null; }
    }

    public static string Str(JsonNode? n, string fallback = "")
    {
        try { return n?.GetValue<string>() ?? fallback; }
        catch (InvalidOperationException) { return fallback; }
    }

    public static bool? Bool(JsonNode? n)
    {
        try { return n?.GetValue<bool>(); }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>Numbers from the wire (parsed) as well as from objects built in this process.</summary>
    public static double? Num(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        if (v.TryGetValue<double>(out var d)) return d;
        if (v.TryGetValue<long>(out var l)) return l;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<float>(out var f)) return f;
        if (v.TryGetValue<decimal>(out var m)) return (double)m;
        return null;
    }

    public static JsonObject State(ServerState state, DateTime? startedAt, DateTime? lastBackup, bool pending) => new()
    {
        ["state"] = state.ToString(),
        ["startedAt"] = Time(startedAt),
        ["lastBackup"] = Time(lastBackup),
        ["pending"] = pending,
    };

    public static JsonArray Players(IEnumerable<OnlinePlayer> list) =>
        new(list.Select(p => (JsonNode?)new JsonObject { ["n"] = p.Name, ["s"] = Time(p.Since) }).ToArray());

    public static List<OnlinePlayer> Players(JsonNode? n) => n is JsonArray a
        ? a.OfType<JsonObject>().Select(o => new OnlinePlayer(Str(o["n"]), Time(o["s"]) ?? DateTime.Now)).ToList()
        : [];

    public static JsonArray Backups(IEnumerable<Esm.Core.Backups.Entry> list) =>
        new(list.Select(b => (JsonNode?)new JsonObject { ["p"] = b.Path, ["t"] = Time(b.Time), ["b"] = b.Bytes }).ToArray());

    public static List<Esm.Core.Backups.Entry> Backups(JsonNode? n) => n is JsonArray a
        ? a.OfType<JsonObject>().Select(o => new Esm.Core.Backups.Entry(Str(o["p"]), Time(o["t"]) ?? DateTime.MinValue, (long)(Num(o["b"]) ?? 0))).ToList()
        : [];
}

/// <summary>
/// The server as seen from another PC: state comes from the host's events, commands go to the host.
/// </summary>
public sealed class RemoteServerProxy : IServerControl
{
    RpcPeer? _peer;

    public ServerState State { get; private set; } = ServerState.Offline;
    public DateTime? StartedAt { get; private set; }
    public DateTime? LastBackup { get; private set; }
    public bool PendingChanges { get; private set; }
    public bool IsRunning => State is ServerState.Starting or ServerState.Online or ServerState.Stopping;
    public bool IsBusy => State is ServerState.Updating or ServerState.Starting or ServerState.Stopping;
    public bool Closing { get; set; }
    public bool IsConnected => _peer is { IsClosed: false };

    public event Action<ServerState>? StateChanged;
    public event Action<LogEntry>? Log;
    public event Action<string>? ServerOutput;
    public event Action? PlayersChanged;
    public event Action<string>? BackupCreated;

    public void Attach(RpcPeer? peer) => _peer = peer;

    /// <summary>Applies a "state" event (or the welcome). Returns true when the server state changed.</summary>
    public bool ApplyState(JsonObject? a)
    {
        if (a is null) return false;
        var s = Enum.TryParse<ServerState>(Wire.Str(a["state"]), out var parsed) ? parsed : ServerState.Offline;
        StartedAt = Wire.Time(a["startedAt"]);
        LastBackup = Wire.Time(a["lastBackup"]);
        PendingChanges = Wire.Bool(a["pending"]) ?? false;
        if (s == State) return false;
        State = s;
        StateChanged?.Invoke(s);
        return true;
    }

    /// <summary>The connection is gone: the server state is unknown, show it as off.</summary>
    public void MarkDisconnected()
    {
        _peer = null;
        if (State == ServerState.Offline) return;
        State = ServerState.Offline;
        StateChanged?.Invoke(State);
    }

    public void RaiseLog(LogEntry e)
    {
        if (e.Kind == LogKind.Server) ServerOutput?.Invoke(e.Text);
        else Log?.Invoke(e);
    }

    public void RaisePlayersChanged() => PlayersChanged?.Invoke();

    public void RaiseBackupCreated(string path) => BackupCreated?.Invoke(path);

    RpcPeer Peer => _peer is { IsClosed: false } p ? p : throw new IOException("Nicht mit dem Server-PC verbunden / not connected to the server PC");

    static readonly TimeSpan Long = TimeSpan.FromMinutes(30);

    public async Task<bool> StartAsync(bool unattended, IStartPrompts? prompts = null) =>
        Wire.Bool(await Peer.RequestAsync("start", null, Long)) ?? false;

    public Task StopAsync() => Peer.RequestAsync("stop", null, Long);

    public Task RestartAsync() => Peer.RequestAsync("restart", null, Long);

    public async Task<string?> BackupNowAsync(string reason) =>
        await Peer.RequestAsync("backup.now", new JsonObject { ["reason"] = reason }, Long) is { } r ? Wire.Str(r) : null;

    public async Task<bool> RestoreAsync(string zipPath) =>
        Wire.Bool(await Peer.RequestAsync("backup.restore", new JsonObject { ["p"] = zipPath }, Long)) ?? false;

    public async Task<List<OnlinePlayer>> QueryPlayersAsync() => Wire.Players(await Peer.RequestAsync("players"));

    public void Dispose() => _peer?.Close();
}
