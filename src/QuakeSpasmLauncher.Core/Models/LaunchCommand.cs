namespace QuakeSpasmLauncher.Core.Models;

using QuakeSpasmLauncher.Core.Services;

public sealed class LaunchCommand
{
    public string ExecutablePath { get; init; } = "";
    public string WorkingDirectory { get; init; } = "";
    public List<string> Arguments { get; init; } = [];
    public Dictionary<string, string?> EnvironmentChanges { get; init; } = [];

    public string GetDisplayCommand()
    {
        var executable = ExecutablePath;
        if (!string.IsNullOrWhiteSpace(WorkingDirectory))
        {
            var fullWorkingDirectory = Path.GetFullPath(WorkingDirectory);
            var fullExecutable = Path.GetFullPath(ExecutablePath);
            if (string.Equals(Path.GetDirectoryName(fullExecutable), fullWorkingDirectory, StringComparison.Ordinal))
            {
                executable = "." + Path.DirectorySeparatorChar + Path.GetFileName(fullExecutable);
            }
        }

        return CommandLine.Join([executable, .. Arguments]);
    }
}
