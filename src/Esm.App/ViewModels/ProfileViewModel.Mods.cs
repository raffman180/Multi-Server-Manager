using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Esm.App.Services;
using Esm.Core;

namespace Esm.App.ViewModels;

/// <summary>One installed mod: a Minecraft .jar, a Conan .pak from modlist.txt or a Soulmask Workshop ID.</summary>
public sealed partial class ModItem : ObservableObject
{
    internal ModFile? File { get; init; }
    internal ConanMods.Entry? Conan { get; init; }
    internal ulong? WorkshopId { get; init; }
    internal string? Sha512 { get; set; }
    internal ModrinthFile? Update { get; set; }

    [ObservableProperty] string _title = "";
    [ObservableProperty] string _details = "";
    [ObservableProperty] string? _url;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasUpdate))] string _updateText = "";
    [ObservableProperty] bool _warning;
    [ObservableProperty] bool _first;
    public bool Enabled => File?.Enabled ?? true;
    public bool CanToggle => File is not null;
    public bool CanMove => File is null;
    public bool HasUpdate => UpdateText.Length > 0;
    public bool HasUrl => Url is not null;
    partial void OnUrlChanged(string? value) => OnPropertyChanged(nameof(HasUrl));
}

/// <summary>A result in the mod browser: a Modrinth project (Minecraft) or a Steam Workshop item.</summary>
public sealed partial class ModSearchItem : ObservableObject
{
    public ModSearchItem(ModrinthHit hit)
    {
        Hit = hit;
        Title = hit.Title;
        Description = hit.Description;
        Meta = Loc.T($"von {hit.Author} · {Downloads(hit.Downloads)} Downloads", $"by {hit.Author} · {Downloads(hit.Downloads)} downloads");
        PageUrl = hit.PageUrl;
    }

    public ModSearchItem(WorkshopItem item)
    {
        Workshop = item;
        Title = item.Title;
        Description = item.Description;
        Meta = Loc.T($"{Downloads(item.Subscriptions)} Abos · aktualisiert {item.Updated:dd.MM.yyyy}",
            $"{Downloads(item.Subscriptions)} subscribers · updated {item.Updated:MMM d, yyyy}");
        PageUrl = item.PageUrl;
    }

    public ModrinthHit? Hit { get; }
    public WorkshopItem? Workshop { get; }
    public string Title { get; }
    public string Description { get; }
    public string Meta { get; }
    public string PageUrl { get; }
    [ObservableProperty] bool _installed;
    [ObservableProperty] bool _first;

    static string Downloads(long n) => n switch
    {
        >= 1_000_000 => $"{n / 1_000_000d:0.#} Mio.".Replace("Mio.", Loc.T("Mio.", "M")),
        >= 1_000 => $"{n / 1_000d:0.#} k",
        _ => n.ToString(),
    };
}

public sealed partial class ProfileViewModel
{
    readonly Dictionary<ulong, WorkshopItem> _workshopDetails = [];
    readonly Dictionary<string, string> _hashCache = new(StringComparer.OrdinalIgnoreCase);

    static readonly string[] LoaderNames = MinecraftLoaders.All.Select(l => l.ToString()).ToArray();
    public string[] ServerTypes => LoaderNames;

    public bool IsConan => Profile.Game == ProfileGame.ConanExiles;
    public bool IsSoulmask => Profile.Game == ProfileGame.Soulmask;
    public bool IsWorkshopGame => IsConan || IsSoulmask;
    /// <summary>Games the manager can manage mods for. Dragonwilds and Enshrouded have no official server mods.</summary>
    public bool HasModsPage => IsMinecraft || IsWorkshopGame;
    public MinecraftLoader Loader => IsMinecraft ? MinecraftLoaders.Of(Profile) : MinecraftLoader.Vanilla;
    public bool CanSearchMods => IsMinecraft && MinecraftLoaders.ModrinthLoaders(Loader).Length > 0 || IsWorkshopGame;
    public string BrowserTitle => IsMinecraft ? Loc.T("Mod-Browser · Modrinth", "Mod browser · Modrinth") : Loc.T("Mod-Browser · Steam Workshop", "Mod browser · Steam Workshop");
    public string BrowserHint => IsMinecraft
        ? Loc.T("Leere Suche zeigt die beliebtesten. Benötigte Mods (z. B. Fabric API) installiert der Manager mit.",
            "An empty search shows the most popular. The manager also installs required mods (e.g. Fabric API).")
        : IsConan
            ? Loc.T("Leere Suche zeigt, was gerade beliebt ist. „Installieren“ lädt den Mod mit SteamCMD und trägt ihn in modlist.txt ein.",
                "An empty search shows what is popular right now. “Install” downloads the mod with SteamCMD and adds it to modlist.txt.")
            : Loc.T("Leere Suche zeigt, was gerade beliebt ist. „Installieren“ trägt den Mod ein; der Server lädt ihn beim nächsten Start.",
                "An empty search shows what is popular right now. “Install” adds the mod; the server downloads it on the next start.");
    public string WorkshopUrl => $"https://steamcommunity.com/app/{Workshop.AppFor(Profile.Game)}/workshop/";
    public bool ModsUnavailable => IsMinecraft && MinecraftLoaders.ModrinthLoaders(Loader).Length == 0;
    public bool ModsAvailable => HasModsPage && !ModsUnavailable;
    public bool CanEditMods => CanEdit || IsSoulmask && !Busy;
    public bool ShowStopForMods => Running && !IsSoulmask;
    public bool CanAddModFiles => ShowAddModFiles && CanEdit;
    public bool ShowAddModFiles => IsMinecraft && !ModsUnavailable || IsConan;

