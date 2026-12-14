using System.IO.Compression;
using Esm.Core;

namespace Esm.Tests;

public class MinecraftLoaderTests
{
    [Theory]
    [InlineData("1.21.1", "21.1.")]
    [InlineData("1.21", "21.0.")]
    [InlineData("26.4", "26.4.0.")]
    [InlineData("26.1.2", "26.1.2.")]
    public void NeoForgePrefix_FollowsTheMinecraftVersion(string game, string prefix) =>
        Assert.Equal(prefix, MinecraftLoaders.NeoForgePrefix(game));

    [Fact]
    public void NeoForgePrefix_RejectsSnapshots() =>
        Assert.Throws<ArgumentException>(() => MinecraftLoaders.NeoForgePrefix("26w14a"));

    [Theory]
    [InlineData("1.21.1", "21.1.100")]       // stable beats beta, 100 beats 99 (numeric, not text order)
    [InlineData("1.21.10", "21.10.2")]       // 21.10.x is not 21.1.x
    [InlineData("26.4", "26.4.0.12-beta")]   // only betas exist: newest beta
    [InlineData("1.20.4", null)]
    public void PickNeoForge_PrefersNewestStableBuild(string game, string? expected)
    {
        string[] versions = ["21.1.99", "21.1.100", "21.1.101-beta", "21.10.2", "21.10.1", "26.4.0.3-beta", "26.4.0.12-beta"];
        Assert.Equal(expected, MinecraftLoaders.PickNeoForge(versions, game));
    }

    [Fact]
    public void Detect_RecognisesServerTypesFromStartFileAndFolder()
    {
        using var temp = new TempDir();
        Assert.Equal(MinecraftLoader.Vanilla, MinecraftLoaders.Detect(temp.Path, "server.jar"));
        Assert.Equal(MinecraftLoader.NeoForge, MinecraftLoaders.Detect(temp.Path, @"libraries\net\neoforged\neoforge\21.1.100\win_args.txt"));
        Assert.Equal(MinecraftLoader.Forge, MinecraftLoaders.Detect(temp.Path, "libraries/net/minecraftforge/forge/1.20.1-47.3.0/win_args.txt"));
        Assert.Equal(MinecraftLoader.Fabric, MinecraftLoaders.Detect(temp.Path, "fabric-server-mc.26.4-loader.0.20.1-launcher.1.1.2.jar"));
        Assert.Equal(MinecraftLoader.Paper, MinecraftLoaders.Detect(temp.Path, "paper-26.4-12.jar"));

        Directory.CreateDirectory(temp.File(@"libraries\net\neoforged\neoforge"));
        Assert.Equal(MinecraftLoader.NeoForge, MinecraftLoaders.Detect(temp.Path));
    }

    [Fact]
    public void Of_UsesTheChosenTypeBeforeTheFiles()
    {
        using var temp = new TempDir();
        File.WriteAllText(temp.File("paper-26.4-12.jar"), "");
        var profile = new GameProfile { Game = ProfileGame.MinecraftJava, Folder = temp.Path, Jar = "paper-26.4-12.jar" };
        Assert.Equal(MinecraftLoader.Paper, MinecraftLoaders.Of(profile));
        profile.ServerType = "Fabric";
        Assert.Equal(MinecraftLoader.Fabric, MinecraftLoaders.Of(profile));
        Assert.Equal("mods", MinecraftLoaders.ContentFolder(MinecraftLoader.Fabric));
        Assert.Equal("plugins", MinecraftLoaders.ContentFolder(MinecraftLoader.Paper));
        Assert.Null(MinecraftLoaders.ContentFolder(MinecraftLoader.Vanilla));
        Assert.Equal(["paper", "spigot", "bukkit"], MinecraftLoaders.ModrinthLoaders(MinecraftLoader.Paper));
    }
}

