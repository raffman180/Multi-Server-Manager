using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace Esm.Core.Remote;

/// <summary>
/// Lets other PCs control this manager: TCP for the encrypted control connection and a UDP responder so PCs in the
/// home network can find it. Each person has an own access key with a role. Connections from outside the local
/// network are dropped unless internet access is allowed; repeated wrong keys from one address are locked out.
/// </summary>
public sealed class RemoteHost : IDisposable
{
    sealed record KeyEntry(RemoteAccess Access, byte[] Master);

    readonly IPAddress _bind;
    readonly int _port;
    readonly Func<Action, Task> _onUi;
    readonly Func<RpcPeer, JsonObject> _snapshot;
    readonly Func<RpcPeer, string, JsonObject?, Task<JsonNode?>> _handler;
    readonly CancellationTokenSource _cts = new();
    readonly List<RpcPeer> _peers = [];
    readonly Dictionary<IPAddress, (int Fails, DateTime Until)> _fails = [];
    volatile KeyEntry[] _keys = [];
    volatile bool _allowInternet;
    int _handshakes;
    TcpListener? _listener;
    UdpClient? _udp;

    /// <param name="access">Access keys with their roles (see <see cref="AccessKey"/>).</param>
    /// <param name="onUi">Runs an action on the UI thread (the snapshot and the admission must not interleave with broadcasts).</param>
    /// <param name="snapshot">Everything a new client needs, fitting its role (runs on the UI thread).</param>
    /// <param name="handler">Answers requests the client's role allows (marshal to the UI thread yourself).</param>
    public RemoteHost(IReadOnlyList<RemoteAccess> access, IPAddress bind, int port, Func<Action, Task> onUi, Func<RpcPeer, JsonObject> snapshot,
                      Func<RpcPeer, string, JsonObject?, Task<JsonNode?>> handler)
    {
        _bind = bind;
        _port = port;
        _onUi = onUi;
        _snapshot = snapshot;
        _handler = handler;
        SetAccess(access);
    }

    /// <summary>Reply to "who is there?" in the home network (JSON, set by the app).</summary>
    public volatile string DiscoveryReply = "{}";

    public TimeSpan LockoutTime { get; set; } = TimeSpan.FromMinutes(5);
    public int LockoutAfter { get; set; } = 8;
    public TimeSpan RejectDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Most connections still proving their key at once (the rest is dropped).</summary>
    public int MaxHandshakes { get; set; } = 16;

    /// <summary>Connected PCs changed. Fires on a worker thread.</summary>
    public event Action? ClientsChanged;

    /// <summary>Something worth a log line (connect, disconnect, wrong key). Fires on a worker thread.</summary>
    public event Action<LogKind, string, string>? Notice;

    public IReadOnlyList<RpcPeer> Clients
    {
        get { lock (_peers) return _peers.ToList(); }
    }

    public int Port => _port;

    /// <summary>
    /// Also accept connections from outside the home network. Turning it off disconnects PCs connected from outside.
    /// </summary>
    public bool AllowInternet
    {
        get => _allowInternet;
        set
        {
            _allowInternet = value;
            if (!value)
                foreach (var p in Clients.Where(p => p.FromInternet))
                    p.Close();
        }
    }

    /// <summary>
    /// Replaces the keys. PCs whose key was removed or whose role changed are disconnected; renamed ones stay.
    /// The key stretching is slow (PBKDF2) but cached, so only new keys cost time.
    /// </summary>
    public void SetAccess(IReadOnlyList<RemoteAccess> access)
    {
        var keys = access.Where(a => AccessKey.IsValid(a.Key))
                         .Select(a => new KeyEntry(a, AccessKey.DeriveMaster(a.Key)))
                         .ToArray();
        _keys = keys;
        foreach (var p in Clients)
        {
            var now = keys.FirstOrDefault(k => k.Access.Id == p.Access?.Id)?.Access;
            if (now is null || p.Access is null || AccessKey.Normalize(now.Key) != AccessKey.Normalize(p.Access.Key) || now.Role != p.Access.Role)
                p.Close();
            else
                p.Access = now;
        }
        ClientsChanged?.Invoke();
    }

