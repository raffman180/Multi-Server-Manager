using System.Net;
using System.Net.Sockets;
using System.Text;
using Esm.Core;
using Xunit;

namespace Esm.Tests;

public class UnrealPlayerLogTests
{
    // Line shapes copied from a real Conan Exiles server log (names, ids and addresses replaced).
    const string Probe1 = "[2026.05.23-21.03.50:288][242]LogNet: NotifyAcceptingConnection accepted from: 203.0.113.5:61000";
    const string LoginA = "[2026.05.23-21.04.41:407][245]LogNet: Login request: userId: STEAM:111 platform: Fls";
    const string JoinA = "[2026.05.23-21.04.42:283][297]LogNet: Join succeeded: Alice";
    const string LoginB = "[2026.05.23-21.10.00:000][100]LogNet: Login request: userId: STEAM:222 platform: Fls";
    const string JoinB = "[2026.05.23-21.10.01:000][101]LogNet: Join succeeded: Bob Builder";
    const string ProbeClose = "[2026.05.23-21.04.33:102][753]LogNet: UNetConnection::Close: [UNetConnection] RemoteAddr: 203.0.113.5:61000, Name: IpConnection_1, Driver: Name:GameNetDriver Def:GameNetDriver IpNetDriver_1, IsServer: YES, PC: NULL, Owner: NULL, UniqueId: INVALID, Channels: 3, Time: 2026.05.23-21.04.33";
    const string ProbeDisconnect = "[2026.05.23-21.04.33:102][753]LogNet: Player disconnected: Unknown";
    const string CloseA = "[2026.05.23-21.31.18:000][500]LogNet: UNetConnection::Close: [UNetConnection] RemoteAddr: 198.51.100.7:50000, Name: IpConnection_2, Driver: Name:GameNetDriver Def:GameNetDriver IpNetDriver_1, IsServer: YES, PC: FunCombat_PlayerController_C_1, Owner: FunCombat_PlayerController_C_1, UniqueId: STEAM:111, Channels: 173, Time: 2026.05.23-21.31.18";
    const string DisconnectB = "[2026.05.23-21.40.00:000][600]LogNet: Player disconnected: Bob Builder";

    static UnrealPlayerLog Feed(params string[] lines)
    {
        var log = new UnrealPlayerLog();
        foreach (var line in lines) log.Feed(line);
        return log;
    }

    [Fact]
    public void Join_AddsPlayerWithLocalJoinTime()
    {
        var log = Feed(Probe1, LoginA, JoinA);

        var player = Assert.Single(log.Players);
        Assert.Equal("Alice", player.Name);
        Assert.Equal(new DateTime(2026, 5, 23, 21, 4, 42, 283, DateTimeKind.Utc).ToLocalTime(), player.Since);
    }

    [Fact]
    public void ProbesWithoutController_AreIgnored()
    {
        var log = Feed(Probe1, ProbeClose, ProbeDisconnect, LoginA, JoinA, ProbeClose, ProbeDisconnect);

        Assert.Equal(1, log.Count);
    }

    [Fact]
    public void ConnectionClose_RemovesThePlayerByUniqueId()
    {
        var log = Feed(LoginA, JoinA, LoginB, JoinB, CloseA);

        Assert.Equal("Bob Builder", Assert.Single(log.Players).Name);
    }

    [Fact]
    public void PlayerDisconnected_RemovesThePlayerByName()
    {
        var log = Feed(LoginA, JoinA, LoginB, JoinB, DisconnectB);

        Assert.Equal("Alice", Assert.Single(log.Players).Name);
    }

    [Fact]
    public void CloseAndDisconnectForTheSamePlayer_RemoveOnlyOnce()
    {
        var log = Feed(LoginA, JoinA, LoginB, JoinB, CloseA, "[2026.05.23-21.31.18:001][500]LogNet: Player disconnected: Alice");

        Assert.Equal("Bob Builder", Assert.Single(log.Players).Name);
    }

    [Fact]
    public void Reconnect_KeepsOneEntryWithTheFirstJoinTime()
    {
        var log = Feed(LoginA, JoinA, LoginA, "[2026.05.23-22.00.00:000][1]LogNet: Join succeeded: Alice");

        var player = Assert.Single(log.Players);
        Assert.Equal(new DateTime(2026, 5, 23, 21, 4, 42, 283, DateTimeKind.Utc).ToLocalTime(), player.Since);
    }

    [Fact]
    public void NewLogFile_ResetsThePlayers()
    {
        var log = Feed(LoginA, JoinA, "Log file open, 12/14/26 06:29:41");

        Assert.Equal(0, log.Count);
    }

    [Fact]
    public void DragonwildsBuildLimit_BecomesTheMaximum()
    {
        var log = Feed("[2026.12.14-05.29.47:608][121]LogDomMatcherSession: Maximum allowed player number by this build is 6.");

        Assert.Equal(6, log.Snapshot(fallbackMax: 40).Max);
    }

