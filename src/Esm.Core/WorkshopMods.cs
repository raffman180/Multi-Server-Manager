using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Esm.Core;

/// <param name="Found">False when Steam does not know the item, or it is hidden or deleted.</param>
public sealed record WorkshopItem(ulong Id, string Title, DateTime Updated, long Bytes, uint AppId, string[] Tags, bool Found,
    string Description = "", long Subscriptions = 0)
{
    public string PageUrl => $"https://steamcommunity.com/sharedfiles/filedetails/?id={Id}";
}

/// <summary>Steam Workshop mods: IDs, details from Steam's public API, and downloads with SteamCMD.</summary>
public static partial class Workshop
{
    public const uint ConanApp = 440900;
    public const uint SoulmaskApp = 2646460;

    public static uint? AppFor(ProfileGame game) => game switch
    {
        ProfileGame.ConanExiles => ConanApp,
        ProfileGame.Soulmask => SoulmaskApp,
        _ => null,
    };

    /// <summary>Workshop IDs from text: plain IDs or Steam links (…filedetails/?id=123), separated by spaces, commas or lines.</summary>
    public static List<ulong> ParseIds(string text)
    {
        var ids = new List<ulong>();
        foreach (Match m in IdPattern().Matches(text ?? ""))
        {
            var value = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            if (ulong.TryParse(value, out var id) && id > 0 && !ids.Contains(id)) ids.Add(id);
        }
        return ids;
    }

    [GeneratedRegex(@"[?&]id=(\d{3,20})|(?<![\w=/])(\d{3,20})(?![\w/])")]
    private static partial Regex IdPattern();

