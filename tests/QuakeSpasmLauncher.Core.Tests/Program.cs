using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using QuakeSpasmLauncher.Core.Models;
using QuakeSpasmLauncher.Core.Services;

var tests = new (string Name, Func<Task> Run)[]
{
    ("tokenizer round-trips quoted values", TokenizerRoundTrip),
    ("default settings have no built-in server or update URL", DefaultSettingsHaveNoServer),
    ("settings preserve saved server list", SettingsPreserveSavedServers),
    ("join mode falls back to a saved server", JoinModeFallsBackToSavedServer),
    ("command parsing preserves the selected server", CommandParsingPreservesSelectedServer),
    ("command builder and parser sync known flags", CommandSync),
    ("vr commands omit desktop video flags", VrCommandOmitsDesktopVideoFlags),
    ("ARM64 VR commands prioritize a native SteamVR runtime", Arm64VrEnvironmentPrefersNativeSteamVr),
    ("global postcfg is generated and parsed", GlobalPostConfigSync),
    ("global cfg imports mod config for cross-mod persistence", GlobalConfigImportsModConfig),
    ("global cfg synchronizes active mod changes", GlobalConfigSynchronizesActiveModChanges),
    ("a newer mod config does not replace the global cfg", NewerModConfigKeepsGlobalConfig),
    ("existing minimal global cfg is preserved", ExistingMinimalGlobalConfigIsPreserved),
    ("game locator checks published launcher parent", GameLocatorChecksParent),
    ("update helper finds platform executables", UpdateHelperFindsPlatformExecutables),
    ("discovery finds quake content directories", DiscoveryFindsMods),
    ("discovery finds the mods folder", DiscoveryFindsModsFolder),
    ("updates follow a mod into the mods folder", UpdateFollowsModsFolder),
    ("VR launch leaves the library path alone for a packaged 2.x runtime", PackagedRuntimeKeepsLibraryPath),
    ("ARM64 discovery selects a native engine and rejects x86 payloads", Arm64DiscoverySelectsNativeEngine),
    ("update service applies file and extract manifest entries", UpdateServiceAppliesManifest),
    ("update service replaces a symlink, not its target", UpdateReplacesSymlink),
    ("a failed download leaves the installed files alone", FailedUpdateChangesNothing),
    ("a stalled download fails instead of hanging", StalledDownloadFails),
    ("the last update error is read from the helper log", LastUpdateErrorIsRead),
    ("ARM64 updater rejects legacy binaries and accepts compatible records", Arm64UpdaterFiltersExecutableEntries),
    ("update checks detect bucket changes without downloading payloads", UpdateChecksDetectChanges)
};

var failures = 0;
foreach (var test in tests)
{
    try
    {
        await test.Run();
        Console.WriteLine("PASS " + test.Name);
    }
    catch (Exception ex)
    {
        failures++;
        Console.Error.WriteLine("FAIL " + test.Name);
        Console.Error.WriteLine(ex);
    }
}

if (failures > 0)
{
    Environment.ExitCode = 1;
}

static Task TokenizerRoundTrip()
{
    var tokens = CommandLine.Split("./quakespasm-openvr -vr +_cl_name \"test player\" +skill 2");
    AssertEqual("test player", tokens[3]);
    AssertEqual("./quakespasm-openvr -vr +_cl_name \"test player\" +skill 2", CommandLine.Join(tokens));
    return Task.CompletedTask;
}

static Task DefaultSettingsHaveNoServer()
{
    var settings = new LauncherSettings();
    AssertEqual(LaunchMode.JoinMultiplayer, settings.LaunchMode);
    AssertEqual("", settings.ServerAddress);
    AssertEqual(0, settings.SavedServerAddresses.Count);
    AssertEqual("", settings.UpdateBaseUrl);
    return Task.CompletedTask;
}

static Task SettingsPreserveSavedServers()
{
    var settings = new LauncherSettings
    {
        ServerAddress = "quake.example.net",
        SavedServerAddresses = ["192.0.2.10", "quake.example.net"]
    };

    var clone = settings.Clone();
    clone.SavedServerAddresses.Add("localhost");

    AssertEqual(2, settings.SavedServerAddresses.Count);
    AssertSequenceContains("quake.example.net", settings.SavedServerAddresses);
    AssertSequenceContains("localhost", clone.SavedServerAddresses);
    return Task.CompletedTask;
}

static Task JoinModeFallsBackToSavedServer()
{
    var temp = CreateTempDirectory();
    var enginePath = Path.Combine(temp, "quakespasm-openvr");
    File.WriteAllText(enginePath, "");
    var settings = new LauncherSettings
    {
        GameDirectory = temp,
        EnginePath = enginePath,
        LaunchMode = LaunchMode.JoinMultiplayer,
        ServerAddress = "",
        SavedServerAddresses = ["quake.example.net"]
    };

    var command = new CommandBuilder().Build(settings).GetDisplayCommand();
    AssertStringContains("+connect quake.example.net", command);
    return Task.CompletedTask;
}

static Task CommandParsingPreservesSelectedServer()
{
    var current = new LauncherSettings
    {
        ServerAddress = "quake.example.net",
        SavedServerAddresses = ["quake.example.net"]
    };

    var parsed = new CommandParser().ApplyCommandText("quakespasm-openvr +map start", current, [], []);
    AssertEqual(LaunchMode.Singleplayer, parsed.LaunchMode);
    AssertEqual("quake.example.net", parsed.ServerAddress);
    return Task.CompletedTask;
}

