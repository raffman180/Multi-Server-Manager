using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Esm.Core;

/// <summary>Who is on a profile server right now. Known lists the players whose names are known; Count can be higher.</summary>
public sealed record PlayerSnapshot(int Count, int? Max, IReadOnlyList<OnlinePlayer> Known);

/// <summary>How the manager learns the players of a game.</summary>
public enum PlayerSource { None, UnrealLog, SteamQuery, MinecraftPing }

public static class ProfilePlayers
{
    /// <summary>
    /// Dragonwilds has no query port (it lists itself through Epic Online Services), so the log is the only source.
    /// Conan writes every join and leave to its log, with names. Soulmask answers Steam queries on its query port.
    /// Minecraft answers the status ping every client sends to show the server list.
    /// </summary>
    public static PlayerSource SourceFor(ProfileGame game) => game switch
    {
        ProfileGame.Dragonwilds or ProfileGame.ConanExiles => PlayerSource.UnrealLog,
        ProfileGame.Soulmask => PlayerSource.SteamQuery,
        ProfileGame.MinecraftJava => PlayerSource.MinecraftPing,
        _ => PlayerSource.None,
    };

    /// <summary>The player limit from the profile settings, if the game has one there.</summary>
    public static int? ConfiguredMax(GameProfile profile)
    {
        var key = profile.Game switch
        {
            ProfileGame.ConanExiles or ProfileGame.Soulmask => "MaxPlayers",
            ProfileGame.MinecraftJava => "max-players",
            _ => null,
        };
        if (key is null || profile.Definition.Fields.All(f => f.Key != key)) return null;
        return int.TryParse(GameProfiles.Read(profile, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var max) && max > 0 ? max : null;
    }

    /// <summary>
    /// Asks the running server itself (Steam query or Minecraft status ping). Returns null when it does not answer,
    /// for example while it is still starting. Blocking: call it off the UI thread.
    /// </summary>
    public static PlayerSnapshot? Query(GameProfile profile, Func<string, DateTime> firstSeen, int timeoutMs = 2000)
    {
        switch (SourceFor(profile.Game))
        {
            case PlayerSource.SteamQuery:
            {
                var port = Port(profile, "QueryPort");
                if (port is null) return null;
                var count = A2s.QueryPlayerCount(port.Value, timeoutMs: timeoutMs);
                if (count is null) return null;
                var now = DateTime.Now;
                var known = count > 0
                    ? A2s.QueryPlayers(port.Value, timeoutMs: timeoutMs)
                        .Select(p => new OnlinePlayer(p.Name, now - p.Online)).ToList()
                    : [];
                return new PlayerSnapshot(Math.Max(count.Value, known.Count), ConfiguredMax(profile), known);
            }
            case PlayerSource.MinecraftPing:
            {
                var port = Port(profile, "server-port");
                if (port is null) return null;
                var status = MinecraftPing.Query("127.0.0.1", port.Value, timeoutMs);
                if (status is null) return null;
                var known = status.Names.Select(n => new OnlinePlayer(n, firstSeen(n))).ToList();
                return new PlayerSnapshot(Math.Max(status.Online, known.Count), status.Max ?? ConfiguredMax(profile), known);
            }
            default:
                return null;
        }
    }

    static int? Port(GameProfile profile, string key) =>
        int.TryParse(GameProfiles.Read(profile, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) && port is > 0 and < 65536 ? port : null;
}

/// <summary>
/// Follows an Unreal Engine server log and keeps the list of players on the server.
/// Unreal writes "Login request: … userId: X", then "Join succeeded: Name" when a player is in.
/// Leaving shows as "UNetConnection::Close: … PC: &lt;controller&gt; … UniqueId: X" and, in many games, "Player disconnected: Name".
/// Connections that never got a player controller (server browsers, port scanners) end with "PC: NULL" and are ignored.
/// </summary>
public sealed partial class UnrealPlayerLog
{
    readonly Dictionary<string, OnlinePlayer> _players = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> _nameById = new(StringComparer.Ordinal);
    string? _pendingId;

    /// <summary>The player limit the server printed at start (Dragonwilds: "Maximum allowed player number by this build is 6.").</summary>
    public int? Max { get; private set; }

    public int Count => _players.Count;

    public IReadOnlyList<OnlinePlayer> Players => _players.Values.OrderBy(p => p.Since).ToList();

    public PlayerSnapshot Snapshot(int? fallbackMax) => new(Count, Max ?? fallbackMax, Players);

    public void Reset()
    {
        _players.Clear();
        _nameById.Clear();
        _pendingId = null;
        Max = null;
    }

    /// <summary>Feeds one log line. Lines that are not about players are ignored.</summary>
    public void Feed(string line, DateTime? fallbackTime = null)
    {
        if (line.Length == 0) return;
        if (line.Contains("Log file open", StringComparison.Ordinal) && !line.Contains("LogNet", StringComparison.Ordinal))
        {
            Reset();   // the server started over with a new log
            return;
        }
        if (MaxRegex().Match(line) is { Success: true } max)
        {
            Max = int.Parse(max.Groups[1].Value, CultureInfo.InvariantCulture);
            return;
        }
        if (!line.Contains("LogNet", StringComparison.Ordinal)) return;

        if (LoginRegex().Match(line) is { Success: true } login)
        {
            _pendingId = login.Groups[1].Value;
            return;
        }
        if (JoinRegex().Match(line) is { Success: true } join)
        {
            var name = join.Groups[1].Value.Trim();
            if (name.Length == 0) return;
            var since = LineTime(line) ?? fallbackTime ?? DateTime.Now;
            // A reconnect under the same name keeps its first join time.
            if (!_players.ContainsKey(name)) _players[name] = new OnlinePlayer(name, since);
            if (_pendingId is { } id && IsRealId(id)) _nameById[id] = name;
            _pendingId = null;
            return;
        }
        if (CloseRegex().Match(line) is { Success: true } close)
        {
            var pc = close.Groups[1].Value;
            var id = close.Groups[2].Value.Trim();
            if (pc != "NULL" && _nameById.Remove(id, out var gone)) _players.Remove(gone);
            return;
        }
        if (DisconnectRegex().Match(line) is { Success: true } left)
        {
            var name = left.Groups[1].Value.Trim();
            if (name.Length > 0 && name != "Unknown" && _players.Remove(name))
                foreach (var key in _nameById.Where(kv => kv.Value == name).Select(kv => kv.Key).ToList()) _nameById.Remove(key);
        }
    }

    /// <summary>Reads the whole current log once, e.g. after the manager took over a server that was already running.</summary>
    public void Rebuild(string path)
    {
        Reset();
        try
        {
            if (!File.Exists(path)) return;
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (reader.ReadLine() is { } line) Feed(line);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static bool IsRealId(string id) => id.Length > 0 && !id.Equals("INVALID", StringComparison.OrdinalIgnoreCase);

    /// <summary>Unreal stamps lines in UTC: "[2026.05.23-21.04.42:283][297]…".</summary>
    static DateTime? LineTime(string line) =>
        line.Length > 24 && line[0] == '['
        && DateTime.TryParseExact(line.AsSpan(1, 23), "yyyy.MM.dd-HH.mm.ss:fff", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc)
            ? utc.ToLocalTime()
            : null;

    [GeneratedRegex(@"LogNet: Login request: .*?userId: (\S+)")]
    private static partial Regex LoginRegex();

    [GeneratedRegex(@"LogNet: Join succeeded: (.+)$")]
    private static partial Regex JoinRegex();

    [GeneratedRegex(@"UNetConnection::Close: .*?\bPC: ([^,]+),.*?\bUniqueId: ([^,]+)")]
    private static partial Regex CloseRegex();

    [GeneratedRegex(@"LogNet: Player disconnected: (.+)$")]
    private static partial Regex DisconnectRegex();

    [GeneratedRegex(@"Maximum allowed player number by this build is (\d+)")]
    private static partial Regex MaxRegex();
}

/// <summary>The Minecraft Java status ping (what the multiplayer list shows): online count, limit and up to 12 names.</summary>
public static class MinecraftPing
{
    public sealed record Status(int Online, int? Max, IReadOnlyList<string> Names);

    const string AnonymousId = "00000000-0000-0000-0000-000000000000";

    public static Status? Query(string host, int port, int timeoutMs = 2000)
    {
        try
        {
            using var tcp = new TcpClient();
            if (!tcp.ConnectAsync(host, port).Wait(timeoutMs)) return null;
            tcp.ReceiveTimeout = timeoutMs;
            tcp.SendTimeout = timeoutMs;
            using var stream = tcp.GetStream();

            var handshake = new List<byte>();
            WriteVarInt(handshake, 0x00);              // packet id: handshake
            WriteVarInt(handshake, -1);                // protocol version: any, for a status request
            WriteString(handshake, host);
            handshake.Add((byte)(port >> 8));
            handshake.Add((byte)port);
            WriteVarInt(handshake, 1);                 // next state: status
            Send(stream, handshake);
            Send(stream, [0x00]);                      // status request

            ReadVarInt(stream);                        // packet length
            if (ReadVarInt(stream) != 0x00) return null;
            var length = ReadVarInt(stream);
            if (length is <= 0 or > 1 << 21) return null;
            var json = new byte[length];
            var read = 0;
            while (read < length)
            {
                var n = stream.Read(json, read, length - read);
                if (n <= 0) return null;
                read += n;
            }
            return Parse(Encoding.UTF8.GetString(json));
        }
        catch (Exception ex) when (ex is SocketException or IOException or AggregateException or ObjectDisposedException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Reads the status JSON. Hidden player lists ("hide-online-players") send anonymous entries, which are skipped.</summary>
    public static Status? Parse(string json)
    {
        try
        {
            if (JsonNode.Parse(json)?["players"] is not JsonObject players) return null;
            var online = players["online"]?.GetValue<int>() ?? 0;
            var max = players["max"]?.GetValue<int>();
            var names = players["sample"] is JsonArray sample
                ? sample.OfType<JsonObject>()
                    .Where(p => (string?)p["id"] != AnonymousId)
                    .Select(p => ((string?)p["name"] ?? "").Trim())
                    .Where(n => n.Length > 0)
                    .Distinct()
                    .ToList()
                : [];
            return new Status(online, max, names);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException) { return null; }
    }

    static void Send(Stream stream, IReadOnlyCollection<byte> packet)
    {
        var framed = new List<byte>();
        WriteVarInt(framed, packet.Count);
        framed.AddRange(packet);
        stream.Write(framed.ToArray());
    }

    static void WriteString(List<byte> buffer, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        WriteVarInt(buffer, bytes.Length);
        buffer.AddRange(bytes);
    }

    static void WriteVarInt(List<byte> buffer, int value)
    {
        var v = (uint)value;
        do
        {
            var b = (byte)(v & 0x7F);
            v >>= 7;
            if (v != 0) b |= 0x80;
            buffer.Add(b);
        } while (v != 0);
    }

    static int ReadVarInt(Stream stream)
    {
        int value = 0, shift = 0;
        while (true)
        {
            var b = stream.ReadByte();
            if (b < 0) throw new IOException("Connection closed.");
            value |= (b & 0x7F) << shift;
            if ((b & 0x80) == 0) return value;
            shift += 7;
            if (shift > 35) throw new IOException("VarInt too long.");
        }
    }
}
