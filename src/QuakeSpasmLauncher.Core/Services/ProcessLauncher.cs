using System.Diagnostics;
using QuakeSpasmLauncher.Core.Models;

namespace QuakeSpasmLauncher.Core.Services;

public sealed class ProcessLauncher
{
    public Process Start(LaunchCommand command)
    {
        if (string.IsNullOrWhiteSpace(command.ExecutablePath))
        {
            throw new InvalidOperationException("No engine executable is selected.");
        }

        if (!File.Exists(command.ExecutablePath))
        {
            throw new FileNotFoundException("Engine executable was not found.", command.ExecutablePath);
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = command.ExecutablePath,
            WorkingDirectory = command.WorkingDirectory,
            UseShellExecute = false
        };

        foreach (var argument in command.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        foreach (var (key, value) in command.EnvironmentChanges)
        {
            if (value is null)
            {
                startInfo.Environment.Remove(key);
            }
            else
            {
                startInfo.Environment[key] = value;
            }
        }

        return Process.Start(startInfo) ?? throw new InvalidOperationException("The engine process could not be started.");
    }
}
