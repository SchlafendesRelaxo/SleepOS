using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.Input;
using SleepOS.Core;
using SleepOS.Games;

namespace SleepOS.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    public ObservableCollection<GamePerformanceProfile> GameProcessProfiles { get; } = [];
    public ObservableCollection<InstalledGameInfo> DiscoveredGames { get; } = [];
    public ObservableCollection<GameSessionRecord> GameSessionHistory { get; } = [];

    public string GameProfileStatus { get; private set; } = "Scan installed games or add an executable to create a custom profile.";
    public string GameDiscoveryStatus { get; private set; } = "Scan Steam, Epic Games, or GOG Galaxy libraries (read-only).";
    public bool IsScanningGames { get; private set; }
    public bool AutomaticGamingModeEnabled { get; private set; }

    public int ActiveGamesCount => ActiveGames.Count(g => string.Equals(g.Status, "Running", StringComparison.OrdinalIgnoreCase));

    [RelayCommand]
    public async Task DiscoverInstalledGamesAsync()
    {
        if (IsScanningGames) return;
        IsScanningGames = true;
        GameDiscoveryStatus = "Scanning Steam, Epic Games, and GOG libraries...";
        OnPropertyChanged(nameof(IsScanningGames));
        OnPropertyChanged(nameof(GameDiscoveryStatus));

        try
        {
            var profiles = _settingsStore.Load().GameProfiles ?? [];
            var found = await _gameService.DiscoverInstalledGamesAsync(profiles);
            DiscoveredGames.Clear();
            foreach (var game in found)
            {
                DiscoveredGames.Add(game);
            }

            GameDiscoveryStatus = found.Count == 0
                ? "No Steam, Epic, or GOG manifests found in default locations. You can still browse any .exe manually."
                : $"Found {found.Count:N0} installed game(s) across local libraries.";
        }
        catch (Exception ex)
        {
            GameDiscoveryStatus = $"Game library scan failed: {ex.Message}";
        }
        finally
        {
            IsScanningGames = false;
            OnPropertyChanged(nameof(IsScanningGames));
            OnPropertyChanged(nameof(GameDiscoveryStatus));
            OnPropertyChanged(nameof(DiscoveredGames));
        }
    }

    [RelayCommand]
    public void AddGameFromFile()
    {
        var path = _dialogs.PickExecutableFile("Select game executable (.exe)");
        if (string.IsNullOrWhiteSpace(path)) return;

        var profile = GameService.ValidateGameProfile(new GamePerformanceProfile
        {
            ExecutablePath = path,
            ProcessName = Path.GetFileNameWithoutExtension(path),
            DisplayName = Path.GetFileNameWithoutExtension(path),
            Source = "Manual",
            PerformanceMode = "Gaming",
            EnableBackgroundEcoQoS = true,
            AutoActivate = true,
            Enabled = true
        });

        AddOrUpdateGameProfile(profile);
    }

    [RelayCommand]
    public void AddInstalledGameProfile(InstalledGameInfo? game)
    {
        if (game is null) return;
        var exePath = game.ExecutablePath;
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            exePath = _dialogs.PickExecutableFile($"Select executable for {game.DisplayName}") ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(exePath)) return;

        var profile = GameService.ValidateGameProfile(new GamePerformanceProfile
        {
            ExecutablePath = exePath,
            ProcessName = Path.GetFileNameWithoutExtension(exePath),
            DisplayName = game.DisplayName,
            Source = game.StoreSource,
            PerformanceMode = "Gaming",
            EnableBackgroundEcoQoS = true,
            AutoActivate = true,
            Enabled = true
        });

        game.HasProfile = true;
        AddOrUpdateGameProfile(profile);
    }

    [RelayCommand]
    public void AddSelectedToGameProfiles()
    {
        var selected = SelectedStoppableProcesses;
        if (selected.Count == 0)
        {
            GameProfileStatus = "Select one or more running app processes in Process Manager first.";
            OnPropertyChanged(nameof(GameProfileStatus));
            return;
        }

        foreach (var process in selected)
        {
            if (string.IsNullOrWhiteSpace(process.ExecutablePath)) continue;
            AddOrUpdateGameProfile(GameService.ValidateGameProfile(new GamePerformanceProfile
            {
                ExecutablePath = process.ExecutablePath,
                ProcessName = process.Name,
                DisplayName = process.ProductDescription,
                Source = "Running Process",
                PerformanceMode = "Gaming",
                EnableBackgroundEcoQoS = true,
                AutoActivate = true,
                Enabled = true
            }), silentNotification: true);
        }

        _notifications.Push("Game profiles updated", $"Added {selected.Count:N0} process(es) to Gaming Optimizer.", NotificationSeverity.Success);
    }

    [RelayCommand]
    public void RemoveGameProcessProfile(GamePerformanceProfile? profile)
    {
        if (profile is null) return;
        var settings = _settingsStore.Load();
        settings.GameProfiles ??= [];
        settings.GameProfiles.RemoveAll(candidate =>
            string.Equals(candidate.ExecutablePath, profile.ExecutablePath, StringComparison.OrdinalIgnoreCase));
        if (!SaveSettings(settings)) return;

        UpdateGameProcessProfiles(settings.GameProfiles);
        GameProfileStatus = $"Removed {profile.DisplayName} from custom game profiles.";
        OnPropertyChanged(nameof(GameProfileStatus));
    }

    [RelayCommand]
    public void SaveGameProfiles()
    {
        var settings = _settingsStore.Load();
        settings.GameProfiles = GameProcessProfiles
            .Where(p => !string.IsNullOrWhiteSpace(p.ExecutablePath))
            .Select(GameService.ValidateGameProfile)
            .DistinctBy(p => p.ExecutablePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (!SaveSettings(settings)) return;

        GameProfileStatus = $"Saved {settings.GameProfiles.Count:N0} game profile(s).";
        OnPropertyChanged(nameof(GameProfileStatus));
        _notifications.Push("Game profiles saved", GameProfileStatus, NotificationSeverity.Success);
    }

    [RelayCommand]
    public void ToggleAutomaticGamingMode()
    {
        var settings = _settingsStore.Load();
        settings.AutomaticGamingModeEnabled = !settings.AutomaticGamingModeEnabled;
        if (!SaveSettings(settings)) return;

        AutomaticGamingModeEnabled = settings.AutomaticGamingModeEnabled;
        ActionStatus = AutomaticGamingModeEnabled
            ? "Automatic gaming detection enabled. Policies restore automatically when games exit."
            : "Automatic gaming detection disabled.";
        OnPropertyChanged(nameof(AutomaticGamingModeEnabled));
        OnPropertyChanged(nameof(ActionStatus));
        RecordHistory("Gaming", "Automatic gaming detection", ActionStatus, isReversible: true);
    }

    private void AddOrUpdateGameProfile(GamePerformanceProfile profile, bool silentNotification = false)
    {
        var settings = _settingsStore.Load();
        settings.GameProfiles ??= [];
        settings.GameProfiles.RemoveAll(p =>
            string.Equals(p.ExecutablePath, profile.ExecutablePath, StringComparison.OrdinalIgnoreCase));
        settings.GameProfiles.Add(profile);

        if (!SaveSettings(settings)) return;
        UpdateGameProcessProfiles(settings.GameProfiles);
        GameProfileStatus = $"Saved profile for {profile.DisplayName} ({profile.PerformanceMode}).";
        OnPropertyChanged(nameof(GameProfileStatus));
        if (!silentNotification)
        {
            _notifications.Push("Game profile saved", GameProfileStatus, NotificationSeverity.Success);
        }
    }

    private void UpdateGameProcessProfiles(IEnumerable<GamePerformanceProfile> profiles)
    {
        GameProcessProfiles.Clear();
        foreach (var profile in profiles
                     .Where(p => !string.IsNullOrWhiteSpace(p.ExecutablePath))
                     .Select(GameService.ValidateGameProfile)
                     .DistinctBy(p => p.ExecutablePath, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase))
        {
            GameProcessProfiles.Add(profile);
        }

        OnPropertyChanged(nameof(GameProcessProfiles));
    }

    private void TrackGameSessions(IReadOnlyList<GameSession> runningGames, SystemMetrics metrics)
    {
        OnPropertyChanged(nameof(ActiveGamesCount));

        var snapshot = new PerformanceBenchmarkRecord
        {
            CapturedAt = metrics.CapturedAt,
            Label = "Session Snapshot",
            CpuUsagePercent = metrics.CpuUsagePercent,
            GpuUsagePercent = metrics.GpuUsagePercent,
            GpuTemperatureC = metrics.GpuTemperatureC,
            DiskUsagePercent = metrics.DiskUsagePercent,
            RamUsedGb = metrics.RamUsedGb,
            TotalRamGb = metrics.TotalRamGb,
            TotalProcessCount = metrics.ActiveProcessCount,
            SystemState = SystemStatus
        };

        var update = _gameSessionTracker.StartOrUpdateSessions(runningGames, DateTimeOffset.Now, snapshot);
        if (update.StartedSessions.Count > 0)
        {
            foreach (var s in update.StartedSessions)
            {
                RecordHistory("Gaming", $"Game session started: {s.GameName}", $"Detected active game ({s.PerformanceMode}).", isReversible: true);
            }
        }

        if (update.EndedSessions.Count > 0)
        {
            var settings = _settingsStore.Load();
            settings.GameSessionHistory ??= [];
            foreach (var ended in update.EndedSessions)
            {
                settings.GameSessionHistory.Add(ended);
                GameSessionHistory.Insert(0, ended);
                while (GameSessionHistory.Count > 25) GameSessionHistory.RemoveAt(GameSessionHistory.Count - 1);
                RecordHistory("Gaming", $"Game session ended: {ended.GameName}",
                    $"Played for {TimeSpan.FromSeconds(ended.DurationSeconds):hh\\:mm\\:ss}.", isReversible: false);
            }

            settings.GameSessionHistory = settings.GameSessionHistory.TakeLast(25).ToList();
            SaveSettings(settings);
            OnPropertyChanged(nameof(GameSessionHistory));
        }
    }
}
