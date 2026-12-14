using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Esm.Core;
using Esm.Core.Remote;

namespace Esm.Tests;

public class AccessKeyTests
{
    [Fact]
    public void Generate_IsValidAndFormatted()
    {
        var key = AccessKey.Generate();
        Assert.True(AccessKey.IsValid(key));
        Assert.Matches("^[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}$", AccessKey.Format(key));
        Assert.NotEqual(key, AccessKey.Generate());
    }

    [Theory]
    [InlineData("abcd-efgh-jkmn-pqrs", "ABCD-EFGH-JKMN-PQRS")]
    [InlineData(" ABCD EFGH JKMN PQRS ", "ABCD-EFGH-JKMN-PQRS")]
    [InlineData("ABCDEFGHJKMNPQRS", "ABCD-EFGH-JKMN-PQRS")]
    public void Format_AcceptsLooseInput(string input, string expected)
    {
        Assert.True(AccessKey.IsValid(input));
        Assert.Equal(expected, AccessKey.Format(input));
    }

    [Theory]
    [InlineData("")]
    [InlineData("ABCD-EFGH")]
    [InlineData("ABCD-EFGH-JKMN-PQRS-TUVW")]
    public void IsValid_RejectsWrongLength(string input) => Assert.False(AccessKey.IsValid(input));

    [Fact]
    public void Lan_AcceptsOnlyLocalAddresses()
    {
        Assert.True(Lan.IsLocal(IPAddress.Parse("192.168.178.20")));
        Assert.True(Lan.IsLocal(IPAddress.Parse("10.0.0.5")));
        Assert.True(Lan.IsLocal(IPAddress.Parse("172.20.1.1")));
        Assert.True(Lan.IsLocal(IPAddress.Loopback));
        Assert.True(Lan.IsLocal(IPAddress.Parse("::ffff:192.168.178.20")));
        Assert.False(Lan.IsLocal(IPAddress.Parse("203.0.113.10")));
        Assert.False(Lan.IsLocal(IPAddress.Parse("8.8.8.8")));
        Assert.False(Lan.IsLocal(IPAddress.Parse("172.32.0.1")));
    }
}

/// <summary>Host and client talking over the loopback interface, like two PCs in a home network.</summary>
public sealed class RemoteRoundTripTests : IDisposable
{
    readonly string _key = AccessKey.Generate();
    readonly int _port = FreePort();
    readonly RemoteHost _host;
    readonly List<RemoteConnection> _connections = [];

    static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    public RemoteRoundTripTests()
    {
        _host = new RemoteHost([new RemoteAccess(RemoteAccess.OwnerId, "Test owner", _key, RemoteRole.Full)], IPAddress.Loopback, _port, a => { a(); return Task.CompletedTask; },
            _ => new JsonObject { ["state"] = "Offline", ["hello"] = "snapshot" },
            async (peer, op, a) =>
            {
                await Task.Yield();
                return op switch
                {
                    "ping" => "pong",
                    "echo" => a?["x"]?.DeepClone(),
                    "big" => new string('x', 2_000_000),
                    _ => throw new InvalidOperationException("unknown request " + op),
                };
            })
        { RejectDelay = TimeSpan.FromMilliseconds(50) };
        _host.DiscoveryReply = new JsonObject { ["app"] = "ESM", ["v"] = 1, ["name"] = "Test [RM]", ["machine"] = "TESTPC", ["port"] = _port, ["version"] = "1.0" }.ToJsonString();
        _host.Start();
    }

    async Task<RemoteConnection> ConnectAsync(string? key = null)
    {
        var conn = await RemoteClient.ConnectAsync("127.0.0.1", _port, key ?? _key, "test", CancellationToken.None);
        _connections.Add(conn);
        return conn;
    }

    [Fact]
    public async Task Connect_GetsSnapshot_AndAnswersRequests()
    {
        var conn = await ConnectAsync();
        _ = conn.Peer.RunAsync();
        Assert.Equal("snapshot", conn.Welcome["hello"]?.GetValue<string>());
        Assert.Equal("pong", (await conn.Peer.RequestAsync("ping", null))?.GetValue<string>());
        var echo = await conn.Peer.RequestAsync("echo", new JsonObject { ["x"] = new JsonObject { ["umlaut"] = "Jörg" } });
        Assert.Equal("Jörg", echo?["umlaut"]?.GetValue<string>());
        Assert.Equal(2_000_000, (await conn.Peer.RequestAsync("big", null))?.GetValue<string>().Length);
        await Assert.ThrowsAsync<RemoteRequestException>(() => conn.Peer.RequestAsync("nope", null));
        Assert.Single(_host.Clients);
    }

