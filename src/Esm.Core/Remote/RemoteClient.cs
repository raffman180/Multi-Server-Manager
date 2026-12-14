using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace Esm.Core.Remote;

public enum ConnectFailure { Unreachable, WrongKey, NotAManager, Timeout }

public sealed class RemoteConnectException(ConnectFailure failure, string message, Exception? inner = null) : Exception(message, inner)
{
    public ConnectFailure Failure { get; } = failure;
}

/// <summary>An open connection to a manager on another PC, with the state it sent on connect.</summary>
public sealed record RemoteConnection(RpcPeer Peer, JsonObject Welcome, string Address);

public static class RemoteClient
{
    /// <summary>"host" or "host:port".</summary>
    public static (string Host, int Port) ParseAddress(string address, int defaultPort)
    {
        var a = address.Trim();
        if (IPAddress.TryParse(a, out var ip)) return (ip.ToString(), defaultPort);
        var i = a.LastIndexOf(':');
        if (i > 0 && int.TryParse(a[(i + 1)..], out var p) && p is > 0 and <= 65535) return (a[..i].Trim('[', ']'), p);
        return (a, defaultPort);
    }

    /// <summary>
    /// Connects, proves the key and returns once the other manager sent its state.
    /// The caller must start <see cref="RpcPeer.RunAsync"/> after wiring the handlers.
    /// </summary>
    public static async Task<RemoteConnection> ConnectAsync(string address, int defaultPort, string key, string version, CancellationToken ct = default, string? machine = null)
    {
        var (host, port) = ParseAddress(address, defaultPort);
        var master = await Task.Run(() => AccessKey.DeriveMaster(key), ct);
        var tcp = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        try
        {
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(TimeSpan.FromSeconds(5));
                try { await tcp.ConnectAsync(host, port, cts.Token); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new RemoteConnectException(ConnectFailure.Unreachable, $"{host}:{port} antwortet nicht / does not answer");
                }
                catch (SocketException e)
                {
                    throw new RemoteConnectException(ConnectFailure.Unreachable, $"{host}:{port}: {e.Message}", e);
                }
            }
            using var hs = CancellationTokenSource.CreateLinkedTokenSource(ct);
            hs.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                var ch = await SecureChannel.ConnectAsync(tcp.GetStream(), master, hs.Token);
                var hello = new JsonObject { ["op"] = "hello", ["a"] = new JsonObject { ["machine"] = machine ?? Environment.MachineName, ["version"] = version } };
                await ch.SendAsync(RpcPeer.Encode(hello), hs.Token);
                var first = await ch.ReceiveAsync(hs.Token) ?? throw new RemoteAuthException();
                if (JsonNode.Parse(first) is not JsonObject msg || (string?)msg["op"] != "welcome" || msg["a"] is not JsonObject welcome)
                    throw new RemoteProtocolException("unexpected first message");
                var peer = new RpcPeer(ch, tcp, host);
                return new RemoteConnection(peer, (JsonObject)welcome.DeepClone(), host);
            }
            catch (RemoteAuthException e)
            {
                throw new RemoteConnectException(ConnectFailure.WrongKey, "Zugangsschlüssel passt nicht / access key does not match", e);
            }
            catch (RemoteProtocolException e)
            {
                throw new RemoteConnectException(ConnectFailure.NotAManager, e.Message, e);
            }
            catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
            {
                throw new RemoteConnectException(ConnectFailure.Timeout, "Keine Antwort / no answer", e);
            }
            catch (Exception e) when (e is IOException or SocketException or EndOfStreamException)
            {
                // the other side closed during the handshake: an older lock-out or another program on the port
                throw new RemoteConnectException(ConnectFailure.NotAManager, e.Message, e);
            }
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }
}

/// <summary>A manager that answered the search in the home network.</summary>
public sealed record FoundManager(string Address, int Port, string Name, string Machine, string Version)
{
    public string Display => $"{Name} · {Machine} ({Address})";
}

/// <summary>Finds managers with remote access in the home network (UDP broadcast).</summary>
public static class Discovery
{
    /// <param name="bind">Local address to send from; 127.0.0.1 searches only this PC (checks).</param>
    public static async Task<List<FoundManager>> SearchAsync(int port, TimeSpan wait, string bind = "0.0.0.0", CancellationToken ct = default)
    {
        var local = IPAddress.TryParse(bind, out var b) ? b : IPAddress.Any;
        using var udp = new UdpClient(new IPEndPoint(local, 0)) { EnableBroadcast = !IPAddress.IsLoopback(local) };
        Lan.IgnoreConnReset(udp);
        var ask = Encoding.ASCII.GetBytes(RemoteDefaults.DiscoverRequest);
        var targets = IPAddress.IsLoopback(local) ? [new IPEndPoint(IPAddress.Loopback, port)] : Targets(port);
        var found = new Dictionary<string, FoundManager>();

        async Task SendAllAsync()
        {
            foreach (var t in targets)
            {
                try { await udp.SendAsync(ask, t, ct); }
                catch (SocketException) { /* interface without route */ }
            }
        }

        await SendAllAsync();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(wait);
        var resent = false;
        var started = DateTime.Now;
        while (!cts.IsCancellationRequested)
        {
            if (!resent && DateTime.Now - started > TimeSpan.FromMilliseconds(400))
            {
                resent = true;
                await SendAllAsync(); // one more try: broadcasts get lost
            }
            UdpReceiveResult r;
            try
            {
                using var step = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                step.CancelAfter(TimeSpan.FromMilliseconds(250));
                r = await udp.ReceiveAsync(step.Token);
            }
            catch (OperationCanceledException) { continue; }
            catch (SocketException) { continue; }
            if (!Lan.IsLocal(r.RemoteEndPoint.Address)) continue;
            try
            {
                if (JsonNode.Parse(r.Buffer) is not JsonObject o || (string?)o["app"] != "ESM") continue;
                var addr = r.RemoteEndPoint.Address.IsIPv4MappedToIPv6 ? r.RemoteEndPoint.Address.MapToIPv4() : r.RemoteEndPoint.Address;
                var m = new FoundManager(addr.ToString(), o["port"]?.GetValue<int>() ?? port, (string?)o["name"] ?? "?",
                                         (string?)o["machine"] ?? "?", (string?)o["version"] ?? "");
                var id = $"{m.Machine}:{m.Port}";
                // the same PC may answer on loopback and on its LAN address: keep the LAN one
                if (!found.TryGetValue(id, out var old) || IPAddress.IsLoopback(IPAddress.Parse(old.Address))) found[id] = m;
            }
            catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or FormatException) { }
        }
        return found.Values.OrderBy(f => f.Name).ToList();
    }

    static List<IPEndPoint> Targets(int port)
    {
        var list = new List<IPEndPoint> { new(IPAddress.Broadcast, port), new(IPAddress.Loopback, port) };
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var u in ni.GetIPProperties().UnicastAddresses)
                {
                    if (u.Address.AddressFamily != AddressFamily.InterNetwork || u.IPv4Mask is null) continue;
                    var a = u.Address.GetAddressBytes();
                    var mask = u.IPv4Mask.GetAddressBytes();
                    var bc = new byte[4];
                    for (var i = 0; i < 4; i++) bc[i] = (byte)(a[i] | ~mask[i]);
                    list.Add(new IPEndPoint(new IPAddress(bc), port));
                }
            }
        }
        catch (Exception e) when (e is NetworkInformationException or PlatformNotSupportedException or SocketException) { /* the plain broadcast still goes out */ }
        return list.DistinctBy(e => e.ToString()).ToList();
    }
}
