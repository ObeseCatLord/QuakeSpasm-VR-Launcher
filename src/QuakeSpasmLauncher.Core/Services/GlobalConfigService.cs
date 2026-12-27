using System.Text;
using QuakeSpasmLauncher.Core.Models;

namespace QuakeSpasmLauncher.Core.Services;

public sealed record GlobalConfigSyncResult(string GlobalConfigPath, string? SourceConfigPath, bool Updated, string? PlayerName);

public sealed class GlobalConfigService
{
    public const string FileName = "quake.cfg";
    private const string ModConfigFileName = "config.cfg";
    // The engine fills its own XR controller defaults; the launcher adds none.
    private static readonly (string Key, string Binding)[] DefaultBindings = [];

    // Binds earlier launchers added. Removed when still exactly as added: the
    // 180-degree turn is not wanted by default, and stick-up opening the wheel
    // belongs to Index controllers only (the engine handles that itself).
    private static readonly (string Key, string Binding)[] RetiredDefaultBindings =
    [
        ("VR_RIGHT_STICK_UP", "+vr_weaponmenu"),
        ("VR_RIGHT_STICK_DOWN", "vr_turn180")
    ];

    private static readonly HashSet<string> LauncherOwnedCvars = new(StringComparer.OrdinalIgnoreCase)
    {
        "cl_startdemos",
        "joy_enable"
    };

    private static readonly (string Name, string Value)[] ForcedGlobalCvars =
    [
        ("r_oldwater", "0")
    ];

    public static string GetDefaultConfigPath()
    {
        return Path.Combine(AppContext.BaseDirectory, FileName);
    }

    public static string GetConfigPath(string configuredPath)
    {
        return string.IsNullOrWhiteSpace(configuredPath) ? GetDefaultConfigPath() : Path.GetFullPath(configuredPath);
    }

    public string EnsureConfig(string configuredPath = "")
    {
        return EnsureConfig(new LauncherSettings(), configuredPath);
    }

    public string EnsureConfig(LauncherSettings settings, string configuredPath = "")
    {
        var path = GetConfigPath(configuredPath);
        var profile = File.Exists(path)
            ? QuakeConfigProfile.Parse(File.ReadAllLines(path))
            : new QuakeConfigProfile();

        if (!profile.IsEmpty)
        {
            // The engine keeps this file current (-writepostcfg). A mod's own
            // config.cfg, however new, must not replace these settings.
            ApplyLauncherDefaults(profile, settings, forcePlayerName: !string.IsNullOrWhiteSpace(settings.PlayerName));
            if (!string.IsNullOrWhiteSpace(settings.PlayerName))
            {
                profile.ForceCvar("_cl_name", settings.PlayerName.Trim());
            }

            WriteProfileIfChanged(path, profile);
            return path;
        }

        var seedConfig = FindNewestModConfig(settings.GameDirectory);
        if (seedConfig is not null)
        {
            profile = ReadProfile(seedConfig);
        }

        ApplyLauncherDefaults(profile, settings, forcePlayerName: !string.IsNullOrWhiteSpace(settings.PlayerName));
        WriteProfileIfChanged(path, profile);
        return path;
    }

    public GlobalConfigSyncResult SyncFromModConfig(LauncherSettings settings, string configuredPath = "")
    {
        var path = GetConfigPath(configuredPath);
        var sourceConfig = GetModConfigPath(settings);
        var sourceExists = sourceConfig is not null && File.Exists(sourceConfig);
        var profile = File.Exists(path)
            ? QuakeConfigProfile.Parse(File.ReadAllLines(path))
            : new QuakeConfigProfile();

        if (sourceExists)
        {
            var sourceProfile = ReadProfile(sourceConfig!);
            if (!sourceProfile.IsEmpty)
            {
                profile.MergeFrom(sourceProfile);
                ApplyLauncherDefaults(profile, settings, forcePlayerName: false);
                var updated = WriteProfileIfChanged(path, profile);
                profile.TryGetCvar("_cl_name", out var sourcePlayerName);
                return new GlobalConfigSyncResult(path, sourceConfig, updated, sourcePlayerName);
            }
        }

        if (profile.IsEmpty)
        {
            ApplyLauncherDefaults(profile, settings, forcePlayerName: false);
            var updated = WriteProfileIfChanged(path, profile);
            profile.TryGetCvar("_cl_name", out var emptyProfilePlayerName);
            return new GlobalConfigSyncResult(path, null, updated, emptyProfilePlayerName);
        }

        var forcedCvarsUpdated = ApplyForcedGlobalCvars(profile, settings);
        if (forcedCvarsUpdated)
        {
            WriteProfileIfChanged(path, profile);
        }

        profile.TryGetCvar("_cl_name", out var existingPlayerName);
        return new GlobalConfigSyncResult(path, null, forcedCvarsUpdated, existingPlayerName);
    }

