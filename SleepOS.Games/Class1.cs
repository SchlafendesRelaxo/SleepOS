using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using SleepOS.Core;

namespace SleepOS.Games;

public interface IGameService
{
    IReadOnlyList<GameSession> GetDetectedGames();
    IReadOnlyList<GameSession> GetRunningGames(IReadOnlyList<GamePerformanceProfile>? profiles = null);
    Task<IReadOnlyList<InstalledGameInfo>> DiscoverInstalledGamesAsync(
        IReadOnlyList<GamePerformanceProfile>? profiles = null,
        CancellationToken cancellationToken = default);
}

public sealed class GameService : IGameService
{
    private static readonly HashSet<string> KnownGameProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "apex_legends", "r5apex", "r5apex_dx12", "cs2", "dota2", "eldenring",
        "fortniteclient-win64-shipping", "fivem", "gta5", "gta5_enhanced", "rdr2",
        "minecraft", "minecraft.windows", "javaw", "league of legends", "overwatch",
        "valorant-win64-shipping", "witcher3", "cyberpunk2077", "bg3", "bg3_dx11",
        "helldivers2", "destiny2", "warframe.x64", "pubg", "tslgame", "cod",
        "rocketleague", "rainbowsix", "rainbowsix_vulkan", "rustclient", "tarkov",
        "escapefromtarkov", "starfield", "hogwartslegacy", "palworld-win64-shipping",
        "marvel-win64-shipping", "poe2", "pathofexile_x64", "diablo iv", "wow",
        "genshinimpact", "starrail", "zenlesszonezero", "halo infinite", "forzahorizon5",
        "fh5", "f1_24", "ea_fc25", "fc25", "fc24", "stardew valley", "terraria", "factorio"
    };

    private static readonly HashSet<string> ExcludedLauncherProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam", "steamwebhelper", "steamservice", "epicgameslauncher", "epicwebhelper",
        "battlenet", "battle.net", "riotclientservices", "riotclientux", "eadesktop",
        "eabackgroundservice", "upc", "ubisoftconnect", "galaxyclient", "discord",
        "xboxapp", "gamingservices", "nvcontainer", "radeonsoftware", "sleepos.app"
    };

    private static readonly HashSet<string> SafeTargetPriorities = new(StringComparer.OrdinalIgnoreCase)
    {
        "Normal", "AboveNormal"
    };

    public IReadOnlyList<GameSession> GetDetectedGames() => GetRunningGames();

    public IReadOnlyList<GameSession> GetRunningGames(IReadOnlyList<GamePerformanceProfile>? profiles = null)
    {
        var running = new List<GameSession>();
        var profilesByProcessName = (profiles ?? [])
            .Where(profile => profile.Enabled && !string.IsNullOrWhiteSpace(profile.ProcessName))
            .GroupBy(profile => profile.ProcessName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);

        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (ExcludedLauncherProcesses.Contains(process.ProcessName))
                {
                    continue;
                }

                var isKnownGame = IsKnownGameProcess(process.ProcessName);
                var hasNamedProfile = profilesByProcessName.TryGetValue(process.ProcessName, out var matchingProfiles);
                if (!isKnownGame && !hasNamedProfile)
                {
                    continue;
                }

                var executablePath = process.MainModule?.FileName ?? string.Empty;
                var profile = hasNamedProfile
                    ? matchingProfiles!.FirstOrDefault(candidate =>
                        string.Equals(candidate.ExecutablePath, executablePath, StringComparison.OrdinalIgnoreCase))
                    : null;

                if (!isKnownGame && profile is null)
                {
                    continue;
                }

                running.Add(new GameSession
                {
                    Name = process.ProcessName,
                    DisplayName = !string.IsNullOrWhiteSpace(profile?.DisplayName)
                        ? profile.DisplayName
                        : process.ProcessName,
                    Status = "Running",
                    Path = executablePath,
                    PerformanceMode = profile?.PerformanceMode ?? "Gaming",
                    ProcessId = process.Id,
                    DetectedAt = DateTimeOffset.Now,
                    IsCustomProfile = profile is not null
                });
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
            {
                // Protected or exited process; skip safely.
            }
            finally
            {
                process.Dispose();
            }
        }

        return running
            .OrderByDescending(game => game.IsCustomProfile)
            .ThenBy(game => game.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .ToArray();
    }

    public Task<IReadOnlyList<InstalledGameInfo>> DiscoverInstalledGamesAsync(
        IReadOnlyList<GamePerformanceProfile>? profiles = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<InstalledGameInfo>>(() =>
        {
            var discovered = new List<InstalledGameInfo>();
            var profilePaths = (profiles ?? [])
                .Where(p => !string.IsNullOrWhiteSpace(p.ExecutablePath))
                .Select(p => Path.GetFullPath(p.ExecutablePath))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            DiscoverSteamGames(discovered, profilePaths, cancellationToken);
            DiscoverEpicGames(discovered, profilePaths, cancellationToken);
            if (OperatingSystem.IsWindows())
            {
                DiscoverGogGames(discovered, profilePaths, cancellationToken);
            }

            return discovered
                .DistinctBy(g => string.IsNullOrWhiteSpace(g.InstallDirectory)
                    ? $"{g.StoreSource}:{g.DisplayName}"
                    : Path.GetFullPath(g.InstallDirectory), StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }, cancellationToken);
    }

    public static GamePerformanceProfile ValidateGameProfile(GamePerformanceProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var normalizedPath = string.IsNullOrWhiteSpace(profile.ExecutablePath)
            ? string.Empty
            : Path.GetFullPath(profile.ExecutablePath.Trim());
        var procName = string.IsNullOrWhiteSpace(profile.ProcessName) && !string.IsNullOrWhiteSpace(normalizedPath)
            ? Path.GetFileNameWithoutExtension(normalizedPath)
            : profile.ProcessName.Trim();

        return new GamePerformanceProfile
        {
            ExecutablePath = normalizedPath,
            ProcessName = procName,
            DisplayName = string.IsNullOrWhiteSpace(profile.DisplayName) ? procName : profile.DisplayName.Trim(),
            Source = string.IsNullOrWhiteSpace(profile.Source) ? "Manual" : profile.Source.Trim(),
            PerformanceMode = NormalizePerformanceMode(profile.PerformanceMode),
            PowerPlanGuid = profile.PowerPlanGuid,
            EnableBackgroundEcoQoS = profile.EnableBackgroundEcoQoS,
            EnableMemoryPriorityReduction = profile.EnableMemoryPriorityReduction,
            EnableWorkingSetTrimOnLaunch = profile.EnableWorkingSetTrimOnLaunch,
            TargetProcessPriority = SafeTargetPriorities.Contains(profile.TargetProcessPriority)
                ? profile.TargetProcessPriority
                : "Normal",
            AutoActivate = profile.AutoActivate,
            Enabled = profile.Enabled,
            Notes = profile.Notes ?? string.Empty,
            LastPlayedAt = profile.LastPlayedAt,
            LastSessionDurationSeconds = profile.LastSessionDurationSeconds
        };
    }

    private static string NormalizePerformanceMode(string? mode) => mode?.Trim().ToLowerInvariant() switch
    {
        "balanced" => "Balanced",
        "extreme performance" => "Extreme Performance",
        "battery saver" => "Battery Saver",
        _ => "Gaming"
    };

    private static bool IsKnownGameProcess(string processName) =>
        KnownGameProcesses.Contains(processName) ||
        processName.StartsWith("fivem_", StringComparison.OrdinalIgnoreCase);

    private static void DiscoverSteamGames(
        ICollection<InstalledGameInfo> results,
        HashSet<string> profilePaths,
        CancellationToken cancellationToken)
    {
        var steamRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(pf86)) steamRoots.Add(Path.Combine(pf86, "Steam"));
        if (!string.IsNullOrWhiteSpace(pf)) steamRoots.Add(Path.Combine(pf, "Steam"));

        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam", writable: false);
                if (key?.GetValue("SteamPath") is string regPath && !string.IsNullOrWhiteSpace(regPath))
                {
                    steamRoots.Add(Path.GetFullPath(regPath));
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                // Ignore inaccessible registry key.
            }
        }

        var libraryFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in steamRoots.Where(Directory.Exists))
        {
            libraryFolders.Add(root);
            var vdfPath = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdfPath)) continue;

            try
            {
                var text = File.ReadAllText(vdfPath);
                foreach (Match match in Regex.Matches(text, "\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase))
                {
                    var libPath = match.Groups[1].Value.Replace("\\\\", "\\");
                    if (Directory.Exists(libPath))
                    {
                        libraryFolders.Add(libPath);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Skip unreadable VDF.
            }
        }

        foreach (var lib in libraryFolders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var steamApps = Path.Combine(lib, "steamapps");
            if (!Directory.Exists(steamApps)) continue;

            IEnumerable<string> manifests;
            try
            {
                manifests = Directory.EnumerateFiles(steamApps, "appmanifest_*.acf");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var acf in manifests)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var content = File.ReadAllText(acf);
                    var appId = ExtractAcfValue(content, "appid");
                    var name = ExtractAcfValue(content, "name");
                    var installDir = ExtractAcfValue(content, "installdir");
                    var sizeStr = ExtractAcfValue(content, "SizeOnDisk");

                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(installDir)) continue;
                    if (name.Contains("Steamworks Common Redistributables", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("Proton ", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var fullInstallDir = Path.Combine(steamApps, "common", installDir);
                    if (!Directory.Exists(fullInstallDir)) continue;

                    var exe = FindLikelyGameExecutable(fullInstallDir, installDir);
                    long? sizeBytes = long.TryParse(sizeStr, out var s) && s > 0 ? s : null;
                    results.Add(new InstalledGameInfo
                    {
                        DisplayName = name,
                        StoreSource = "Steam",
                        InstallDirectory = fullInstallDir,
                        ExecutablePath = exe,
                        ProcessName = string.IsNullOrWhiteSpace(exe) ? string.Empty : Path.GetFileNameWithoutExtension(exe),
                        AppId = appId,
                        SizeBytes = sizeBytes,
                        HasProfile = (!string.IsNullOrWhiteSpace(exe) && profilePaths.Contains(exe)) ||
                                     profilePaths.Any(p => p.StartsWith(fullInstallDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Skip unreadable ACF.
                }
            }
        }
    }

    private static void DiscoverEpicGames(
        ICollection<InstalledGameInfo> results,
        HashSet<string> profilePaths,
        CancellationToken cancellationToken)
    {
        var manifestDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (!Directory.Exists(manifestDir)) return;

        IEnumerable<string> items;
        try
        {
            items = Directory.EnumerateFiles(manifestDir, "*.item");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var file in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                var root = doc.RootElement;
                var displayName = root.TryGetProperty("DisplayName", out var dn) ? dn.GetString() : null;
                var installLoc = root.TryGetProperty("InstallLocation", out var il) ? il.GetString() : null;
                var launchExe = root.TryGetProperty("LaunchExecutable", out var le) ? le.GetString() : null;
                var appName = root.TryGetProperty("AppName", out var an) ? an.GetString() : null;
                long? installSize = root.TryGetProperty("InstallSize", out var isz) && isz.TryGetInt64(out var sz) ? sz : null;

                if (string.IsNullOrWhiteSpace(displayName) || string.IsNullOrWhiteSpace(installLoc) || !Directory.Exists(installLoc))
                {
                    continue;
                }

                var fullExe = !string.IsNullOrWhiteSpace(launchExe)
                    ? Path.Combine(installLoc, launchExe)
                    : string.Empty;
                if (!string.IsNullOrWhiteSpace(fullExe) && !File.Exists(fullExe))
                {
                    fullExe = FindLikelyGameExecutable(installLoc, displayName);
                }

                results.Add(new InstalledGameInfo
                {
                    DisplayName = displayName,
                    StoreSource = "Epic Games",
                    InstallDirectory = Path.GetFullPath(installLoc),
                    ExecutablePath = fullExe,
                    ProcessName = string.IsNullOrWhiteSpace(fullExe) ? string.Empty : Path.GetFileNameWithoutExtension(fullExe),
                    AppId = appName ?? string.Empty,
                    SizeBytes = installSize,
                    HasProfile = !string.IsNullOrWhiteSpace(fullExe) && profilePaths.Contains(fullExe)
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // Skip invalid Epic manifest.
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static void DiscoverGogGames(
        ICollection<InstalledGameInfo> results,
        HashSet<string> profilePaths,
        CancellationToken cancellationToken)
    {
        try
        {
            using var rootKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games", writable: false);
            if (rootKey is null) return;

            foreach (var subName in rootKey.GetSubKeyNames())
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var gameKey = rootKey.OpenSubKey(subName, writable: false);
                if (gameKey is null) continue;

                var name = gameKey.GetValue("gameName") as string;
                var path = gameKey.GetValue("path") as string;
                var exe = gameKey.GetValue("exe") as string;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
                {
                    continue;
                }

                var fullExe = !string.IsNullOrWhiteSpace(exe) && File.Exists(exe)
                    ? Path.GetFullPath(exe)
                    : FindLikelyGameExecutable(path, name);

                results.Add(new InstalledGameInfo
                {
                    DisplayName = name,
                    StoreSource = "GOG Galaxy",
                    InstallDirectory = Path.GetFullPath(path),
                    ExecutablePath = fullExe,
                    ProcessName = string.IsNullOrWhiteSpace(fullExe) ? string.Empty : Path.GetFileNameWithoutExtension(fullExe),
                    AppId = subName,
                    HasProfile = !string.IsNullOrWhiteSpace(fullExe) && profilePaths.Contains(fullExe)
                });
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            // Ignore registry access failure.
        }
    }

    private static string ExtractAcfValue(string content, string key)
    {
        var match = Regex.Match(content, $"\"{Regex.Escape(key)}\"\\s+\"([^\"]*)\"", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value : string.Empty;
    }

    private static string FindLikelyGameExecutable(string installDir, string hintName)
    {
        try
        {
            var exes = Directory.EnumerateFiles(installDir, "*.exe", SearchOption.TopDirectoryOnly)
                .Where(f => !IsHelperExecutable(Path.GetFileNameWithoutExtension(f)))
                .ToArray();
            if (exes.Length == 0) return string.Empty;

            var cleanHint = Regex.Replace(hintName, "[^a-zA-Z0-9]", string.Empty);
            var best = exes.FirstOrDefault(e =>
                Regex.Replace(Path.GetFileNameWithoutExtension(e), "[^a-zA-Z0-9]", string.Empty)
                    .Contains(cleanHint, StringComparison.OrdinalIgnoreCase));
            return Path.GetFullPath(best ?? exes[0]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    internal static string NormalizePathForComparison(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        try { return Path.GetFullPath(path.Trim()); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return string.Empty; }
    }

    internal static string NormalizeProcessName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? string.Empty : name.Trim();

    private static bool IsHelperExecutable(string fileNameWithoutExt) =>
        fileNameWithoutExt.Contains("unins", StringComparison.OrdinalIgnoreCase) ||
        fileNameWithoutExt.Contains("crash", StringComparison.OrdinalIgnoreCase) ||
        fileNameWithoutExt.Contains("redist", StringComparison.OrdinalIgnoreCase) ||
        fileNameWithoutExt.Contains("setup", StringComparison.OrdinalIgnoreCase) ||
        fileNameWithoutExt.Contains("launcher", StringComparison.OrdinalIgnoreCase);
}
