namespace Esm.Core;

public static class ProfileProvisioning
{
    /// <summary>Allocates a new game folder beside the manager without reusing content from previous profiles.</summary>
    public static GameProfile Create(string managerFolder, ProfileGame game, string name, IEnumerable<string> assignedFolders)
    {
        var slug = game switch
        {
            ProfileGame.Dragonwilds => "dragonwilds",
            ProfileGame.ConanExiles => "conan-exiles",
            ProfileGame.MinecraftJava => "minecraft-java",
            ProfileGame.Soulmask => "soulmask",
            _ => "custom",
        };

        var assigned = assignedFolders.Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var parent = GameProfiles.LocalPath(managerFolder, "servers");
        for (var number = 1; ; number++)
        {
            var leaf = number == 1 ? slug : $"{slug}-{number}";
            var folder = Path.Combine(parent, leaf);
            if (assigned.Contains(folder) || Directory.Exists(folder) || File.Exists(folder)) continue;
            Directory.CreateDirectory(folder);
            return new GameProfile
            {
                Game = game,
                Name = number == 1 ? name : $"{name} {number}",
                Folder = folder,
                InstallPending = game != ProfileGame.Custom,
            };
        }
    }

    /// <summary>Prepares the manager's editable defaults without replacing vendor or user configuration.</summary>
    public static void InitializeConfigs(GameProfile profile)
    {
        // Only files the server needs before its first start. Conan and Soulmask write their own files on first start,
        // with their own defaults; the manager then changes only the values someone edits.
        string[] creatable = profile.Game switch
        {
            ProfileGame.Dragonwilds => [profile.Definition.Files[0]],
            ProfileGame.MinecraftJava => ["server.properties"],
            _ => [],
        };
        foreach (var group in profile.Definition.Fields.Where(field => field.File is { } f && creatable.Contains(f) && !field.IsJson)
                     .GroupBy(field => field.File!))
        {
            var path = GameProfiles.LocalPath(profile.Folder, group.Key);
            if (File.Exists(path)) continue;
            var content = group.Aggregate("", (text, field) => GameConfig.Set(text, field.Section, field.Key, field.Default));
            CreateIfMissing(path, content);
        }

        if (profile.Game == ProfileGame.MinecraftJava)
            CreateIfMissing(GameProfiles.LocalPath(profile.Folder, "eula.txt"), "# https://www.minecraft.net/eula\r\neula=false\r\n");
    }

    static void CreateIfMissing(string path, string content)
    {
        if (File.Exists(path)) return;
        try { GameConfig.WriteAtomic(path, content, overwrite: false); }
        catch (IOException) when (File.Exists(path)) { }
    }
}
