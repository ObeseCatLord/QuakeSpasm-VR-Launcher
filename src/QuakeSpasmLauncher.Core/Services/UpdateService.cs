using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace QuakeSpasmLauncher.Core.Services;

public sealed record UpdateOptions(string TargetDirectory, string BaseUrl, string? RuntimeIdentifier = null);

public sealed record UpdateResult(int Checked, int Updated);

public enum UpdateCategory { Engine, Mods, Other }

/// <param name="IsNewMod">A mod the user doesn't have yet (its folder is absent), not an update.</param>
public sealed record AvailableUpdate(string SourcePath, string DestinationPath, UpdateCategory Category, bool IsNewMod = false);

/// <summary>Which headline the launcher shows for a check result.</summary>
public enum UpdateBanner { None, Update, NewMod, UpdateAndMod }

public static class UpdateBannerText
{
    public static UpdateBanner Classify(IEnumerable<AvailableUpdate> available)
    {
        bool update = false, newMod = false;
        foreach (var item in available)
        {
            if (item.IsNewMod) newMod = true;
            else update = true;
        }
        return update && newMod ? UpdateBanner.UpdateAndMod : update ? UpdateBanner.Update : newMod ? UpdateBanner.NewMod : UpdateBanner.None;
    }

    public static string Text(UpdateBanner banner) => banner switch
    {
        UpdateBanner.Update => "UPDATE AVAILABLE",
        UpdateBanner.NewMod => "NEW MOD AVAILABLE",
        UpdateBanner.UpdateAndMod => "UPDATE+MOD AVAILABLE",
        _ => ""
    };
}

public sealed record UpdateCheckResult(int Checked, IReadOnlyList<AvailableUpdate> Available);

internal sealed record ManifestEntry(
    string ExpectedHash,
    string Action,
    string SourcePath,
    string DestinationPath,
    IReadOnlyList<string> TargetRuntimeIdentifiers);

public sealed class UpdateService
{
    private const string RuntimeManifestEntryPrefix = "#qsvr-runtime-v1\t";
    private readonly HttpClient _httpClient;

    public UpdateService(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient();
    }

    public async Task<UpdateCheckResult> CheckAsync(UpdateOptions options, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(options.TargetDirectory) || string.IsNullOrWhiteSpace(options.BaseUrl))
            throw new ArgumentException("Game folder and update URL are required.", nameof(options));

