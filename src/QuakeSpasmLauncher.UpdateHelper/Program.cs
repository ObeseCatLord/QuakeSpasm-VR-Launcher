using System.Diagnostics;
using QuakeSpasmLauncher.Core.Services;

UpdateHelperArguments options;
try
{
    options = UpdateHelperArguments.Parse(args);
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine(ex.Message);
    Console.Error.WriteLine(UpdateHelperArguments.HelpText);
    return 2;
}

if (options.ShowHelp)
{
    Console.WriteLine(UpdateHelperArguments.HelpText);
    return 0;
}

if (!options.IsValid(out var validationError))
{
    Console.Error.WriteLine(validationError);
    Console.Error.WriteLine(UpdateHelperArguments.HelpText);
    return 2;
}

await using var log = UpdateHelperLog.Open(options.LogPath);
var exitCode = 0;
try
{
    log.Write("QuakeSpasmLauncher.UpdateHelper started.");
    if (options.WaitPid is > 0)
    {
        WaitForProcessExit(options.WaitPid.Value, log);
    }

    var progress = new SynchronousProgress<string>(line => log.Write(line));
    var result = await new UpdateService().RunAsync(new UpdateOptions(options.TargetDirectory, options.BaseUrl), progress);
    log.Write($"Update completed. Checked {result.Checked}, updated {result.Updated}.");
}
catch (Exception ex)
{
    log.Write("ERROR: " + ex);
    exitCode = 1;
}
finally
{
    try
    {
        RestartLauncher(options.RestartPath, log);
    }
    catch (Exception ex)
    {
        log.Write("ERROR: launcher restart failed: " + ex);
        exitCode = 1;
    }

    TryCleanup(options.CleanupDirectory, log);
}

return exitCode;

static void WaitForProcessExit(int pid, UpdateHelperLog log)
{
    try
    {
        using var process = Process.GetProcessById(pid);
        log.Write($"Waiting for launcher PID {pid} to exit.");
        if (!process.WaitForExit(TimeSpan.FromMinutes(2)))
        {
            log.Write($"Launcher PID {pid} did not exit before timeout. Continuing update attempt.");
        }
    }
    catch (ArgumentException)
    {
        log.Write($"Launcher PID {pid} is not running.");
    }
}

static void RestartLauncher(string restartPath, UpdateHelperLog log)
{
    if (string.IsNullOrWhiteSpace(restartPath))
    {
        log.Write("No restart path provided.");
        return;
    }

    if (!File.Exists(restartPath))
    {
        log.Write($"Restart path does not exist: {restartPath}");
        return;
    }

    var startInfo = new ProcessStartInfo
    {
        FileName = restartPath,
        WorkingDirectory = Path.GetDirectoryName(restartPath) ?? Environment.CurrentDirectory,
        UseShellExecute = false
    };

    var process = Process.Start(startInfo);
    log.Write(process is null
        ? $"Could not restart launcher: {restartPath}"
        : $"Restarted launcher PID {process.Id}: {restartPath}");
}

static void TryCleanup(string cleanupDirectory, UpdateHelperLog log)
{
    if (string.IsNullOrWhiteSpace(cleanupDirectory) || !Directory.Exists(cleanupDirectory))
    {
        return;
    }

    try
    {
        Directory.Delete(cleanupDirectory, recursive: true);
        log.Write($"Cleaned temporary directory: {cleanupDirectory}");
    }
    catch (Exception ex)
    {
        log.Write($"Temporary directory cleanup deferred: {cleanupDirectory} ({ex.Message})");
    }
}

internal sealed class UpdateHelperArguments
{
    public const string HelpText = """
Usage:
  QuakeSpasmLauncher.UpdateHelper --target-dir <game-dir> --base-url <url> [options]

Options:
  --wait-pid <pid>       Wait for the launcher process to exit before updating.
  --restart <path>       Restart this launcher executable after updating.
  --log <path>           Append helper progress to this log file.
  --cleanup-dir <path>   Best-effort removal of the temporary helper copy.
""";