static Task CommandSync()
{
    var temp = CreateTempDirectory();
    var enginePath = Path.Combine(temp, "quakespasm-openvr");
    File.WriteAllText(enginePath, "");
    Directory.CreateDirectory(Path.Combine(temp, "id1"));
    Directory.CreateDirectory(Path.Combine(temp, "rogue"));
    File.WriteAllText(Path.Combine(temp, "rogue", "pak0.pak"), "");

    var engines = new DiscoveryService().FindEngines(temp);
    var mods = new DiscoveryService().FindMods(temp);
    var settings = new LauncherSettings
    {
        GameDirectory = temp,
        EnginePath = enginePath,
        ModName = "rogue",
        LaunchMode = LaunchMode.JoinMultiplayer,
        EnableVr = false,
        ServerAddress = "127.0.0.1",
        PlayerName = "test player",
        DesktopResolution = "1920x1080",
        Fullscreen = true,
        CustomArguments = "+skill 2"
    };

    var command = new CommandBuilder().Build(settings).GetDisplayCommand();
    AssertStringContains("-game rogue", command);
    AssertStringContains("-novr", command);
    AssertStringNotContains(" -vr", command);
    AssertStringNotContains("+joy_enable", command);
    AssertStringContains("+cl_startdemos 0", command);
    AssertStringContains("+r_enhancedmodels 0", command);
    AssertStringContains("+connect 127.0.0.1", command);
    AssertStringContains("+name \"test player\"", command);
    AssertStringContains("-width 1920", command);
    AssertStringContains("-height 1080", command);
    AssertStringContains("-fullscreen", command);

    var parsed = new CommandParser().ApplyCommandText(command.Replace("rogue", "id1", StringComparison.Ordinal), settings, engines, mods);
    AssertEqual("id1", parsed.ModName);
    AssertEqual(false, parsed.EnableVr);
    AssertStringNotContains("-novr", parsed.CustomArguments ?? "");
    AssertEqual(LaunchMode.JoinMultiplayer, parsed.LaunchMode);
    AssertEqual(false, parsed.StartDemos);
    AssertEqual(false, parsed.EnhancedModels);
    AssertEqual("1920x1080", parsed.DesktopResolution);
    AssertEqual(true, parsed.Fullscreen);
    AssertEqual("+skill 2", parsed.CustomArguments);

    var customJoystick = new CommandParser().ApplyCommandText(command + " +joy_enable 0", settings, engines, mods);
    AssertEqual("+skill 2 +joy_enable 0", customJoystick.CustomArguments);

    var customConsoleLog = new CommandParser().ApplyCommandText(command + " -condebug", settings, engines, mods);
    AssertEqual("+skill 2 -condebug", customConsoleLog.CustomArguments);

    var enhancedModels = new CommandParser().ApplyCommandText(
        command.Replace("+r_enhancedmodels 0", "+r_enhancedmodels 1", StringComparison.Ordinal),
        settings,
        engines,
        mods);
    AssertEqual(true, enhancedModels.EnhancedModels);
    return Task.CompletedTask;
}

static Task VrCommandOmitsDesktopVideoFlags()
{
    var temp = CreateTempDirectory();
    var enginePath = Path.Combine(temp, "quakespasm-openvr");
    File.WriteAllText(enginePath, "");
    var settings = new LauncherSettings
    {
        GameDirectory = temp,
        EnginePath = enginePath,
        ModName = "dwellv2p2",
        LaunchMode = LaunchMode.Singleplayer,
        EnableVr = true,
        DesktopResolution = "1920x1080",
        Fullscreen = true
    };

    var command = new CommandBuilder().Build(settings).GetDisplayCommand();
    AssertStringContains("-vr", command);
    AssertStringContains("+map start", command);
    AssertStringNotContains("-window", command);
    AssertStringNotContains("-fullscreen", command);
    AssertStringNotContains("-width", command);
    AssertStringNotContains("-height", command);
    return Task.CompletedTask;
}

static Task Arm64VrEnvironmentPrefersNativeSteamVr()
{
    var game = CreateTempDirectory();
    var steamVr = Path.Combine(CreateTempDirectory(), "linuxarm64");
    Directory.CreateDirectory(steamVr);
    File.WriteAllText(Path.Combine(steamVr, "libopenvr_api.so"), "native loader");
    File.WriteAllText(Path.Combine(steamVr, "vrclient.so"), "native client");
    var inherited = "/existing/one:/existing/two";
    var engineDirectory = Path.Combine(game, "linux-arm64");
    Directory.CreateDirectory(engineDirectory);
    var directPayload = Path.Combine(engineDirectory, "quakespasm-openvr.bin");
    File.WriteAllText(directPayload, "");

    var builder = new CommandBuilder(
        getProcessArchitecture: () => Architecture.Arm64,
        getLdLibraryPath: () => inherited,
        getSteamVrPathCandidates: _ => [steamVr]);

    var directCommand = builder.Build(new LauncherSettings
    {
        GameDirectory = game,
        EnginePath = directPayload,
        EnableVr = true,
        LaunchMode = LaunchMode.Singleplayer
    });
    AssertStringContains("-vr", directCommand.GetDisplayCommand());
    AssertEqual($"{steamVr}:{engineDirectory}:{inherited}", directCommand.EnvironmentChanges["LD_LIBRARY_PATH"]);
    AssertStringNotContains("linux64", directCommand.EnvironmentChanges["LD_LIBRARY_PATH"]!);

    var wrapperDirectory = Path.Combine(game, "wrapper-engine");
    Directory.CreateDirectory(wrapperDirectory);
    var wrapper = Path.Combine(wrapperDirectory, "quakespasm-openvr");
    File.WriteAllText(wrapper, "#!/bin/sh\nexec ./quakespasm-openvr.bin \"$@\"\n");
    File.WriteAllText(Path.Combine(wrapperDirectory, "quakespasm-openvr.bin"), "");

    var wrapperCommand = builder.Build(new LauncherSettings
    {
        GameDirectory = game,
        EnginePath = wrapper,
        EnableVr = true,
        LaunchMode = LaunchMode.Singleplayer
    });
    AssertEqual($"{steamVr}:{wrapperDirectory}:{inherited}", wrapperCommand.EnvironmentChanges["LD_LIBRARY_PATH"]);

    File.Delete(Path.Combine(steamVr, "vrclient.so"));
    var incompleteRuntimeCommand = builder.Build(new LauncherSettings
    {
        GameDirectory = game,
        EnginePath = directPayload,
        EnableVr = true,
        LaunchMode = LaunchMode.Singleplayer
    });
    AssertEqual($"{engineDirectory}:{inherited}", incompleteRuntimeCommand.EnvironmentChanges["LD_LIBRARY_PATH"]);
    return Task.CompletedTask;
}

static Task GlobalPostConfigSync()
{
    var temp = CreateTempDirectory();
    var settings = new LauncherSettings
    {
        GameDirectory = temp,
        EnginePath = Path.Combine(temp, "quakespasm-openvr"),
        UseGlobalConfig = true,
        PlayerName = "test player"
    };

    var cfgPath = GlobalConfigService.GetDefaultConfigPath();
    var command = new CommandBuilder().Build(settings).GetDisplayCommand();
    AssertStringContains("-postcfg", command);
    AssertStringContains("-writepostcfg", command);
    AssertStringContains(cfgPath, command);

    var parsed = new CommandParser().ApplyCommandText(command, settings, [], []);
    AssertEqual(true, parsed.UseGlobalConfig);
    AssertEqual(cfgPath, parsed.GlobalConfigPath);

    var generatedPath = new GlobalConfigService().EnsureConfig(settings, Path.Combine(temp, "quake.cfg"));
    var content = File.ReadAllText(generatedPath);
    AssertFalse(content.Contains("bind \"VR_RIGHT_STICK_UP\" \"+vr_weaponmenu\""), "launcher must not add the stick-up wheel bind");
    AssertFalse(content.Contains("vr_turn180"), "launcher must not add or keep its old 180 turn bind");
    AssertStringContains("r_oldwater \"0\"", content);
    AssertStringContains("r_enhancedmodels \"0\"", content);
    AssertStringContains("_cl_name \"test player\"", content);
    AssertStringContains("name \"test player\"", content);
    AssertStringNotContains("unbindall", content);
    AssertStringNotContains("_cl_name \"player\"", content);
    AssertStringNotContains("vid_restart", content);

    settings.EnhancedModels = true;
    new GlobalConfigService().EnsureConfig(settings, generatedPath);
    AssertStringContains("r_enhancedmodels \"1\"", File.ReadAllText(generatedPath));
    return Task.CompletedTask;
}