    /// <summary>Title, size and last update from Steam (no key needed).</summary>
    public static async Task<Dictionary<ulong, WorkshopItem>> DetailsAsync(IReadOnlyCollection<ulong> ids, CancellationToken ct = default)
    {
        var result = new Dictionary<ulong, WorkshopItem>();
        if (ids.Count == 0) return result;
        using var http = MinecraftLoaders.CreateHttp(TimeSpan.FromSeconds(30));
        foreach (var chunk in ids.Chunk(100))
        {
            var form = new List<KeyValuePair<string, string>> { new("itemcount", chunk.Length.ToString()) };
            form.AddRange(chunk.Select((id, i) => new KeyValuePair<string, string>($"publishedfileids[{i}]", id.ToString())));
            using var response = await http.PostAsync("https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/",
                new FormUrlEncodedContent(form), ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var details = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false))?["response"]?["publishedfiledetails"]?.AsArray() ?? [];
            foreach (var d in details)
            {
                if (d is null || !ulong.TryParse(d["publishedfileid"]?.ToString(), out var id)) continue;
                var found = d["result"]?.GetValue<int>() == 1;
                result[id] = new WorkshopItem(id,
                    found ? d["title"]?.GetValue<string>() ?? id.ToString() : id.ToString(),
                    found && d["time_updated"] is { } t ? DateTimeOffset.FromUnixTimeSeconds(t.GetValue<long>()).LocalDateTime : default,
                    found && long.TryParse(d["file_size"]?.ToString(), out var size) ? size : 0,
                    found ? d["consumer_app_id"]?.GetValue<uint>() ?? 0 : 0,
                    d["tags"]?.AsArray().Select(tag => tag?["tag"]?.GetValue<string>() ?? "").Where(tag => tag.Length > 0).ToArray() ?? [],
                    found, Plain(d["description"]?.GetValue<string>() ?? ""),
                    long.TryParse(d["subscriptions"]?.ToString(), out var subs) ? subs : 0);
            }
        }
        return result;
    }

    /// <summary>
    /// Browses the public Workshop page (most popular, or a text search) and returns the items with their details.
    /// Empty when Steam does not show the list without signing in (e.g. games with an age check).
    /// </summary>
    public static async Task<List<WorkshopItem>> BrowseAsync(uint app, string query, CancellationToken ct = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) " + MinecraftLoaders.UserAgent);
        var url = $"https://steamcommunity.com/workshop/browse/?appid={app}&section=readytouseitems&p=1&numperpage=30" +
                  (string.IsNullOrWhiteSpace(query) ? "&browsesort=trend&days=-1" : $"&browsesort=textsearch&searchtext={Uri.EscapeDataString(query.Trim())}");
        var html = await http.GetStringAsync(url, ct).ConfigureAwait(false);
        var ids = ItemLink().Matches(html).Select(m => ulong.Parse(m.Groups[1].Value)).Distinct().Take(30).ToList();
        if (ids.Count == 0) return [];
        var details = await DetailsAsync(ids, ct).ConfigureAwait(false);
        return ids.Where(id => details.TryGetValue(id, out var d) && d.Found && d.AppId == app).Select(id => details[id]).ToList();
    }

    [GeneratedRegex(@"sharedfiles/filedetails/\?id=(\d{3,20})")]
    private static partial Regex ItemLink();

    /// <summary>Workshop descriptions use BBCode; the list shows plain text.</summary>
    static string Plain(string bbcode)
    {
        var text = Regex.Replace(bbcode, @"\[/?[^\]]{1,40}\]", " ");
        text = Regex.Replace(text, @"https?://\S+", " ");
        text = Regex.Replace(text, @"\s+", " ").Trim();
        return text.Length > 220 ? text[..220].TrimEnd() + " …" : text;
    }

    /// <summary>Downloads Workshop items with SteamCMD into &lt;target&gt;\steamapps\workshop\content\&lt;app&gt;\&lt;id&gt;.</summary>
    public static async Task DownloadAsync(string steamCmd, string targetDir, uint app, IReadOnlyCollection<ulong> ids,
        IProgress<string>? output = null, CancellationToken ct = default)
    {
        if (ids.Count == 0) return;
        var path = Path.GetFullPath(steamCmd);
        var psi = new ProcessStartInfo(path)
        {
            WorkingDirectory = Path.GetDirectoryName(path)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[] { "+force_install_dir", targetDir, "+login", "anonymous" }) psi.ArgumentList.Add(a);
        foreach (var id in ids)
        {
            psi.ArgumentList.Add("+workshop_download_item");
            psi.ArgumentList.Add(app.ToString());
            psi.ArgumentList.Add(id.ToString());
            psi.ArgumentList.Add("validate");
        }
        psi.ArgumentList.Add("+quit");

        await SteamCmd.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var process = Process.Start(psi) ?? throw new InvalidOperationException("SteamCMD did not start.");
            var errors = new List<string>();
            async Task Pump(StreamReader reader)
            {
                while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
                {
                    var clean = line.Trim();
                    if (clean.Length == 0) continue;
                    output?.Report(clean);
                    if (clean.StartsWith("ERROR!", StringComparison.OrdinalIgnoreCase)) lock (errors) errors.Add(clean);
                }
            }
            await Task.WhenAll(process.WaitForExitAsync(ct), Pump(process.StandardOutput), Pump(process.StandardError)).ConfigureAwait(false);
            if (errors.Count > 0) throw new InvalidOperationException(string.Join(" | ", errors.Take(3)));
            if (process.ExitCode != 0) throw new InvalidOperationException($"SteamCMD: {process.ExitCode}");
        }
        finally { SteamCmd.Gate.Release(); }

        var missing = ids.Where(id => !Directory.Exists(ContentFolder(targetDir, app, id))).ToList();
        if (missing.Count > 0)
            throw new InvalidOperationException(Text.T($"SteamCMD hat diese Mods nicht geladen: {string.Join(", ", missing)}",
                $"SteamCMD did not download these mods: {string.Join(", ", missing)}"));
    }

    public static string ContentFolder(string targetDir, uint app, ulong id) =>
        Path.Combine(targetDir, "steamapps", "workshop", "content", app.ToString(), id.ToString());
}

/// <summary>
/// Conan Exiles loads the .pak files listed in ConanSandbox\Mods\modlist.txt, top to bottom ("*Name.pak" = file in that folder).
/// Players need the same mods in the same order. The manager remembers which .pak came from which Workshop item in rm_workshop.json.
/// </summary>
public static class ConanMods
{
    public const string Folder = @"ConanSandbox\Mods";
    const string MapFile = "rm_workshop.json";