    /// <summary>The server type in the settings draft (Minecraft). Empty profiles show what the files say.</summary>
    public string ServerTypeChoice
    {
        get => string.IsNullOrWhiteSpace(Draft.ServerType) ? MinecraftLoaders.Detect(Draft.Folder, Draft.Jar).ToString() : Draft.ServerType;
        set
        {
            if (value == ServerTypeChoice) return;
            Draft = Draft with { ServerType = value };
            OnPropertyChanged();
        }
    }

    public string ModsTitle => IsSoulmask || IsConan ? "Mods (Steam Workshop)"
        : MinecraftLoaders.UsesPlugins(Loader) ? "Plugins" : "Mods";

    public string ModsLead => Profile.Game switch
    {
        ProfileGame.MinecraftJava when ModsUnavailable => Loc.T(
            "Ein Vanilla-Server lädt keine Mods. Wähle in den Einstellungen unter „Servertyp“ Fabric, NeoForge oder Forge für Mods oder Paper für Plugins und klicke auf „Installieren“. Welt und Einstellungen bleiben erhalten.",
            "A vanilla server loads no mods. In Settings, pick Fabric, NeoForge or Forge for mods, or Paper for plugins, under “Server type” and click “Install”. World and settings stay."),
        ProfileGame.MinecraftJava when MinecraftLoaders.UsesPlugins(Loader) => Loc.T(
            "Plugins liegen im Ordner „plugins“. Spieler brauchen keine Plugins. Paper lädt auch Plugins für Spigot und Bukkit.",
            "Plugins live in the “plugins” folder. Players need no plugins. Paper also loads plugins made for Spigot and Bukkit."),
        ProfileGame.MinecraftJava => Loc.T(
            $"Mods liegen im Ordner „mods“ und müssen zu {Loader} und Minecraft {GameVersionText} passen. Mods, die nur das Spiel verändern (z. B. Grafik), gehören nicht auf den Server. Spieler brauchen dieselben Inhalts-Mods.",
            $"Mods live in the “mods” folder and must match {Loader} and Minecraft {GameVersionText}. Mods that only change the game client (e.g. graphics) don't belong on a server. Players need the same content mods."),
        ProfileGame.ConanExiles => Loc.T(
            "Der Manager lädt Workshop-Mods mit SteamCMD, kopiert die .pak-Dateien nach ConanSandbox\\Mods und schreibt modlist.txt. Die Reihenfolge ist die Ladereihenfolge: Mods weiter unten gewinnen. Spieler brauchen dieselben Mods in derselben Reihenfolge; das Spiel bietet sie beim Beitreten an.",
            "The manager downloads Workshop mods with SteamCMD, copies the .pak files to ConanSandbox\\Mods and writes modlist.txt. The order is the load order: mods further down win. Players need the same mods in the same order; the game offers them when joining."),
        ProfileGame.Soulmask => Loc.T(
            "Soulmask lädt diese Workshop-Mods beim Start selbst herunter. Spieler bekommen sie beim Beitreten angeboten. Entfernst du einen Mod, der Gegenstände oder Gebäude hinzugefügt hat, können diese aus der Welt verschwinden: vorher sichern.",
            "Soulmask downloads these Workshop mods itself when it starts. Players are offered them when joining. Removing a mod that added items or buildings can remove them from the world: back up first."),
        _ => "",
    };

    string GameVersionText => string.IsNullOrWhiteSpace(Profile.MinecraftVersion) ? "?" : Profile.MinecraftVersion;

