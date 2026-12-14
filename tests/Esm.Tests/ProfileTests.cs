using System.Net.Sockets;
using Esm.Core;

namespace Esm.Tests;

public class ProfileTests
{
    [Fact]
    public void IniEditKeepsOtherSectionsAndUnrealArrayEntries()
    {
        const string original = "[OnlineSubsystem]\r\n; comment\r\nServerName=Old\r\n+Mods=123\r\n+Mods=456\r\n[Other]\r\nServerName=Keep\r\n";
        var edited = GameConfig.Set(original, "OnlineSubsystem", "ServerName", "Neuer Server");
        Assert.Equal(original.Replace("Name=Old", "Name=Neuer Server"), edited);
        Assert.Equal("Neuer Server", GameConfig.Read(edited, "onlinesubsystem", "servername"));
        Assert.Equal("Keep", GameConfig.Read(edited, "Other", "ServerName"));
    }

    [Fact]
    public void JavaPropertiesReadEscapesAndContinuationAndRoundTripNewValue()
    {
        const string original = "# comment\nmotd : Old\\\n  Server\\u0021\nserver-port=25565\n";
        Assert.Equal("OldServer!", GameConfig.Read(original, null, "motd"));
        var edited = GameConfig.Set(original, null, "motd", " Über\\Server");
        Assert.Equal(" Über\\Server", GameConfig.Read(edited, null, "motd"));
        Assert.Equal("# comment\nmotd=\\ \\u00dcber\\\\Server\nserver-port=25565\n", edited);
    }

    [Fact]
    public void ProfilesStoreIndependentInstancesWithoutRewritingLegacySettings()
    {
        using var temp = new TempDir();
        const string legacy = """{"InstallDir":"legacy","Other":"preserve"}""";
        File.WriteAllText(temp.File(ManagerSettings.FileName), legacy);
        var first = new GameProfile { Game = ProfileGame.MinecraftJava, Name = "Forge", Folder = temp.File("first"), UseJavaArgsFile = true };
        var second = new GameProfile { Game = ProfileGame.MinecraftJava, Name = "Vanilla", Folder = temp.File("second") };
        GameProfiles.Save(temp.Path, [first, second]);

        var profiles = GameProfiles.Load(temp.Path);
        Assert.Collection(profiles,
            p => { Assert.Equal(first.Id, p.Id); Assert.True(p.UseJavaArgsFile); },
            p => { Assert.Equal(second.Id, p.Id); Assert.False(p.UseJavaArgsFile); });
        Assert.Equal(legacy, File.ReadAllText(temp.File(ManagerSettings.FileName)));
    }

    [Theory]
    [InlineData(@"..\another-world")]
    [InlineData(@"C:\another-world")]
    [InlineData(@"data\..\..")]
    [InlineData(".")]
    public void ProfileRelativePathsStayInsideServerFolder(string path)
    {
        using var temp = new TempDir();
        Assert.Throws<ArgumentException>(() => GameProfiles.LocalPath(temp.Path, path));
    }

    [Fact]
    public void ConanReadsBothUdpPortsAndReservesThePingerPort()
    {
        using var temp = new TempDir();
        var profile = new GameProfile { Game = ProfileGame.ConanExiles, Folder = temp.Path };
        GameConfig.WriteAtomic(temp.File(profile.Definition.Files[0]), "[URL]\nPort=7790\n[OnlineSubsystemNull]\nGameServerQueryPort=27030\n");
        Assert.Equal([(7790, ProtocolType.Udp), (7791, ProtocolType.Udp), (27030, ProtocolType.Udp)], ProfileServer.Ports(profile));
        Assert.Contains("-Port=7790 -QueryPort=27030", ProfileServer.LaunchArguments(profile));
    }

    [Fact]
    public void DragonwildsRequiresOwnerAndUsesTheConfiguredPort()
    {
        using var temp = new TempDir();
        var profile = new GameProfile { Game = ProfileGame.Dragonwilds, Folder = temp.Path };
        Assert.Contains("OwnerId", Assert.Throws<InvalidOperationException>(() => ProfileServer.LaunchArguments(profile)).Message);
        const string section = "[/Script/Dominion.DedicatedServerSettings]";
        GameConfig.WriteAtomic(temp.File(profile.Definition.Files[0]),
            section + "\nOwnerId=PlayerId\nServerName=Test server\nDefaultWorldName=Test world\n");
        profile.Startup["Port"] = "7997";
        // No -NewConsole: the game's own window ignores Ctrl+C and dies without shutting down when closed.
        Assert.Equal("-log -Port=7997", ProfileServer.LaunchArguments(profile));
        Assert.Equal([(7997, ProtocolType.Udp)], ProfileServer.Ports(profile));
        profile.Startup["MaxPlayers"] = "4";   // left over from older versions: the server has no such setting
        Assert.Equal("-log -Port=7997", ProfileServer.LaunchArguments(profile));
        profile.Arguments = "-NewConsole -BeaconPort=8888 -newconsole";   // the console belongs in the manager
        Assert.Equal("-log -Port=7997 -BeaconPort=8888", ProfileServer.LaunchArguments(profile));
    }

    [Fact]
    public void AnExistingDragonwildsProfileTracksTheGameProcessInsteadOfTheBootstrapper()
    {
        using var temp = new TempDir();
        const string bootstrap = "RSDragonwildsServer.exe";
        const string shipping = @"RSDragonwilds\Binaries\Win64\RSDragonwildsServer-Win64-Shipping.exe";
        File.WriteAllText(temp.File(bootstrap), "");
        var profile = new GameProfile { Game = ProfileGame.Dragonwilds, Folder = temp.Path, Executable = temp.File(bootstrap) };

        Assert.Equal(temp.File(bootstrap), GameProfiles.ExecutableFor(profile));
        GameConfig.WriteAtomic(temp.File(shipping), "");
        Assert.Equal(temp.File(shipping), GameProfiles.ExecutableFor(profile));
        Assert.Equal(temp.File("other.exe"), GameProfiles.ExecutableFor(profile with { Executable = "other.exe" }));
    }