        var targetDirectory = Path.GetFullPath(options.TargetDirectory);
        var stateDirectory = Path.Combine(targetDirectory, ".quakespasmvr-updater");
        var manifest = await DownloadManifestAsync(options.BaseUrl, cancellationToken).ConfigureAwait(false);
        var available = new List<AvailableUpdate>();
        var runtimeIdentifier = ResolveRuntimeIdentifier(options.RuntimeIdentifier);
        var checkedCount = 0;
        foreach (var entry in manifest)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!AppliesToRuntime(entry, runtimeIdentifier))
            {
                continue;
            }

            checkedCount++;
            var current = entry.Action switch
            {
                "file" => await IsFileCurrentAsync(targetDirectory, entry, cancellationToken).ConfigureAwait(false),
                "extract" => await IsExtractCurrentAsync(targetDirectory, stateDirectory, entry, cancellationToken).ConfigureAwait(false),
                _ => throw new InvalidOperationException($"Unknown manifest action: {entry.Action}")
            };
            if (!current)
            {
                var category = entry.Action == "extract" ? UpdateCategory.Mods
                    : entry.SourcePath.StartsWith("builds/", StringComparison.Ordinal) ||
                      Path.GetFileName(entry.DestinationPath).StartsWith("quakespasm-openvr", StringComparison.OrdinalIgnoreCase)
                        ? UpdateCategory.Engine : UpdateCategory.Other;
                var isNewMod = entry.Action == "extract" &&
                    !Directory.Exists(GetDestination(targetDirectory, entry));
                available.Add(new AvailableUpdate(entry.SourcePath, entry.DestinationPath, category, isNewMod));
            }
        }

        return new UpdateCheckResult(checkedCount, available);
    }

    private static async Task<bool> IsFileCurrentAsync(string targetDirectory, ManifestEntry entry, CancellationToken cancellationToken)
    {
        var destination = GetDestination(targetDirectory, entry);
        return File.Exists(destination) && string.Equals(
            await HashFileAsync(destination, cancellationToken).ConfigureAwait(false), entry.ExpectedHash, StringComparison.OrdinalIgnoreCase);
    }

    private static string GetExtractMarker(string stateDirectory, ManifestEntry entry) =>
        Path.Combine(stateDirectory, GetSafeMarkerName(entry.SourcePath + "__" + entry.DestinationPath) + ".sha256");

    private static async Task<bool> IsExtractCurrentAsync(string targetDirectory, string stateDirectory, ManifestEntry entry, CancellationToken cancellationToken)
    {
        var marker = GetExtractMarker(stateDirectory, entry);
        return Directory.Exists(GetDestination(targetDirectory, entry)) && File.Exists(marker) &&
            string.Equals((await File.ReadAllTextAsync(marker, cancellationToken).ConfigureAwait(false)).Trim(),
                entry.ExpectedHash, StringComparison.OrdinalIgnoreCase);
    }

    public async Task<UpdateResult> RunAsync(UpdateOptions options, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(options.TargetDirectory))
        {
            throw new ArgumentException("Target directory is required.", nameof(options));
        }

        if (string.IsNullOrWhiteSpace(options.BaseUrl))
        {
            throw new ArgumentException("Update URL is required.", nameof(options));
        }

        var baseUrl = options.BaseUrl.TrimEnd('/');
        var targetDirectory = Path.GetFullPath(options.TargetDirectory);
        Directory.CreateDirectory(targetDirectory);

        // Download beside the install, not into the system temp folder, which
        // may be another filesystem (or a small one held in memory).
        var stateDirectory = Path.Combine(targetDirectory, ".quakespasmvr-updater");
        var tempDirectory = Path.Combine(stateDirectory, "download-" + Guid.NewGuid().ToString("N"));
        if (Directory.Exists(stateDirectory))
        {
            // Left behind by an update that was killed.
            foreach (var abandoned in Directory.GetDirectories(stateDirectory, "download-*")
                         .Where(path => Directory.GetLastWriteTimeUtc(path) < DateTime.UtcNow.AddDays(-1)))
            {
                Directory.Delete(abandoned, recursive: true);
            }
        }

        Directory.CreateDirectory(tempDirectory);

        try
        {
            var manifest = await DownloadManifestAsync(baseUrl, cancellationToken).ConfigureAwait(false);
            var checkedCount = 0;
            var updatedCount = 0;
            var runtimeIdentifier = ResolveRuntimeIdentifier(options.RuntimeIdentifier);

            // Fetch and verify every program file before replacing any, so a
            // failed download never leaves a mix of two versions.
            foreach (var entry in manifest)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.Action == "file" && AppliesToRuntime(entry, runtimeIdentifier) &&
                    IsSafeRelativePath(entry.SourcePath) && IsSafeRelativePath(entry.DestinationPath) &&
                    !await IsFileCurrentAsync(targetDirectory, entry, cancellationToken).ConfigureAwait(false))
                {
                    await DownloadEntryAsync(baseUrl, tempDirectory, entry, entry.ExpectedHash.ToLowerInvariant(), cancellationToken).ConfigureAwait(false);
                    progress?.Report($"downloaded: {entry.DestinationPath}");
                }
            }

            foreach (var entry in manifest)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!AppliesToRuntime(entry, runtimeIdentifier))
                {
                    progress?.Report($"skipped for {runtimeIdentifier}: {entry.DestinationPath}");
                    continue;
                }

                checkedCount++;

                if (await ProcessEntryAsync(baseUrl, targetDirectory, tempDirectory, stateDirectory, entry, progress, cancellationToken).ConfigureAwait(false))
                {
                    updatedCount++;
                }
            }

            progress?.Report($"Done. Checked {checkedCount} files, updated {updatedCount}.");
            return new UpdateResult(checkedCount, updatedCount);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    private async Task<IReadOnlyList<ManifestEntry>> DownloadManifestAsync(string baseUrl, CancellationToken cancellationToken)
    {
        string manifestText;
        try
        {
            manifestText = await FetchTextAsync(BuildCacheBustedUri(baseUrl, "manifest.tsv"), cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            var shaManifestText = await FetchTextAsync(BuildCacheBustedUri(baseUrl, "manifest.sha256"), cancellationToken).ConfigureAwait(false);
            return ParseSha256Manifest(shaManifestText);
        }
        catch (FileNotFoundException)
        {
            var shaManifestText = await FetchTextAsync(BuildCacheBustedUri(baseUrl, "manifest.sha256"), cancellationToken).ConfigureAwait(false);
            return ParseSha256Manifest(shaManifestText);
        }

        return ParseTsvManifest(manifestText);
    }

    private async Task<bool> ProcessEntryAsync(
        string baseUrl,
        string targetDirectory,
        string tempDirectory,
        string stateDirectory,
        ManifestEntry entry,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        if (!IsSafeRelativePath(entry.SourcePath) || !IsSafeRelativePath(entry.DestinationPath))
        {
            throw new InvalidOperationException($"Unsafe manifest path: {entry.SourcePath} -> {entry.DestinationPath}");
        }

        var expectedHash = entry.ExpectedHash.ToLowerInvariant();
        switch (entry.Action)
        {
            case "file":
                return await ProcessFileEntryAsync(baseUrl, targetDirectory, tempDirectory, entry, expectedHash, progress, cancellationToken).ConfigureAwait(false);

            case "extract":
                return await ProcessExtractEntryAsync(baseUrl, targetDirectory, tempDirectory, stateDirectory, entry, expectedHash, progress, cancellationToken).ConfigureAwait(false);

            default:
                throw new InvalidOperationException($"Unknown manifest action: {entry.Action}");
        }
    }

    private static string GetDownloadPath(string tempDirectory, ManifestEntry entry) =>
        Path.Combine(tempDirectory, entry.SourcePath);

    private async Task<string> DownloadEntryAsync(
        string baseUrl,
        string tempDirectory,
        ManifestEntry entry,
        string expectedHash,
        CancellationToken cancellationToken)
    {
        var downloadPath = GetDownloadPath(tempDirectory, entry);
        Directory.CreateDirectory(Path.GetDirectoryName(downloadPath) ?? tempDirectory);
        await FetchFileAsync(BuildManifestFileUri(baseUrl, entry.SourcePath, expectedHash), downloadPath, cancellationToken).ConfigureAwait(false);
        await VerifyHashAsync(downloadPath, expectedHash, entry.SourcePath, cancellationToken).ConfigureAwait(false);
        return downloadPath;
    }

    // Moving across filesystems copies into an existing destination: through a
    // symlink into whatever it points at, and over a library in use. Bring the
    // file next to the destination first, then rename it into place.
    public static void ReplaceFile(string source, string destination)
    {
        var staged = destination + ".update-" + Guid.NewGuid().ToString("N");
        try
        {
            File.Move(source, staged);
            File.Move(staged, destination, overwrite: true);
        }
        finally
        {
            File.Delete(staged);
        }
    }

    private async Task<bool> ProcessFileEntryAsync(
        string baseUrl,
        string targetDirectory,
        string tempDirectory,
        ManifestEntry entry,
        string expectedHash,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        var destination = GetDestination(targetDirectory, entry);
        if (await IsFileCurrentAsync(targetDirectory, entry, cancellationToken).ConfigureAwait(false))
        {
            EnsureExecutableBitIfNeeded(destination, entry.DestinationPath);
            progress?.Report($"current: {entry.DestinationPath}");
            return false;
        }

        // Usually fetched already; the same source may serve two destinations.
        var downloadPath = GetDownloadPath(tempDirectory, entry);
        if (!File.Exists(downloadPath))
        {
            await DownloadEntryAsync(baseUrl, tempDirectory, entry, expectedHash, cancellationToken).ConfigureAwait(false);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(destination) ?? targetDirectory);
        ReplaceFile(downloadPath, destination);
        EnsureExecutableBitIfNeeded(destination, entry.DestinationPath);
        progress?.Report($"updated: {entry.DestinationPath}");
        return true;
    }

    private async Task<bool> ProcessExtractEntryAsync(
        string baseUrl,
        string targetDirectory,
        string tempDirectory,
        string stateDirectory,
        ManifestEntry entry,
        string expectedHash,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        var destination = GetDestination(targetDirectory, entry);
        var marker = GetExtractMarker(stateDirectory, entry);
        if (await IsExtractCurrentAsync(targetDirectory, stateDirectory, entry, cancellationToken).ConfigureAwait(false))
        {
            progress?.Report($"current: {entry.SourcePath} extracted to {entry.DestinationPath}");
            return false;
        }

        var downloadPath = await DownloadEntryAsync(baseUrl, tempDirectory, entry, expectedHash, cancellationToken).ConfigureAwait(false);

        Directory.CreateDirectory(destination);
        ExtractZipSafely(downloadPath, destination);
        File.Delete(downloadPath);
        await File.WriteAllTextAsync(marker, expectedHash, cancellationToken).ConfigureAwait(false);
        progress?.Report($"extracted: {entry.SourcePath} -> {entry.DestinationPath}");
        return true;
    }

    internal static IReadOnlyList<ManifestEntry> ParseTsvManifest(string manifestText)
    {
        var entries = new List<ManifestEntry>();
        foreach (var rawLine in SplitLines(manifestText))
        {
            var line = rawLine.TrimEnd();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith(RuntimeManifestEntryPrefix, StringComparison.Ordinal))
            {
                line = line[RuntimeManifestEntryPrefix.Length..];
            }
            else if (line.StartsWith('#'))
            {
                continue;
            }

            var parts = line.Split('\t');
            if (parts.Length is < 3 or > 5)
            {
                throw new InvalidOperationException($"Malformed manifest.tsv line: {line}");
            }

            var expectedHash = parts[0].Trim();
            var action = parts[1].Trim();
            var sourcePath = parts[2].Trim();
            var destinationPath = parts.Length >= 4 && !string.IsNullOrWhiteSpace(parts[3]) ? parts[3].Trim() : sourcePath;
            var targetRuntimeIdentifiers = parts.Length == 5 ? ParseTargetRuntimeIdentifiers(parts[4]) : [];
            ValidateManifestEntry(expectedHash, action, sourcePath, destinationPath);
            entries.Add(new ManifestEntry(expectedHash, action, sourcePath, destinationPath, targetRuntimeIdentifiers));
        }

        return entries;
    }

    internal static IReadOnlyList<ManifestEntry> ParseSha256Manifest(string manifestText)
    {
        var entries = new List<ManifestEntry>();
        foreach (var rawLine in SplitLines(manifestText))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var parts = line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2)
            {
                throw new InvalidOperationException($"Malformed manifest.sha256 line: {line}");
            }

            ValidateManifestEntry(parts[0], "file", parts[1], parts[1]);
            entries.Add(new ManifestEntry(parts[0], "file", parts[1], parts[1], []));
        }

        return entries;
    }

    internal static bool IsSafeRelativePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path))
        {
            return false;
        }

        return path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).All(part => part != "..");
    }

    private static void ValidateManifestEntry(string expectedHash, string action, string sourcePath, string destinationPath)
    {
        if (string.IsNullOrWhiteSpace(expectedHash) ||
            string.IsNullOrWhiteSpace(action) ||
            string.IsNullOrWhiteSpace(sourcePath) ||
            string.IsNullOrWhiteSpace(destinationPath))
        {
            throw new InvalidOperationException("Malformed manifest entry.");
        }

        if (expectedHash.Length != 64 || !expectedHash.All(Uri.IsHexDigit) || action is not ("file" or "extract"))
            throw new InvalidOperationException("Invalid manifest checksum or action.");

        if (!IsSafeRelativePath(sourcePath) || !IsSafeRelativePath(destinationPath))
        {
            throw new InvalidOperationException($"Unsafe manifest path: {sourcePath} -> {destinationPath}");
        }
    }

    private static IReadOnlyList<string> ParseTargetRuntimeIdentifiers(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return [];
        }

        var identifiers = value.Split(',', StringSplitOptions.None)
            .Select(identifier => identifier.Trim().ToLowerInvariant())
            .ToArray();
        if (identifiers.Any(identifier => identifier.Length == 0 ||
            identifier.Any(character => !((character is >= 'a' and <= 'z') || (character is >= '0' and <= '9') || character == '-'))))
        {
            throw new InvalidOperationException("Invalid manifest target runtime identifier.");
        }

        return identifiers;
    }

    private static bool AppliesToRuntime(ManifestEntry entry, string runtimeIdentifier)
    {
        if (entry.TargetRuntimeIdentifiers.Count > 0)
        {
            return entry.TargetRuntimeIdentifiers.Contains("all", StringComparer.OrdinalIgnoreCase) ||
                entry.TargetRuntimeIdentifiers.Contains(runtimeIdentifier, StringComparer.OrdinalIgnoreCase);
        }

        // Legacy manifests predate target runtime IDs. On Linux ARM64, never let
        // an unqualified entry replace a native executable with an x86-64 payload.
        return !runtimeIdentifier.Equals("linux-arm64", StringComparison.OrdinalIgnoreCase) ||
            entry.Action != "file" || !IsArchitectureSensitiveDestination(entry.DestinationPath);
    }

    /// <summary>
    /// A mod the player moved into the mods folder is updated there instead of
    /// being installed a second time beside id1.
    /// </summary>
    private static string GetDestination(string targetDirectory, ManifestEntry entry)
    {
        var parts = entry.DestinationPath.Split(['/', '\\'], 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || (parts.Length == 1 && entry.Action != "extract"))
        {
            return Path.Combine(targetDirectory, entry.DestinationPath);
        }

        var directory = DiscoveryService.GetModDirectory(targetDirectory, parts[0]);
        return parts.Length == 1 ? directory : Path.Combine(directory, parts[1]);
    }

    private static bool IsArchitectureSensitiveDestination(string destinationPath)
    {
        var fileName = Path.GetFileName(destinationPath);
        return fileName.Equals("quakespasm-openvr", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("quakespasm-openvr.bin", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("quakespasm-openvr.exe", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("quakespasm.exe", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("QuakeSpasmLauncher", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("QuakeSpasmLauncher.exe", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("QuakeSpasmLauncher.UpdateHelper", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("QuakeSpasmLauncher.UpdateHelper.exe", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("libopenvr_api.so", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("libjsoncpp.so", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("libphonon.so", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveRuntimeIdentifier(string? runtimeIdentifier)
    {
        if (!string.IsNullOrWhiteSpace(runtimeIdentifier))
        {
            return runtimeIdentifier.Trim().ToLowerInvariant();
        }

        var os = OperatingSystem.IsWindows() ? "win"
            : OperatingSystem.IsLinux() ? "linux"
            : OperatingSystem.IsMacOS() ? "osx"
            : "unknown";
        var architecture = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            Architecture.X64 => "x64",
            Architecture.Arm => "arm",
            Architecture.X86 => "x86",
            _ => RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()
        };
        return $"{os}-{architecture}";
    }

    private async Task<string> FetchTextAsync(Uri uri, CancellationToken cancellationToken)
    {
        if (uri.IsFile)
        {
            return await File.ReadAllTextAsync(uri.LocalPath, cancellationToken).ConfigureAwait(false);
        }

        return await WithRetryAsync(() => _httpClient.GetStringAsync(uri, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private async Task FetchFileAsync(Uri uri, string outputPath, CancellationToken cancellationToken)
    {
        if (uri.IsFile)
        {
            File.Copy(uri.LocalPath, outputPath, overwrite: true);
            return;
        }

        await WithRetryAsync(async () =>
        {
            await using var stream = await _httpClient.GetStreamAsync(uri, cancellationToken).ConfigureAwait(false);
            await using var output = File.Create(outputPath);
            await CopyWithStallTimeoutAsync(stream, output, StallTimeout, cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    // HttpClient.Timeout ends once the headers arrive; without this a transfer
    // that stops halfway would wait forever.
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(60);

    public static async Task CopyWithStallTimeoutAsync(Stream input, Stream output, TimeSpan stallTimeout, CancellationToken cancellationToken)
    {
        var buffer = new byte[81920];
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        while (true)
        {
            stall.CancelAfter(stallTimeout);
            int read;
            try
            {
                read = await input.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new IOException("The download stopped making progress.");
            }

            if (read == 0)
            {
                return;
            }

            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
    }

    // The bucket's CDN occasionally answers 5xx or drops a transfer. Retry
    // those a few times; a 4xx (missing object) fails immediately.
    private static async Task<T> WithRetryAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken)
    {
        const int attempts = 4;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await operation().ConfigureAwait(false);
            }
            catch (Exception ex) when (attempt < attempts && !cancellationToken.IsCancellationRequested && IsTransient(ex))
            {
                await Task.Delay(TimeSpan.FromSeconds(1 << attempt), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static bool IsTransient(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: { } status } => (int)status >= 500,
        HttpRequestException => true,
        IOException => true,
        TaskCanceledException => true,
        _ => false
    };

    private static Uri BuildUri(string baseUrl, string relativePath)
    {
        return new Uri(baseUrl.TrimEnd('/') + "/" + relativePath.TrimStart('/'), UriKind.Absolute);
    }

    private static Uri BuildCacheBustedUri(string baseUrl, string relativePath)
    {
        var separator = relativePath.Contains('?') ? "&" : "?";
        return BuildUri(baseUrl, relativePath + separator + "t=" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    private static Uri BuildManifestFileUri(string baseUrl, string sourcePath, string expectedHash)
    {
        var separator = sourcePath.Contains('?') ? "&" : "?";
        return BuildUri(baseUrl, sourcePath + separator + "sha256=" + expectedHash);
    }

    private static async Task VerifyHashAsync(string path, string expectedHash, string sourcePath, CancellationToken cancellationToken)
    {
        var actualHash = await HashFileAsync(path, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Checksum mismatch for {sourcePath}: expected {expectedHash}, got {actualHash}");
        }
    }

    private static async Task<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void ExtractZipSafely(string zipPath, string destination)
    {
        var destinationFullPath = Path.GetFullPath(destination);
        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrWhiteSpace(entry.FullName) || !IsSafeRelativePath(entry.FullName))
            {
                throw new InvalidOperationException($"Unsafe zip entry: {entry.FullName}");
            }

            var fullPath = Path.GetFullPath(Path.Combine(destinationFullPath, entry.FullName));
            if (!fullPath.StartsWith(destinationFullPath + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
                !string.Equals(fullPath, destinationFullPath, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Unsafe zip entry: {entry.FullName}");
            }

            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(fullPath);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(fullPath) ?? destinationFullPath);
            entry.ExtractToFile(fullPath, overwrite: true);
        }
    }

    private static void EnsureExecutableBitIfNeeded(string destination, string destinationPath)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var fileName = Path.GetFileName(destinationPath);
        if (!destinationPath.EndsWith(".sh", StringComparison.OrdinalIgnoreCase) &&
            !fileName.Equals("quakespasm-openvr", StringComparison.OrdinalIgnoreCase) &&
            !fileName.Equals("quakespasm-openvr.bin", StringComparison.OrdinalIgnoreCase) &&
            !IsLauncherUnixAppHost(destinationPath, fileName))
        {
            return;
        }

        var mode = File.GetUnixFileMode(destination);
        File.SetUnixFileMode(destination, mode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
    }

    private static bool IsLauncherUnixAppHost(string destinationPath, string fileName)
    {
        if (fileName.Equals("QuakeSpasmLauncher", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("QuakeSpasmLauncher.UpdateHelper", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var normalizedPath = destinationPath.Replace('\\', '/');
        if (!normalizedPath.StartsWith("launcher", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return Path.GetExtension(fileName).Length == 0;
    }

    private static string GetSafeMarkerName(string path)
    {
        var builder = new StringBuilder(path.Length);
        foreach (var c in path)
        {
            builder.Append(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '_');
        }

        return builder.ToString();
    }

    private static IEnumerable<string> SplitLines(string text)
    {
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            yield return line;
        }
    }
}
