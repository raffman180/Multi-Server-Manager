using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Esm.Core;

public sealed record ModrinthHit(string ProjectId, string Slug, string Title, string Description, string Author, long Downloads,
    string ProjectType)
{
    public string PageUrl => $"https://modrinth.com/{(ProjectType == "plugin" ? "plugin" : "mod")}/{Slug}";
}

public sealed record ModrinthFile(string ProjectId, string VersionId, string VersionNumber, string FileName, string Url, string Sha512,
    long Size, string[] RequiredProjects, string VersionType);

/// <summary>Search, download and update Minecraft mods and plugins from Modrinth (https://docs.modrinth.com).</summary>
public sealed class ModrinthClient(HttpClient http)
{
    const string Api = "https://api.modrinth.com/v2/";

    public static ModrinthClient Create() => new(MinecraftLoaders.CreateHttp());

    /// <summary>Server-capable mods (or plugins) for this server type and Minecraft version, most downloaded first.</summary>
    public async Task<List<ModrinthHit>> SearchAsync(string query, MinecraftLoader loader, string gameVersion, CancellationToken ct = default)
    {
        var plugins = MinecraftLoaders.UsesPlugins(loader);
        var facets = new List<string[]>
        {
            new[] { $"project_type:{(plugins ? "plugin" : "mod")}" },
            MinecraftLoaders.ModrinthLoaders(loader).Select(l => $"categories:{l}").ToArray(),
        };
        if (!string.IsNullOrWhiteSpace(gameVersion)) facets.Add([$"versions:{gameVersion.Trim()}"]);
        if (!plugins) facets.Add(["server_side:required", "server_side:optional"]);
        var url = $"{Api}search?limit=20&index={(string.IsNullOrWhiteSpace(query) ? "downloads" : "relevance")}" +
                  $"&query={Uri.EscapeDataString(query.Trim())}&facets={Uri.EscapeDataString(JsonSerializer.Serialize(facets))}";
        var root = JsonNode.Parse(await http.GetStringAsync(url, ct).ConfigureAwait(false))!;
        return root["hits"]!.AsArray().Select(h => new ModrinthHit(
            h!["project_id"]!.GetValue<string>(), h["slug"]?.GetValue<string>() ?? "", h["title"]?.GetValue<string>() ?? "",
            h["description"]?.GetValue<string>() ?? "", h["author"]?.GetValue<string>() ?? "", h["downloads"]?.GetValue<long>() ?? 0,
            h["project_type"]?.GetValue<string>() ?? "mod")).ToList();
    }

    /// <summary>The newest file for this server type and version. Releases win over betas, betas over alphas.</summary>
    public async Task<ModrinthFile?> BestVersionAsync(string projectId, MinecraftLoader loader, string gameVersion, CancellationToken ct = default)
    {
        var url = $"{Api}project/{Uri.EscapeDataString(projectId)}/version" +
                  $"?loaders={Uri.EscapeDataString(JsonSerializer.Serialize(MinecraftLoaders.ModrinthLoaders(loader)))}";
        if (!string.IsNullOrWhiteSpace(gameVersion)) url += $"&game_versions={Uri.EscapeDataString(JsonSerializer.Serialize(new[] { gameVersion.Trim() }))}";
        var versions = JsonNode.Parse(await http.GetStringAsync(url, ct).ConfigureAwait(false))!.AsArray();
        var best = versions.Select(v => v!)
            .OrderBy(v => Rank(v["version_type"]?.GetValue<string>()))
            .ThenByDescending(v => v["date_published"]?.GetValue<string>(), StringComparer.Ordinal)
            .FirstOrDefault();
        return best is null ? null : ToFile(best);
    }

