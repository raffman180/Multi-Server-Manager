using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Esm.Core.Remote;

public static class RemoteDefaults
{
    /// <summary>TCP for the control connection, UDP for the search in the home network.</summary>
    public const int Port = 15640;

    public const string DiscoverRequest = "ESM-DISCOVER-1";
}

/// <summary>The access key: 16 characters (80 bit) shown as XXXX-XXXX-XXXX-XXXX, typed once on the other PC.</summary>
public static class AccessKey
{
    const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // no 0/O, 1/I
    static readonly ConcurrentDictionary<string, byte[]> Derived = new();

    public static string Generate() => Format(new string(RandomNumberGenerator.GetItems<char>(Alphabet, 16)));

    /// <summary>Upper case without dashes or spaces.</summary>
    public static string Normalize(string? key) => new((key ?? "").Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    public static bool IsValid(string? key) => Normalize(key) is { Length: 16 } n && n.All(c => Alphabet.Contains(c));

    public static string Format(string key)
    {
        var n = Normalize(key);
        return n.Length == 16 ? $"{n[..4]}-{n[4..8]}-{n[8..12]}-{n[12..]}" : n;
    }

    /// <summary>Stretched key both sides share. Slow on purpose (PBKDF2), cached per key.</summary>
    public static byte[] DeriveMaster(string key) => Derived.GetOrAdd(Normalize(key), n =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(n), "ESM-Remote-v1"u8.ToArray(), 100_000, HashAlgorithmName.SHA256, 32));
}

/// <summary>Only the home network may connect: private, link-local and loopback addresses.</summary>
public static class Lan
{
    /// <summary>Windows reports ICMP "port unreachable" from earlier sends as an error on the next receive; switch that off.</summary>
    public static void IgnoreConnReset(UdpClient udp)
    {
        if (!OperatingSystem.IsWindows()) return;
        const int SIO_UDP_CONNRESET = -1744830452;
        try { udp.Client.IOControl(SIO_UDP_CONNRESET, [0, 0, 0, 0], null); } catch (Exception) { /* not supported */ }
    }

    public static bool IsLocal(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return b[0] == 10
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254);
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal || ip.IsIPv6SiteLocal;
        return false;
    }

    /// <summary>IPv4 addresses of this PC in the home network (for "type this on the other PC").</summary>
    public static List<string> OwnAddresses()
    {
        var list = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var u in ni.GetIPProperties().UnicastAddresses)
                    if (u.Address.AddressFamily == AddressFamily.InterNetwork && Lan.IsLocal(u.Address) && !IPAddress.IsLoopback(u.Address)
                        && !u.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                        list.Add(u.Address.ToString());
            }
        }
        catch (NetworkInformationException) { }
        return list.Distinct().ToList();
    }
}

/// <summary>The access key did not match (the other side rejected us, or could not read our frames).</summary>
public sealed class RemoteAuthException() : Exception("Zugangsschlüssel passt nicht / access key does not match");

/// <summary>The other side is not an Enshrouded Server Manager (or a different protocol version).</summary>
public sealed class RemoteProtocolException(string message) : Exception(message);

/// <summary>
/// Encrypted, authenticated frames over a stream. Both sides prove the key: a session key is derived from the
/// shared key and two fresh random values, and every frame is AES-256-GCM sealed with a counter nonce, so
/// frames cannot be read, changed, replayed or reordered.
/// Frame: [int32 big-endian length][ciphertext][16-byte tag]; length 0 = "rejected" (sent in plain).
/// </summary>
public sealed class SecureChannel : IDisposable
{
    static readonly byte[] Magic = "ESMR"u8.ToArray();
    const byte Version = 1;
    const int HelloSize = 4 + 1 + 32;
    public const int MaxFrame = 32 * 1024 * 1024;

    readonly Stream _stream;
    readonly AesGcm _send, _recv;
    readonly SemaphoreSlim _sendLock = new(1, 1);
    ulong _sendCounter, _recvCounter;

    SecureChannel(Stream stream, byte[] master, byte[] clientNonce, byte[] serverNonce, bool isClient)
    {
        _stream = stream;
        var prk = HKDF.Extract(HashAlgorithmName.SHA256, master, [.. clientNonce, .. serverNonce]);
        var c2s = HKDF.Expand(HashAlgorithmName.SHA256, prk, 32, "client-to-server"u8.ToArray());
        var s2c = HKDF.Expand(HashAlgorithmName.SHA256, prk, 32, "server-to-client"u8.ToArray());
        _send = new AesGcm(isClient ? c2s : s2c, 16);
        _recv = new AesGcm(isClient ? s2c : c2s, 16);
    }

    public static async Task<SecureChannel> ConnectAsync(Stream stream, byte[] master, CancellationToken ct)
    {
        var clientNonce = RandomNumberGenerator.GetBytes(32);
        await stream.WriteAsync(Hello(clientNonce), ct);
        await stream.FlushAsync(ct);
        var serverNonce = ParseHello(await ReadExactAsync(stream, HelloSize, ct)
                                     ?? throw new RemoteProtocolException("Verbindung sofort geschlossen / closed right away"));
        return new SecureChannel(stream, master, clientNonce, serverNonce, isClient: true);
    }

    /// <summary>Largest first frame accepted before the key is known (the client's short hello).</summary>
    const int MaxFirstFrame = 64 * 1024;