static Task GlobalConfigImportsModConfig()
{
    var temp = CreateTempDirectory();
    var modDirectory = Path.Combine(temp, "vr");
    Directory.CreateDirectory(modDirectory);
    File.WriteAllText(Path.Combine(modDirectory, "config.cfg"), string.Join('\n',
        "unbindall",
        "bind \"1\" \"impulse 42\"",
        "bind \"F6\" \"echo Quicksaving...; wait; save quick\"",
        "_cl_color \"77\"",
        "_cl_name \"Test Player\"",
        "sensitivity \"4.5\"",
        "r_oldwater \"1\"",
        "r_enhancedmodels \"1\"",
        "cl_startdemos \"1\"",
        "joy_enable \"0\"",
        "vid_width \"3440\"",
        "vid_height \"1440\"",
        "vid_fullscreen \"0\"",
        "vid_restart",
        "+mlook"));

    var globalPath = Path.Combine(temp, "quake.cfg");
    var result = new GlobalConfigService().SyncFromModConfig(new LauncherSettings
    {
        GameDirectory = temp,
        ModName = "vr",
        UseGlobalConfig = true
    }, globalPath);

    var content = File.ReadAllText(globalPath);
    AssertEqual(globalPath, result.GlobalConfigPath);
    AssertEqual("Test Player", result.PlayerName);
    AssertStringContains("unbindall", content);
    AssertStringContains("bind \"1\" \"impulse 42\"", content);
    AssertStringContains("bind \"F6\" \"echo Quicksaving...; wait; save quick\"", content);
    AssertStringContains("_cl_color \"77\"", content);
    AssertStringContains("color 4 13", content);
    AssertStringContains("_cl_name \"Test Player\"", content);
    AssertStringContains("name \"Test Player\"", content);
    AssertStringContains("sensitivity \"4.5\"", content);
    AssertStringContains("r_oldwater \"0\"", content);
    AssertStringNotContains("r_oldwater \"1\"", content);
    AssertStringContains("r_enhancedmodels \"0\"", content);
    AssertStringNotContains("r_enhancedmodels \"1\"", content);
    AssertStringContains("+mlook", content);
    AssertFalse(content.Contains("bind \"VR_RIGHT_STICK_UP\" \"+vr_weaponmenu\""), "launcher must not add the stick-up wheel bind");
    AssertFalse(content.Contains("vr_turn180"), "launcher must not add or keep its old 180 turn bind");
    AssertStringNotContains("cl_startdemos", content);
    AssertStringNotContains("joy_enable", content);
    AssertStringNotContains("vid_width", content);
    AssertStringNotContains("vid_height", content);
    AssertStringNotContains("vid_fullscreen", content);
    AssertStringNotContains("vid_restart", content);
    return Task.CompletedTask;
}

static Task ExistingMinimalGlobalConfigIsPreserved()
{
    var temp = CreateTempDirectory();
    var existingGlobalPath = Path.Combine(temp, "quake.cfg");
    File.WriteAllText(existingGlobalPath, string.Join('\n',
        "// Generated by QuakeSpasm Launcher.",
        "bind \"VR_RIGHT_STICK_UP\" \"+vr_weaponmenu\"",
        "bind \"VR_RIGHT_STICK_DOWN\" \"vr_turn180\"",
        "name \"Old Launcher Name\""));

    var modDirectory = Path.Combine(temp, "smej2");
    Directory.CreateDirectory(modDirectory);
    File.WriteAllText(Path.Combine(modDirectory, "config.cfg"), string.Join('\n',
        "unbindall",
        "bind \"2\" \"impulse 99\"",
        "_cl_color \"17\"",
        "_cl_name \"Config Player\"",
        "sensitivity \"6\""));
    File.SetLastWriteTimeUtc(existingGlobalPath, DateTime.UtcNow.AddMinutes(1));

    var globalPath = new GlobalConfigService().EnsureConfig(new LauncherSettings
    {
        GameDirectory = temp,
        ModName = "smej2",
        PlayerName = "Launcher Player"
    }, existingGlobalPath);

    var content = File.ReadAllText(globalPath);
    AssertFalse(content.Contains("bind \"VR_RIGHT_STICK_UP\" \"+vr_weaponmenu\""), "launcher must not add the stick-up wheel bind");
    AssertFalse(content.Contains("vr_turn180"), "launcher must not add or keep its old 180 turn bind");
    AssertStringContains("name \"Launcher Player\"", content);
    AssertStringNotContains("name \"Old Launcher Name\"", content);
    AssertStringNotContains("impulse 99", content);
    AssertStringNotContains("_cl_color \"17\"", content);
    AssertStringNotContains("sensitivity \"6\"", content);
    return Task.CompletedTask;
}

static Task NewerModConfigKeepsGlobalConfig()
{
    var temp = CreateTempDirectory();
    var globalPath = Path.Combine(temp, "quake.cfg");
    File.WriteAllText(globalPath, string.Join('\n',
        "unbindall",
        "bind \"1\" \"impulse 1\"",
        "bind \"\\\" \"+mlook\"",
        "_cl_color \"0\"",
        "seta \"mod_one\" \"1\"",
        "seta \"mod_two\" \"2\"",
        "_cl_name \"Old Player\""));
    File.SetLastWriteTimeUtc(globalPath, DateTime.UtcNow.AddMinutes(-2));

    var modDirectory = Path.Combine(temp, "mg3");
    Directory.CreateDirectory(modDirectory);
    var modConfigPath = Path.Combine(modDirectory, "config.cfg");
    File.WriteAllText(modConfigPath, string.Join('\n',
        "unbindall",
        "bind \"1\" \"impulse 42\"",
        "bind \"\\\" \"+mlook\"",
        "_cl_color \"17\"",
        "_cl_name \"New Player\"",
        "sensitivity \"7\""));
    File.SetLastWriteTimeUtc(modConfigPath, DateTime.UtcNow.AddMinutes(-1));

    new GlobalConfigService().EnsureConfig(new LauncherSettings
    {
        GameDirectory = temp,
        ModName = "mg3"
    }, globalPath);

    var content = File.ReadAllText(globalPath);
    AssertStringContains("bind \"1\" \"impulse 1\"", content);
    AssertStringContains("bind \"\\\" \"+mlook\"", content);
    AssertStringContains("_cl_color \"0\"", content);
    AssertStringContains("_cl_name \"Old Player\"", content);
    AssertStringNotContains("sensitivity \"7\"", content);
    AssertStringContains("mod_one", content);
    AssertStringContains("mod_two", content);
    return Task.CompletedTask;
}