    [Fact]
    public async Task Broadcast_ReachesClient_InOrder()
    {
        var conn = await ConnectAsync();
        var got = new List<int>();
        var done = new TaskCompletionSource();
        conn.Peer.OnEvent = (op, a) =>
        {
            lock (got) got.Add(a!["n"]!.GetValue<int>());
            if (got.Count == 50) done.TrySetResult();
        };
        _ = conn.Peer.RunAsync();
        await WaitAsync(() => _host.HasClients);
        for (var i = 0; i < 50; i++) _host.Broadcast("log", new JsonObject { ["n"] = i });
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(Enumerable.Range(0, 50), got);
    }

    [Fact]
    public async Task WrongKey_IsRejected()
    {
        var ex = await Assert.ThrowsAsync<RemoteConnectException>(() => ConnectAsync(AccessKey.Generate()));
        Assert.Equal(ConnectFailure.WrongKey, ex.Failure);
        Assert.Empty(_host.Clients);
    }

    [Fact]
    public async Task ManyWrongKeys_LockOutTheAddress_EvenWithTheRightKey()
    {
        _host.LockoutAfter = 3;
        for (var i = 0; i < 3; i++)
            await Assert.ThrowsAsync<RemoteConnectException>(() => ConnectAsync(AccessKey.Generate()));
        var ex = await Assert.ThrowsAsync<RemoteConnectException>(() => ConnectAsync());
        Assert.Equal(ConnectFailure.WrongKey, ex.Failure);
    }

    [Fact]
    public async Task ClientDisconnect_IsNoticedByHost()
    {
        var conn = await ConnectAsync();
        _ = conn.Peer.RunAsync();
        await WaitAsync(() => _host.Clients.Count == 1);
        conn.Peer.Close();
        await WaitAsync(() => _host.Clients.Count == 0);
    }

    [Fact]
    public async Task HostDispose_ClosesClient()
    {
        var conn = await ConnectAsync();
        var closed = new TaskCompletionSource();
        conn.Peer.Closed += _ => closed.TrySetResult();
        _ = conn.Peer.RunAsync();
        await WaitAsync(() => _host.HasClients);
        _host.Dispose();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(conn.Peer.IsClosed);
    }

    [Fact]
    public async Task NotAManager_IsReported()
    {
        var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        var port = ((IPEndPoint)other.LocalEndpoint).Port;
        var serve = Task.Run(async () =>
        {
            using var c = await other.AcceptTcpClientAsync();
            var s = c.GetStream();
            await s.WriteAsync("HTTP/1.1 400 Bad Request\r\n\r\n"u8.ToArray());
            await Task.Delay(500);
        });
        var ex = await Assert.ThrowsAsync<RemoteConnectException>(() => RemoteClient.ConnectAsync("127.0.0.1", port, _key, "test", CancellationToken.None));
        Assert.Equal(ConnectFailure.NotAManager, ex.Failure);
        other.Stop();
        await serve;
    }

    [Fact]
    public async Task Unreachable_IsReported()
    {
        var ex = await Assert.ThrowsAsync<RemoteConnectException>(() => RemoteClient.ConnectAsync("127.0.0.1", FreePort(), _key, "test", CancellationToken.None));
        Assert.Equal(ConnectFailure.Unreachable, ex.Failure);
    }

    [Fact]
    public async Task Discovery_FindsHost()
    {
        var found = await Discovery.SearchAsync(_port, TimeSpan.FromSeconds(1), "127.0.0.1");
        var m = Assert.Single(found);
        Assert.Equal("Test [RM]", m.Name);
        Assert.Equal("TESTPC", m.Machine);
        Assert.Equal(_port, m.Port);
    }

    [Theory]
    [InlineData("127.0.0.1", "127.0.0.1", 15640)]
    [InlineData("192.168.178.20:15641", "192.168.178.20", 15641)]
    [InlineData(" server-pc ", "server-pc", 15640)]
    public void ParseAddress_SplitsHostAndPort(string input, string host, int port)
    {
        var (h, p) = RemoteClient.ParseAddress(input, 15640);
        Assert.Equal(host, h);
        Assert.Equal(port, p);
    }

    static async Task WaitAsync(Func<bool> condition)
    {
        var until = DateTime.Now.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.Now > until) throw new TimeoutException();
            await Task.Delay(20);
        }
    }

    public void Dispose()
    {
        foreach (var c in _connections) c.Peer.Close();
        _host.Dispose();
    }
}

public class RemoteWireTests
{
    [Fact]
    public void Backups_RoundTrip()
    {
        var list = new List<Backups.Entry> { new(@"C:\b\savegame_20261213_101500_manual.zip", new DateTime(2026, 12, 13, 10, 15, 0), 12345) };
        var back = Wire.Backups(Wire.Backups(list));
        var e = Assert.Single(back);
        Assert.Equal(list[0].Path, e.Path);
        Assert.Equal(list[0].Time, e.Time);
        Assert.Equal(12345, e.Bytes);
    }

