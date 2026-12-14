using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Esm.Core;

/// <summary>Minecraft server types. Vanilla runs no mods; Paper runs plugins; Fabric, NeoForge and Forge run mods.</summary>
public enum MinecraftLoader { Vanilla, Paper, Fabric, NeoForge, Forge }

/// <param name="Installer">The download is an installer that has to run with Java (NeoForge, Forge).</param>
public sealed record LoaderRelease(MinecraftLoader Loader, string GameVersion, string LoaderVersion, string Url, string FileName,
    string? Sha256, bool Stable, bool Installer);

/// <summary>Finds and installs Paper, Fabric, NeoForge and Forge servers from their official download services.</summary>
public static class MinecraftLoaders
{
    public const string UserAgent = "MultiServerManager-RM (Windows; +https://www.nexusmods.com)";

    public static readonly MinecraftLoader[] All = Enum.GetValues<MinecraftLoader>();

    public static HttpClient CreateHttp(TimeSpan? timeout = null)
    {
        var http = new HttpClient { Timeout = timeout ?? TimeSpan.FromMinutes(2) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return http;
    }

    public static MinecraftLoader Parse(string? value) =>
        Enum.TryParse<MinecraftLoader>(value, ignoreCase: true, out var loader) ? loader : MinecraftLoader.Vanilla;

    /// <summary>The server type set in the profile, or the one its files show.</summary>
    public static MinecraftLoader Of(GameProfile profile) =>
        string.IsNullOrWhiteSpace(profile.ServerType) ? Detect(profile.Folder, profile.Jar) : Parse(profile.ServerType);

    /// <summary>Recognises an existing server by its start file and libraries.</summary>
    public static MinecraftLoader Detect(string folder, string? jar = null)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return MinecraftLoader.Vanilla;
        var start = (jar ?? "").Replace('/', '\\');
        if (start.Contains(@"net\neoforged\", StringComparison.OrdinalIgnoreCase)) return MinecraftLoader.NeoForge;
        if (start.Contains(@"net\minecraftforge\", StringComparison.OrdinalIgnoreCase)) return MinecraftLoader.Forge;
        var name = Path.GetFileName(start);
        if (name.StartsWith("fabric-server", StringComparison.OrdinalIgnoreCase)) return MinecraftLoader.Fabric;
        if (name.StartsWith("paper-", StringComparison.OrdinalIgnoreCase)) return MinecraftLoader.Paper;
        if (name.StartsWith("forge-", StringComparison.OrdinalIgnoreCase)) return MinecraftLoader.Forge;

        if (Directory.Exists(Path.Combine(folder, @"libraries\net\neoforged\neoforge"))) return MinecraftLoader.NeoForge;
        if (Directory.Exists(Path.Combine(folder, @"libraries\net\minecraftforge\forge"))) return MinecraftLoader.Forge;
        if (Directory.EnumerateFiles(folder, "fabric-server*.jar").Any()) return MinecraftLoader.Fabric;
        if (Directory.EnumerateFiles(folder, "paper-*.jar").Any() || File.Exists(Path.Combine(folder, "config", "paper-global.yml")))
            return MinecraftLoader.Paper;
        return MinecraftLoader.Vanilla;
    }

    public static bool UsesMods(MinecraftLoader loader) => loader is MinecraftLoader.Fabric or MinecraftLoader.NeoForge or MinecraftLoader.Forge;
    public static bool UsesPlugins(MinecraftLoader loader) => loader == MinecraftLoader.Paper;

    /// <summary>Folder the server loads mods or plugins from, relative to the server folder.</summary>
    public static string? ContentFolder(MinecraftLoader loader) =>
        UsesMods(loader) ? "mods" : UsesPlugins(loader) ? "plugins" : null;

    /// <summary>Loader names Modrinth uses for files that run on this server type.</summary>
    public static string[] ModrinthLoaders(MinecraftLoader loader) => loader switch
    {
        MinecraftLoader.Fabric => ["fabric"],
        MinecraftLoader.NeoForge => ["neoforge"],
        MinecraftLoader.Forge => ["forge"],
        MinecraftLoader.Paper => ["paper", "spigot", "bukkit"],
        _ => [],
    };

    /// <summary>NeoForge numbers its builds after the Minecraft version: 1.21.1 → 21.1.x, 26.4 → 26.4.0.x, 26.1.2 → 26.1.2.x.</summary>
    public static string NeoForgePrefix(string gameVersion)
    {
        var parts = gameVersion.Trim().Split('.');
        if (parts.Length < 2 || parts.Any(p => !int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
            throw new ArgumentException($"NeoForge: unsupported Minecraft version {gameVersion}");
        if (parts[0] == "1") return $"{parts[1]}.{(parts.Length > 2 ? parts[2] : "0")}.";
        return parts.Length == 2 ? $"{gameVersion}.0." : $"{gameVersion}.";
    }

    /// <summary>Newest build for a Minecraft version; stable builds win over beta builds.</summary>
    public static string? PickNeoForge(IEnumerable<string> versions, string gameVersion)
    {
        var prefix = NeoForgePrefix(gameVersion);
        var matching = versions.Where(v => v.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        return matching.Where(v => !v.Contains('-')).OrderBy(Key).LastOrDefault()
            ?? matching.OrderBy(Key).LastOrDefault();

        static string Key(string v) => string.Concat(v.Split('-')[0].Split('.').Select(p => p.PadLeft(8, '0')));
    }

    public static async Task<LoaderRelease> ResolveAsync(MinecraftLoader loader, string gameVersion, CancellationToken ct = default)
    {
        using var http = CreateHttp();
        async Task<JsonNode> Get(string url) => JsonNode.Parse(await http.GetStringAsync(url, ct).ConfigureAwait(false))!;
        var mc = gameVersion.Trim();
        switch (loader)
        {
            case MinecraftLoader.Paper:
            {
                JsonArray builds;
                try { builds = (await Get($"https://fill.papermc.io/v3/projects/paper/versions/{Uri.EscapeDataString(mc)}/builds")).AsArray(); }
                catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
                { throw new InvalidOperationException(Loc($"Paper gibt es für Minecraft {mc} (noch) nicht.", $"Paper is not available for Minecraft {mc} (yet).")); }
                var build = builds.FirstOrDefault(b => b?["channel"]?.GetValue<string>() == "STABLE") ?? builds.FirstOrDefault()
                    ?? throw new InvalidOperationException(Loc($"Paper hat für Minecraft {mc} noch keinen Build.", $"Paper has no build for Minecraft {mc} yet."));
                var file = build["downloads"]?["server:default"] ?? throw new InvalidOperationException("Paper: no server download.");
                return new(loader, mc, build["id"]!.ToString(), file["url"]!.GetValue<string>(), file["name"]!.GetValue<string>(),
                    file["checksums"]?["sha256"]?.GetValue<string>(), build["channel"]?.GetValue<string>() == "STABLE", Installer: false);
            }
            case MinecraftLoader.Fabric:
            {
                var loaders = (await Get($"https://meta.fabricmc.net/v2/versions/loader/{Uri.EscapeDataString(mc)}")).AsArray();
                var entry = loaders.FirstOrDefault(l => l?["loader"]?["stable"]?.GetValue<bool>() == true) ?? loaders.FirstOrDefault()
                    ?? throw new InvalidOperationException(Loc($"Fabric gibt es für Minecraft {mc} (noch) nicht.", $"Fabric is not available for Minecraft {mc} (yet)."));
                var loaderVersion = entry["loader"]!["version"]!.GetValue<string>();
                var installers = (await Get("https://meta.fabricmc.net/v2/versions/installer")).AsArray();
                var installer = (installers.FirstOrDefault(i => i?["stable"]?.GetValue<bool>() == true) ?? installers.First())!["version"]!.GetValue<string>();
                return new(loader, mc, loaderVersion,
                    $"https://meta.fabricmc.net/v2/versions/loader/{Uri.EscapeDataString(mc)}/{loaderVersion}/{installer}/server/jar",
                    $"fabric-server-mc.{mc}-loader.{loaderVersion}-launcher.{installer}.jar", null,
                    entry["loader"]?["stable"]?.GetValue<bool>() == true, Installer: false);
            }
            case MinecraftLoader.NeoForge:
            {
                var versions = (await Get("https://maven.neoforged.net/api/maven/versions/releases/net/neoforged/neoforge"))["versions"]!.AsArray()
                    .Select(v => v!.GetValue<string>());
                var version = PickNeoForge(versions, mc)
                    ?? throw new InvalidOperationException(Loc($"NeoForge gibt es für Minecraft {mc} (noch) nicht.", $"NeoForge is not available for Minecraft {mc} (yet)."));
                return new(loader, mc, version,
                    $"https://maven.neoforged.net/releases/net/neoforged/neoforge/{version}/neoforge-{version}-installer.jar",
                    $"neoforge-{version}-installer.jar", null, !version.Contains('-'), Installer: true);
            }
            case MinecraftLoader.Forge:
            {
                var promos = (await Get("https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json"))["promos"]!;
                var recommended = promos[$"{mc}-recommended"]?.GetValue<string>();
                var version = recommended ?? promos[$"{mc}-latest"]?.GetValue<string>()
                    ?? throw new InvalidOperationException(Loc($"Forge gibt es für Minecraft {mc} (noch) nicht.", $"Forge is not available for Minecraft {mc} (yet)."));
                var full = $"{mc}-{version}";
                return new(loader, mc, version,
                    $"https://maven.minecraftforge.net/net/minecraftforge/forge/{full}/forge-{full}-installer.jar",
                    $"forge-{full}-installer.jar", null, recommended is not null, Installer: true);
            }
            default:
                throw new ArgumentException("Vanilla uses MinecraftDownload.");
        }
    }

    /// <summary>
    /// Puts the release into the server folder. Returns the start file (relative) and whether it is a Java argument file.
    /// The world, configs, mods and plugins stay where they are.
    /// </summary>
    public static async Task<(string Jar, bool ArgsFile)> InstallAsync(LoaderRelease release, string folder, string java,
        IProgress<string>? output = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(folder);
        var target = GameProfiles.LocalPath(folder, release.FileName);
        await DownloadAsync(release.Url, target, release.Sha256, ct).ConfigureAwait(false);
        if (!release.Installer)
        {
            if (UsesMods(release.Loader) || UsesPlugins(release.Loader))
                Directory.CreateDirectory(Path.Combine(folder, ContentFolder(release.Loader)!));
            return (release.FileName, false);
        }

        try
        {
            var psi = new ProcessStartInfo(java)
            {
                WorkingDirectory = folder,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in new[] { "-jar", release.FileName, "--installServer" }) psi.ArgumentList.Add(a);
            using var process = Process.Start(psi) ?? throw new InvalidOperationException("Java did not start.");
            var lines = new List<string>();
            async Task Pump(StreamReader reader)
            {
                while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
                {
                    lock (lines) lines.Add(line);
                    if (line.Trim().Length > 0) output?.Report(line.Trim());
                }
            }
            await Task.WhenAll(process.WaitForExitAsync(ct), Pump(process.StandardOutput), Pump(process.StandardError)).ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"{release.Loader} installer: exit code {process.ExitCode}. " +
                    string.Join(" | ", lines.TakeLast(3)));
        }
        finally
        {
            TryDelete(target);
            TryDelete(target + ".log");
            TryDelete(Path.Combine(folder, "installer.log"));
        }

        var root = release.Loader == MinecraftLoader.NeoForge ? @"libraries\net\neoforged\neoforge" : @"libraries\net\minecraftforge\forge";
        var versionFolder = release.Loader == MinecraftLoader.NeoForge ? release.LoaderVersion : $"{release.GameVersion}-{release.LoaderVersion}";
        var args = Path.Combine(root, versionFolder, "win_args.txt");
        if (!File.Exists(Path.Combine(folder, args)))
            throw new FileNotFoundException(Loc($"{release.Loader} wurde installiert, aber win_args.txt fehlt.",
                $"{release.Loader} was installed, but win_args.txt is missing."), args);
        Directory.CreateDirectory(Path.Combine(folder, "mods"));
        return (args, true);
    }

    static async Task DownloadAsync(string url, string target, string? sha256, CancellationToken ct)
    {
        using var http = CreateHttp(TimeSpan.FromMinutes(10));
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".download";
        try
        {
            using (var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                await using var file = File.Create(temporary);
                await response.Content.CopyToAsync(file, ct).ConfigureAwait(false);
            }
            if (sha256 is not null)
            {
                await using var file = File.OpenRead(temporary);
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false));
                if (!hash.Equals(sha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException(Loc("Die Prüfsumme des Downloads stimmt nicht.", "The download's checksum does not match."));
            }
            File.Move(temporary, target, overwrite: true);
        }
        finally { TryDelete(temporary); }
    }

    static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static string Loc(string de, string en) => Text.T(de, en);
}
