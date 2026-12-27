using System.Runtime.InteropServices;
using QuakeSpasmLauncher.Core.Models;

namespace QuakeSpasmLauncher.Core.Services;

public sealed class DiscoveryService
{
    public const string ModsFolderName = "mods";

    private static readonly string[] EngineNames =
    [
        "quakespasm-openvr",
        "quakespasm-openvr.bin",
        "quakespasm-openvr.exe",
        "quakespasm.exe",
        "quakespasm"
    ];

    private static readonly HashSet<string> KnownModFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "id1",
        "hipnotic",
        "rogue",
        "dopa",
        "alk",
        "mg1",
        "ad",
        "enyo",
        "honey",
        "ravenkeep",
        "tombofthunder",
        "udob",
        "vr"
    };

    /// <summary>
    /// Finds engines compatible with the current host.  On Linux ARM64 an
    /// explicitly packaged linux-arm64 engine is preferred, and known x86 ELF
    /// payloads (including wrappers whose .bin target is x86) are omitted.
    /// </summary>
    public IReadOnlyList<EngineOption> FindEngines(
        string gameDirectory,
        Architecture? processArchitecture = null,
        bool? isLinux = null)
    {
        if (!Directory.Exists(gameDirectory))
        {
            return [];
        }

        var hostArchitecture = processArchitecture ?? RuntimeInformation.ProcessArchitecture;
        var runningOnLinux = isLinux ?? OperatingSystem.IsLinux();
        var directories = GetEngineDirectories(gameDirectory, hostArchitecture, runningOnLinux);

        return directories
            .SelectMany(directory => EngineNames.Select(name => Path.Combine(directory, name)))
            .Where(File.Exists)
            .Where(path => IsCompatibleWithHost(path, hostArchitecture, runningOnLinux))
            .Select(path => new EngineOption(
                Path.GetFileName(path),
                path,
                Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase),
                Path.GetFileName(path).Contains("openvr", StringComparison.OrdinalIgnoreCase)))
            .DistinctBy(engine => engine.Path, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(engine => IsPreferredArm64Path(engine.Path, gameDirectory, hostArchitecture, runningOnLinux))
            .ThenByDescending(engine => engine.LooksVrCapable)
            .ThenBy(engine => Array.IndexOf(EngineNames, Path.GetFileName(engine.Path)))
            .ThenBy(engine => engine.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<GameMod> FindMods(string gameDirectory)
    {
        if (!Directory.Exists(gameDirectory))
        {
            return [];
        }

        // The engine finds a mod beside id1 or in the mods folder by the same
        // name; one entry stands for both.
        var mods = new List<GameMod>();
        AddMods(gameDirectory, mods, inModsFolder: false);
        var modsDirectory = Path.Combine(gameDirectory, ModsFolderName);
        if (Directory.Exists(modsDirectory))
        {
            try
            {
                AddMods(modsDirectory, mods, inModsFolder: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // An unreadable mods folder must not hide the other games.
            }
        }

        return mods
            .OrderByDescending(mod => mod.IsVanilla)
            .ThenBy(mod => mod.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// The folder of a mod: beside id1 when it exists there, otherwise in the
    /// mods folder. A mod found in neither is expected beside id1.
    /// </summary>
    public static string GetModDirectory(string gameDirectory, string modName)
    {
        var direct = Path.Combine(gameDirectory, modName);
        var inMods = Path.Combine(gameDirectory, ModsFolderName, modName);
        return !modName.Equals("id1", StringComparison.OrdinalIgnoreCase) && !Directory.Exists(direct) && Directory.Exists(inMods)
            ? inMods
            : direct;
    }

    private static void AddMods(string parent, List<GameMod> mods, bool inModsFolder)
    {
        foreach (var directory in Directory.EnumerateDirectories(parent))
        {
            var info = new DirectoryInfo(directory);
            if (info.Name.StartsWith(".", StringComparison.Ordinal) || info.Name.Equals("quakespasm-launcher", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (inModsFolder && (info.Name.Equals("id1", StringComparison.OrdinalIgnoreCase) ||
                mods.Any(mod => mod.Name.Equals(info.Name, StringComparison.OrdinalIgnoreCase))))
            {
                continue;
            }

            var isLink = !string.IsNullOrWhiteSpace(info.LinkTarget);
            if (!isLink && !KnownModFolders.Contains(info.Name) && !LooksLikeModDirectory(info.FullName))
            {
                continue;
            }

            mods.Add(new GameMod(info.Name, info.FullName, info.Name.Equals("id1", StringComparison.OrdinalIgnoreCase), isLink));
        }
    }

    private static IEnumerable<string> GetEngineDirectories(string gameDirectory, Architecture hostArchitecture, bool runningOnLinux)
    {
        if (runningOnLinux && hostArchitecture == Architecture.Arm64)
        {
            yield return Path.Combine(gameDirectory, "linux-arm64");
        }

        yield return gameDirectory;
    }

    private static bool IsPreferredArm64Path(string path, string gameDirectory, Architecture hostArchitecture, bool runningOnLinux)
    {
        if (!runningOnLinux || hostArchitecture != Architecture.Arm64)
        {
            return false;
        }

        var armDirectory = Path.GetFullPath(Path.Combine(gameDirectory, "linux-arm64")) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(armDirectory, StringComparison.Ordinal);
    }

    private static bool IsCompatibleWithHost(string path, Architecture hostArchitecture, bool runningOnLinux)
    {
        if (!runningOnLinux || hostArchitecture != Architecture.Arm64)
        {
            return true;
        }

        if (Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var architecture = TryReadElfArchitecture(path);
        if (architecture is not null)
        {
            return architecture == Architecture.Arm64;
        }

        // The distributed Linux launcher is a shell wrapper around the native
        // .bin payload.  Do not offer an otherwise architecture-neutral script
        // if its payload is known to be an x86-64 executable.
        if (Path.GetFileName(path).Equals("quakespasm-openvr", StringComparison.OrdinalIgnoreCase))
        {
            var payloadArchitecture = TryReadElfArchitecture(path + ".bin");
            return payloadArchitecture is null || payloadArchitecture == Architecture.Arm64;
        }

        // Keep third-party scripts and non-ELF native loaders visible: their
        // architecture cannot be established safely from the file header.
        return true;
    }

    private static Architecture? TryReadElfArchitecture(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[20];
            if (stream.Read(header) != header.Length ||
                header[0] != 0x7f || header[1] != (byte)'E' || header[2] != (byte)'L' || header[3] != (byte)'F')
            {
                return null;
            }

            var littleEndian = header[5] == 1;
            var bigEndian = header[5] == 2;
            if (!littleEndian && !bigEndian)
            {
                return null;
            }

            var machine = littleEndian
                ? header[18] | (header[19] << 8)
                : (header[18] << 8) | header[19];
            return machine switch
            {
                183 => Architecture.Arm64,
                62 => Architecture.X64,
                40 => Architecture.Arm,
                3 => Architecture.X86,
                _ => null
            };
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    // Mods made on Windows often ship PAK0.PAK, PROGS.DAT or MAPS/; the engine
    // accepts any case, so discovery must too on case-sensitive file systems.
    private static readonly EnumerationOptions AnyCase = new()
    {
        MatchCasing = MatchCasing.CaseInsensitive,
        RecurseSubdirectories = false,
        IgnoreInaccessible = true
    };

    private static bool LooksLikeModDirectory(string directory)
    {
        try
        {
            if (Directory.EnumerateFiles(directory, "*.pak", AnyCase).Any() ||
                Directory.EnumerateFiles(directory, "*.pk3", AnyCase).Any() ||
                Directory.EnumerateFiles(directory, "progs.dat", AnyCase).Any())
            {
                return true;
            }

            return Directory.EnumerateDirectories(directory, "maps", AnyCase)
                .Any(maps => Directory.EnumerateFiles(maps, "*.bsp", AnyCase).Any());
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