public class ModFileTests
{
    static string Jar(TempDir temp, string name, params (string Entry, string Text)[] entries)
    {
        var path = temp.File(Path.Combine("mods", name));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entry, text) in entries)
        {
            using var writer = new StreamWriter(zip.CreateEntry(entry).Open());
            writer.Write(text);
        }
        return path;
    }

    [Fact]
    public void Read_TakesNameAndVersionFromFabricMetadata()
    {
        using var temp = new TempDir();
        var path = Jar(temp, "lithium.jar", ("fabric.mod.json", """{ "id": "lithium", "name": "Lithium", "version": "0.27.0+mc26.4", }"""));
        var mod = ModFiles.Read(path);
        Assert.Equal(("Lithium", "0.27.0+mc26.4", "lithium", true), (mod.Name, mod.Version, mod.ModId, mod.Enabled));
    }

    [Fact]
    public void Read_ReplacesNeoForgePlaceholderWithManifestVersion()
    {
        using var temp = new TempDir();
        var path = Jar(temp, "storage.jar",
            ("META-INF/neoforge.mods.toml", "modLoader=\"javafml\"\n[[mods]]\nmodId=\"storage\"\nversion=\"${file.jarVersion}\"\ndisplayName=\"Storage Plus\"\n"),
            ("META-INF/MANIFEST.MF", "Manifest-Version: 1.0\r\nImplementation-Version: 2.3.1\r\n"));
        var mod = ModFiles.Read(path);
        Assert.Equal(("Storage Plus", "2.3.1", "storage"), (mod.Name, mod.Version, mod.ModId));
    }

    [Fact]
    public void Read_UnderstandsPaperPluginsAndBrokenFiles()
    {
        using var temp = new TempDir();
        var plugin = ModFiles.Read(Jar(temp, "EssentialsX.jar", ("plugin.yml", "name: Essentials\nversion: '2.21.0'\nmain: x.Y\n")));
        Assert.Equal(("Essentials", "2.21.0"), (plugin.Name, plugin.Version));

        var broken = temp.File(@"mods\broken-1.0.jar.disabled");
        File.WriteAllText(broken, "not a zip");
        var mod = ModFiles.Read(broken);
        Assert.Equal(("broken-1.0", false, null), (mod.Name, mod.Enabled, mod.Version));
    }

    [Fact]
    public void SetEnabled_RenamesAndAddNeverOverwrites()
    {
        using var temp = new TempDir();
        var path = Jar(temp, "lithium.jar", ("fabric.mod.json", """{ "id": "lithium", "name": "Lithium", "version": "1" }"""));
        var folder = Path.GetDirectoryName(path)!;
        var off = ModFiles.SetEnabled(ModFiles.Read(path), false);
        Assert.EndsWith("lithium.jar.disabled", off);
        Assert.False(File.Exists(path));
        Assert.False(Assert.Single(ModFiles.List(folder)).Enabled);

        var source = temp.File("lithium.jar");
        File.Copy(off, source);
        Assert.Throws<IOException>(() => ModFiles.Add(folder, source));          // the disabled copy counts as installed
        Assert.Throws<ArgumentException>(() => ModFiles.Add(folder, temp.File("readme.txt")));
        Assert.Equal(path, ModFiles.SetEnabled(ModFiles.Read(off), true));
    }
}

public class WorkshopTests
{
    [Theory]
    [InlineData("https://steamcommunity.com/sharedfiles/filedetails/?id=3324057706&searchtext=", new ulong[] { 3324057706 })]
    [InlineData("880454836, 3324057706\n880454836", new ulong[] { 880454836, 3324057706 })]
    [InlineData("steamcommunity.com/workshop/filedetails/?l=german&id=880454836", new ulong[] { 880454836 })]
    [InlineData("Mod v2 by user42", new ulong[0])]
    public void ParseIds_ReadsLinksAndLists(string text, ulong[] expected) => Assert.Equal(expected, Workshop.ParseIds(text));