    public static string BuildDefaultConfig()
    {
        return BuildConfig(new LauncherSettings());
    }

    public static string BuildConfig(LauncherSettings settings)
    {
        var profile = new QuakeConfigProfile();
        ApplyLauncherDefaults(profile, settings, forcePlayerName: !string.IsNullOrWhiteSpace(settings.PlayerName));
        return BuildConfig(profile);
    }

    private static string BuildConfig(QuakeConfigProfile profile)
    {
        var builder = new StringBuilder();
        builder.AppendLine("// Generated by QuakeSpasm Launcher.");
        builder.AppendLine("// Loaded with the engine -postcfg flag after normal game/mod configs.");
        builder.AppendLine("// This file is the cross-mod profile for bindings and archived user settings.");
        builder.AppendLine("// The engine writes changes here on shutdown and before in-process mod switches.");
        builder.AppendLine();

        if (profile.HasUnbindAll && profile.Binds.Count > 0)
        {
            builder.AppendLine("unbindall");
        }

        if (profile.Binds.Count > 0)
        {
            builder.AppendLine("// Bindings.");
            foreach (var (key, binding) in profile.Binds)
            {
                builder.AppendLine(QuakeCommand("bind", key, binding));
            }

            builder.AppendLine();
        }

        if (profile.Cvars.Count > 0)
        {
            builder.AppendLine("// Archived cvars.");
            foreach (var (name, value) in profile.Cvars)
            {
                builder.AppendLine(QuakeCommand(name, value));
            }

            builder.AppendLine();
        }

        var wroteIdentityCommand = false;
        if (profile.TryGetCvar("_cl_name", out var playerName) && !string.IsNullOrWhiteSpace(playerName))
        {
            builder.AppendLine("// Multiplayer identity commands are repeated so late -postcfg execution updates active connections.");
            builder.AppendLine(QuakeCommand("name", playerName));
            wroteIdentityCommand = true;
        }

        if (profile.TryGetCvar("_cl_color", out var colorText) && TryParseColor(colorText, out var top, out var bottom))
        {
            if (!wroteIdentityCommand)
            {
                builder.AppendLine("// Multiplayer identity commands are repeated so late -postcfg execution updates active connections.");
            }

            builder.AppendLine(CommandLine.Join(["color", top.ToString(), bottom.ToString()]));
            wroteIdentityCommand = true;
        }

        if (wroteIdentityCommand)
        {
            builder.AppendLine();
        }

        if (profile.ExtraCommands.Count > 0)
        {
            builder.AppendLine("// Extra persistent state commands.");
            foreach (var command in profile.ExtraCommands)
            {
                builder.AppendLine(command);
            }
        }

        return builder.ToString();
    }

    private static string QuakeCommand(string command, params string[] arguments)
    {
        return command + " " + string.Join(" ", arguments.Select(QuoteQuakeString));
    }

    private static string QuoteQuakeString(string value)
    {
        return "\"" + value.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }

    private static void ApplyLauncherDefaults(QuakeConfigProfile profile, LauncherSettings settings, bool forcePlayerName)
    {
        foreach (var cvar in LauncherOwnedCvars)
        {
            profile.RemoveCvar(cvar);
        }

        foreach (var (key, binding) in RetiredDefaultBindings)
        {
            profile.RemoveBindIf(key, binding);
        }

        foreach (var (key, binding) in DefaultBindings)
        {
            if (!profile.HasBind(key))
            {
                profile.SetBind(key, binding);
            }
        }

        if (forcePlayerName && !string.IsNullOrWhiteSpace(settings.PlayerName))
        {
            profile.SetCvar("_cl_name", settings.PlayerName.Trim());
        }

        ApplyForcedGlobalCvars(profile, settings);
    }

    private static bool ApplyForcedGlobalCvars(QuakeConfigProfile profile, LauncherSettings settings)
    {
        var changed = false;
        foreach (var (name, value) in ForcedGlobalCvars)
        {
            changed |= profile.ForceCvar(name, value);
        }

        changed |= profile.ForceCvar("r_enhancedmodels", settings.EnhancedModels ? "1" : "0");

        return changed;
    }

