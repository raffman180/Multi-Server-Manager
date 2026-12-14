using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace Esm.Core.Remote;

/// <summary>A request the other side answered with an error.</summary>
public sealed class RemoteRequestException(string message) : Exception(message);

/// <summary>
/// Requests, answers and events in both directions over one <see cref="SecureChannel"/>.
/// Messages: {"t":"q","id":1,"op":"start","a":{}} · {"t":"r","id":1,"ok":true,"r":…} · {"t":"e","op":"state","a":{}}.
/// Outgoing frames leave in the order they were posted; requests are handed to <see cref="OnRequest"/> in arrival order.
/// </summary>
public sealed class RpcPeer : IDisposable
{
    readonly SecureChannel _ch;
    readonly TcpClient _tcp;
    readonly Channel<byte[]> _out = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    readonly ConcurrentDictionary<long, TaskCompletionSource<JsonNode?>> _pending = new();
    readonly CancellationTokenSource _cts = new();
    long _nextId;
    int _closed;

    public RpcPeer(SecureChannel channel, TcpClient tcp, string address)
    {
        _ch = channel;
        _tcp = tcp;
        Address = address;
        _ = WriteLoopAsync();
    }

    /// <summary>Machine name the other side sent.</summary>
    public string Name { get; set; } = "";

    /// <summary>Which access key the PC used (server side); decides what it may do.</summary>
    public RemoteAccess? Access { get; set; }

    /// <summary>Connected from outside the home network (server side).</summary>
    public bool FromInternet { get; init; }
    public string Address { get; }
    public DateTime ConnectedAt { get; } = DateTime.Now;
    public bool IsClosed => Volatile.Read(ref _closed) != 0;

    /// <summary>Answers a request; the returned node is sent back. Exceptions become error answers.</summary>
    public Func<string, JsonObject?, Task<JsonNode?>>? OnRequest { get; set; }

    public Action<string, JsonObject?>? OnEvent { get; set; }

    public event Action<RpcPeer>? Closed;

    public static byte[] Encode(JsonObject msg) => Encoding.UTF8.GetBytes(msg.ToJsonString());

    public static byte[] EncodeEvent(string op, JsonObject? args) => Encode(new JsonObject { ["t"] = "e", ["op"] = op, ["a"] = args });

    /// <summary>Queues raw frame content (already encoded); used to send one event to many peers.</summary>
    public void Post(byte[] frame)
    {
        if (!IsClosed) _out.Writer.TryWrite(frame);
    }

    public void PostEvent(string op, JsonObject? args) => Post(EncodeEvent(op, args));

    public async Task<JsonNode?> RequestAsync(string op, JsonObject? args = null, TimeSpan? timeout = null)
    {
        if (IsClosed) throw new IOException("Verbindung getrennt / disconnected");
        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            Post(Encode(new JsonObject { ["t"] = "q", ["id"] = id, ["op"] = op, ["a"] = args }));
            using var to = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(30));
            using var reg = to.Token.Register(() => tcs.TrySetException(new TimeoutException($"Keine Antwort auf „{op}“ / no answer to “{op}”")));
            return await tcs.Task;
        }
        finally { _pending.TryRemove(id, out _); }
    }

    /// <summary>Reads until the connection ends. Call once.</summary>
    public async Task RunAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var data = await _ch.ReceiveAsync(_cts.Token);
                if (data is null) break;
                if (JsonNode.Parse(data) is not JsonObject msg) continue;
                var t = (string?)msg["t"];
                var op = (string?)msg["op"] ?? "";
                var args = msg["a"] as JsonObject;
                switch (t)
                {
                    case "q":
                        _ = AnswerAsync(msg["id"]?.GetValue<long>() ?? 0, op, args);
                        break;
                    case "r":
                        if (_pending.TryRemove(msg["id"]?.GetValue<long>() ?? 0, out var tcs))
                        {
                            if (msg["ok"]?.GetValue<bool>() == true) tcs.TrySetResult(msg["r"]?.DeepClone());
                            else tcs.TrySetException(new RemoteRequestException((string?)msg["e"] ?? "error"));
                        }
                        break;
                    case "e":
                        OnEvent?.Invoke(op, args);
                        break;
                }
            }
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or OperationCanceledException
                                      or RemoteAuthException or RemoteProtocolException or System.Text.Json.JsonException or EndOfStreamException
                                      or InvalidOperationException)
        {
        }
        finally { Close(); }
    }

    async Task AnswerAsync(long id, string op, JsonObject? args)
    {
        JsonObject res;
        try
        {
            var handler = OnRequest ?? throw new InvalidOperationException($"unknown request {op}");
            var r = await handler(op, args);
            res = new JsonObject { ["t"] = "r", ["id"] = id, ["ok"] = true, ["r"] = r?.Parent is null ? r : r.DeepClone() };
        }
        catch (Exception e)
        {
            res = new JsonObject { ["t"] = "r", ["id"] = id, ["ok"] = false, ["e"] = e.Message };
        }
        Post(Encode(res));
    }

    async Task WriteLoopAsync()
    {
        try
        {
            await foreach (var frame in _out.Reader.ReadAllAsync(_cts.Token))
                await _ch.SendAsync(frame, _cts.Token);
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
        {
        }
        finally { Close(); }
    }

    public void Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        _out.Writer.TryComplete();
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
        try { _tcp.Dispose(); } catch (Exception) { /* already gone */ }
        foreach (var (_, tcs) in _pending)
            tcs.TrySetException(new IOException("Verbindung getrennt / disconnected"));
        _pending.Clear();
        Closed?.Invoke(this);
    }

    public void Dispose() => Close();
}
