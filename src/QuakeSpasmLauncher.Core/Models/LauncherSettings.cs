namespace QuakeSpasmLauncher.Core.Models;

public sealed class LauncherSettings
{
    /* No built-in server: players add their own addresses. */
    public const string DefaultServerAddress = "";

    public string GameDirectory { get; set; } = "";
    public string EnginePath { get; set; } = "";
    public string ModName { get; set; } = "id1";
    public LaunchMode LaunchMode { get; set; } = LaunchMode.JoinMultiplayer;
    public bool EnableVr { get; set; } = true;
    public string ServerAddress { get; set; } = DefaultServerAddress;
    public List<string> SavedServerAddresses { get; set; } = [];
    public string PlayerName { get; set; } = "";
    public string StartMap { get; set; } = "";
    public int MaxPlayers { get; set; } = 16;
    public bool Coop { get; set; } = true;
    public bool Deathmatch { get; set; }
    public bool Cheats { get; set; }
    public bool NoFriendlyFire { get; set; } = true;
    public bool StartDemos { get; set; }
    public bool EnhancedModels { get; set; }
    public string DesktopResolution { get; set; } = "";
    public bool Fullscreen { get; set; }
    public bool UseGlobalConfig { get; set; } = true;
    public string GlobalConfigPath { get; set; } = "";
    public string HostIp { get; set; } = "";
    public string MaxPacketSize { get; set; } = "";
    public string CustomArguments { get; set; } = "";
    public bool UseLinuxVrEnvironment { get; set; } = true;
    public string OpenXrRuntimeJson { get; set; } = "";
    public string VrOverride { get; set; } = "";
    public string LdPreload { get; set; } = "";
    public string Display { get; set; } = "";
    public string ExtraEnvironment { get; set; } = "";
    /* No built-in update server: updates run once a URL is set. */
    public string UpdateBaseUrl { get; set; } = "";

    public string GetPreferredServerAddress()
    {
        if (!string.IsNullOrWhiteSpace(ServerAddress))
        {
            return ServerAddress.Trim();
        }

        return SavedServerAddresses.FirstOrDefault(address => !string.IsNullOrWhiteSpace(address))?.Trim() ?? "";
    }

    public LauncherSettings Clone()
    {
        return new LauncherSettings
        {
            GameDirectory = GameDirectory,
            EnginePath = EnginePath,
            ModName = ModName,
            LaunchMode = LaunchMode,
            EnableVr = EnableVr,
            ServerAddress = ServerAddress,
            SavedServerAddresses = [.. SavedServerAddresses],
            PlayerName = PlayerName,
            StartMap = StartMap,
            MaxPlayers = MaxPlayers,
            Coop = Coop,
            Deathmatch = Deathmatch,
            Cheats = Cheats,
            NoFriendlyFire = NoFriendlyFire,
            StartDemos = StartDemos,
            EnhancedModels = EnhancedModels,
            DesktopResolution = DesktopResolution,
            Fullscreen = Fullscreen,
            UseGlobalConfig = UseGlobalConfig,
            GlobalConfigPath = GlobalConfigPath,
            HostIp = HostIp,
            MaxPacketSize = MaxPacketSize,
            CustomArguments = CustomArguments,
            UseLinuxVrEnvironment = UseLinuxVrEnvironment,
            OpenXrRuntimeJson = OpenXrRuntimeJson,
            VrOverride = VrOverride,
            LdPreload = LdPreload,
            Display = Display,
            ExtraEnvironment = ExtraEnvironment,
            UpdateBaseUrl = UpdateBaseUrl
        };
    }
}