static Task GlobalConfigSynchronizesActiveModChanges()
{
    var temp = CreateTempDirectory();
    var globalPath = Path.Combine(temp, "quake.cfg");
    File.WriteAllText(globalPath, string.Join('\n',
        "unbindall",
        "bind \"1\" \"impulse 1\"",
        "bind \"2\" \"impulse 2\"",
        "_cl_name \"Existing Player\"",
        "_cl_color \"17\"",
        "r_oldwater \"1\"",
        "r_enhancedmodels \"1\"",
        "sensitivity \"3\"",
        "custom_global \"keep\"",
        "+mlook"));

    var modDirectory = Path.Combine(temp, "dwellv2p2");
    Directory.CreateDirectory(modDirectory);
    var sourceConfig = Path.Combine(modDirectory, "config.cfg");
    File.WriteAllText(sourceConfig, string.Join('\n',
        "unbindall",
        "bind \"1\" \"impulse 42\"",
        "bind \"3\" \"impulse 3\"",
        "_cl_name \"Changed Player\"",
        "_cl_color \"34\"",
        "sensitivity \"6\"",
        "r_oldwater \"1\"",
        "r_enhancedmodels \"1\"",
        "cl_startdemos \"1\"",
        "joy_enable \"0\"",
        "vid_width \"3440\""));

    var result = new GlobalConfigService().SyncFromModConfig(new LauncherSettings
    {
        GameDirectory = temp,
        ModName = "dwellv2p2",
        UseGlobalConfig = true
    }, globalPath);

    var content = File.ReadAllText(globalPath);
    AssertEqual(sourceConfig, result.SourceConfigPath);
    AssertEqual("Changed Player", result.PlayerName);
    AssertStringContains("bind \"1\" \"impulse 42\"", content);
    AssertStringContains("bind \"3\" \"impulse 3\"", content);
    AssertStringNotContains("bind \"2\" \"impulse 2\"", content);
    AssertStringContains("_cl_name \"Changed Player\"", content);
    AssertStringNotContains("_cl_name \"Existing Player\"", content);
    AssertStringContains("_cl_color \"34\"", content);
    AssertStringContains("color 2 2", content);
    AssertStringContains("r_oldwater \"0\"", content);
    AssertStringNotContains("r_oldwater \"1\"", content);
    AssertStringContains("r_enhancedmodels \"0\"", content);
    AssertStringNotContains("r_enhancedmodels \"1\"", content);
    AssertStringContains("sensitivity \"6\"", content);
    AssertStringNotContains("sensitivity \"3\"", content);
    AssertStringContains("custom_global \"keep\"", content);
    AssertStringNotContains("+mlook", content);
    AssertStringNotContains("cl_startdemos", content);
    AssertStringNotContains("joy_enable", content);
    AssertStringNotContains("vid_width", content);
    return Task.CompletedTask;
}

static Task PackagedRuntimeKeepsLibraryPath()
{
    if (!OperatingSystem.IsLinux())
    {
        return Task.CompletedTask;
    }

    var game = CreateTempDirectory();
    Directory.CreateDirectory(Path.Combine(game, "id1"));
    Directory.CreateDirectory(Path.Combine(game, "bin"));
    File.WriteAllText(Path.Combine(game, "bin", "quakespasm-openvr.bin"), "");
    File.WriteAllText(Path.Combine(game, "libphonon.so"), "");
    var wrapper = Path.Combine(game, "quakespasm-openvr");
    File.WriteAllText(wrapper, "#!/bin/bash\n");
    var settings = new LauncherSettings
    {
        GameDirectory = game,
        EnginePath = wrapper,
        EnableVr = true,
        UseLinuxVrEnvironment = true
    };
    var command = new CommandBuilder(getLdLibraryPath: () => "/inherited").Build(settings);
    AssertFalse(command.EnvironmentChanges.ContainsKey("LD_LIBRARY_PATH"), "a packaged runtime must keep its own libraries");
    AssertEqual("x11", command.EnvironmentChanges["SDL_VIDEODRIVER"]);
    return Task.CompletedTask;
}

static Task DiscoveryFindsMods()
{
    var temp = CreateTempDirectory();
    Directory.CreateDirectory(Path.Combine(temp, "id1"));
    File.WriteAllText(Path.Combine(temp, "id1", "pak0.pak"), "");
    Directory.CreateDirectory(Path.Combine(temp, "dopa"));
    File.WriteAllText(Path.Combine(temp, "dopa", "pak0.pak"), "");
    // Windows-authored mods with upper-case names (twxfinal ships PAK0.PAK).
    Directory.CreateDirectory(Path.Combine(temp, "twxfinal"));
    File.WriteAllText(Path.Combine(temp, "twxfinal", "PAK0.PAK"), "");
    Directory.CreateDirectory(Path.Combine(temp, "upperprogs"));
    File.WriteAllText(Path.Combine(temp, "upperprogs", "PROGS.DAT"), "");
    Directory.CreateDirectory(Path.Combine(temp, "uppermaps", "MAPS"));
    File.WriteAllText(Path.Combine(temp, "uppermaps", "MAPS", "START.BSP"), "");
    Directory.CreateDirectory(Path.Combine(temp, "not-a-mod"));
    var symlinkCreated = TryCreateDirectorySymlink(Path.Combine(temp, "ad"), Path.Combine(temp, "not-a-mod"));

    var mods = new DiscoveryService().FindMods(temp).Select(mod => mod.Name).ToArray();
    AssertSequenceContains("id1", mods);
    AssertSequenceContains("dopa", mods);
    AssertSequenceContains("twxfinal", mods);
    AssertSequenceContains("upperprogs", mods);
    AssertSequenceContains("uppermaps", mods);
    if (symlinkCreated)
    {
        AssertSequenceContains("ad", mods);
    }

    AssertFalse(mods.Contains("not-a-mod", StringComparer.OrdinalIgnoreCase), "non-content directory should not be detected as a mod");
    return Task.CompletedTask;
}

static Task DiscoveryFindsModsFolder()
{
    var temp = CreateTempDirectory();
    foreach (var mod in new[] { "id1", "both", Path.Combine("mods", "both"), Path.Combine("mods", "inside"), Path.Combine("mods", "id1") })
    {
        Directory.CreateDirectory(Path.Combine(temp, mod));
        File.WriteAllText(Path.Combine(temp, mod, "pak0.pak"), "");
    }
    Directory.CreateDirectory(Path.Combine(temp, "mods", "empty"));

    var mods = new DiscoveryService().FindMods(temp);
    AssertEqual("id1,both,inside", string.Join(",", mods.Select(mod => mod.Name)));
    AssertEqual(Path.Combine(temp, "id1"), mods[0].Path);
    AssertEqual(Path.Combine(temp, "both"), mods[1].Path);
    AssertEqual(Path.Combine(temp, "mods", "inside"), mods[2].Path);

    AssertEqual(Path.Combine(temp, "mods", "inside"), DiscoveryService.GetModDirectory(temp, "inside"));
    AssertEqual(Path.Combine(temp, "both"), DiscoveryService.GetModDirectory(temp, "both"));
    AssertEqual(Path.Combine(temp, "id1"), DiscoveryService.GetModDirectory(temp, "id1"));
    AssertEqual(Path.Combine(temp, "unknown"), DiscoveryService.GetModDirectory(temp, "unknown"));
    return Task.CompletedTask;
}

