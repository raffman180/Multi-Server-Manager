using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Esm.Core;

/// <summary>Steam server query (A2S) on the query port: player count and player list.</summary>
public static class A2s
{
    public sealed record Player(string Name, TimeSpan Online);

    static readonly byte[] InfoRequest = [0xFF, 0xFF, 0xFF, 0xFF, (byte)'T', .. "Source Engine Query\0"u8];

    static byte[]? Exchange(string host, int port, byte[] request, Func<byte[], byte[]?> challengeFollowUp, int timeoutMs)
    {
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        udp.Client.ReceiveTimeout = timeoutMs;
        var ep = new IPEndPoint(IPAddress.Parse(host), port);
        try
        {
            udp.Send(request, request.Length, ep);
            IPEndPoint? from = null;
            var data = udp.Receive(ref from);
            if (data.Length >= 9 && data[4] == 0x41) // challenge
            {
                var follow = challengeFollowUp(data[5..9]);
                if (follow is null) return null;
                udp.Send(follow, follow.Length, ep);
                data = udp.Receive(ref from);
            }
            return data;
        }
        catch (SocketException)
        {
            return null;
        }
    }

    /// <summary>Player count from A2S_INFO, or null if the server does not answer.</summary>
    public static int? QueryPlayerCount(int port, string host = "127.0.0.1", int timeoutMs = 2000)
    {
        var data = Exchange(host, port, InfoRequest, ch => [.. InfoRequest, .. ch], timeoutMs);
        if (data is null) return null;
        if (data.Length <= 5 || data[4] != 0x49) return 0;
        var off = 6;
        for (var i = 0; i < 4; i++) // name, map, folder, game
        {
            var end = Array.IndexOf(data, (byte)0, off);
            if (end < 0) return 0;
            off = end + 1;
        }
        off += 2; // app id
        return off < data.Length ? data[off] : 0;
    }

    /// <summary>Server name from A2S_INFO, or null.</summary>
    public static string? QueryName(int port, string host = "127.0.0.1", int timeoutMs = 2000)
    {
        var data = Exchange(host, port, InfoRequest, ch => [.. InfoRequest, .. ch], timeoutMs);
        if (data is null || data.Length <= 6 || data[4] != 0x49) return null;
        var end = Array.IndexOf(data, (byte)0, 6);
        return end < 0 ? null : Encoding.UTF8.GetString(data, 6, end - 6);
    }

    public static List<Player> QueryPlayers(int port, string host = "127.0.0.1", int timeoutMs = 2000)
    {
        var players = new List<Player>();
        byte[] req = [0xFF, 0xFF, 0xFF, 0xFF, 0x55, 0xFF, 0xFF, 0xFF, 0xFF];
        var data = Exchange(host, port, req, ch => [0xFF, 0xFF, 0xFF, 0xFF, 0x55, .. ch], timeoutMs);
        if (data is null || data.Length < 6 || data[4] != 0x44) return players;
        int count = data[5], off = 6;
        for (var i = 0; i < count && off < data.Length; i++)
        {
            off += 1; // index
            var end = Array.IndexOf(data, (byte)0, off);
            var name = end >= 0 ? Encoding.UTF8.GetString(data, off, end - off).Trim() : "";
            off = end >= 0 ? end + 1 : data.Length;
            off += 4; // score
            var seconds = off + 4 <= data.Length ? BitConverter.ToSingle(data, off) : 0f;
            off += 4;
            players.Add(new Player(name, TimeSpan.FromSeconds(Math.Max(0, seconds))));
        }
        return players;
    }
}
