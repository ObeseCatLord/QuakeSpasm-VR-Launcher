using System.Runtime.InteropServices;
using QuakeSpasmLauncher.Core.Models;

namespace QuakeSpasmLauncher.Core.Services;

public sealed class CommandBuilder
{
    private readonly Func<Architecture> getProcessArchitecture;
    private readonly Func<string, bool> directoryExists;
    private readonly Func<string?> getLdLibraryPath;
    private readonly Func<Architecture, IEnumerable<string>> getSteamVrPathCandidates;

    // The optional delegates make platform-specific launch environment ordering testable
    // without depending on the host machine's SteamVR installation.
    public CommandBuilder(
        Func<Architecture>? getProcessArchitecture = null,
        Func<string, bool>? directoryExists = null,
        Func<string?>? getLdLibraryPath = null,
        Func<Architecture, IEnumerable<string>>? getSteamVrPathCandidates = null)
    {
        this.getProcessArchitecture = getProcessArchitecture ?? (() => RuntimeInformation.ProcessArchitecture);
        this.directoryExists = directoryExists ?? Directory.Exists;
        this.getLdLibraryPath = getLdLibraryPath ?? (() => Environment.GetEnvironmentVariable("LD_LIBRARY_PATH"));
        this.getSteamVrPathCandidates = getSteamVrPathCandidates ?? GetDefaultSteamVrPathCandidates;
    }

    public LaunchCommand Build(LauncherSettings settings)
    {
        var gameDirectory = Path.GetFullPath(settings.GameDirectory);
        var executablePath = ResolveExecutablePath(settings.EnginePath, gameDirectory);
        var arguments = new List<string>();
        var isDedicated = settings.LaunchMode == LaunchMode.HostDedicatedServer;
        var isVrClient = settings.EnableVr && !isDedicated;

        if (isVrClient)
        {
            arguments.Add("-vr");
        }
        else if (!isDedicated)
        {
            // Without a flag the engine starts in VR whenever an OpenXR
            // runtime is running, so desktop play has to ask for it.
            arguments.Add("-novr");
        }

        if (settings.LaunchMode == LaunchMode.HostListenServer)
        {
            arguments.Add("-listen");
            arguments.Add(Math.Max(1, settings.MaxPlayers).ToString());
        }
        else if (settings.LaunchMode == LaunchMode.HostDedicatedServer)
        {
            arguments.Add("-dedicated");
            arguments.Add(Math.Max(1, settings.MaxPlayers).ToString());
        }

        if (settings.UseGlobalConfig)
        {
            arguments.Add("-postcfg");
            arguments.Add(GlobalConfigService.GetConfigPath(settings.GlobalConfigPath));
            arguments.Add("-writepostcfg");
        }

        AddPairIfValue(arguments, "-ip", settings.HostIp);
        AddPairIfValue(arguments, "-maxpacketsize", settings.MaxPacketSize);

        if (!isDedicated && !isVrClient)
        {
            if (VideoModeParser.TryParseResolution(settings.DesktopResolution, out var width, out var height))
            {
                arguments.Add("-width");
                arguments.Add(width.ToString());
                arguments.Add("-height");
                arguments.Add(height.ToString());
            }

            arguments.Add(settings.Fullscreen ? "-fullscreen" : "-window");
        }

        if (!string.IsNullOrWhiteSpace(settings.ModName) && !settings.ModName.Equals("id1", StringComparison.OrdinalIgnoreCase))
        {
            arguments.Add("-game");
            arguments.Add(settings.ModName.Trim());
        }

        arguments.Add("+cl_startdemos");
        arguments.Add(settings.StartDemos ? "1" : "0");
        arguments.Add("+r_enhancedmodels");
        arguments.Add(settings.EnhancedModels ? "1" : "0");

        AddPairIfValue(arguments, "+name", settings.PlayerName);

        switch (settings.LaunchMode)
        {
            case LaunchMode.JoinMultiplayer:
                AddPairIfValue(arguments, "+connect", settings.GetPreferredServerAddress());
                break;

            case LaunchMode.HostListenServer:
            case LaunchMode.HostDedicatedServer:
                arguments.Add("+deathmatch");
                arguments.Add(settings.Deathmatch ? "1" : "0");
                arguments.Add("+coop");
                arguments.Add(settings.Coop ? "1" : "0");
                arguments.Add("+sv_cheats");
                arguments.Add(settings.Cheats ? "1" : "0");
                arguments.Add("+sv_nofriendlyfire");
                arguments.Add(settings.NoFriendlyFire ? "1" : "0");
                arguments.Add("+map");
                arguments.Add(GetStartMapOrDefault(settings));
                break;

            case LaunchMode.Singleplayer:
                arguments.Add("+map");
                arguments.Add(GetStartMapOrDefault(settings));
                break;
        }

        arguments.AddRange(CommandLine.Split(settings.CustomArguments));

        return new LaunchCommand
        {
            ExecutablePath = executablePath,
            WorkingDirectory = gameDirectory,
            Arguments = arguments,
            EnvironmentChanges = BuildEnvironment(settings, gameDirectory, executablePath, isDedicated)
        };
    }