    public sealed record Entry(string Line, string FileName, bool Exists, ulong? WorkshopId);

    public static string ModsFolder(string server) => GameProfiles.LocalPath(server, Folder);
    public static string ListPath(string server) => Path.Combine(ModsFolder(server), "modlist.txt");

    public static List<Entry> Read(string server)
    {
        var path = ListPath(server);
        if (!File.Exists(path)) return [];
        var map = ReadMap(server);
        var mods = ModsFolder(server);
        var entries = new List<Entry>();
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';')) continue;
            var file = line.StartsWith('*') ? Path.Combine(mods, line[1..]) : line;
            var name = Path.GetFileName(file);
            entries.Add(new Entry(line, name, File.Exists(file), map.TryGetValue(name, out var id) ? id : null));
        }
        return entries;
    }

    /// <summary>Writes the list in this order. Lines that are not plain file names (absolute paths) are kept as they were.</summary>
    public static void Write(string server, IEnumerable<Entry> entries)
    {
        Directory.CreateDirectory(ModsFolder(server));
        GameConfig.WriteAtomic(ListPath(server), string.Concat(entries.Select(e => e.Line + "\r\n")));
    }

    /// <summary>Copies the .pak files of a downloaded Workshop item into the mods folder. Returns their file names.</summary>
    public static List<string> CopyFromWorkshop(string server, ulong id)
    {
        var source = Workshop.ContentFolder(server, Workshop.ConanApp, id);
        var paks = Directory.Exists(source) ? Directory.GetFiles(source, "*.pak", SearchOption.AllDirectories) : [];
        if (paks.Length == 0)
            throw new InvalidOperationException(Text.T($"Workshop-Mod {id} enthält keine .pak-Datei.", $"Workshop mod {id} contains no .pak file."));
        var mods = ModsFolder(server);
        Directory.CreateDirectory(mods);
        var map = ReadMap(server);
        var names = new List<string>();
        foreach (var pak in paks)
        {
            var name = Path.GetFileName(pak);
            if (map.TryGetValue(name, out var owner) && owner != id)
                throw new IOException(Text.T($"{name} gehört schon zu Workshop-Mod {owner}.", $"{name} already belongs to Workshop mod {owner}."));
            File.Copy(pak, Path.Combine(mods, name), overwrite: true);
            map[name] = id;
            names.Add(name);
        }
        WriteMap(server, map);
        return names;
    }

    public static void Forget(string server, string fileName)
    {
        var map = ReadMap(server);
        if (map.Remove(fileName)) WriteMap(server, map);
    }

    public static Dictionary<string, ulong> ReadMap(string server)
    {
        var path = Path.Combine(ModsFolder(server), MapFile);
        try
        {
            return File.Exists(path)
                ? new Dictionary<string, ulong>(JsonSerializer.Deserialize<Dictionary<string, ulong>>(File.ReadAllText(path)) ?? [], StringComparer.OrdinalIgnoreCase)
                : new(StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException) { return new(StringComparer.OrdinalIgnoreCase); }
    }

    static void WriteMap(string server, Dictionary<string, ulong> map) =>
        GameConfig.WriteAtomic(Path.Combine(ModsFolder(server), MapFile), JsonSerializer.Serialize(map, JsonFiles.WriteOptions));
}

/// <summary>Soulmask downloads the Workshop mods named in -mod="…" itself when it starts. The list is kept in the profile.</summary>
public static class SoulmaskMods
{
    public static List<ulong> Read(GameProfile profile) => Workshop.ParseIds(profile.Startup.GetValueOrDefault("Mods", ""));

    public static void Write(GameProfile profile, IEnumerable<ulong> ids)
    {
        var text = string.Join(",", ids);
        if (text.Length == 0) profile.Startup.Remove("Mods");
        else profile.Startup["Mods"] = text;
    }
}