    /// <summary>Starts listening. Throws <see cref="SocketException"/> when the port is taken.</summary>
    public void Start()
    {
        _listener = new TcpListener(_bind, _port);
        _listener.Start();
        try
        {
            _udp = new UdpClient(new IPEndPoint(_bind, _port));
            IgnoreConnReset(_udp);
        }
        catch (SocketException)
        {
            _udp = null; // search does not work then, typing the address still does
        }
        _ = AcceptLoopAsync(_listener);
        if (_udp is not null) _ = DiscoveryLoopAsync(_udp);
    }

    internal static void IgnoreConnReset(UdpClient udp)
    {
        // Windows reports ICMP "port unreachable" from earlier sends as an error on the next receive
        const int SIO_UDP_CONNRESET = -1744830452;
        try { udp.Client.IOControl(SIO_UDP_CONNRESET, [0, 0, 0, 0], null); } catch (Exception) { /* not supported */ }
    }

    /// <summary>Sends an event to the connected PCs (call on the UI thread, see constructor).</summary>
    /// <param name="to">Only PCs this returns true for (e.g. by role); null = all.</param>
    public void Broadcast(string op, JsonObject? args, RpcPeer? except = null, Func<RpcPeer, bool>? to = null)
    {
        List<RpcPeer> peers;
        lock (_peers)
        {
            if (_peers.Count == 0) return;
            peers = _peers.ToList();
        }
        byte[]? frame = null;
        foreach (var p in peers)
        {
            if (ReferenceEquals(p, except) || (to is not null && !to(p))) continue;
            frame ??= RpcPeer.EncodeEvent(op, args);
            p.Post(frame);
        }
    }

    public bool HasClients
    {
        get { lock (_peers) return _peers.Count > 0; }
    }

