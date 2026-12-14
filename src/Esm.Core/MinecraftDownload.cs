using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Esm.Core;

public sealed record MinecraftRelease(string Version, int JavaMajor, string Url, string Sha1);

public static class MinecraftDownload
{
    const string Manifest = "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";

    public static async Task<MinecraftRelease> ResolveAsync(string version, CancellationToken ct = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        var manifest = JsonNode.Parse(await http.GetStringAsync(Manifest, ct).ConfigureAwait(false))!;
        var id = string.IsNullOrWhiteSpace(version) ? manifest["latest"]!["release"]!.GetValue<string>() : version.Trim();
        var entry = manifest["versions"]!.AsArray().FirstOrDefault(n => n?["id"]?.GetValue<string>() == id)
            ?? throw new ArgumentException($"Unknown Minecraft version: {id}");
        var info = JsonNode.Parse(await http.GetStringAsync(entry["url"]!.GetValue<string>(), ct).ConfigureAwait(false))!;
        var server = info["downloads"]?["server"] ?? throw new InvalidOperationException($"Minecraft {id} has no server download.");
        return new MinecraftRelease(id, info["javaVersion"]?["majorVersion"]?.GetValue<int>() ?? 8,
            server["url"]!.GetValue<string>(), server["sha1"]!.GetValue<string>());
    }

    public static async Task DownloadAsync(string target, MinecraftRelease release, bool resume, CancellationToken ct = default)
    {
        if (File.Exists(target))
        {
            if (resume && await HasChecksumAsync(target, release.Sha1, ct).ConfigureAwait(false)) return;
            throw new IOException($"The existing file could not be reused: {target}");
        }

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".download";
        try
        {
            using var response = await http.GetAsync(release.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using (var file = File.Create(temporary))
                await response.Content.CopyToAsync(file, ct).ConfigureAwait(false);
            if (!await HasChecksumAsync(temporary, release.Sha1, ct).ConfigureAwait(false))
                throw new IOException("Minecraft server download did not match Mojang's checksum.");
            File.Move(temporary, target);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    static async Task<bool> HasChecksumAsync(string path, string expected, CancellationToken ct)
    {
        using var file = File.OpenRead(path);
        var checksum = Convert.ToHexString(await SHA1.HashDataAsync(file, ct).ConfigureAwait(false));
        return checksum.Equals(expected, StringComparison.OrdinalIgnoreCase);
    }
}