    private static bool IsLegacyMinimalProfile(QuakeConfigProfile profile)
    {
        if (profile.HasUnbindAll || profile.ExtraCommands.Count > 0)
        {
            return false;
        }

        foreach (var (key, binding) in profile.Binds)
        {
            if (!DefaultBindings.Any(defaultBinding =>
                    defaultBinding.Key.Equals(key, StringComparison.OrdinalIgnoreCase) &&
                    defaultBinding.Binding.Equals(binding, StringComparison.Ordinal)))
            {
                return false;
            }
        }

        return profile.Cvars.All(cvar => cvar.Name.Equals("_cl_name", StringComparison.OrdinalIgnoreCase));
    }

    private static QuakeConfigProfile ReadProfile(string path)
    {
        return QuakeConfigProfile.Parse(File.ReadAllLines(path));
    }

    private static bool WriteProfileIfChanged(string path, QuakeConfigProfile profile)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var content = BuildConfig(profile);
        if (File.Exists(path) && string.Equals(File.ReadAllText(path), content, StringComparison.Ordinal))
        {
            return false;
        }

        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return true;
    }

    private static string? GetModConfigPath(LauncherSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.GameDirectory))
        {
            return null;
        }

        var modName = string.IsNullOrWhiteSpace(settings.ModName) ? "id1" : settings.ModName.Trim();
        return Path.Combine(DiscoveryService.GetModDirectory(Path.GetFullPath(settings.GameDirectory), modName), ModConfigFileName);
    }

    private static string? FindNewestModConfig(string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
        {
            return null;
        }

        var candidates = new List<string>();
        var baseConfig = Path.Combine(gameDirectory, ModConfigFileName);
        if (File.Exists(baseConfig))
        {
            candidates.Add(baseConfig);
        }

        var directories = Directory.EnumerateDirectories(gameDirectory);
        var modsDirectory = Path.Combine(gameDirectory, DiscoveryService.ModsFolderName);
        if (Directory.Exists(modsDirectory))
        {
            directories = directories.Concat(Directory.EnumerateDirectories(modsDirectory));
        }

        foreach (var directory in directories)
        {
            var config = Path.Combine(directory, ModConfigFileName);
            if (File.Exists(config))
            {
                candidates.Add(config);
            }
        }

        return candidates
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }

    private static bool TryParseColor(string value, out int top, out int bottom)
    {
        top = 0;
        bottom = 0;
        if (!int.TryParse(value, out var color))
        {
            return false;
        }

        top = Math.Clamp((color >> 4) & 0x0f, 0, 13);
        bottom = Math.Clamp(color & 0x0f, 0, 13);
        return true;
    }

    private sealed class QuakeConfigProfile
    {
        private readonly Dictionary<string, string> _binds = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _cvars = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _bindOrder = [];
        private readonly List<string> _cvarOrder = [];

        public bool HasUnbindAll { get; private set; }
        public bool IsEmpty => !HasUnbindAll && _binds.Count == 0 && _cvars.Count == 0 && ExtraCommands.Count == 0;
        public IReadOnlyList<(string Key, string Binding)> Binds => _bindOrder
            .Where(_binds.ContainsKey)
            .Select(key => (key, _binds[key]))
            .ToArray();

        public IReadOnlyList<(string Name, string Value)> Cvars => _cvarOrder
            .Where(_cvars.ContainsKey)
            .Select(name => (name, _cvars[name]))
            .ToArray();

        public List<string> ExtraCommands { get; } = [];

        public static QuakeConfigProfile Parse(IEnumerable<string> lines)
        {
            var profile = new QuakeConfigProfile();
            foreach (var rawLine in lines)
            {
                profile.ParseLine(rawLine);
            }

            return profile;
        }

        public bool HasBind(string key)
        {
            return _binds.ContainsKey(key);
        }

        public void RemoveBindIf(string key, string binding)
        {
            if (_binds.TryGetValue(key, out var current) && string.Equals(current, binding, StringComparison.Ordinal))
            {
                _binds.Remove(key);
                _bindOrder.RemoveAll(existing => existing.Equals(key, StringComparison.OrdinalIgnoreCase));
            }
        }

        public void SetBind(string key, string binding)
        {
            if (!_binds.ContainsKey(key))
            {
                _bindOrder.Add(key);
            }

            _binds[key] = binding;
        }

        public void SetCvar(string name, string value)
        {
            if (LauncherOwnedCvars.Contains(name) || name.StartsWith("vid_", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (!_cvars.ContainsKey(name))
            {
                _cvarOrder.Add(name);
            }

            _cvars[name] = value;
        }

        public bool ForceCvar(string name, string value)
        {
            if (_cvars.TryGetValue(name, out var existingValue) && string.Equals(existingValue, value, StringComparison.Ordinal))
            {
                return false;
            }

            if (!_cvars.ContainsKey(name))
            {
                _cvarOrder.Add(name);
            }

            _cvars[name] = value;
            return true;
        }

        public void RemoveCvar(string name)
        {
            _cvars.Remove(name);
        }

        public bool TryGetCvar(string name, out string value)
        {
            return _cvars.TryGetValue(name, out value!);
        }

        public void MergeFrom(QuakeConfigProfile source)
        {
            // Quake writes a complete binding snapshot on exit, so replacing
            // this set also carries unbound keys into the global profile.
            _binds.Clear();
            _bindOrder.Clear();
            HasUnbindAll = source.HasUnbindAll || source.Binds.Count > 0;
            foreach (var (key, binding) in source.Binds)
            {
                SetBind(key, binding);
            }

            foreach (var (name, value) in source.Cvars)
            {
                SetCvar(name, value);
            }

            // These commands represent the current persisted engine state.
            ExtraCommands.Clear();
            foreach (var command in source.ExtraCommands)
            {
                AddExtraCommand(command);
            }
        }

        private void ParseLine(string rawLine)
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal))
            {
                return;
            }

            var tokens = SplitQuakeConfigLine(line);
            if (tokens.Count == 0)
            {
                return;
            }

            var command = tokens[0];
            if (command.Equals("unbindall", StringComparison.OrdinalIgnoreCase))
            {
                HasUnbindAll = true;
                return;
            }

            if (command.Equals("bind", StringComparison.OrdinalIgnoreCase) && tokens.Count >= 3)
            {
                SetBind(tokens[1], string.Join(' ', tokens.Skip(2)));
                return;
            }

            if (command.Equals("vid_restart", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (command.Equals("name", StringComparison.OrdinalIgnoreCase) && tokens.Count >= 2)
            {
                SetCvar("_cl_name", tokens[1]);
                return;
            }

            if (command.Equals("color", StringComparison.OrdinalIgnoreCase) && tokens.Count >= 2)
            {
                SetCvar("_cl_color", BuildColorValue(tokens));
                return;
            }

            // Cvars a mod or the player created: the command recreates them.
            if (IsPersistentStateCommand(command) ||
                (tokens.Count >= 3 && (command.Equals("seta", StringComparison.OrdinalIgnoreCase) ||
                                       command.Equals("set", StringComparison.OrdinalIgnoreCase))))
            {
                AddExtraCommand(CommandLine.Join(tokens));
                return;
            }

            if (tokens.Count >= 2 && IsLikelyCvar(command))
            {
                SetCvar(command, string.Join(' ', tokens.Skip(1)));
            }
        }

        private void AddExtraCommand(string command)
        {
            if (!ExtraCommands.Contains(command, StringComparer.OrdinalIgnoreCase))
            {
                ExtraCommands.Add(command);
            }
        }

        private static string BuildColorValue(IReadOnlyList<string> tokens)
        {
            var top = ParseColorPart(tokens[1]);
            var bottom = tokens.Count >= 3 ? ParseColorPart(tokens[2]) : top;
            return (top * 16 + bottom).ToString();
        }

        private static int ParseColorPart(string value)
        {
            return int.TryParse(value, out var parsed) ? Math.Clamp(parsed & 0x0f, 0, 13) : 0;
        }

        private static bool IsPersistentStateCommand(string command)
        {
            return command.Equals("+mlook", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsLikelyCvar(string name)
        {
            if (name.Length == 0 || name[0] is '+' or '-')
            {
                return false;
            }

            return name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.');
        }

        private static IReadOnlyList<string> SplitQuakeConfigLine(string line)
        {
            var tokens = new List<string>();
            var token = new StringBuilder();
            var inQuotes = false;

            foreach (var c in line)
            {
                if (c == '"')
                {
                    inQuotes = !inQuotes;
                    continue;
                }

                if (!inQuotes && char.IsWhiteSpace(c))
                {
                    if (token.Length > 0)
                    {
                        tokens.Add(token.ToString());
                        token.Clear();
                    }

                    continue;
                }

                token.Append(c);
            }

            if (token.Length > 0)
            {
                tokens.Add(token.ToString());
            }

            return tokens;
        }
    }
}