    [Fact]
    public void AppFor_KnowsWhichGamesUseTheWorkshop()
    {
        Assert.Equal(Workshop.ConanApp, Workshop.AppFor(ProfileGame.ConanExiles));
        Assert.Equal(Workshop.SoulmaskApp, Workshop.AppFor(ProfileGame.Soulmask));
        Assert.Null(Workshop.AppFor(ProfileGame.Dragonwilds));
    }

    [Fact]
    public void ConanMods_CopiesWorkshopFilesAndKeepsTheLoadOrder()
    {
        using var temp = new TempDir();
        var content = Workshop.ContentFolder(temp.Path, Workshop.ConanApp, 880454836);
        Directory.CreateDirectory(content);
        File.WriteAllText(Path.Combine(content, "Pippi.pak"), "pak");

        Assert.Equal(["Pippi.pak"], ConanMods.CopyFromWorkshop(temp.Path, 880454836));
        File.WriteAllText(temp.File(@"ConanSandbox\Mods\Own.pak"), "pak");
        ConanMods.Write(temp.Path, [new("*Own.pak", "Own.pak", true, null), new("*Pippi.pak", "Pippi.pak", true, 880454836), new("*Gone.pak", "Gone.pak", false, null)]);

        Assert.Equal("*Own.pak\r\n*Pippi.pak\r\n*Gone.pak\r\n", File.ReadAllText(ConanMods.ListPath(temp.Path)));
        var entries = ConanMods.Read(temp.Path);
        Assert.Equal(["Own.pak", "Pippi.pak", "Gone.pak"], entries.Select(e => e.FileName));
        Assert.Equal([true, true, false], entries.Select(e => e.Exists));
        Assert.Equal([null, 880454836UL, null], entries.Select(e => e.WorkshopId));

        // Another Workshop item must not take over a file that belongs to the first one.
        var other = Workshop.ContentFolder(temp.Path, Workshop.ConanApp, 111111111);
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "Pippi.pak"), "other");
        Assert.Throws<IOException>(() => ConanMods.CopyFromWorkshop(temp.Path, 111111111));

        ConanMods.Forget(temp.Path, "Pippi.pak");
        Assert.Empty(ConanMods.ReadMap(temp.Path));
    }

    [Fact]
    public void ConanMods_RefusesWorkshopItemsWithoutPak()
    {
        using var temp = new TempDir();
        Directory.CreateDirectory(Workshop.ContentFolder(temp.Path, Workshop.ConanApp, 222222222));
        Assert.Throws<InvalidOperationException>(() => ConanMods.CopyFromWorkshop(temp.Path, 222222222));
    }

    [Fact]
    public void SoulmaskMods_AreStoredInTheProfileAndQuotedOnLaunch()
    {
        using var temp = new TempDir();
        var profile = new GameProfile { Game = ProfileGame.Soulmask, Folder = temp.Path };
        SoulmaskMods.Write(profile, [3324057706, 3325034091]);
        Assert.Equal("3324057706,3325034091", profile.Startup["Mods"]);
        Assert.Contains("-mod=\"3324057706,3325034091\"", ProfileServer.LaunchArguments(profile));

        SoulmaskMods.Write(profile, []);
        Assert.False(profile.Startup.ContainsKey("Mods"));
        Assert.DoesNotContain("-mod=", ProfileServer.LaunchArguments(profile));
    }

    [Theory]
    [InlineData("PSW", "abc", "-PSW=abc")]
    [InlineData("SteamServerName", "Jörg Server", "-SteamServerName=\"Jörg Server\"")]
    [InlineData("SteamServerName", "A,B", "-SteamServerName=\"A,B\"")]
    public void UnrealArg_QuotesValuesUnrealWouldCut(string key, string value, string expected) =>
        Assert.Equal(expected, ProfileServer.UnrealArg(key, value));

    [Fact]
    public void UnrealArg_RefusesQuotes() => Assert.Throws<ArgumentException>(() => ProfileServer.UnrealArg("PSW", "a\"b"));
}