static Task GameLocatorChecksParent()
{
    var game = CreateTempDirectory();
    Directory.CreateDirectory(Path.Combine(game, "id1"));
    var launcher = Path.Combine(game, "launcher");
    Directory.CreateDirectory(launcher);
    AssertEqual(game, GameLocator.GetDefaultGameDirectory(launcher));
    return Task.CompletedTask;
}

static Task Arm64DiscoverySelectsNativeEngine()
{
    var game = CreateTempDirectory();
    var armDirectory = Path.Combine(game, "linux-arm64");
    Directory.CreateDirectory(armDirectory);

    var x64Payload = Path.Combine(game, "quakespasm-openvr.bin");
    File.WriteAllText(Path.Combine(game, "quakespasm-openvr"), "#!/bin/sh\nexec ./quakespasm-openvr.bin \"$@\"\n");
    WriteElfHeader(x64Payload, 62);

    var armWrapper = Path.Combine(armDirectory, "quakespasm-openvr");
    File.WriteAllText(armWrapper, "#!/bin/sh\nexec ./quakespasm-openvr.bin \"$@\"\n");
    WriteElfHeader(Path.Combine(armDirectory, "quakespasm-openvr.bin"), 183);

    var engines = new DiscoveryService().FindEngines(game, Architecture.Arm64, isLinux: true);
    AssertEqual(2, engines.Count);
    AssertEqual(armWrapper, engines[0].Path);
    AssertTrue(engines.All(engine => engine.Path.StartsWith(armDirectory + Path.DirectorySeparatorChar, StringComparison.Ordinal)),
        "ARM64 discovery must not expose a wrapper or payload backed by an x86 engine.");
    return Task.CompletedTask;
}

static Task UpdateHelperFindsPlatformExecutables()
{
    var temp = CreateTempDirectory();
    File.WriteAllText(Path.Combine(temp, "QuakeSpasmLauncher"), "");
    File.WriteAllText(Path.Combine(temp, "QuakeSpasmLauncher.exe"), "");
    File.WriteAllText(Path.Combine(temp, "QuakeSpasmLauncher.UpdateHelper"), "");
    File.WriteAllText(Path.Combine(temp, "QuakeSpasmLauncher.UpdateHelper.exe"), "");

    var expectedLauncher = OperatingSystem.IsWindows() ? "QuakeSpasmLauncher.exe" : "QuakeSpasmLauncher";
    var expectedHelper = OperatingSystem.IsWindows() ? "QuakeSpasmLauncher.UpdateHelper.exe" : "QuakeSpasmLauncher.UpdateHelper";
    AssertEqual(expectedLauncher, Path.GetFileName(UpdateHelperService.FindRestartExecutable(temp)));
    AssertEqual(expectedHelper, Path.GetFileName(UpdateHelperService.FindHelperExecutable(temp)));
    return Task.CompletedTask;
}

static async Task UpdateServiceAppliesManifest()
{
    var source = CreateTempDirectory();
    var target = CreateTempDirectory();
    Directory.CreateDirectory(Path.Combine(source, "mods"));
    File.WriteAllText(Path.Combine(source, "quakespasm-openvr"), "engine");
    File.WriteAllText(Path.Combine(source, "QuakeSpasmLauncher"), "base launcher");
    Directory.CreateDirectory(Path.Combine(source, "launcher-linux-x64"));
    File.WriteAllText(Path.Combine(source, "launcher-linux-x64", "QuakeSpasmLauncher"), "launcher");

    var zipPath = Path.Combine(source, "mods", "sample.zip");
    using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
    {
        var entry = archive.CreateEntry("sample/pak0.pak");
        await using var writer = entry.Open();
        await using var streamWriter = new StreamWriter(writer);
        await streamWriter.WriteAsync("pak");
    }

    var engineHash = await Sha256(Path.Combine(source, "quakespasm-openvr"));
    var baseLauncherHash = await Sha256(Path.Combine(source, "QuakeSpasmLauncher"));
    var launcherHash = await Sha256(Path.Combine(source, "launcher-linux-x64", "QuakeSpasmLauncher"));
    var zipHash = await Sha256(zipPath);
    var manifest = string.Join('\n',
        $"{engineHash}\tfile\tquakespasm-openvr\tquakespasm-openvr",
        $"{baseLauncherHash}\tfile\tQuakeSpasmLauncher\tQuakeSpasmLauncher",
        $"{launcherHash}\tfile\tlauncher-linux-x64/QuakeSpasmLauncher\tlauncher-linux-x64/QuakeSpasmLauncher",
        $"{zipHash}\textract\tmods/sample.zip\tmods-out");
    File.WriteAllText(Path.Combine(source, "manifest.tsv"), manifest);

    var result = await new UpdateService().RunAsync(new UpdateOptions(target, new Uri(source + Path.DirectorySeparatorChar).AbsoluteUri));
    AssertEqual(4, result.Checked);
    AssertEqual(4, result.Updated);
    AssertEqual("engine", await File.ReadAllTextAsync(Path.Combine(target, "quakespasm-openvr")));
    AssertEqual("base launcher", await File.ReadAllTextAsync(Path.Combine(target, "QuakeSpasmLauncher")));
    AssertEqual("launcher", await File.ReadAllTextAsync(Path.Combine(target, "launcher-linux-x64", "QuakeSpasmLauncher")));
    AssertEqual("pak", await File.ReadAllTextAsync(Path.Combine(target, "mods-out", "sample", "pak0.pak")));

    if (!OperatingSystem.IsWindows())
    {
        var baseLauncherPath = Path.Combine(target, "QuakeSpasmLauncher");
        var launcherPath = Path.Combine(target, "launcher-linux-x64", "QuakeSpasmLauncher");
        var mode = File.GetUnixFileMode(launcherPath);
        AssertTrue(File.GetUnixFileMode(baseLauncherPath).HasFlag(UnixFileMode.UserExecute), "base launcher apphost should be executable after update");
        AssertTrue(mode.HasFlag(UnixFileMode.UserExecute), "launcher apphost should be executable after update");

        File.SetUnixFileMode(baseLauncherPath, mode & ~UnixFileMode.UserExecute & ~UnixFileMode.GroupExecute & ~UnixFileMode.OtherExecute);
        File.SetUnixFileMode(launcherPath, mode & ~UnixFileMode.UserExecute & ~UnixFileMode.GroupExecute & ~UnixFileMode.OtherExecute);
        var currentResult = await new UpdateService().RunAsync(new UpdateOptions(target, new Uri(source + Path.DirectorySeparatorChar).AbsoluteUri));
        AssertEqual(4, currentResult.Checked);
        AssertEqual(0, currentResult.Updated);
        AssertTrue(File.GetUnixFileMode(baseLauncherPath).HasFlag(UnixFileMode.UserExecute), "current base launcher apphost should have executable bit repaired");
        AssertTrue(File.GetUnixFileMode(launcherPath).HasFlag(UnixFileMode.UserExecute), "current launcher apphost should have executable bit repaired");
    }

    manifest = string.Join('\n',
        $"{zipHash}\textract\tmods/sample.zip\tmods-out-copy");
    File.WriteAllText(Path.Combine(source, "manifest.tsv"), manifest);

    var secondExtract = await new UpdateService().RunAsync(new UpdateOptions(target, new Uri(source + Path.DirectorySeparatorChar).AbsoluteUri));
    AssertEqual(1, secondExtract.Checked);
    AssertEqual(1, secondExtract.Updated);
    AssertEqual("pak", await File.ReadAllTextAsync(Path.Combine(target, "mods-out-copy", "sample", "pak0.pak")));

    Directory.Delete(Path.Combine(target, "mods-out-copy"), recursive: true);
    var deletedDestinationExtract = await new UpdateService().RunAsync(new UpdateOptions(target, new Uri(source + Path.DirectorySeparatorChar).AbsoluteUri));
    AssertEqual(1, deletedDestinationExtract.Checked);
    AssertEqual(1, deletedDestinationExtract.Updated);
    AssertEqual("pak", await File.ReadAllTextAsync(Path.Combine(target, "mods-out-copy", "sample", "pak0.pak")));
}