    private static string ResolveExecutablePath(string enginePath, string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(enginePath))
        {
            var discovered = new DiscoveryService().FindEngines(gameDirectory);
            var vrEngine = discovered.FirstOrDefault(engine => engine.LooksVrCapable);
            if (vrEngine is not null)
            {
                return vrEngine.Path;
            }

            return Path.Combine(gameDirectory, RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "quakespasm-openvr.exe" : "quakespasm-openvr");
        }

        return Path.IsPathRooted(enginePath) ? enginePath : Path.Combine(gameDirectory, enginePath);
    }

    private Dictionary<string, string?> BuildEnvironment(LauncherSettings settings, string gameDirectory, string executablePath, bool isDedicated)
    {
        var changes = new Dictionary<string, string?>(StringComparer.Ordinal);
        var linuxVr = RuntimeInformation.IsOSPlatform(OSPlatform.Linux) && settings.EnableVr && !isDedicated && settings.UseLinuxVrEnvironment;

        if (linuxVr)
        {
            // A 2.x runtime (bin/quakespasm-openvr.bin) carries its own libraries and
            // finds them by RUNPATH. The game folder still holds 1.x libraries such as
            // libphonon.so; putting it on LD_LIBRARY_PATH replaces the runtime's copies
            // and the engine fails to start.
            if (!UsesPackagedRuntime(executablePath))
            {
                changes["LD_LIBRARY_PATH"] = BuildLinuxVrLibraryPath(gameDirectory, executablePath);
            }

            changes["SDL_VIDEODRIVER"] = "x11";
            changes["WAYLAND_DISPLAY"] = null;
        }

        AddEnvironmentIfValue(changes, "DISPLAY", settings.Display);
        AddEnvironmentIfValue(changes, "XR_RUNTIME_JSON", settings.OpenXrRuntimeJson);
        AddEnvironmentIfValue(changes, "VR_OVERRIDE", settings.VrOverride);
        AddEnvironmentIfValue(changes, "LD_PRELOAD", settings.LdPreload);

        foreach (var (key, value) in ParseExtraEnvironment(settings.ExtraEnvironment))
        {
            changes[key] = value;
        }

        return changes;
    }

    private static bool UsesPackagedRuntime(string executablePath)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(executablePath));
        return !string.IsNullOrWhiteSpace(directory) &&
            File.Exists(Path.Combine(directory, "bin", "quakespasm-openvr.bin"));
    }

    private string BuildLinuxVrLibraryPath(string gameDirectory, string executablePath)
    {
        var architecture = getProcessArchitecture();
        var existingLdPath = getLdLibraryPath();
        var parts = new List<string>();

        if (architecture == Architecture.Arm64)
        {
            // Steam Frame's SteamVR runtime is native ARM64 under /opt/steamvr.
            // Put a native runtime ahead of the engine so libopenvr_api resolves
            // its matching vrclient, never the incompatible linux64 one.
            var steamVrPath = getSteamVrPathCandidates(architecture).FirstOrDefault(path =>
                directoryExists(path) &&
                File.Exists(Path.Combine(path, "libopenvr_api.so")) &&
                File.Exists(Path.Combine(path, "vrclient.so")));
            if (!string.IsNullOrWhiteSpace(steamVrPath))
            {
                parts.Add(steamVrPath);
            }

            var engineDirectory = Path.GetDirectoryName(Path.GetFullPath(executablePath));
            parts.Add(string.IsNullOrWhiteSpace(engineDirectory) ? gameDirectory : engineDirectory);
        }
        else
        {
            // Preserve the established x86 Linux ordering.
            parts.Add(gameDirectory);
            var steamVrPath = getSteamVrPathCandidates(architecture).FirstOrDefault(directoryExists);
            if (!string.IsNullOrWhiteSpace(steamVrPath))
            {
                parts.Add(steamVrPath);
            }
        }

        if (!string.IsNullOrWhiteSpace(existingLdPath))
        {
            parts.Add(existingLdPath);
        }

        return string.Join(':', parts);
    }

    private static IEnumerable<string> GetDefaultSteamVrPathCandidates(Architecture architecture)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var platformDirectory = architecture == Architecture.Arm64 ? "linuxarm64" : "linux64";

        if (architecture == Architecture.Arm64)
        {
            yield return Path.Combine("/opt", "steamvr", "bin", platformDirectory);
        }

        yield return Path.Combine(home, ".steam", "steam", "steamapps", "common", "SteamVR", "bin", platformDirectory);
        yield return Path.Combine(home, ".local", "share", "Steam", "steamapps", "common", "SteamVR", "bin", platformDirectory);
    }

    private static IEnumerable<(string Key, string Value)> ParseExtraEnvironment(string text)
    {
        foreach (var rawLine in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var equals = line.IndexOf('=');
            if (equals <= 0)
            {
                continue;
            }

            yield return (line[..equals].Trim(), line[(equals + 1)..].Trim());
        }
    }

    private static void AddPairIfValue(List<string> arguments, string key, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        arguments.Add(key);
        arguments.Add(value.Trim());
    }

    private static string GetStartMapOrDefault(LauncherSettings settings)
    {
        return string.IsNullOrWhiteSpace(settings.StartMap) ? "start" : settings.StartMap.Trim();
    }

    private static void AddEnvironmentIfValue(Dictionary<string, string?> changes, string key, string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            changes[key] = value.Trim();
        }
    }
}
