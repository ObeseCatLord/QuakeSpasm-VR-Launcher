using System.Diagnostics;

namespace QuakeSpasmLauncher.Core.Services;

public sealed record UpdateHelperStartOptions(string TargetDirectory, string BaseUrl, string LogPath = "");

public sealed record UpdateHelperStartResult(bool Started, string Message, int? ProcessId = null);

public sealed class UpdateHelperService
{
    public UpdateHelperStartResult StartFromTemporaryCopy(UpdateHelperStartOptions options)
    {
        var appDirectory = Path.GetFullPath(AppContext.BaseDirectory);
        var helperPath = FindHelperExecutable(appDirectory);
        if (helperPath is null)
        {
            return new UpdateHelperStartResult(false, "Update helper executable was not found beside the launcher.");
        }

        string? tempDirectory = null;
        try
        {
            tempDirectory = Path.Combine(Path.GetTempPath(), "quakespasm-launcher-update-" + Guid.NewGuid().ToString("N"));
            var tempHelperPath = CopyHelperPayload(appDirectory, helperPath, tempDirectory);
            EnsureExecutableBit(tempHelperPath);

            var restartPath = FindRestartExecutable(appDirectory) ?? Environment.ProcessPath ?? "";
            var helperArguments = new List<string>
            {
                "--target-dir",
                Path.GetFullPath(options.TargetDirectory),
                "--base-url",
                options.BaseUrl,
                "--wait-pid",
                Environment.ProcessId.ToString(),
                "--restart",
                restartPath
            };

            if (!string.IsNullOrWhiteSpace(options.LogPath))
            {
                helperArguments.Add("--log");
                helperArguments.Add(Path.GetFullPath(options.LogPath));
            }

            helperArguments.Add("--cleanup-dir");
            helperArguments.Add(tempDirectory);

            var startInfo = CreateDetachedStartInfo(tempHelperPath, helperArguments, tempDirectory);

            var process = Process.Start(startInfo);
            if (process is null)
            {
                TryDeleteDirectory(tempDirectory);
                return new UpdateHelperStartResult(false, "Update helper process could not be started.");
            }

            return new UpdateHelperStartResult(true, "Update helper started.", process.Id);
        }
        catch (Exception ex)
        {
            if (tempDirectory is not null)
            {
                TryDeleteDirectory(tempDirectory);
            }

            return new UpdateHelperStartResult(false, "Update helper could not be started: " + ex.Message);
        }
    }

    public static string GetLogPath(string targetDirectory) =>
        Path.Combine(targetDirectory, ".quakespasmvr-updater", "update-helper.log");

    // The error of the most recent helper run in the log, or "" if it succeeded.
    public static string ReadLastError(string targetDirectory)
    {
        if (string.IsNullOrWhiteSpace(targetDirectory) || !File.Exists(GetLogPath(targetDirectory)))
        {
            return "";
        }

        const string marker = "] ERROR: ";
        var error = "";
        // The helper may still hold the log open while it restarts this program.
        using var stream = new FileStream(GetLogPath(targetDirectory), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            if (line.EndsWith("QuakeSpasmLauncher.UpdateHelper started.", StringComparison.Ordinal))
            {
                error = "";
            }
            else if (error.Length == 0 && line.IndexOf(marker, StringComparison.Ordinal) is var index and >= 0)
            {
                error = line[(index + marker.Length)..];
            }
        }

        return error;
    }

    public static string? FindHelperExecutable(string appDirectory)
    {
        var fileName = OperatingSystem.IsWindows() ? "QuakeSpasmLauncher.UpdateHelper.exe" : "QuakeSpasmLauncher.UpdateHelper";
        var candidate = Path.Combine(appDirectory, fileName);
        if (File.Exists(candidate))
        {
            return candidate;
        }

        return null;
    }

    public static string? FindRestartExecutable(string appDirectory)
    {
        var fileName = OperatingSystem.IsWindows() ? "QuakeSpasmLauncher.exe" : "QuakeSpasmLauncher";
        var candidate = Path.Combine(appDirectory, fileName);
        if (File.Exists(candidate))
        {
            return candidate;
        }

        return Environment.ProcessPath;
    }

    private static void CopyDirectory(string sourceDirectory, string destinationDirectory)
    {
        Directory.CreateDirectory(destinationDirectory);

        foreach (var directory in Directory.EnumerateDirectories(sourceDirectory, "*", SearchOption.AllDirectories))
        {
            var relativePath = Path.GetRelativePath(sourceDirectory, directory);
            Directory.CreateDirectory(Path.Combine(destinationDirectory, relativePath));
        }

        foreach (var file in Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.AllDirectories))
        {
            var relativePath = Path.GetRelativePath(sourceDirectory, file);
            var destination = Path.Combine(destinationDirectory, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(destination) ?? destinationDirectory);
            File.Copy(file, destination, overwrite: true);
        }
    }

    private static string CopyHelperPayload(string appDirectory, string helperPath, string tempDirectory)
    {
        if (HasLooseHelperDependencies(helperPath))
        {
            CopyDirectory(appDirectory, tempDirectory);
            return Path.Combine(tempDirectory, Path.GetRelativePath(appDirectory, helperPath));
        }

        Directory.CreateDirectory(tempDirectory);
        var tempHelperPath = Path.Combine(tempDirectory, Path.GetFileName(helperPath));
        File.Copy(helperPath, tempHelperPath, overwrite: true);
        return tempHelperPath;
    }

    private static bool HasLooseHelperDependencies(string helperPath)
    {
        var helperDirectory = Path.GetDirectoryName(helperPath) ?? AppContext.BaseDirectory;
        var helperFileName = Path.GetFileName(helperPath);
        var helperStem = helperFileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? helperFileName[..^4]
            : helperFileName;

        return File.Exists(Path.Combine(helperDirectory, helperStem + ".dll")) ||
            File.Exists(Path.Combine(helperDirectory, helperStem + ".deps.json")) ||
            File.Exists(Path.Combine(helperDirectory, helperStem + ".runtimeconfig.json"));
    }

    private static void EnsureExecutableBit(string path)
    {
        if (OperatingSystem.IsWindows() || !File.Exists(path))
        {
            return;
        }

        var mode = File.GetUnixFileMode(path);
        File.SetUnixFileMode(path, mode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
    }

    private static ProcessStartInfo CreateDetachedStartInfo(string helperPath, IReadOnlyList<string> helperArguments, string workingDirectory)
    {
        var setsid = OperatingSystem.IsWindows() ? null : FindExecutableOnPath("setsid");
        var startInfo = new ProcessStartInfo
        {
            FileName = setsid ?? helperPath,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        if (setsid is not null)
        {
            startInfo.ArgumentList.Add(helperPath);
        }

        foreach (var argument in helperArguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    private static string? FindExecutableOnPath(string fileName)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory, fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
        }
    }
}
