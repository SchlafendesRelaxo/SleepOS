using System.Runtime.Versioning;
using System.Security;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using SleepOS.Core;

namespace SleepOS.Games;

internal static class InstalledGameDiscovery
{
    private static readonly HashSet<string> ExcludedSteamAppIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "228980",  // Steamworks Common Redistributables
        "1070560", // Steam Linux Runtime
        "1161040", // Steam Linux Runtime - Soldier (legacy)
        "1245040", // Proton 5.0
        "1391110", // Steam Linux Runtime - Soldier
        "1493710", // Proton Experimental
        "1628350", // Steam Linux Runtime - Sniper
        "1887720", // Proton 7.0
        "2180100", // Proton Hotfix
        "2348590", // Proton 8.0
        "2805730"  // Proton 9.0
    };

    public static async Task<IReadOnlyList<InstalledGameInfo>> DiscoverAsync(
        IReadOnlyList<GamePerformanceProfile>? profiles,
        CancellationToken cancellationToken)
    {
        var results = new List<InstalledGameInfo>();
        var profilePaths = (profiles ?? [])
            .Where(profile => profile is not null && !string.IsNullOrWhiteSpace(profile.ExecutablePath))
            .Select(profile => GameService.NormalizePathForComparison(profile.ExecutablePath))
            .Where(path => path.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        await ScanSteamLibrariesAsync(results, cancellationToken).ConfigureAwait(false);
        await ScanEpicManifestsAsync(results, cancellationToken).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
        if (OperatingSystem.IsWindows())
        {
            ScanGogRegistryWindows(results, cancellationToken);
        }

        var deduplicated = new List<InstalledGameInfo>(results.Count);
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var game in results)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var normalizedInstallDir = GameService.NormalizePathForComparison(game.InstallDirectory);
            var key = !string.IsNullOrWhiteSpace(game.AppId)
                ? $"{game.StoreSource}:{game.AppId}"
                : $"{game.StoreSource}:{normalizedInstallDir}:{game.DisplayName}";

            if (!seenKeys.Add(key))
            {
                continue;
            }

            game.HasProfile = MatchesAnyProfile(game, profilePaths);
            deduplicated.Add(game);
        }

        return deduplicated
            .OrderBy(game => game.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(game => game.StoreSource, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    internal static async Task ScanSteamLibrariesAsync(
        List<InstalledGameInfo> results,
        CancellationToken cancellationToken,
        IEnumerable<string>? explicitSteamRoots = null)
    {
        var steamRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (explicitSteamRoots is not null)
        {
            foreach (var root in explicitSteamRoots)
            {
                var normalized = GameService.NormalizePathForComparison(root);
                if (normalized.Length > 0)
                {
                    steamRoots.Add(normalized);
                }
            }
        }
        else
        {
            AddDefaultSteamRoots(steamRoots);
        }

        var libraryFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in steamRoots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(root))
            {
                continue;
            }

            libraryFolders.Add(root);
            var vdfPath = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdfPath))
            {
                continue;
            }

            try
            {
                var vdfContent = await File.ReadAllTextAsync(vdfPath, cancellationToken).ConfigureAwait(false);
                foreach (var parsedPath in ParseSteamLibraryFolders(vdfContent))
                {
                    var normalized = GameService.NormalizePathForComparison(parsedPath);
                    if (normalized.Length > 0)
                    {
                        libraryFolders.Add(normalized);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                // Skip unreadable Steam library index files without aborting discovery.
            }
        }

        foreach (var library in libraryFolders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var steamAppsDir = Path.Combine(library, "steamapps");
            if (!Directory.Exists(steamAppsDir))
            {
                continue;
            }

            IEnumerable<string> manifestFiles;
            try
            {
                manifestFiles = Directory.EnumerateFiles(steamAppsDir, "appmanifest_*.acf", SearchOption.TopDirectoryOnly);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
            {
                continue;
            }

            foreach (var manifestFile in manifestFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var content = await File.ReadAllTextAsync(manifestFile, cancellationToken).ConfigureAwait(false);
                    var game = ParseSteamAppManifest(content, steamAppsDir);
                    if (game is not null)
                    {
                        results.Add(game);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
                {
                    // Skip malformed or inaccessible manifest files.
                }
            }
        }
    }

    internal static async Task ScanEpicManifestsAsync(
        List<InstalledGameInfo> results,
        CancellationToken cancellationToken,
        string? explicitManifestDirectory = null)
    {
        var manifestDir = explicitManifestDirectory;
        if (string.IsNullOrWhiteSpace(manifestDir))
        {
            var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (string.IsNullOrWhiteSpace(programData))
            {
                return;
            }

            manifestDir = Path.Combine(programData, "Epic", "EpicGamesLauncher", "Data", "Manifests");
        }

        if (!Directory.Exists(manifestDir))
        {
            return;
        }

        IEnumerable<string> itemFiles;
        try
        {
            itemFiles = Directory.EnumerateFiles(manifestDir, "*.item", SearchOption.TopDirectoryOnly);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            return;
        }

        foreach (var itemFile in itemFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var json = await File.ReadAllTextAsync(itemFile, cancellationToken).ConfigureAwait(false);
                var game = ParseEpicManifest(json);
                if (game is not null)
                {
                    results.Add(game);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or JsonException or ArgumentException)
            {
                // Skip unreadable or malformed Epic manifest entries.
            }
        }
    }

    internal static IReadOnlyList<string> ParseSteamLibraryFolders(string vdfContent)
    {
        var paths = new List<string>();
        foreach (var (depth, key, value) in EnumerateVdfPairs(vdfContent))
        {
            if (depth is 1 or 2 &&
                string.Equals(key, "path", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(value))
            {
                paths.Add(value);
            }
            else if (depth == 1 &&
                     key.All(char.IsDigit) &&
                     !string.IsNullOrWhiteSpace(value) &&
                     Path.IsPathFullyQualified(value))
            {
                // Legacy Steam libraryfolders.vdf format: "1" "D:\\SteamLibrary"
                paths.Add(value);
            }
        }

        return paths;
    }

    internal static InstalledGameInfo? ParseSteamAppManifest(string acfContent, string steamAppsDirectory)
    {
        string? appId = null;
        string? name = null;
        string? installDir = null;
        long? sizeBytes = null;

        foreach (var (depth, key, value) in EnumerateVdfPairs(acfContent))
        {
            if (depth != 1)
            {
                continue;
            }

            if (string.Equals(key, "appid", StringComparison.OrdinalIgnoreCase))
            {
                appId = value.Trim();
            }
            else if (string.Equals(key, "name", StringComparison.OrdinalIgnoreCase))
            {
                name = value.Trim();
            }
            else if (string.Equals(key, "installdir", StringComparison.OrdinalIgnoreCase))
            {
                installDir = value.Trim();
            }
            else if (string.Equals(key, "SizeOnDisk", StringComparison.OrdinalIgnoreCase) &&
                     long.TryParse(value.Trim(), out var parsedSize) &&
                     parsedSize >= 0)
            {
                sizeBytes = parsedSize;
            }
        }

        if (string.IsNullOrWhiteSpace(name) ||
            string.IsNullOrWhiteSpace(installDir) ||
            ShouldSkipSteamEntry(appId, name))
        {
            return null;
        }

        var fullInstallDir = GameService.NormalizePathForComparison(
            Path.Combine(steamAppsDirectory, "common", installDir));
        if (fullInstallDir.Length == 0 || !Directory.Exists(fullInstallDir))
        {
            return null;
        }

        return new InstalledGameInfo
        {
            DisplayName = name,
            StoreSource = "Steam",
            InstallDirectory = fullInstallDir,
            ExecutablePath = string.Empty,
            ProcessName = string.Empty,
            AppId = appId ?? string.Empty,
            SizeBytes = sizeBytes
        };
    }

    internal static InstalledGameInfo? ParseEpicManifest(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (root.TryGetProperty("bIsIncompleteInstall", out var incompleteProp) &&
            incompleteProp.ValueKind == JsonValueKind.True)
        {
            return null;
        }

        var displayName = TryGetJsonString(root, "DisplayName")?.Trim();
        var installLocation = GameService.NormalizePathForComparison(TryGetJsonString(root, "InstallLocation"));
        if (string.IsNullOrWhiteSpace(displayName) || installLocation.Length == 0 || !Directory.Exists(installLocation))
        {
            return null;
        }

        var launchExecutable = TryGetJsonString(root, "LaunchExecutable")?.Trim() ?? string.Empty;
        var executablePath = ResolveSafeChildPath(installLocation, launchExecutable);
        var appName = TryGetJsonString(root, "AppName")?.Trim() ?? string.Empty;
        long? sizeBytes = TryGetJsonInt64(root, "InstallSize");

        return new InstalledGameInfo
        {
            DisplayName = displayName,
            StoreSource = "Epic",
            InstallDirectory = installLocation,
            ExecutablePath = executablePath,
            ProcessName = executablePath.Length > 0 ? Path.GetFileNameWithoutExtension(executablePath) : string.Empty,
            AppId = appName,
            SizeBytes = sizeBytes is >= 0 ? sizeBytes : null
        };
    }

    internal static bool ShouldSkipSteamEntry(string? appId, string name)
    {
        if (!string.IsNullOrWhiteSpace(appId) && ExcludedSteamAppIds.Contains(appId.Trim()))
        {
            return true;
        }

        var trimmed = name.Trim();
        if (trimmed.Contains("Steamworks Common Redistributables", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Proton", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("Proton ", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("Steam Linux Runtime", StringComparison.OrdinalIgnoreCase) ||
            trimmed.EndsWith(" Redistributable", StringComparison.OrdinalIgnoreCase) ||
            trimmed.EndsWith(" Redistributables", StringComparison.OrdinalIgnoreCase) ||
            trimmed.EndsWith(" Dedicated Server", StringComparison.OrdinalIgnoreCase) ||
            trimmed.EndsWith(" Mod Tools", StringComparison.OrdinalIgnoreCase) ||
            trimmed.EndsWith(" Authoring Tools", StringComparison.OrdinalIgnoreCase) ||
            trimmed.EndsWith(" Benchmark Tool", StringComparison.OrdinalIgnoreCase) ||
            trimmed.EndsWith(" SDK", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static void AddDefaultSteamRoots(HashSet<string> steamRoots)
    {
        if (OperatingSystem.IsWindows())
        {
            TryAddSteamRegistryPath(steamRoots, Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath");
            TryAddSteamRegistryPath(steamRoots, Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
            TryAddSteamRegistryPath(steamRoots, Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath");
        }

        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrWhiteSpace(programFilesX86))
        {
            steamRoots.Add(GameService.NormalizePathForComparison(Path.Combine(programFilesX86, "Steam")));
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(programFiles))
        {
            steamRoots.Add(GameService.NormalizePathForComparison(Path.Combine(programFiles, "Steam")));
        }
    }

    [SupportedOSPlatform("windows")]
    private static void TryAddSteamRegistryPath(
        HashSet<string> steamRoots,
        RegistryKey hive,
        string subKeyPath,
        string valueName)
    {
        try
        {
            using var key = hive.OpenSubKey(subKeyPath, writable: false);
            if (key?.GetValue(valueName) is string value)
            {
                var normalized = GameService.NormalizePathForComparison(value);
                if (normalized.Length > 0)
                {
                    steamRoots.Add(normalized);
                }
            }
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            // Registry path is inaccessible; fall back to standard filesystem locations.
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ScanGogRegistryWindows(
        List<InstalledGameInfo> results,
        CancellationToken cancellationToken)
    {
        string[] registryPaths =
        [
            @"SOFTWARE\WOW6432Node\GOG.com\Games",
            @"SOFTWARE\GOG.com\Games"
        ];

        foreach (var registryPath in registryPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var gamesKey = Registry.LocalMachine.OpenSubKey(registryPath, writable: false);
                if (gamesKey is null)
                {
                    continue;
                }

                foreach (var subKeyName in gamesKey.GetSubKeyNames())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        using var gameKey = gamesKey.OpenSubKey(subKeyName, writable: false);
                        if (gameKey is null)
                        {
                            continue;
                        }

                        var displayName = (gameKey.GetValue("gameName") as string ??
                                           gameKey.GetValue("GAMENAME") as string)?.Trim();
                        var installDir = GameService.NormalizePathForComparison(
                            gameKey.GetValue("path") as string ??
                            gameKey.GetValue("PATH") as string);
                        if (string.IsNullOrWhiteSpace(displayName) || installDir.Length == 0 || !Directory.Exists(installDir))
                        {
                            continue;
                        }

                        var rawExe = (gameKey.GetValue("exe") as string ??
                                      gameKey.GetValue("EXE") as string)?.Trim() ?? string.Empty;
                        var executablePath = ResolveGogExecutablePath(installDir, rawExe);
                        var appId = (gameKey.GetValue("gameID") as string ?? subKeyName).Trim();

                        results.Add(new InstalledGameInfo
                        {
                            DisplayName = displayName,
                            StoreSource = "GOG",
                            InstallDirectory = installDir,
                            ExecutablePath = executablePath,
                            ProcessName = executablePath.Length > 0 ? Path.GetFileNameWithoutExtension(executablePath) : string.Empty,
                            AppId = appId,
                            SizeBytes = null
                        });
                    }
                    catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException or ArgumentException)
                    {
                        // Skip individual inaccessible GOG registry entries.
                    }
                }
            }
            catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
            {
                // GOG registry branch is absent or inaccessible.
            }
        }
    }

    private static bool MatchesAnyProfile(InstalledGameInfo game, string[] normalizedProfilePaths)
    {
        if (normalizedProfilePaths.Length == 0)
        {
            return false;
        }

        var normalizedExe = GameService.NormalizePathForComparison(game.ExecutablePath);
        if (normalizedExe.Length > 0 &&
            normalizedProfilePaths.Any(path => string.Equals(path, normalizedExe, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        var normalizedInstallDir = GameService.NormalizePathForComparison(game.InstallDirectory);
        if (normalizedInstallDir.Length == 0)
        {
            return false;
        }

        var installPrefix = Path.EndsInDirectorySeparator(normalizedInstallDir)
            ? normalizedInstallDir
            : normalizedInstallDir + Path.DirectorySeparatorChar;

        return normalizedProfilePaths.Any(path =>
            path.StartsWith(installPrefix, StringComparison.OrdinalIgnoreCase));
    }

    private static string ResolveSafeChildPath(string baseDirectory, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return string.Empty;
        }

        var normalizedRelative = relativePath.Trim().Trim('"').Replace('/', Path.DirectorySeparatorChar);
        if (normalizedRelative.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            return string.Empty;
        }

        try
        {
            var combined = Path.IsPathFullyQualified(normalizedRelative)
                ? Path.GetFullPath(normalizedRelative)
                : Path.GetFullPath(Path.Combine(baseDirectory, normalizedRelative));

            var basePrefix = Path.EndsInDirectorySeparator(baseDirectory)
                ? baseDirectory
                : baseDirectory + Path.DirectorySeparatorChar;

            return combined.StartsWith(basePrefix, StringComparison.OrdinalIgnoreCase)
                ? combined
                : string.Empty;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Empty;
        }
    }

    private static string ResolveGogExecutablePath(string installDirectory, string rawExecutable)
    {
        if (string.IsNullOrWhiteSpace(rawExecutable))
        {
            return string.Empty;
        }

        var cleaned = rawExecutable.Trim().Trim('"').Replace('/', Path.DirectorySeparatorChar);
        if (cleaned.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            return string.Empty;
        }

        if (Path.IsPathFullyQualified(cleaned))
        {
            return GameService.NormalizePathForComparison(cleaned);
        }

        return ResolveSafeChildPath(installDirectory, cleaned);
    }

    private static string? TryGetJsonString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;
    }

    private static long? TryGetJsonInt64(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property))
        {
            return null;
        }

        if (property.ValueKind == JsonValueKind.Number && property.TryGetInt64(out var number))
        {
            return number;
        }

        if (property.ValueKind == JsonValueKind.String && long.TryParse(property.GetString(), out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private static IEnumerable<(int Depth, string Key, string Value)> EnumerateVdfPairs(string content)
    {
        if (string.IsNullOrEmpty(content))
        {
            yield break;
        }

        var index = 0;
        var length = content.Length;
        var depth = 0;
        string? pendingKey = null;

        while (index < length)
        {
            var ch = content[index];
            if (char.IsWhiteSpace(ch))
            {
                index++;
                continue;
            }

            if (ch == '/' && index + 1 < length && content[index + 1] == '/')
            {
                while (index < length && content[index] != '\n')
                {
                    index++;
                }

                continue;
            }

            if (ch == '{')
            {
                pendingKey = null;
                depth++;
                index++;
                continue;
            }

            if (ch == '}')
            {
                pendingKey = null;
                depth = Math.Max(0, depth - 1);
                index++;
                continue;
            }

            if (ch == '"')
            {
                var token = ReadQuotedVdfString(content, ref index);
                if (pendingKey is null)
                {
                    pendingKey = token;
                }
                else
                {
                    yield return (depth, pendingKey, token);
                    pendingKey = null;
                }

                continue;
            }

            index++;
        }
    }

    private static string ReadQuotedVdfString(string content, ref int index)
    {
        var sb = new StringBuilder();
        index++; // skip opening quote

        while (index < content.Length)
        {
            var ch = content[index++];
            if (ch == '\\' && index < content.Length)
            {
                var next = content[index++];
                sb.Append(next switch
                {
                    '\\' => '\\',
                    '"' => '"',
                    'n' => '\n',
                    'r' => '\r',
                    't' => '\t',
                    _ => next
                });
                continue;
            }

            if (ch == '"')
            {
                break;
            }

            sb.Append(ch);
        }

        return sb.ToString();
    }
}