static async Task UpdateFollowsModsFolder()
{
    var source = CreateTempDirectory();
    var target = CreateTempDirectory();
    Directory.CreateDirectory(Path.Combine(source, "content"));
    File.WriteAllText(Path.Combine(source, "content", "pak0.pak"), "new");
    ZipFile.CreateFromDirectory(Path.Combine(source, "content"), Path.Combine(source, "sample.zip"));
    File.WriteAllText(Path.Combine(source, "extra"), "extra");
    var zipHash = await Sha256(Path.Combine(source, "sample.zip"));
    var extraHash = await Sha256(Path.Combine(source, "extra"));
    File.WriteAllText(Path.Combine(source, "manifest.tsv"), string.Join('\n',
        $"{zipHash}\textract\tsample.zip\tmoved",
        $"{extraHash}\tfile\textra\tmoved/maps/extra.bsp",
        $"{zipHash}\textract\tsample.zip\tfresh"));
    Directory.CreateDirectory(Path.Combine(target, "mods", "moved"));

    var options = new UpdateOptions(target, new Uri(source + Path.DirectorySeparatorChar).AbsoluteUri);
    AssertEqual(3, (await new UpdateService().RunAsync(options)).Updated);
    AssertEqual("new", File.ReadAllText(Path.Combine(target, "mods", "moved", "pak0.pak")));
    AssertEqual("extra", File.ReadAllText(Path.Combine(target, "mods", "moved", "maps", "extra.bsp")));
    AssertFalse(Directory.Exists(Path.Combine(target, "moved")), "a moved mod must not be installed twice");
    AssertEqual("new", File.ReadAllText(Path.Combine(target, "fresh", "pak0.pak")));
    AssertEqual(0, (await new UpdateService().RunAsync(options)).Updated);
}