    [Fact]
    public void Players_RoundTrip()
    {
        var since = new DateTime(2026, 12, 13, 20, 0, 0);
        var back = Wire.Players(Wire.Players([new OnlinePlayer("Jörg", since), new OnlinePlayer("", since.AddMinutes(5))]));
        Assert.Equal(["Jörg", ""], back.Select(p => p.Name));
        Assert.Equal(since, back[0].Since);
    }

    [Fact]
    public void Proxy_AppliesState()
    {
        var proxy = new RemoteServerProxy();
        var changes = new List<ServerState>();
        proxy.StateChanged += changes.Add;
        var started = new DateTime(2026, 12, 13, 18, 0, 0);
        Assert.True(proxy.ApplyState(Wire.State(ServerState.Online, started, null, true)));
        Assert.Equal(ServerState.Online, proxy.State);
        Assert.Equal(started, proxy.StartedAt);
        Assert.True(proxy.PendingChanges);
        Assert.True(proxy.IsRunning);
        Assert.False(proxy.ApplyState(Wire.State(ServerState.Online, started, null, true)));
        proxy.MarkDisconnected(); // the server PC is out of reach: shown as offline until reconnected
        Assert.Equal([ServerState.Online, ServerState.Offline], changes);
        Assert.False(proxy.IsRunning);
    }

    [Fact]
    public void Backups_Contains_OnlyListedBackups()
    {
        using var t = new TempDir();
        var good = t.File("savegame_20261213_101500_manual.zip");
        File.WriteAllBytes(good, [1, 2, 3]);
        var other = t.File("enshrouded_server.json");
        File.WriteAllText(other, "{}");
        Assert.True(Backups.Contains(t.Path, good));
        Assert.False(Backups.Contains(t.Path, other));
        Assert.False(Backups.Contains(t.Path, t.File("savegame_19990101_000000_manual.zip")));
        Assert.False(Backups.Contains(t.Path, Path.Combine(t.Path, "..", Path.GetFileName(t.Path), "..", "x.zip")));
    }

    [Fact]
    public void Settings_MachineKeys_ArePartOfTheFile_AndFromJsonCopies()
    {
        var s = new ManagerSettings { RemoteEnabled = true, RemoteKey = AccessKey.Generate(), ClientMode = true, ClientHost = "192.168.178.20" };
        var j = s.ToJson();
        foreach (var k in ManagerSettings.MachineKeys) Assert.True(j.ContainsKey(k), k);
        var copy = ManagerSettings.FromJson(j);
        j["ClientHost"] = "changed";
        Assert.Equal("192.168.178.20", copy.ClientHost);
        Assert.True(copy.RemoteEnabled);
        Assert.Equal(s.RemoteKey, copy.RemoteKey);
    }

    [Fact]
    public void Settings_RemotePort_IsClamped()
    {
        var j = new ManagerSettings().ToJson();
        j["RemotePort"] = 99999;
        Assert.Equal(65535, ManagerSettings.FromJson(j).RemotePort);
        Assert.Equal(RemoteDefaults.Port, new ManagerSettings().RemotePort);
    }
}

public class RemoteAccessRoleTests
{
    [Theory]
    [InlineData("p.list")]
    [InlineData("p.log")]
    [InlineData("p.start")]
    [InlineData("p.stop")]
    [InlineData("p.restart")]
    [InlineData("p.skip")]
    [InlineData("players")]
    public void Operator_MayWatchAndControlEveryServer(string op) =>
        Assert.True(new RemoteAccess("a", "Mitspieler", "KEY", RemoteRole.Operator).May(op));

    [Theory]
    [InlineData("p.fields")]
    [InlineData("p.save")]
    [InlineData("p.mods")]
    [InlineData("p.mod.toggle")]
    [InlineData("p.mods.update")]
    [InlineData("p.backup")]
    [InlineData("settings.save")]
    [InlineData("backup.delete")]
    public void Operator_MayNotChangeSettingsModsOrBackups(string op) =>
        Assert.False(new RemoteAccess("a", "Mitspieler", "KEY", RemoteRole.Operator).May(op));

    [Fact]
    public void Full_MayDoEverything() =>
        Assert.True(new RemoteAccess(RemoteAccess.OwnerId, "Owner", "KEY", RemoteRole.Full).May("p.save"));

    [Fact]
    public void IgnoreConnReset_DoesNotThrow()
    {
        using var udp = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
        Lan.IgnoreConnReset(udp);
    }
}