    public string TargetDirectory { get; private init; } = "";
    public string BaseUrl { get; private init; } = "";
    public int? WaitPid { get; private init; }
    public string RestartPath { get; private init; } = "";
    public string LogPath { get; private init; } = "";
    public string CleanupDirectory { get; private init; } = "";
    public bool ShowHelp { get; private init; }

    public static UpdateHelperArguments Parse(IReadOnlyList<string> args)
    {
        var parsed = new MutableArguments();
        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "-h":
                case "--help":
                    parsed.ShowHelp = true;
                    break;

                case "--target-dir":
                    parsed.TargetDirectory = ReadValue(args, ref i, "--target-dir");
                    break;

                case "--base-url":
                    parsed.BaseUrl = ReadValue(args, ref i, "--base-url");
                    break;

                case "--wait-pid":
                    var pidValue = ReadValue(args, ref i, "--wait-pid");
                    if (!int.TryParse(pidValue, out var pid))
                    {
                        throw new ArgumentException("--wait-pid requires an integer value.");
                    }

                    parsed.WaitPid = pid;
                    break;

                case "--restart":
                    parsed.RestartPath = ReadValue(args, ref i, "--restart");
                    break;

                case "--log":
                    parsed.LogPath = ReadValue(args, ref i, "--log");
                    break;

                case "--cleanup-dir":
                    parsed.CleanupDirectory = ReadValue(args, ref i, "--cleanup-dir");
                    break;
            }
        }

        return new UpdateHelperArguments
        {
            TargetDirectory = parsed.TargetDirectory,
            BaseUrl = parsed.BaseUrl,
            WaitPid = parsed.WaitPid,
            RestartPath = parsed.RestartPath,
            LogPath = parsed.LogPath,
            CleanupDirectory = parsed.CleanupDirectory,
            ShowHelp = parsed.ShowHelp
        };
    }

    public bool IsValid(out string error)
    {
        if (ShowHelp)
        {
            error = "";
            return true;
        }

        if (string.IsNullOrWhiteSpace(TargetDirectory))
        {
            error = "--target-dir is required.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(BaseUrl))
        {
            error = "--base-url is required.";
            return false;
        }

        error = "";
        return true;
    }

    private static string ReadValue(IReadOnlyList<string> args, ref int index, string option)
    {
        if (index + 1 >= args.Count)
        {
            throw new ArgumentException($"{option} requires a value.");
        }

        return args[++index];
    }

    private sealed class MutableArguments
    {
        public string TargetDirectory { get; set; } = "";
        public string BaseUrl { get; set; } = "";
        public int? WaitPid { get; set; }
        public string RestartPath { get; set; } = "";
        public string LogPath { get; set; } = "";
        public string CleanupDirectory { get; set; } = "";
        public bool ShowHelp { get; set; }
    }
}

internal sealed class UpdateHelperLog : IAsyncDisposable
{
    private readonly StreamWriter? _writer;
    private readonly object _gate = new();

    private UpdateHelperLog(StreamWriter? writer)
    {
        _writer = writer;
    }

    public static UpdateHelperLog Open(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new UpdateHelperLog(null);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)) ?? Environment.CurrentDirectory);
        return new UpdateHelperLog(new StreamWriter(File.Open(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true });
    }

    public void Write(string message)
    {
        var line = $"[{DateTimeOffset.Now:O}] {message}";
        lock (_gate)
        {
            try
            {
                Console.WriteLine(line);
            }
            catch (IOException)
            {
            }
            catch (ObjectDisposedException)
            {
            }

            _writer?.WriteLine(line);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_writer is not null)
        {
            await _writer.DisposeAsync();
        }
    }
}

internal sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
{
    public void Report(T value)
    {
        handler(value);
    }
}
