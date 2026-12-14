namespace QuakeSpasmLauncher.Core.Services;

public static class GameLocator
{
    public static string GetDefaultGameDirectory(string? applicationBaseDirectory = null)
    {
        var appDirectory = applicationBaseDirectory ?? AppContext.BaseDirectory;
        var parentDirectory = Directory.GetParent(Path.GetFullPath(appDirectory))?.FullName;
        var candidates = new[]
        {
            appDirectory,
            parentDirectory,
            Environment.GetEnvironmentVariable("QUAKESPASMVR_GAME_DIR"),
            Environment.CurrentDirectory
        };

        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            var fullPath = Path.GetFullPath(candidate);
            if (LooksLikeGameDirectory(fullPath))
            {
                return fullPath;
            }
        }

        return Path.GetFullPath(applicationBaseDirectory ?? Environment.CurrentDirectory);
    }

    public static bool LooksLikeGameDirectory(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return false;
        }

        return Directory.Exists(Path.Combine(directory, "id1")) ||
            File.Exists(Path.Combine(directory, "quakespasm-openvr")) ||
            File.Exists(Path.Combine(directory, "linux-arm64", "quakespasm-openvr")) ||
            File.Exists(Path.Combine(directory, "quakespasm-openvr.exe")) ||
            File.Exists(Path.Combine(directory, "quakespasm.exe"));
    }
}