    async Task AcceptLoopAsync(TcpListener listener)
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient tcp;
            try { tcp = await listener.AcceptTcpClientAsync(_cts.Token); }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { return; }
            catch (SocketException) { continue; }
            _ = HandleAsync(tcp);
        }
    }

    async Task HandleAsync(TcpClient tcp)
    {
        var ep = tcp.Client.RemoteEndPoint as IPEndPoint;
        var ip = ep?.Address is { IsIPv4MappedToIPv6: true } m ? m.MapToIPv4() : ep?.Address;
        var local = ip is not null && Lan.IsLocal(ip);
        if (ip is null || (!local && !_allowInternet))
        {
            tcp.Dispose();
            return;
        }
        if (Interlocked.Increment(ref _handshakes) > MaxHandshakes)
        {
            Interlocked.Decrement(ref _handshakes);
            tcp.Dispose();
            return;
        }
        var counted = true;
        var where = local ? ip.ToString() : $"{ip} (Internet)";
        var lockedOut = IsLockedOut(ip); // still answered like a wrong key, so the other PC can say why
        tcp.NoDelay = true;
        RpcPeer? peer = null;
        try
        {
            using var hs = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            hs.CancelAfter(TimeSpan.FromSeconds(15));
            var stream = tcp.GetStream();
            var keys = _keys;
            SecureChannel ch;
            byte[] hello;
            int index;
            try
            {
                (ch, index, hello) = await SecureChannel.AcceptAnyAsync(stream, keys.Select(k => k.Master).ToList(), hs.Token);
            }
            catch (RemoteAuthException)
            {
                var locked = RegisterFailure(ip);
                if (!lockedOut)
                    Notice?.Invoke(LogKind.Warning,
                        $"Fernzugriff: falscher Zugangsschlüssel von {where}" + (locked ? $" – für {LockoutTime.TotalMinutes:0} Minuten gesperrt." : "."),
                        $"Remote access: wrong access key from {where}" + (locked ? $" – locked out for {LockoutTime.TotalMinutes:0} minutes." : "."));
                await Task.Delay(RejectDelay);
                await SecureChannel.SendRejectAsync(stream);
                tcp.Dispose();
                return;
            }
            if (lockedOut)
            {
                await Task.Delay(RejectDelay);
                await ch.SendRejectAsync();
                tcp.Dispose();
                return;
            }
            if (JsonNode.Parse(hello) is not JsonObject h || (string?)h["op"] != "hello")
            {
                tcp.Dispose();
                return;
            }
            ClearFailures(ip);
            var access = keys[index].Access;
            peer = new RpcPeer(ch, tcp, ip.ToString())
            {
                Name = Clean((string?)h["a"]?["machine"]) is { Length: > 0 } n ? n : ip.ToString(),
                Access = access,
                FromInternet = !local,
            };
            var p = peer;
            p.OnRequest = (op, a) => p.Access?.May(op) == true
                ? _handler(p, op, a)
                : throw new UnauthorizedAccessException("Dafür fehlt diesem Zugang die Berechtigung. / This access is not allowed to do that.");
            p.Closed += OnPeerClosed;
            // welcome and admission in one UI step: no broadcast can slip in between
            await _onUi(() =>
            {
                var w = _snapshot(p);
                w["role"] = RemoteAccess.RoleId(access.Role);
                w["access"] = access.Name;
                p.PostEvent("welcome", w);
                lock (_peers) _peers.Add(p);
            });
            Interlocked.Decrement(ref _handshakes);
            counted = false;
            Notice?.Invoke(LogKind.System, $"Fernzugriff: {p.Name} ({where}, Zugang „{access.Name}“) verbunden.",
                                           $"Remote access: {p.Name} ({where}, access “{access.Name}”) connected.");
            ClientsChanged?.Invoke();
            await p.RunAsync();
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or RemoteProtocolException
                                      or ObjectDisposedException or System.Text.Json.JsonException or EndOfStreamException or InvalidOperationException)
        {
            peer?.Close();
            tcp.Dispose();
        }
        finally
        {
            if (counted) Interlocked.Decrement(ref _handshakes);
        }
    }

    static string Clean(string? s) => new string((s ?? "").Where(c => !char.IsControl(c)).Take(40).ToArray()).Trim();

    void OnPeerClosed(RpcPeer p)
    {
        bool removed;
        lock (_peers) removed = _peers.Remove(p);
        if (!removed) return;
        if (!_cts.IsCancellationRequested)
            Notice?.Invoke(LogKind.System, $"Fernzugriff: {p.Name} getrennt.", $"Remote access: {p.Name} disconnected.");
        ClientsChanged?.Invoke();
    }

    bool IsLockedOut(IPAddress ip)
    {
        lock (_fails) return _fails.TryGetValue(ip, out var f) && f.Fails >= LockoutAfter && f.Until > DateTime.Now;
    }

    /// <summary>Counts a wrong key; true when the address is now locked out.</summary>
    bool RegisterFailure(IPAddress ip)
    {
        lock (_fails)
        {
            if (_fails.Count > 1000) // from the internet many addresses may try: forget the expired ones
                foreach (var old in _fails.Where(f => f.Value.Until <= DateTime.Now).Select(f => f.Key).ToList())
                    _fails.Remove(old);
            var count = _fails.TryGetValue(ip, out var prev) && prev.Until > DateTime.Now ? prev.Fails : 0;
            _fails[ip] = (count + 1, DateTime.Now + LockoutTime);
            return count + 1 >= LockoutAfter;
        }
    }

    void ClearFailures(IPAddress ip)
    {
        lock (_fails) _fails.Remove(ip);
    }

    async Task DiscoveryLoopAsync(UdpClient udp)
    {
        var ask = Encoding.ASCII.GetBytes(RemoteDefaults.DiscoverRequest);
        while (!_cts.IsCancellationRequested)
        {
            UdpReceiveResult r;
            try { r = await udp.ReceiveAsync(_cts.Token); }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { return; }
            catch (SocketException) { continue; }
            // the search answers only the home network, also when internet access is on
            if (!Lan.IsLocal(r.RemoteEndPoint.Address) || !r.Buffer.AsSpan().SequenceEqual(ask)) continue;
            try { await udp.SendAsync(Encoding.UTF8.GetBytes(DiscoveryReply), r.RemoteEndPoint, _cts.Token); }
            catch (Exception e) when (e is SocketException or ObjectDisposedException or OperationCanceledException) { }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener?.Stop(); } catch (SocketException) { }
        _udp?.Dispose();
        List<RpcPeer> peers;
        lock (_peers)
        {
            peers = _peers.ToList();
            _peers.Clear();
        }
        foreach (var p in peers) p.Close();
    }
}