static async Task UpdateReplacesSymlink()
{
    if (OperatingSystem.IsWindows())
    {
        return;
    }

    var source = CreateTempDirectory();
    var target = CreateTempDirectory();
    var runtime = Path.Combine(CreateTempDirectory(), "vkquake");
    File.WriteAllText(runtime, "deployed");
    File.WriteAllText(Path.Combine(source, "engine"), "new");
    var link = Path.Combine(target, "engine");
    File.CreateSymbolicLink(link, runtime);
    File.WriteAllText(Path.Combine(source, "manifest.tsv"), $"{await Sha256(Path.Combine(source, "engine"))}\tfile\tengine\tengine");
    await new UpdateService().RunAsync(new UpdateOptions(target, new Uri(source + Path.DirectorySeparatorChar).AbsoluteUri));
    AssertEqual("new", File.ReadAllText(link));
    AssertTrue(new FileInfo(link).LinkTarget is null, "the link should have been replaced");
    AssertEqual("deployed", File.ReadAllText(runtime));

    // The same with the download on another filesystem, where a plain move copies.
    if (Directory.Exists("/dev/shm"))
    {
        var other = Path.Combine("/dev/shm", "qsl-test-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(other, "newer");
        File.Delete(link);
        File.CreateSymbolicLink(link, runtime);
        UpdateService.ReplaceFile(other, link);
        AssertEqual("newer", File.ReadAllText(link));
        AssertEqual("deployed", File.ReadAllText(runtime));
    }
}

static async Task FailedUpdateChangesNothing()
{
    var source = CreateTempDirectory();
    var target = CreateTempDirectory();
    File.WriteAllText(Path.Combine(source, "one"), "new one");
    File.WriteAllText(Path.Combine(source, "two"), "damaged");
    File.WriteAllText(Path.Combine(target, "one"), "old one");
    File.WriteAllText(Path.Combine(target, "two"), "old two");
    File.WriteAllText(Path.Combine(source, "manifest.tsv"),
        $"{await Sha256(Path.Combine(source, "one"))}\tfile\tone\tone\n{new string('0', 64)}\tfile\ttwo\ttwo");
    var failed = false;
    try
    {
        await new UpdateService().RunAsync(new UpdateOptions(target, new Uri(source + Path.DirectorySeparatorChar).AbsoluteUri));
    }
    catch (InvalidOperationException)
    {
        failed = true;
    }

    AssertTrue(failed, "a checksum mismatch should fail the update");
    AssertEqual("old one", File.ReadAllText(Path.Combine(target, "one")));
    AssertEqual("old two", File.ReadAllText(Path.Combine(target, "two")));
    AssertEqual(0, Directory.GetDirectories(Path.Combine(target, ".quakespasmvr-updater")).Length);
}

static async Task StalledDownloadFails()
{
    var pipe = new System.IO.Pipelines.Pipe();
    await pipe.Writer.WriteAsync(new byte[1000]);
    var failed = false;
    try
    {
        await UpdateService.CopyWithStallTimeoutAsync(pipe.Reader.AsStream(), new MemoryStream(), TimeSpan.FromMilliseconds(200), CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(10));
    }
    catch (IOException)
    {
        failed = true;
    }

    AssertTrue(failed, "a stalled transfer should raise a retryable error");
}

static Task LastUpdateErrorIsRead()
{
    var target = CreateTempDirectory();
    AssertEqual("", UpdateHelperService.ReadLastError(target));
    Directory.CreateDirectory(Path.Combine(target, ".quakespasmvr-updater"));
    var log = UpdateHelperService.GetLogPath(target);
    File.WriteAllText(log, "[t] QuakeSpasmLauncher.UpdateHelper started.\n[t] ERROR: disk full\n   at X\n");
    AssertEqual("disk full", UpdateHelperService.ReadLastError(target));
    File.AppendAllText(log, "[t] QuakeSpasmLauncher.UpdateHelper started.\n[t] Update completed.\n");
    AssertEqual("", UpdateHelperService.ReadLastError(target));
    return Task.CompletedTask;
}

static async Task Arm64UpdaterFiltersExecutableEntries()
{
    var source = CreateTempDirectory();
    var target = CreateTempDirectory();
    Directory.CreateDirectory(Path.Combine(source, "linux-x64"));
    Directory.CreateDirectory(Path.Combine(source, "linux-arm64"));

    var x64Engine = Path.Combine(source, "linux-x64", "quakespasm-openvr");
    var armEngine = Path.Combine(source, "linux-arm64", "quakespasm-openvr");
    var x64Launcher = Path.Combine(source, "linux-x64", "QuakeSpasmLauncher");
    var armLauncher = Path.Combine(source, "linux-arm64", "QuakeSpasmLauncher");
    var asset = Path.Combine(source, "asset.txt");
    var nativeLibraries = new[] { "libopenvr_api.so", "libjsoncpp.so.25", "libphonon.so" };
    const string windowsLibrary = "openvr_api.dll";
    const string windowsExecutable = "QuakeSpasmLauncher.exe";
    File.WriteAllText(x64Engine, "x64 engine");
    File.WriteAllText(armEngine, "arm engine");
    File.WriteAllText(x64Launcher, "x64 launcher");
    File.WriteAllText(armLauncher, "arm launcher");
    File.WriteAllText(asset, "shared asset");
    foreach (var nativeLibrary in nativeLibraries)
    {
        File.WriteAllText(Path.Combine(source, "linux-x64", nativeLibrary), "x64 " + nativeLibrary);
        File.WriteAllText(Path.Combine(source, "linux-arm64", nativeLibrary), "arm " + nativeLibrary);
    }

    File.WriteAllText(Path.Combine(source, windowsLibrary), "windows library");
    File.WriteAllText(Path.Combine(source, windowsExecutable), "windows executable");

    var targetEngine = Path.Combine(target, "quakespasm-openvr");
    var targetLauncher = Path.Combine(target, "QuakeSpasmLauncher");
    File.WriteAllText(targetEngine, "installed arm engine");
    File.WriteAllText(targetLauncher, "installed arm launcher");
    foreach (var nativeLibrary in nativeLibraries)
    {
        File.WriteAllText(Path.Combine(target, nativeLibrary), "installed arm " + nativeLibrary);
    }

    File.WriteAllText(Path.Combine(target, windowsLibrary), "installed arm windows library");
    File.WriteAllText(Path.Combine(target, windowsExecutable), "installed arm windows executable");

    var legacyEntries = new List<string>
    {
        $"{await Sha256(x64Engine)}\tfile\tlinux-x64/quakespasm-openvr\tquakespasm-openvr",
        $"{await Sha256(x64Launcher)}\tfile\tlinux-x64/QuakeSpasmLauncher\tQuakeSpasmLauncher\tlinux-x64",
        $"{await Sha256(asset)}\tfile\tasset.txt\tasset.txt",
        $"{await Sha256(Path.Combine(source, windowsLibrary))}\tfile\t{windowsLibrary}\t{windowsLibrary}",
        $"{await Sha256(Path.Combine(source, windowsExecutable))}\tfile\t{windowsExecutable}\t{windowsExecutable}"
    };
    foreach (var nativeLibrary in nativeLibraries)
    {
        legacyEntries.Add($"{await Sha256(Path.Combine(source, "linux-x64", nativeLibrary))}\tfile\tlinux-x64/{nativeLibrary}\t{nativeLibrary}");
    }

    var legacyManifest = string.Join('\n', legacyEntries);
    File.WriteAllText(Path.Combine(source, "manifest.tsv"), legacyManifest);

    var options = new UpdateOptions(target, new Uri(source + Path.DirectorySeparatorChar).AbsoluteUri, "linux-arm64");
    var check = await new UpdateService().CheckAsync(options);
    AssertEqual(1, check.Checked);
    AssertEqual(1, check.Available.Count);
    AssertEqual("asset.txt", check.Available[0].DestinationPath);

    var result = await new UpdateService().RunAsync(options);
    AssertEqual(1, result.Checked);
    AssertEqual(1, result.Updated);
    AssertEqual("installed arm engine", await File.ReadAllTextAsync(targetEngine));
    AssertEqual("installed arm launcher", await File.ReadAllTextAsync(targetLauncher));
    AssertEqual("shared asset", await File.ReadAllTextAsync(Path.Combine(target, "asset.txt")));
    foreach (var nativeLibrary in nativeLibraries)
    {
        AssertEqual("installed arm " + nativeLibrary, await File.ReadAllTextAsync(Path.Combine(target, nativeLibrary)));
    }

    AssertEqual("installed arm windows library", await File.ReadAllTextAsync(Path.Combine(target, windowsLibrary)));
    AssertEqual("installed arm windows executable", await File.ReadAllTextAsync(Path.Combine(target, windowsExecutable)));

    var armEntries = new List<string>
    {
        $"#qsvr-runtime-v1\t{await Sha256(armEngine)}\tfile\tlinux-arm64/quakespasm-openvr\tquakespasm-openvr\tlinux-arm64",
        $"#qsvr-runtime-v1\t{await Sha256(armLauncher)}\tfile\tlinux-arm64/QuakeSpasmLauncher\tQuakeSpasmLauncher\tlinux-arm64"
    };
    foreach (var nativeLibrary in nativeLibraries)
    {
        armEntries.Add($"#qsvr-runtime-v1\t{await Sha256(Path.Combine(source, "linux-arm64", nativeLibrary))}\tfile\tlinux-arm64/{nativeLibrary}\t{nativeLibrary}\tlinux-arm64");
    }

    var armManifest = string.Join('\n', armEntries);
    File.WriteAllText(Path.Combine(source, "manifest.tsv"), armManifest);

    result = await new UpdateService().RunAsync(options);
    AssertEqual(5, result.Checked);
    AssertEqual(5, result.Updated);
    AssertEqual("arm engine", await File.ReadAllTextAsync(targetEngine));
    AssertEqual("arm launcher", await File.ReadAllTextAsync(targetLauncher));
    foreach (var nativeLibrary in nativeLibraries)
    {
        AssertEqual("arm " + nativeLibrary, await File.ReadAllTextAsync(Path.Combine(target, nativeLibrary)));
    }
}

static async Task UpdateChecksDetectChanges()
{
    var source = CreateTempDirectory();
    var target = Path.Combine(CreateTempDirectory(), "not-created");
    File.WriteAllText(Path.Combine(source, "quakespasm-openvr.bin"), "engine v1");
    File.WriteAllText(Path.Combine(source, "asset.txt"), "asset v1");
    using (var archive = ZipFile.Open(Path.Combine(source, "mod.zip"), ZipArchiveMode.Create))
    {
        await using var writer = new StreamWriter(archive.CreateEntry("sample/pak0.pak").Open());
        await writer.WriteAsync("pak");
    }
    var engineHash = await Sha256(Path.Combine(source, "quakespasm-openvr.bin"));
    var assetHash = await Sha256(Path.Combine(source, "asset.txt"));
    var zipHash = await Sha256(Path.Combine(source, "mod.zip"));
    var manifest = $"{engineHash}\tfile\tquakespasm-openvr.bin\tquakespasm-openvr.bin\n" +
        $"{assetHash}\tfile\tasset.txt\tasset.txt\n{zipHash}\textract\tmod.zip\t.";
    var handler = new ManifestOnlyHandler { Manifest = manifest };
    using var client = new HttpClient(handler);
    var checker = new UpdateService(client);
    var options = new UpdateOptions(target, "https://bucket.example/latest");
    var check = await checker.CheckAsync(options);
    AssertEqual(3, check.Available.Count);
    AssertEqual(UpdateCategory.Engine, check.Available[0].Category);
    AssertEqual(UpdateCategory.Other, check.Available[1].Category);
    AssertEqual(UpdateCategory.Mods, check.Available[2].Category);
    AssertTrue(check.Available[2].IsNewMod, "a mod whose folder is absent is new");
    AssertEqual(UpdateBanner.UpdateAndMod, UpdateBannerText.Classify(check.Available));
    AssertEqual("UPDATE+MOD AVAILABLE", UpdateBannerText.Text(UpdateBanner.UpdateAndMod));
    AssertFalse(Directory.Exists(target), "checking must not create install state");

    File.WriteAllText(Path.Combine(source, "manifest.tsv"), manifest);
    await new UpdateService().RunAsync(new UpdateOptions(target, new Uri(source + Path.DirectorySeparatorChar).AbsoluteUri));
    AssertEqual(0, (await checker.CheckAsync(options)).Available.Count);
    handler.Manifest = manifest.Replace(engineHash, new string('a', 64)) +
        $"\n{zipHash}\textract\tnew-mod.zip\tnew-mod\n{assetHash}\tfile\tnew-file.txt\tnew-file.txt";
    check = await checker.CheckAsync(options);
    AssertEqual(3, check.Available.Count);
    AssertEqual(1, check.Available.Count(update => update.Category == UpdateCategory.Engine));
    AssertEqual(1, check.Available.Count(update => update.Category == UpdateCategory.Mods));
    AssertEqual(1, check.Available.Count(update => update.Category == UpdateCategory.Other));
    AssertEqual(1, check.Available.Count(update => update.IsNewMod));
    AssertEqual(UpdateBanner.UpdateAndMod, UpdateBannerText.Classify(check.Available));
    handler.Manifest = manifest + $"\n{zipHash}\textract\tnew-mod.zip\tnew-mod";
    check = await checker.CheckAsync(options);
    AssertEqual(UpdateBanner.NewMod, UpdateBannerText.Classify(check.Available));
    AssertEqual("NEW MOD AVAILABLE", UpdateBannerText.Text(UpdateBanner.NewMod));
    handler.Manifest = manifest.Replace(zipHash, new string('b', 64));
    check = await checker.CheckAsync(options);
    AssertEqual(UpdateCategory.Mods, check.Available.Single().Category);
    AssertFalse(check.Available.Single().IsNewMod, "an installed mod with new content is an update");
    AssertEqual(UpdateBanner.Update, UpdateBannerText.Classify(check.Available));
    AssertEqual("UPDATE AVAILABLE", UpdateBannerText.Text(UpdateBanner.Update));
    AssertEqual(UpdateBanner.None, UpdateBannerText.Classify(Array.Empty<AvailableUpdate>()));
    handler.Manifest = manifest;
    File.Delete(Path.Combine(target, "asset.txt"));
    AssertEqual("asset.txt", (await checker.CheckAsync(options)).Available.Single().DestinationPath);
    handler.StatusCode = System.Net.HttpStatusCode.ServiceUnavailable;
    try
    {
        await checker.CheckAsync(options);
        throw new Exception("An unavailable bucket must not be reported as current.");
    }
    catch (HttpRequestException) { }
    using var cancellation = new CancellationTokenSource();
    cancellation.Cancel();
    try
    {
        await checker.CheckAsync(options, cancellation.Token);
        throw new Exception("Cancellation must terminate the check.");
    }
    catch (OperationCanceledException) { }
}

static string CreateTempDirectory()
{
    var path = Path.Combine(Path.GetTempPath(), "quakespasm-launcher-test-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(path);
    return path;
}

static bool TryCreateDirectorySymlink(string linkPath, string targetPath)
{
    try
    {
        Directory.CreateSymbolicLink(linkPath, targetPath);
        return true;
    }
    catch
    {
        return false;
    }
}

static void WriteElfHeader(string path, ushort machine)
{
    var header = new byte[20];
    header[0] = 0x7f;
    header[1] = (byte)'E';
    header[2] = (byte)'L';
    header[3] = (byte)'F';
    header[4] = 2; // ELF64
    header[5] = 1; // little endian
    header[18] = (byte)machine;
    header[19] = (byte)(machine >> 8);
    File.WriteAllBytes(path, header);
}

static async Task<string> Sha256(string path)
{
    await using var stream = File.OpenRead(path);
    return Convert.ToHexString(await SHA256.HashDataAsync(stream)).ToLowerInvariant();
}

static void AssertStringContains(string expected, string actual)
{
    if (!actual.Contains(expected, StringComparison.Ordinal))
    {
        throw new InvalidOperationException($"Expected '{actual}' to contain '{expected}'.");
    }
}

static void AssertStringNotContains(string unexpected, string actual)
{
    if (actual.Contains(unexpected, StringComparison.Ordinal))
    {
        throw new InvalidOperationException($"Expected '{actual}' not to contain '{unexpected}'.");
    }
}

static void AssertSequenceContains(string expected, IEnumerable<string> actual)
{
    if (!actual.Contains(expected, StringComparer.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException($"Expected sequence to contain '{expected}'.");
    }
}

static void AssertEqual<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException($"Expected '{expected}', got '{actual}'.");
    }
}

static void AssertFalse(bool condition, string message)
{
    if (condition)
    {
        throw new InvalidOperationException(message);
    }
}

static void AssertTrue(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

sealed class ManifestOnlyHandler : HttpMessageHandler
{
    public string Manifest { get; set; } = "";
    public System.Net.HttpStatusCode StatusCode { get; set; } = System.Net.HttpStatusCode.OK;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (request.RequestUri?.AbsolutePath != "/latest/manifest.tsv")
            throw new InvalidOperationException("Update checks must download only the manifest.");
        return Task.FromResult(new HttpResponseMessage(StatusCode) { Content = new StringContent(Manifest) });
    }
}