    [Fact]
    public void Snapshot_UsesTheFallbackMaximumWithoutALogLimit()
    {
        Assert.Equal(40, Feed(LoginA, JoinA).Snapshot(fallbackMax: 40).Max);
    }

    [Fact]
    public void Rebuild_ReadsTheWholeLogOfARunningServer()
    {
        var path = Path.Combine(Path.GetTempPath(), $"esm-players-{Guid.NewGuid():N}.log");
        try
        {
            File.WriteAllLines(path, ["Log file open, 05/23/26 20:00:00", LoginA, JoinA, LoginB, JoinB, DisconnectB]);
            using var open = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);   // the server keeps its log open
            var log = new UnrealPlayerLog();
            log.Feed(LoginB);
            log.Feed(JoinB);

            log.Rebuild(path);

            Assert.Equal("Alice", Assert.Single(log.Players).Name);
        }
        finally { File.Delete(path); }
    }
}

public class MinecraftPingTests
{
    [Fact]
    public void Parse_ReadsCountLimitAndNames()
    {
        var status = MinecraftPing.Parse("""{"version":{"name":"1.21.4","protocol":769},"players":{"max":20,"online":2,"sample":[{"name":"Alex","id":"1b2c3d4e-0000-0000-0000-000000000001"},{"name":"Steve","id":"1b2c3d4e-0000-0000-0000-000000000002"}]},"description":"x"}""");

        Assert.NotNull(status);
        Assert.Equal(2, status.Online);
        Assert.Equal(20, status.Max);
        Assert.Equal(["Alex", "Steve"], status.Names);
    }

    [Fact]
    public void Parse_SkipsAnonymousEntriesOfAHiddenPlayerList()
    {
        var status = MinecraftPing.Parse("""{"players":{"max":10,"online":3,"sample":[{"name":"Anonymous Player","id":"00000000-0000-0000-0000-000000000000"}]}}""");

        Assert.NotNull(status);
        Assert.Equal(3, status.Online);
        Assert.Empty(status.Names);
    }

    [Fact]
    public void Parse_WithoutPlayers_ReturnsNull() => Assert.Null(MinecraftPing.Parse("""{"description":"starting"}"""));

    [Fact]
    public void Query_SpeaksTheStatusProtocol()
    {
        // A tiny fake server: answers one status request the way a Minecraft server does.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        const string json = """{"players":{"max":8,"online":1,"sample":[{"name":"Kai","id":"aa000000-0000-0000-0000-000000000001"}]}}""";
        var server = Task.Run(() =>
        {
            using var client = listener.AcceptTcpClient();
            using var stream = client.GetStream();
            var handshake = ReadPacket(stream);
            Assert.Equal(0x00, handshake[0]);
            Assert.Equal(1, handshake[^1]);                // next state: status
            Assert.Equal(new byte[] { 0x00 }, ReadPacket(stream));
            var body = new List<byte> { 0x00 };
            var text = Encoding.UTF8.GetBytes(json);
            body.AddRange(VarInt(text.Length));
            body.AddRange(text);
            var framed = VarInt(body.Count).Concat(body).ToArray();
            stream.Write(framed);
        });

        var status = MinecraftPing.Query("127.0.0.1", port, 3000);
        server.Wait(5000);
        listener.Stop();

        Assert.NotNull(status);
        Assert.Equal(1, status.Online);
        Assert.Equal(8, status.Max);
        Assert.Equal(["Kai"], status.Names);
    }

    [Fact]
    public void Query_NobodyListening_ReturnsNull()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        Assert.Null(MinecraftPing.Query("127.0.0.1", port, 1000));
    }

    static byte[] ReadPacket(Stream stream)
    {
        var length = ReadVarInt(stream);
        var data = new byte[length];
        var read = 0;
        while (read < length) read += stream.Read(data, read, length - read);
        return data;
    }

    static int ReadVarInt(Stream stream)
    {
        int value = 0, shift = 0;
        while (true)
        {
            var b = stream.ReadByte();
            value |= (b & 0x7F) << shift;
            if ((b & 0x80) == 0) return value;
            shift += 7;
        }
    }

    static List<byte> VarInt(int value)
    {
        var bytes = new List<byte>();
        var v = (uint)value;
        do
        {
            var b = (byte)(v & 0x7F);
            v >>= 7;
            if (v != 0) b |= 0x80;
            bytes.Add(b);
        } while (v != 0);
        return bytes;
    }
}

public class ProfilePlayersTests
{
    [Theory]
    [InlineData(ProfileGame.Dragonwilds, PlayerSource.UnrealLog)]
    [InlineData(ProfileGame.ConanExiles, PlayerSource.UnrealLog)]
    [InlineData(ProfileGame.Soulmask, PlayerSource.SteamQuery)]
    [InlineData(ProfileGame.MinecraftJava, PlayerSource.MinecraftPing)]
    [InlineData(ProfileGame.Custom, PlayerSource.None)]
    public void SourceFor_PicksTheWayEachGameReportsPlayers(ProfileGame game, PlayerSource expected) =>
        Assert.Equal(expected, ProfilePlayers.SourceFor(game));
}