    public ObservableCollection<ModItem> Mods { get; } = [];
    public ObservableCollection<ModSearchItem> ModResults { get; } = [];
    [ObservableProperty] string _modsSummary = "";
    [ObservableProperty] bool _hasMods;
    [ObservableProperty] string _modQuery = "";
    [ObservableProperty] string _modSearchInfo = "";
    [ObservableProperty] string _workshopInput = "";
    [ObservableProperty] bool _hasModResults;
    public bool HasModUpdates => Mods.Any(m => m.HasUpdate);
    public string ModUpdatesText => Loc.T($"Für {Mods.Count(m => m.HasUpdate)} Mod(s) gibt es eine neue Version, die zu deinem Server passt.",
        $"{Mods.Count(m => m.HasUpdate)} mod(s) have a newer version that fits your server.");

    void NotifyUpdates()
    {
        OnPropertyChanged(nameof(HasModUpdates));
        OnPropertyChanged(nameof(ModUpdatesText));
    }

    public bool UpdateModsOnStart
    {
        get => Profile.UpdateModsOnStart;
        set
        {
            if (value == Profile.UpdateModsOnStart) return;
            var updated = Copy(Profile);
            updated.UpdateModsOnStart = value;
            _commit(updated);
            Profile = updated;
            Draft = Draft with { UpdateModsOnStart = value };
            OnPropertyChanged();
        }
    }

    string? ContentFolder => IsMinecraft && MinecraftLoaders.ContentFolder(Loader) is { } rel ? GameProfiles.LocalPath(Profile.Folder, rel) : null;

    partial void OnPageChanged(string value)
    {
        if (value == "mods") RefreshMods(lookUp: true);
    }

    void NotifyModState()
    {
        foreach (var name in new[] { nameof(Loader), nameof(CanSearchMods), nameof(ModsUnavailable), nameof(ModsAvailable), nameof(ModsTitle),
                     nameof(ModsLead), nameof(ServerTypeChoice), nameof(CanEditMods), nameof(ShowStopForMods), nameof(CanAddModFiles), nameof(UpdateModsOnStart),
                     nameof(BrowserTitle), nameof(BrowserHint), nameof(ShowAddModFiles) })
            OnPropertyChanged(name);
    }

    /// <summary>Reads the installed mods again. With lookUp, names of Workshop items come from Steam.</summary>
    void RefreshMods(bool lookUp = false)
    {
        NotifyModState();
        Mods.Clear();
        try
        {
            if (IsMinecraft && ContentFolder is { } folder)
            {
                foreach (var file in ModFiles.List(folder))
                    Mods.Add(new ModItem
                    {
                        File = file,
                        Title = file.Name,
                        Details = string.Join(" · ", new[] { file.Version, file.FileName, Size(file.Bytes) }.Where(s => !string.IsNullOrEmpty(s))),
                    });
                var off = Mods.Count(m => !m.Enabled);
                ModsSummary = Mods.Count == 0 ? Loc.T("Noch nichts installiert.", "Nothing installed yet.")
                    : Loc.T($"{Mods.Count} installiert{(off > 0 ? $", {off} ausgeschaltet" : "")} · {Loader} · Minecraft {GameVersionText}",
                        $"{Mods.Count} installed{(off > 0 ? $", {off} turned off" : "")} · {Loader} · Minecraft {GameVersionText}");
            }
            else if (IsConan)
            {
                foreach (var entry in ConanMods.Read(Profile.Folder))
                    Mods.Add(new ModItem { Conan = entry, WorkshopId = entry.WorkshopId, Warning = !entry.Exists });
                ModsSummary = Mods.Count switch
                {
                    0 => Loc.T("Keine Mods in modlist.txt.", "No mods in modlist.txt."),
                    1 => Loc.T("1 Datei in modlist.txt", "1 file in modlist.txt"),
                    var n => Loc.T($"{n} Dateien in modlist.txt", $"{n} files in modlist.txt"),
                };
            }
            else if (IsSoulmask)
            {
                foreach (var id in SoulmaskMods.Read(Profile))
                    Mods.Add(new ModItem { WorkshopId = id });
                ModsSummary = Mods.Count == 0 ? Loc.T("Keine Mods eingetragen.", "No mods added.")
                    : Loc.T($"{Mods.Count} Mods · werden beim Start geladen", $"{Mods.Count} mods · downloaded on start");
            }
            for (var i = 0; i < Mods.Count; i++) Mods[i].First = i == 0;
            HasMods = Mods.Count > 0;
            NotifyUpdates();
            FillWorkshopTexts();
            if (lookUp && IsWorkshopGame) _ = LookUpWorkshopAsync();
        }
        catch (Exception ex) { ReportError(ex); }
    }

