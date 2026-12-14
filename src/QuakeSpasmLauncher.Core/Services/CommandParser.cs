using QuakeSpasmLauncher.Core.Models;

namespace QuakeSpasmLauncher.Core.Services;

public sealed class CommandParser
{
    public LauncherSettings ApplyCommandText(
        string commandText,
        LauncherSettings current,
        IReadOnlyList<EngineOption> engines,
        IReadOnlyList<GameMod> mods)
    {
        var tokens = CommandLine.Split(commandText);
        if (tokens.Count == 0)
        {
            return current.Clone();
        }

        var parsed = current.Clone();
        parsed.EnableVr = false;
        parsed.ModName = "id1";
        parsed.LaunchMode = LaunchMode.Singleplayer;
        parsed.PlayerName = "";
        parsed.StartMap = "";
        parsed.UseGlobalConfig = false;
        parsed.GlobalConfigPath = "";
        parsed.HostIp = "";
        parsed.MaxPacketSize = "";
        parsed.CustomArguments = "";
        parsed.Coop = true;
        parsed.Deathmatch = false;
        parsed.Cheats = false;
        parsed.NoFriendlyFire = true;
        parsed.StartDemos = false;
        parsed.EnhancedModels = false;
        parsed.DesktopResolution = "";
        parsed.Fullscreen = false;

        var executable = tokens[0];
        var engine = MatchEngine(executable, engines);
        parsed.EnginePath = engine?.Path ?? executable;

        var custom = new List<string>();
        var width = 0;
        var height = 0;
        for (var i = 1; i < tokens.Count; i++)
        {
            var token = tokens[i];
            switch (token)
            {
                case "-vr":
                    parsed.EnableVr = true;
                    break;

                case "-novr":
                    parsed.EnableVr = false;
                    break;

                case "-game":
                    if (TryReadValue(tokens, ref i, out var game))
                    {
                        parsed.ModName = MatchModName(game, mods);
                    }
                    break;

                case "-listen":
                    parsed.LaunchMode = LaunchMode.HostListenServer;
                    if (TryReadValue(tokens, ref i, out var listenPlayers) && int.TryParse(listenPlayers, out var parsedListenPlayers))
                    {
                        parsed.MaxPlayers = Math.Max(1, parsedListenPlayers);
                    }
                    break;

                case "-dedicated":
                    parsed.LaunchMode = LaunchMode.HostDedicatedServer;
                    if (TryReadValue(tokens, ref i, out var dedicatedPlayers) && int.TryParse(dedicatedPlayers, out var parsedDedicatedPlayers))
                    {
                        parsed.MaxPlayers = Math.Max(1, parsedDedicatedPlayers);
                    }
                    break;

                case "-postcfg":
                    if (TryReadValue(tokens, ref i, out var postConfig))
                    {
                        parsed.UseGlobalConfig = true;
                        parsed.GlobalConfigPath = postConfig;
                    }
                    break;

                case "-writepostcfg":
                    break;

                case "-ip":
                    if (TryReadValue(tokens, ref i, out var ip))
                    {
                        parsed.HostIp = ip;
                    }
                    break;

                case "-maxpacketsize":
                    if (TryReadValue(tokens, ref i, out var packetSize))
                    {
                        parsed.MaxPacketSize = packetSize;
                    }
                    break;

                case "-width":
                    if (TryReadValue(tokens, ref i, out var widthValue) && int.TryParse(widthValue, out var parsedWidth))
                    {
                        width = Math.Max(1, parsedWidth);
                    }
                    break;

                case "-height":
                    if (TryReadValue(tokens, ref i, out var heightValue) && int.TryParse(heightValue, out var parsedHeight))
                    {
                        height = Math.Max(1, parsedHeight);
                    }
                    break;

                case "-window":
                case "-w":
                    parsed.Fullscreen = false;
                    break;

                case "-fullscreen":
                case "-f":
                    parsed.Fullscreen = true;
                    break;

                case "+connect":
                    parsed.LaunchMode = LaunchMode.JoinMultiplayer;
                    if (TryReadValue(tokens, ref i, out var server))
                    {
                        parsed.ServerAddress = server;
                    }
                    break;

                case "+map":
                    if (TryReadValue(tokens, ref i, out var map))
                    {
                        parsed.StartMap = map;
                    }
                    break;

                case "+coop":
                    if (TryReadValue(tokens, ref i, out var coop))
                    {
                        parsed.Coop = IsTruthy(coop);
                    }
                    break;

                case "+deathmatch":
                    if (TryReadValue(tokens, ref i, out var deathmatch))
                    {
                        parsed.Deathmatch = IsTruthy(deathmatch);
                    }
                    break;

                case "+sv_cheats":
                    if (TryReadValue(tokens, ref i, out var cheats))
                    {
                        parsed.Cheats = IsTruthy(cheats);
                    }
                    break;

                case "+sv_nofriendlyfire":
                    if (TryReadValue(tokens, ref i, out var noFriendlyFire))
                    {
                        parsed.NoFriendlyFire = IsTruthy(noFriendlyFire);
                    }
                    break;

                case "+cl_startdemos":
                    if (TryReadValue(tokens, ref i, out var startDemos))
                    {
                        parsed.StartDemos = IsTruthy(startDemos);
                    }
                    break;

                case "+r_enhancedmodels":
                    if (TryReadValue(tokens, ref i, out var enhancedModels))
                    {
                        parsed.EnhancedModels = IsTruthy(enhancedModels);
                    }
                    break;

                case "+name":
                case "+_cl_name":
                    if (TryReadValue(tokens, ref i, out var playerName))
                    {
                        parsed.PlayerName = playerName;
                    }
                    break;

                default:
                    custom.Add(token);
                    break;
            }
        }

        if (width > 0 && height > 0)
        {
            parsed.DesktopResolution = $"{width}x{height}";
        }

        parsed.CustomArguments = CommandLine.Join(custom);
        return parsed;
    }

    private static EngineOption? MatchEngine(string executable, IReadOnlyList<EngineOption> engines)
    {
        var fileName = Path.GetFileName(executable);
        return engines.FirstOrDefault(engine =>
            string.Equals(engine.Path, executable, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(engine.Name, fileName, StringComparison.OrdinalIgnoreCase));
    }

    private static string MatchModName(string modName, IReadOnlyList<GameMod> mods)
    {
        return mods.FirstOrDefault(mod => mod.Name.Equals(modName, StringComparison.OrdinalIgnoreCase))?.Name ?? modName;
    }

    private static bool TryReadValue(IReadOnlyList<string> tokens, ref int index, out string value)
    {
        if (index + 1 >= tokens.Count)
        {
            value = "";
            return false;
        }

        value = tokens[++index];
        return true;
    }

    private static bool IsTruthy(string value)
    {
        return value.Equals("true", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("on", StringComparison.OrdinalIgnoreCase) ||
            (int.TryParse(value, out var number) && number != 0);
    }
}