    /// <summary>
    /// Server side with several keys (one per person): reads the client's first frame and finds the key that opens it.
    /// Returns the channel, the index of that key and the first frame's content.
    /// Throws <see cref="RemoteAuthException"/> when no key fits; answer with <see cref="SendRejectAsync(Stream)"/>.
    /// </summary>
    public static async Task<(SecureChannel Channel, int KeyIndex, byte[] First)> AcceptAnyAsync(Stream stream, IReadOnlyList<byte[]> masters, CancellationToken ct)
    {
        var clientNonce = ParseHello(await ReadExactAsync(stream, HelloSize, ct)
                                     ?? throw new RemoteProtocolException("closed"));
        var serverNonce = RandomNumberGenerator.GetBytes(32);
        await stream.WriteAsync(Hello(serverNonce), ct);
        await stream.FlushAsync(ct);
        var head = await ReadExactAsync(stream, 4, ct) ?? throw new EndOfStreamException();
        var len = BinaryPrimitives.ReadInt32BigEndian(head);
        if (len < 16 || len > MaxFirstFrame) throw new RemoteProtocolException($"bad first frame length {len}");
        var body = await ReadExactAsync(stream, len, ct) ?? throw new EndOfStreamException();
        for (var i = 0; i < masters.Count; i++)
        {
            var ch = new SecureChannel(stream, masters[i], clientNonce, serverNonce, isClient: false);
            var plain = new byte[len - 16];
            try
            {
                ch._recv.Decrypt(Nonce(0), body.AsSpan(0, len - 16), body.AsSpan(len - 16), plain, head);
                ch._recvCounter = 1;
                return (ch, i, plain);
            }
            catch (CryptographicException)
            {
                ch.Dispose();
            }
        }
        throw new RemoteAuthException();
    }

    static byte[] Hello(byte[] nonce) => [.. Magic, Version, .. nonce];

    static byte[] ParseHello(byte[] hello)
    {
        if (!hello.AsSpan(0, 4).SequenceEqual(Magic))
            throw new RemoteProtocolException("Kein Enshrouded Server Manager / not an Enshrouded Server Manager");
        if (hello[4] != Version)
            throw new RemoteProtocolException($"Andere Programmversion (Protokoll {hello[4]}) / different version (protocol {hello[4]})");
        return hello[5..];
    }

    static byte[] Nonce(ulong counter)
    {
        var n = new byte[12];
        BinaryPrimitives.WriteUInt64BigEndian(n.AsSpan(4), counter);
        return n;
    }

    public async Task SendAsync(ReadOnlyMemory<byte> plain, CancellationToken ct = default)
    {
        if (plain.Length + 16 > MaxFrame) throw new InvalidOperationException("frame too large");
        await _sendLock.WaitAsync(ct);
        try
        {
            var len = plain.Length + 16;
            var buf = new byte[4 + len];
            BinaryPrimitives.WriteInt32BigEndian(buf, len);
            _send.Encrypt(Nonce(_sendCounter++), plain.Span, buf.AsSpan(4, plain.Length), buf.AsSpan(4 + plain.Length, 16), buf.AsSpan(0, 4));
            await _stream.WriteAsync(buf, ct);
            await _stream.FlushAsync(ct);
        }
        finally { _sendLock.Release(); }
    }

    /// <summary>Tells the other side its key was wrong (plain zero-length frame).</summary>
    public Task SendRejectAsync() => SendRejectAsync(_stream);

    /// <inheritdoc cref="SendRejectAsync()"/>
    public static async Task SendRejectAsync(Stream stream)
    {
        try
        {
            await stream.WriteAsync(new byte[4]);
            await stream.FlushAsync();
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException) { }
    }

    /// <summary>
    /// Next frame, or null at the end of the stream. Throws <see cref="RemoteAuthException"/> when the frame
    /// cannot be authenticated (wrong key, tampering) or the other side rejected us.
    /// Only one caller may receive at a time.
    /// </summary>
    public async Task<byte[]?> ReceiveAsync(CancellationToken ct = default)
    {
        var head = await ReadExactAsync(_stream, 4, ct);
        if (head is null) return null;
        var len = BinaryPrimitives.ReadInt32BigEndian(head);
        if (len == 0) throw new RemoteAuthException();
        if (len < 16 || len > MaxFrame) throw new RemoteProtocolException($"bad frame length {len}");
        var body = await ReadExactAsync(_stream, len, ct) ?? throw new EndOfStreamException();
        var plain = new byte[len - 16];
        try
        {
            _recv.Decrypt(Nonce(_recvCounter++), body.AsSpan(0, len - 16), body.AsSpan(len - 16), plain, head);
        }
        catch (CryptographicException)
        {
            throw new RemoteAuthException();
        }
        return plain;
    }

    /// <summary>Reads exactly <paramref name="count"/> bytes; null if the stream ends before the first byte.</summary>
    static async Task<byte[]?> ReadExactAsync(Stream s, int count, CancellationToken ct)
    {
        var buf = new byte[count];
        var read = 0;
        while (read < count)
        {
            var n = await s.ReadAsync(buf.AsMemory(read), ct);
            if (n == 0)
            {
                if (read == 0) return null;
                throw new EndOfStreamException();
            }
            read += n;
        }
        return buf;
    }

    public void Dispose()
    {
        _send.Dispose();
        _recv.Dispose();
        _sendLock.Dispose();
    }
}