    void FillWorkshopTexts()
    {
        foreach (var mod in Mods)
        {
            if (mod.Conan is { } entry)
            {
                var item = entry.WorkshopId is { } id ? _workshopDetails.GetValueOrDefault(id) : null;
                mod.Title = item?.Title ?? entry.FileName;
                var parts = new List<string> { entry.FileName };
                if (entry.WorkshopId is { } wid) parts.Add($"Workshop {wid}");
                else parts.Add(Loc.T("eigene Datei", "own file"));
                if (item is { Found: true }) parts.Add(Loc.T($"aktualisiert {item.Updated:dd.MM.yyyy}", $"updated {item.Updated:MMM d, yyyy}"));
                if (!entry.Exists) parts.Add(Loc.T("Datei fehlt", "file missing"));
                mod.Details = string.Join(" · ", parts);
                mod.Url = item?.PageUrl;
            }
            else if (mod.WorkshopId is { } id)
            {
                var item = _workshopDetails.GetValueOrDefault(id);
                mod.Title = item is { Found: true } ? item.Title : $"Workshop {id}";
                var parts = new List<string> { $"ID {id}" };
                if (item is { Found: true })
                {
                    parts.Add(Loc.T($"aktualisiert {item.Updated:dd.MM.yyyy}", $"updated {item.Updated:MMM d, yyyy}"));
                    if (item.Bytes > 0) parts.Add(Size(item.Bytes));
                }
                else if (item is not null) parts.Add(Loc.T("bei Steam nicht gefunden", "not found on Steam"));
                mod.Warning = item is { Found: false };
                mod.Details = string.Join(" · ", parts);
                mod.Url = $"https://steamcommunity.com/sharedfiles/filedetails/?id={id}";
            }
        }
    }

    async Task LookUpWorkshopAsync()
    {
        var ids = Mods.Select(m => m.WorkshopId).OfType<ulong>().Where(id => !_workshopDetails.ContainsKey(id)).Distinct().ToList();
        if (ids.Count == 0) return;
        try
        {
            foreach (var (id, item) in await Workshop.DetailsAsync(ids)) _workshopDetails[id] = item;
            FillWorkshopTexts();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            // Offline: IDs stay visible without names.
        }
    }

    static string Size(long bytes) => bytes switch
    {
        >= 1024 * 1024 => $"{bytes / (1024d * 1024):0.#} MB",
        >= 1024 => $"{bytes / 1024d:0} KB",
        _ => $"{bytes} B",
    };

    void EnsureModsEditable()
    {
        if (IsSoulmask) return;
        EnsureOffline();
    }

    // ===================================================================== Minecraft: files