    /// <summary>
    /// For files identified by their SHA-512: the newest compatible version on Modrinth (same project). Files Modrinth does not know are left out.
    /// </summary>
    public async Task<Dictionary<string, ModrinthFile>> LatestForHashesAsync(IReadOnlyCollection<string> sha512, MinecraftLoader loader,
        string gameVersion, CancellationToken ct = default)
    {
        if (sha512.Count == 0) return [];
        var body = new JsonObject
        {
            ["hashes"] = new JsonArray(sha512.Select(h => (JsonNode)h).ToArray()),
            ["algorithm"] = "sha512",
            ["loaders"] = new JsonArray(MinecraftLoaders.ModrinthLoaders(loader).Select(l => (JsonNode)l).ToArray()),
        };
        if (!string.IsNullOrWhiteSpace(gameVersion)) body["game_versions"] = new JsonArray(gameVersion.Trim());
        using var response = await http.PostAsJsonAsync($"{Api}version_files/update", body, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var root = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false))!.AsObject();
        return root.Where(p => p.Value is not null).ToDictionary(p => p.Key, p => ToFile(p.Value!), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Project IDs of files Modrinth knows, by SHA-512.</summary>
    public async Task<Dictionary<string, string>> ProjectsForHashesAsync(IReadOnlyCollection<string> sha512, CancellationToken ct = default)
    {
        if (sha512.Count == 0) return [];
        var body = new JsonObject { ["hashes"] = new JsonArray(sha512.Select(h => (JsonNode)h).ToArray()), ["algorithm"] = "sha512" };
        using var response = await http.PostAsJsonAsync($"{Api}version_files", body, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var root = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false))!.AsObject();
        return root.Where(p => p.Value?["project_id"] is not null)
            .ToDictionary(p => p.Key, p => p.Value!["project_id"]!.GetValue<string>(), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The file plus every required dependency that is not installed yet (by project ID), resolved for the same server type and version.
    /// </summary>
    public async Task<List<ModrinthFile>> ResolveAsync(string projectId, MinecraftLoader loader, string gameVersion,
        ISet<string> installedProjects, CancellationToken ct = default)
    {
        var result = new List<ModrinthFile>();
        var seen = new HashSet<string>(installedProjects, StringComparer.Ordinal);
        var queue = new Queue<string>([projectId]);
        while (queue.Count > 0 && result.Count < 30)
        {
            var id = queue.Dequeue();
            if (!seen.Add(id) && id != projectId) continue;
            var file = await BestVersionAsync(id, loader, gameVersion, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException(id == projectId
                    ? Text.T($"Keine passende Version für {loader} {gameVersion}.", $"No version for {loader} {gameVersion}.")
                    : Text.T($"Eine benötigte Abhängigkeit ({id}) gibt es nicht für {loader} {gameVersion}.",
                        $"A required dependency ({id}) is not available for {loader} {gameVersion}."));
            result.Add(file);
            foreach (var dep in file.RequiredProjects.Where(d => !seen.Contains(d))) queue.Enqueue(dep);
        }
        return result;
    }

    /// <summary>Downloads into the folder and checks Modrinth's SHA-512. Returns the new file's path.</summary>
    public async Task<string> DownloadAsync(ModrinthFile file, string folder, bool overwrite = false, CancellationToken ct = default)
    {
        if (file.FileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !file.FileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Unexpected file name: {file.FileName}");
        if (!Uri.TryCreate(file.Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException($"Unexpected download address: {file.Url}");
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, file.FileName);
        if (!overwrite && (File.Exists(target) || File.Exists(target + ModFiles.DisabledSuffix)))
            throw new IOException(Text.T($"{file.FileName} ist schon installiert.", $"{file.FileName} is already installed."));
        var temporary = Path.Combine(folder, "." + Guid.NewGuid().ToString("N") + ".download");
        try
        {
            using (var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                await using var stream = File.Create(temporary);
                await response.Content.CopyToAsync(stream, ct).ConfigureAwait(false);
            }
            string hash;
            await using (var stream = File.OpenRead(temporary))
                hash = Convert.ToHexStringLower(await SHA512.HashDataAsync(stream, ct).ConfigureAwait(false));
            if (!hash.Equals(file.Sha512, StringComparison.OrdinalIgnoreCase))
                throw new IOException(Text.T($"Die Prüfsumme von {file.FileName} stimmt nicht.", $"The checksum of {file.FileName} does not match."));
            File.Move(temporary, target, overwrite);
            return target;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    static int Rank(string? type) => type switch { "release" => 0, "beta" => 1, _ => 2 };

    static ModrinthFile ToFile(JsonNode version)
    {
        var files = version["files"]!.AsArray();
        var file = files.FirstOrDefault(f => f?["primary"]?.GetValue<bool>() == true) ?? files.First()!;
        var required = version["dependencies"]?.AsArray()
            .Where(d => d?["dependency_type"]?.GetValue<string>() == "required" && d["project_id"] is not null)
            .Select(d => d!["project_id"]!.GetValue<string>()).Distinct().ToArray() ?? [];
        return new ModrinthFile(version["project_id"]!.GetValue<string>(), version["id"]!.GetValue<string>(),
            version["version_number"]?.GetValue<string>() ?? "", file["filename"]!.GetValue<string>(), file["url"]!.GetValue<string>(),
            file["hashes"]!["sha512"]!.GetValue<string>(), file["size"]?.GetValue<long>() ?? 0, required,
            version["version_type"]?.GetValue<string>() ?? "release");
    }
}