    [Theory]
    [InlineData("LogPersistence: [DedicatedServer] NewGame() : Create [Guid[] WorldName[Ashenfall] SlotName[Ashenfall]]", "Ashenfall")]
    [InlineData("LogPersistence: [DedicatedServer] Init [Guid[] WorldName[INVALID_WORLD_NAME] SlotName[]]", null)]
    [InlineData("LogChat: Someone wrote WorldName[Something]", null)]
    public void DragonwildsDisplayUsesTheWorldLoadedByTheServer(string log, string? expected)
        => Assert.Equal(expected, GameProfiles.DragonwildsWorldFromLog(log));

    [Fact]
    public void ForgeLaunchAppliesJvmAndLoaderArgumentFilesInOrder()
    {
        using var temp = new TempDir();
        File.WriteAllText(temp.File("user_jvm_args.txt"), "-Xmx1G");
        var profile = new GameProfile { Game = ProfileGame.MinecraftJava, Folder = temp.Path, UseJavaArgsFile = true,
            Jar = @"libraries\example pack\win_args.txt" };

        Assert.Equal("@user_jvm_args.txt \"@libraries\\example pack\\win_args.txt\" nogui", ProfileServer.LaunchArguments(profile));
    }

    [Fact]
    public void ImportsExistingNeoForgeArgumentsWithoutSelectingTheVanillaJar()
    {
        using var temp = new TempDir();
        const string args = @"libraries\net\neoforged\neoforge\21.1.4\win_args.txt";
        GameConfig.WriteAtomic(temp.File(args), "-Djava.net.preferIPv4Stack=true");
        File.WriteAllText(temp.File("server.jar"), "vanilla");
        var profile = new GameProfile { Game = ProfileGame.MinecraftJava, Folder = temp.Path };

        var imported = GameProfiles.WithDetectedMinecraftLauncher(profile);

        Assert.True(imported.UseJavaArgsFile);
        Assert.Equal(args, imported.Jar);
    }

    [Fact]
    public void NewProfilesGetSeparateFoldersAndNeverReuseAnImportedFolder()
    {
        using var temp = new TempDir();
        var assigned = temp.File(@"servers\minecraft-java");
        var first = ProfileProvisioning.Create(temp.Path, ProfileGame.MinecraftJava, "Minecraft Java", [assigned]);
        var second = ProfileProvisioning.Create(temp.Path, ProfileGame.MinecraftJava, "Minecraft Java", [assigned]);

        Assert.Equal(temp.File(@"servers\minecraft-java-2"), first.Folder);
        Assert.Equal(temp.File(@"servers\minecraft-java-3"), second.Folder);
        Assert.True(Directory.Exists(first.Folder));
        Assert.False(Directory.Exists(assigned));
        Assert.True(first.InstallPending);
        Assert.Empty(GameProfiles.Load(temp.Path));
        GameProfiles.Save(temp.Path, [first]);
        Assert.True(Assert.Single(GameProfiles.Load(temp.Path)).InstallPending);
    }

    [Fact]
    public void MinecraftSetupCreatesAnUnacceptedEulaAndKeepsExistingFiles()
    {
        using var temp = new TempDir();
        var profile = ProfileProvisioning.Create(temp.Path, ProfileGame.MinecraftJava, "Minecraft Java", []);
        ProfileProvisioning.InitializeConfigs(profile);

        var eula = temp.File(@"servers\minecraft-java\eula.txt");
        var config = temp.File(@"servers\minecraft-java\server.properties");
        Assert.Equal("false", GameConfig.Read(File.ReadAllText(eula), null, "eula"));
        Assert.Equal("25565", GameConfig.Read(File.ReadAllText(config), null, "server-port"));
        File.WriteAllText(eula, "eula=true");
        File.WriteAllText(config, "motd=Keep me");
        ProfileProvisioning.InitializeConfigs(profile);

        Assert.Equal("eula=true", File.ReadAllText(eula));
        Assert.Equal("motd=Keep me", File.ReadAllText(config));
    }

    [Fact]
    public void DragonwildsSetupPreparesItsSettingsWithoutInventingAnOwnerOrPassword()
    {
        using var temp = new TempDir();
        var profile = ProfileProvisioning.Create(temp.Path, ProfileGame.Dragonwilds, "Dragonwilds", []);
        ProfileProvisioning.InitializeConfigs(profile);

        Assert.Equal("Crossplay", GameProfiles.Read(profile, "PlatformPolicy"));
        Assert.Equal("", GameProfiles.Read(profile, "OwnerId"));
        Assert.Equal("", GameProfiles.Read(profile, "AdminPassword"));
    }

    [Fact]
    public void WorldRestoreKeepsSafetyBackup()
    {
        using var temp = new TempDir();
        var world = temp.File("world");
        var backups = temp.File("backups");
        Directory.CreateDirectory(world);
        var save = Path.Combine(world, "level.dat");
        File.WriteAllText(save, "previous checkpoint");

        var archive = ProfileBackups.Create(world, backups);
        File.WriteAllText(save, "latest checkpoint");
        ProfileBackups.Restore(world, backups, archive!);

        Assert.Equal("previous checkpoint", File.ReadAllText(save));
        Assert.Contains(Backups.List(backups), b => b.IsSafety);
    }
}