    /// <summary>Adds .jar (Minecraft) or .pak (Conan) files chosen in the file dialog.</summary>
    public Task AddModFiles(string[] paths) => RunAsync(async () =>
    {
        EnsureModsEditable();
        var added = 0;
        foreach (var path in paths)
        {
            if (IsMinecraft && ContentFolder is { } folder)
            {
                ModFiles.Add(folder, path);
                added++;
            }
            else if (IsConan)
            {
                if (!path.EndsWith(".pak", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException(Loc.T("Conan-Mods sind .pak-Dateien.", "Conan mods are .pak files."));
                var mods = ConanMods.ModsFolder(Profile.Folder);
                Directory.CreateDirectory(mods);
                var name = Path.GetFileName(path);
                var entries = ConanMods.Read(Profile.Folder);
                if (entries.Any(e => e.FileName.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    throw new IOException(Loc.T($"{name} steht schon in der Modliste.", $"{name} is already in the mod list."));
                File.Copy(path, Path.Combine(mods, name), overwrite: false);
                entries.Add(new ConanMods.Entry("*" + name, name, true, null));
                ConanMods.Write(Profile.Folder, entries);
                added++;
            }
        }
        await Task.CompletedTask;
        RefreshMods(lookUp: true);
        Report(Loc.T($"{added} Datei(en) hinzugefügt. Gilt beim nächsten Start.", $"{added} file(s) added. Applies on the next start."));
    });

    [RelayCommand]
    Task ToggleMod(ModItem mod) => RunAsync(async () =>
    {
        EnsureModsEditable();
        if (mod.File is not { } file) return;
        ModFiles.SetEnabled(file, !file.Enabled);
        await Task.CompletedTask;
        RefreshMods();
        Report(file.Enabled ? Loc.T($"{file.Name} ausgeschaltet.", $"{file.Name} turned off.") : Loc.T($"{file.Name} eingeschaltet.", $"{file.Name} turned on."));
    });

    [RelayCommand]
    Task RemoveMod(ModItem mod) => RunAsync(async () =>
    {
        EnsureModsEditable();
        var name = mod.Title;
        if (!await _dialogs.ConfirmAsync(Loc.T("Mod entfernen", "Remove mod"),
                mod.WorkshopId is not null && IsSoulmask
                    ? Loc.T($"„{name}“ aus der Liste nehmen? Gegenstände und Gebäude aus diesem Mod können aus der Welt verschwinden.",
                        $"Remove “{name}” from the list? Items and buildings from this mod can disappear from the world.")
                    : Loc.T($"„{name}“ entfernen? Die Datei kommt in den Papierkorb. Gegenstände und Gebäude aus diesem Mod können aus der Welt verschwinden.",
                        $"Remove “{name}”? The file goes to the Recycle Bin. Items and buildings from this mod can disappear from the world."),
                Loc.T("Entfernen", "Remove"), Loc.T("Abbrechen", "Cancel"), danger: true)) return;

        if (mod.File is { } file) RecycleBin.Send(file.Path);
        else if (mod.Conan is { } entry)
        {
            var entries = ConanMods.Read(Profile.Folder);
            entries.RemoveAll(e => e.Line == entry.Line);
            ConanMods.Write(Profile.Folder, entries);
            var path = Path.Combine(ConanMods.ModsFolder(Profile.Folder), entry.FileName);
            if (entry.Line.StartsWith('*') && File.Exists(path)) RecycleBin.Send(path);
            ConanMods.Forget(Profile.Folder, entry.FileName);
        }
        else if (mod.WorkshopId is { } id) CommitSoulmaskMods(SoulmaskMods.Read(Profile).Where(x => x != id));
        RefreshMods();
        Report(Loc.T($"{name} entfernt.", $"{name} removed."));
    });

    [RelayCommand]
    Task MoveModUp(ModItem mod) => MoveMod(mod, -1);

    [RelayCommand]
    Task MoveModDown(ModItem mod) => MoveMod(mod, +1);

    Task MoveMod(ModItem mod, int step) => RunAsync(async () =>
    {
        EnsureModsEditable();
        if (mod.Conan is { } entry)
        {
            var entries = ConanMods.Read(Profile.Folder);
            var i = entries.FindIndex(e => e.Line == entry.Line);
            if (i < 0 || i + step < 0 || i + step >= entries.Count) return;
            (entries[i], entries[i + step]) = (entries[i + step], entries[i]);
            ConanMods.Write(Profile.Folder, entries);
        }
        else if (mod.WorkshopId is { } id && IsSoulmask)
        {
            var ids = SoulmaskMods.Read(Profile);
            var i = ids.IndexOf(id);
            if (i < 0 || i + step < 0 || i + step >= ids.Count) return;
            (ids[i], ids[i + step]) = (ids[i + step], ids[i]);
            CommitSoulmaskMods(ids);
        }
        await Task.CompletedTask;
        RefreshMods();
    });

    [RelayCommand]
    void OpenModsFolder()
    {
        try
        {
            var folder = IsConan ? ConanMods.ModsFolder(Profile.Folder) : ContentFolder ?? Profile.Folder;
            Directory.CreateDirectory(folder);
            Open(folder);
        }
        catch (Exception ex) { ReportError(ex); }
    }

    [RelayCommand]
    void OpenModPage(ModItem mod)
    {
        if (mod.Url is { } url) Open(url);
    }

    [RelayCommand]
    void OpenSearchPage(ModSearchItem item) => Open(item.PageUrl);

    [RelayCommand]
    void ShowModSettings() => Page = "settings";

    // ===================================================================== Minecraft: Modrinth

    string HashOf(ModFile file)
    {
        var key = $"{file.Path}|{file.Bytes}|{file.Modified.Ticks}";
        if (!_hashCache.TryGetValue(key, out var hash)) _hashCache[key] = hash = ModFiles.Sha512(file.Path);
        return hash;
    }

    [RelayCommand]
    Task SearchMods() => RunAsync(async () =>
    {
        if (!CanSearchMods) return;
        ModResults.Clear();
        HasModResults = false;
        if (IsWorkshopGame)
        {
            await SearchWorkshopAsync();
            return;
        }
        ModSearchInfo = Loc.T("Suche auf Modrinth …", "Searching Modrinth …");
        var hits = await ModrinthClient.Create().SearchAsync(ModQuery, Loader, Profile.MinecraftVersion);
        var installed = await InstalledProjectsAsync();
        foreach (var hit in hits) ModResults.Add(new ModSearchItem(hit) { Installed = installed.Contains(hit.ProjectId) });
        for (var i = 0; i < ModResults.Count; i++) ModResults[i].First = i == 0;
        HasModResults = ModResults.Count > 0;
        ModSearchInfo = hits.Count == 0
            ? Loc.T($"Nichts gefunden für {Loader} {GameVersionText}.", $"Nothing found for {Loader} {GameVersionText}.")
            : string.IsNullOrWhiteSpace(Profile.MinecraftVersion)
                ? Loc.T("Ohne Minecraft-Version in den Einstellungen passen nicht alle Treffer.", "Without a Minecraft version in Settings, not every result fits.")
                : Loc.T($"Nur Treffer, die auf {Loader} mit Minecraft {GameVersionText} laufen.", $"Only results that run on {Loader} with Minecraft {GameVersionText}.");
    });

    async Task SearchWorkshopAsync()
    {
        ModSearchInfo = Loc.T("Suche im Steam Workshop …", "Searching the Steam Workshop …");
        var app = Workshop.AppFor(Profile.Game)!.Value;
        var items = await Workshop.BrowseAsync(app, ModQuery);
        var installed = Mods.Select(m => m.WorkshopId).OfType<ulong>().ToHashSet();
        foreach (var item in items)
        {
            _workshopDetails[item.Id] = item;
            ModResults.Add(new ModSearchItem(item) { Installed = installed.Contains(item.Id) });
        }
        for (var i = 0; i < ModResults.Count; i++) ModResults[i].First = i == 0;
        HasModResults = ModResults.Count > 0;
        if (IsConan)
        {
            ModSearchInfo = Loc.T("Steam zeigt für Conan ohne Anmeldung nur einen Teil der Mods (Altersabfrage). Findest du einen Mod nicht, öffne den Workshop im Browser und füge seinen Link oben ein.",
                "Without signing in, Steam shows only some Conan mods (age check). If a mod is missing, open the Workshop in your browser and paste its link above.");
            return;
        }
        ModSearchInfo = items.Count > 0
            ? Loc.T("Ergebnisse aus dem öffentlichen Steam Workshop.", "Results from the public Steam Workshop.")
            : Loc.T("Steam zeigt diese Liste ohne Anmeldung nicht (bei Conan wegen der Altersabfrage). Öffne den Workshop im Browser und füge den Link oben ein.",
                "Steam does not show this list without signing in (for Conan because of the age check). Open the Workshop in your browser and paste the link above.");
    }

    [RelayCommand]
    void OpenWorkshop() => Open(WorkshopUrl);

    async Task<HashSet<string>> InstalledProjectsAsync()
    {
        if (ContentFolder is not { } folder) return [];
        var hashes = ModFiles.List(folder).Select(HashOf).ToList();
        try { return (await ModrinthClient.Create().ProjectsForHashesAsync(hashes)).Values.ToHashSet(StringComparer.Ordinal); }
        catch (HttpRequestException) { return []; }
    }

    [RelayCommand]
    async Task InstallMod(ModSearchItem item)
    {
        if (item.Workshop is { } workshop)
        {
            WorkshopInput = workshop.Id.ToString();
            await AddWorkshopCommand.ExecuteAsync(null);
            item.Installed = Mods.Any(m => m.WorkshopId == workshop.Id);
            return;
        }
        await InstallModrinth(item);
    }

    Task InstallModrinth(ModSearchItem item) => RunAsync(async () =>
    {
        EnsureModsEditable();
        if (ContentFolder is not { } folder || item.Hit is not { } hit) return;
        if (string.IsNullOrWhiteSpace(Profile.MinecraftVersion))
            throw new InvalidOperationException(Loc.T("Trage zuerst in den Einstellungen die Minecraft-Version ein.", "Enter the Minecraft version in Settings first."));
        Report(Loc.T($"{item.Title} wird geladen …", $"Downloading {item.Title} …"));
        var client = ModrinthClient.Create();
        var installed = await InstalledProjectsAsync();
        var files = await client.ResolveAsync(hit.ProjectId, Loader, Profile.MinecraftVersion, installed);
        var added = new List<string>();
        foreach (var file in files)
        {
            if (File.Exists(Path.Combine(folder, file.FileName)) || File.Exists(Path.Combine(folder, file.FileName + ModFiles.DisabledSuffix))) continue;
            await client.DownloadAsync(file, folder);
            added.Add(file.FileName);
        }
        item.Installed = true;
        RefreshMods();
        var extra = added.Count - 1;
        Report(added.Count == 0
            ? Loc.T($"{item.Title} ist schon installiert.", $"{item.Title} is already installed.")
            : Loc.T($"{item.Title} installiert{(extra > 0 ? $", dazu {extra} benötigte Mods" : "")}. Gilt beim nächsten Start.",
                $"{item.Title} installed{(extra > 0 ? $", plus {extra} required mods" : "")}. Applies on the next start."));
    });

    [RelayCommand]
    Task CheckModUpdates() => RunAsync(async () =>
    {
        if (IsConan)
        {
            await UpdateConanModsCore();
            return;
        }
        if (IsSoulmask)
        {
            Report(Loc.T("Soulmask holt Mod-Updates bei jedem Start selbst.", "Soulmask fetches mod updates itself on every start."));
            return;
        }
        if (ContentFolder is null || Mods.Count == 0) return;
        Report(Loc.T("Suche nach Updates …", "Checking for updates …"));
        var byHash = Mods.Where(m => m.File is not null).ToDictionary(m => m.Sha512 = HashOf(m.File!), m => m, StringComparer.OrdinalIgnoreCase);
        var latest = await ModrinthClient.Create().LatestForHashesAsync(byHash.Keys, Loader, Profile.MinecraftVersion);
        var updates = 0;
        foreach (var (hash, mod) in byHash)
        {
            if (!latest.TryGetValue(hash, out var file))
            {
                mod.Url = null;
                continue;
            }
            mod.Url = $"https://modrinth.com/project/{file.ProjectId}";
            if (file.Sha512.Equals(hash, StringComparison.OrdinalIgnoreCase)) continue;
            mod.Update = file;
            mod.UpdateText = file.VersionNumber;
            updates++;
        }
        NotifyUpdates();
        var unknown = byHash.Count - latest.Count;
        Report(updates == 0
            ? Loc.T($"Alles aktuell.{(unknown > 0 ? $" {unknown} Datei(en) kennt Modrinth nicht; die prüfst du selbst." : "")}",
                $"Everything is up to date.{(unknown > 0 ? $" Modrinth does not know {unknown} file(s); check those yourself." : "")}")
            : Loc.T($"{updates} Update(s) gefunden.", $"{updates} update(s) found."));
    });

    [RelayCommand]
    Task UpdateMod(ModItem mod) => RunAsync(() => UpdateModCore(mod));

    [RelayCommand]
    Task UpdateAllMods() => RunAsync(async () =>
    {
        var pending = Mods.Where(m => m.Update is not null).ToList();
        foreach (var mod in pending) await UpdateModCore(mod, refresh: false);
        RefreshMods();
        Report(Loc.T($"{pending.Count} Mod(s) aktualisiert. Gilt beim nächsten Start.", $"{pending.Count} mod(s) updated. Applies on the next start."));
    });

    async Task UpdateModCore(ModItem mod, bool refresh = true)
    {
        EnsureModsEditable();
        if (mod.File is not { } old || mod.Update is not { } update || ContentFolder is not { } folder) return;
        Report(Loc.T($"{old.Name} wird aktualisiert …", $"Updating {old.Name} …"));
        var client = ModrinthClient.Create();
        string target;
        if (update.FileName.Equals(old.JarName, StringComparison.OrdinalIgnoreCase))
        {
            RecycleBin.Send(old.Path);
            target = await client.DownloadAsync(update, folder, overwrite: true);
        }
        else
        {
            target = await client.DownloadAsync(update, folder);
            RecycleBin.Send(old.Path);
        }
        if (!old.Enabled) File.Move(target, target + ModFiles.DisabledSuffix);
        if (!refresh) return;
        RefreshMods();
        Report(Loc.T($"{old.Name} ist jetzt auf {update.VersionNumber}. Gilt beim nächsten Start.", $"{old.Name} is now {update.VersionNumber}. Applies on the next start."));
    }

    // ===================================================================== Workshop (Conan, Soulmask)

    [RelayCommand]
    Task AddWorkshop() => RunAsync(async () =>
    {
        EnsureModsEditable();
        var ids = Workshop.ParseIds(WorkshopInput);
        if (ids.Count == 0)
            throw new ArgumentException(Loc.T("Gib eine Workshop-ID oder einen Link aus dem Steam Workshop ein.", "Enter a Workshop ID or a Steam Workshop link."));
        var app = Workshop.AppFor(Profile.Game)!.Value;
        Report(Loc.T("Steam Workshop wird gefragt …", "Asking the Steam Workshop …"));
        var details = await Workshop.DetailsAsync(ids);
        foreach (var (id, item) in details) _workshopDetails[id] = item;
        foreach (var id in ids)
        {
            if (!details.TryGetValue(id, out var item) || !item.Found)
                throw new InvalidOperationException(Loc.T($"Workshop-Mod {id} gibt es nicht oder er ist nicht öffentlich.", $"Workshop mod {id} does not exist or is not public."));
            if (item.AppId != app)
                throw new InvalidOperationException(Loc.T($"„{item.Title}“ ist kein Mod für {Profile.Definition.Name}.", $"“{item.Title}” is not a mod for {Profile.Definition.Name}."));
        }

        if (IsSoulmask)
        {
            var list = SoulmaskMods.Read(Profile);
            var added = ids.Where(id => !list.Contains(id)).ToList();
            CommitSoulmaskMods(list.Concat(added));
            WorkshopInput = "";
            RefreshMods();
            Report(Loc.T($"{added.Count} Mod(s) eingetragen. Der Server lädt sie beim nächsten Start.", $"{added.Count} mod(s) added. The server downloads them on the next start."));
            return;
        }

        var steam = await EnsureSteamCmdAsync();
        State = ServerState.Updating;
        Report(Loc.T("SteamCMD lädt die Mods …", "SteamCMD is downloading the mods …"));
        await Workshop.DownloadAsync(steam, Profile.Folder, app, ids, new Progress<string>(Append));
        var entries = ConanMods.Read(Profile.Folder);
        var copied = 0;
        foreach (var id in ids)
            foreach (var name in ConanMods.CopyFromWorkshop(Profile.Folder, id))
            {
                copied++;
                if (!entries.Any(e => e.FileName.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    entries.Add(new ConanMods.Entry("*" + name, name, true, id));
            }
        ConanMods.Write(Profile.Folder, entries);
        WorkshopInput = "";
        RefreshMods();
        var legacy = Draft.Startup.GetValueOrDefault("Edition", "Enhanced") == "Enhanced" &&
                     ids.Any(id => _workshopDetails.TryGetValue(id, out var i) && i.Title.Contains("[Legacy]", StringComparison.OrdinalIgnoreCase));
        Report(Loc.T($"{copied} Datei(en) installiert und in modlist.txt eingetragen.{(legacy ? " Achtung: Mindestens ein Mod ist für Conan Legacy." : "")}",
            $"{copied} file(s) installed and added to modlist.txt.{(legacy ? " Note: at least one mod is for Conan Legacy." : "")}"), legacy);
    });

    void CommitSoulmaskMods(IEnumerable<ulong> ids)
    {
        var updated = Copy(Profile);
        SoulmaskMods.Write(updated, ids);
        _commit(updated);
        Profile = updated;
        var draft = Copy(Draft);
        SoulmaskMods.Write(draft, SoulmaskMods.Read(updated));
        Draft = draft;
        RefreshFields(keepDrafts: true);
    }

    /// <summary>Fetches all Workshop mods in modlist.txt again and copies their .pak files (Conan).</summary>
    async Task UpdateConanModsCore()
    {
        EnsureModsEditable();
        var ids = ConanMods.Read(Profile.Folder).Select(e => e.WorkshopId).OfType<ulong>().Distinct().ToList();
        if (ids.Count == 0)
        {
            Report(Loc.T("Keine Workshop-Mods in der Modliste.", "No Workshop mods in the mod list."));
            return;
        }
        var steam = await EnsureSteamCmdAsync();
        var before = State;
        State = ServerState.Updating;
        try
        {
            Report(Loc.T($"SteamCMD aktualisiert {ids.Count} Mod(s) …", $"SteamCMD is updating {ids.Count} mod(s) …"));
            await Workshop.DownloadAsync(steam, Profile.Folder, Workshop.ConanApp, ids, new Progress<string>(Append));
            foreach (var id in ids) ConanMods.CopyFromWorkshop(Profile.Folder, id);
        }
        finally { State = before; }
        _workshopDetails.Clear();
        RefreshMods(lookUp: true);
        Report(Loc.T($"{ids.Count} Workshop-Mod(s) sind aktuell.", $"{ids.Count} Workshop mod(s) are up to date."));
    }

    /// <summary>Before a Conan start: fetch Workshop updates so players with updated mods can still join. A failure does not block the start.</summary>
    async Task UpdateModsBeforeStartAsync()
    {
        if (!IsConan || !Profile.UpdateModsOnStart || !ConanMods.Read(Profile.Folder).Any(e => e.WorkshopId is not null)) return;
        try { await UpdateConanModsCore(); }
        catch (Exception ex)
        {
            Append(Loc.T($"Mods konnten nicht aktualisiert werden: {ex.Message}. Der Server startet mit den vorhandenen Dateien.",
                $"Could not update mods: {ex.Message}. The server starts with the files it has."));
        }
    }
}

/// <summary>Moves files to the Windows Recycle Bin instead of deleting them.</summary>
internal static class RecycleBin
{
    public static void Send(string path)
    {
        if (!File.Exists(path)) return;
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
    }
}
