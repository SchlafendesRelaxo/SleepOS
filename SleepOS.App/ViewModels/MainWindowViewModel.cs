using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SleepOS.App.Services;
using SleepOS.Core;
using SleepOS.Games;
using SleepOS.Monitoring;
using SleepOS.Optimizer;
using SleepOS.Settings;
using SleepOS.Updater;
using SleepOS.WindowsSystem;
using Application = System.Windows.Application;

namespace SleepOS.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly ISystemMonitorService _monitorService;
    private readonly IHardwareInventoryService _hardwareInventoryService;
    private readonly IDriverInventoryService _driverInventoryService;
    private readonly INetworkDiagnosticsService _networkDiagnosticsService;
    private readonly IWindowsSystemService _systemService;
    private readonly ITemporaryFilesCleanupService _cleanupService;
    private readonly ISystemCleanerService _systemCleanerService;
    private readonly IStartupItemsService _startupItemsService;
    private readonly IProcessManagementService _processManagementService;
    private readonly IGameService _gameService;
    private readonly IAppSettingsStore _settingsStore;
    private readonly IOperationHistoryStore _historyStore;
    private readonly InstalledVersionService _versionService;
    private readonly IDesktopShortcutService _desktopShortcutService;
    private readonly IWindowsStartupService _startupService;
    private readonly INotificationService _notifications;
    private readonly IDialogService _dialogs;
    private readonly FileLoggerProvider _loggerProvider;
    private readonly ILogger<MainWindowViewModel> _logger;

    private readonly MetricHistoryBuffer _historyBuffer = new(720);
    private readonly GameSessionTracker _gameSessionTracker = new();

    private readonly ConcurrentDictionary<(int ProcessId, long StartTimeTicks), ManagedProcessCandidate> _automaticEfficiencyProcesses = new();
    private readonly ConcurrentDictionary<(int ProcessId, long StartTimeTicks), ManagedProcessCandidate> _automaticMemoryPriorityProcesses = new();
    private readonly ConcurrentDictionary<(int ProcessId, long StartTimeTicks), DateTime> _automaticWorkingSetTrimmedAtUtc = new();
    private static readonly TimeSpan AutomaticWorkingSetTrimCooldown = TimeSpan.FromMinutes(30);

    private volatile bool _isClosing;
    private int _metricsRefreshInFlight;
    private int _automationInProgress;
    private DateTime _lastAutomationRunUtc = DateTime.MinValue;

    private NavPageId _currentPage = NavPageId.Dashboard;
    private string _performanceMode = "Balanced";
    private string _accentTheme = "Violet";
    private string _colorMode = "Dark";
    private bool _glassBackdropEnabled = true;
    private string _memorySaverLevel = "Balanced";
    private int _metricsRefreshSeconds = 5;
    private bool _pageAnimationsEnabled = true;
    private bool _startMinimized;
    private bool _minimizeToTrayOnClose;
    private int _startupDelaySeconds;
    private bool _restorePowerPlanOnExit;
    private bool _autoCheckUpdatesOnStartup;
    private bool _notificationsEnabled = true;
    private int _cleanupTempMinAgeDays = 30;
    private string _selectedHistoryRange = "5 minutes";
    private string _selectedChartMetric = "CPU";
    private SystemMetrics? _latestMetrics;
    private Guid? _previousPowerPlanGuid;

    public MainWindowViewModel(
        ISystemMonitorService monitorService,
        IHardwareInventoryService hardwareInventoryService,
        IDriverInventoryService driverInventoryService,
        INetworkDiagnosticsService networkDiagnosticsService,
        IWindowsSystemService systemService,
        ITemporaryFilesCleanupService cleanupService,
        ISystemCleanerService systemCleanerService,
        IStartupItemsService startupItemsService,
        IProcessManagementService processManagementService,
        IGameService gameService,
        IAppSettingsStore settingsStore,
        IOperationHistoryStore historyStore,
        InstalledVersionService versionService,
        IDesktopShortcutService desktopShortcutService,
        IWindowsStartupService startupService,
        INotificationService notifications,
        IDialogService dialogs,
        FileLoggerProvider loggerProvider,
        ILogger<MainWindowViewModel> logger)
    {
        _monitorService = monitorService;
        _hardwareInventoryService = hardwareInventoryService;
        _driverInventoryService = driverInventoryService;
        _networkDiagnosticsService = networkDiagnosticsService;
        _systemService = systemService;
        _cleanupService = cleanupService;
        _systemCleanerService = systemCleanerService;
        _startupItemsService = startupItemsService;
        _processManagementService = processManagementService;
        _gameService = gameService;
        _settingsStore = settingsStore;
        _historyStore = historyStore;
        _versionService = versionService;
        _desktopShortcutService = desktopShortcutService;
        _startupService = startupService;
        _notifications = notifications;
        _dialogs = dialogs;
        _loggerProvider = loggerProvider;
        _logger = logger;

        _notifications.StateChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(UnreadNotificationCount));
            OnPropertyChanged(nameof(HasUnreadNotifications));
            OnPropertyChanged(nameof(ActiveToast));
            OnPropertyChanged(nameof(HasActiveToast));
        };

        InitializeProcessView();
        UpdateSettings(_settingsStore.Load());
        if (!string.IsNullOrWhiteSpace(_settingsStore.LastLoadWarning))
        {
            _notifications.Push("Settings recovered", _settingsStore.LastLoadWarning, NotificationSeverity.Warning);
        }

        LoadProfiles();
        LoadOperationHistory();
        RefreshStartupStatus();
        RefreshDriveList();
        _ = RefreshMetricsAsync();
    }

    public IReadOnlyList<NavItemDescriptor> NavItems { get; } =
    [
        new(NavPageId.Dashboard, "MONITOR", "Dashboard", "\uE80F", "System overview & live telemetry", "Ctrl+1"),
        new(NavPageId.Hardware, "MONITOR", "Hardware & Drivers", "\uE772", "Components & signed Windows drivers", "Ctrl+2"),
        new(NavPageId.Network, "MONITOR", "Network", "\uE701", "Live throughput, adapters & ICMP test", "Ctrl+3"),
        new(NavPageId.GamingOptimizer, "OPTIMIZE", "Gaming Optimizer", "\uE7FC", "Game detection, library & per-game profiles", "Ctrl+4"),
        new(NavPageId.SystemOptimizer, "OPTIMIZE", "System Optimizer", "\uE9D9", "Power plans, recommendations & benchmarks", "Ctrl+5"),
        new(NavPageId.MemorySaver, "OPTIMIZE", "Memory Saver", "\uE950", "RAM breakdown & opt-in idle app rules", "Ctrl+6"),
        new(NavPageId.ProcessManager, "SYSTEM", "Process Manager", "\uE9D2", "Inspect, prioritize & manage running processes", "Ctrl+7"),
        new(NavPageId.SystemCleaner, "SYSTEM", "System Cleaner", "\uE74D", "Safe previews for temp, cache & Recycle Bin", "Ctrl+8"),
        new(NavPageId.StartupManager, "SYSTEM", "Startup Manager", "\uE7E8", "Windows sign-in entries & SleepOS autostart", "Ctrl+9"),
        new(NavPageId.Maintenance, "SYSTEM", "Maintenance Center", "\uE90F", "Windows tools, health check & report export"),
        new(NavPageId.HistoryRollback, "MANAGE", "History & Rollback", "\uE81C", "Active overrides, restore & operation log"),
        new(NavPageId.Settings, "MANAGE", "Settings", "\uE713", "Appearance, monitoring, updates & shortcuts", "Ctrl+,")
    ];

    public NavPageId CurrentPage
    {
        get => _currentPage;
        set
        {
            if (SetProperty(ref _currentPage, value))
            {
                OnPropertyChanged(nameof(CurrentPageTitle));
                OnPropertyChanged(nameof(CurrentPageSubtitle));
                OnPageNavigated(value);
            }
        }
    }

    public string CurrentPageTitle => NavItems.FirstOrDefault(n => n.Id == CurrentPage)?.Title ?? "Dashboard";
    public string CurrentPageSubtitle => NavItems.FirstOrDefault(n => n.Id == CurrentPage)?.Description ?? string.Empty;

    public ObservableCollection<AppNotification> Notifications => _notifications.Notifications;
    public int UnreadNotificationCount => _notifications.UnreadCount;
    public bool HasUnreadNotifications => UnreadNotificationCount > 0;
    public AppNotification? ActiveToast => _notifications.ActiveToast;
    public bool HasActiveToast => ActiveToast is not null;

    public ObservableCollection<DashboardMetricCard> HardwareCards { get; } = [];
    public ObservableCollection<DriveStatusInfo> SystemDrives { get; } = [];
    public ObservableCollection<RecentOptimizationEntry> RecentOptimizations { get; } = [];
    public ObservableCollection<ProcessPerformance> RunningProcesses { get; } = [];
    public ObservableCollection<GameSession> ActiveGames { get; } = [];

    public IReadOnlyList<string> AccentThemeOptions { get; } = ["Violet", "Blue", "Mint"];
    public IReadOnlyList<string> ColorModeOptions { get; } = ["Dark", "Light"];
    public IReadOnlyList<string> PerformanceModeOptions { get; } = ["Balanced", "Gaming", "Extreme Performance", "Battery Saver", "Custom"];
    public IReadOnlyList<int> MetricsRefreshOptions { get; } = [2, 5, 10, 30];
    public IReadOnlyList<int> MemorySaverInactivityOptions { get; } = [1, 5, 10, 20, 30, 60];
    public IReadOnlyList<string> MemorySaverLevelOptions { get; } = ["Moderate", "Balanced", "Maximum"];
    public IReadOnlyList<int> StartupDelayOptions { get; } = [0, 5, 10, 30, 60, 120, 300];
    public IReadOnlyList<string> GamePerformanceModeOptions { get; } = ["Balanced", "Gaming", "Extreme Performance", "Battery Saver"];
    public IReadOnlyList<string> HistoryRangeOptions { get; } = ["5 minutes", "15 minutes", "1 hour"];
    public IReadOnlyList<string> ChartMetricOptions { get; } = ["CPU", "RAM", "GPU", "Disk", "Network"];

    public IReadOnlyList<double> ChartValues { get; private set; } = Array.Empty<double>();
    public IReadOnlyList<string> ChartLabels { get; private set; } = Array.Empty<string>();
    public string ChartUnit { get; private set; } = "%";
    public bool ChartAutoScale { get; private set; }
    public string ChartSummaryText { get; private set; } = "Collecting live Windows readings...";
    public string ChartCurrentText { get; private set; } = "Waiting...";

    public string Greeting { get; private set; } = "System Cockpit Ready";
    public string SystemStatus { get; private set; } = "Nominal";
    public string SystemStatusTone { get; private set; } = "Success";
    public string GamingModeText { get; private set; } = "Gaming mode: Off";
    public string ActivePowerProfile { get; private set; } = "Balanced";
    public string CurrentProfile { get; private set; } = "Balanced";
    public string UptimeText { get; private set; } = "0d 00:00:00";
    public string ActiveVersion { get; private set; } = "v1.1.0";
    public string ProcessCountText { get; private set; } = "—";
    public string ThreadHandleSummaryText { get; private set; } = "—";
    public string MemorySummaryText { get; private set; } = "—";
    public string MemoryDetailSummaryText { get; private set; } = "—";
    public double RamUsagePercentValue { get; private set; }
    public string GpuTelemetryDetailText { get; private set; } = "Waiting for GPU sensor...";
    public string ActionStatus { get; private set; } = "Ready";
    public bool GamingModeEnabled { get; private set; }
    public bool AutoRefreshEnabled { get; private set; } = true;
    public bool AutomaticHighCpuAnalysisEnabled { get; private set; }
    public string LogDirectoryPath => _loggerProvider.LogDirectory;

    public string SelectedHistoryRange
    {
        get => _selectedHistoryRange;
        set
        {
            if (SetProperty(ref _selectedHistoryRange, value))
            {
                UpdateMainChart();
            }
        }
    }

    public string SelectedChartMetric
    {
        get => _selectedChartMetric;
        set
        {
            if (SetProperty(ref _selectedChartMetric, value))
            {
                UpdateMainChart();
            }
        }
    }

    public string AccentTheme
    {
        get => _accentTheme;
        set
        {
            var normalized = value is "Blue" or "Mint" ? value : "Violet";
            if (string.Equals(_accentTheme, normalized, StringComparison.Ordinal)) return;
            var settings = _settingsStore.Load();
            settings.AccentTheme = normalized;
            if (!SaveSettings(settings)) return;
            SetProperty(ref _accentTheme, normalized);
            ActionStatus = $"Accent theme set to {normalized}.";
            OnPropertyChanged(nameof(ActionStatus));
        }
    }

    public string ColorMode
    {
        get => _colorMode;
        set
        {
            var normalized = string.Equals(value, "Light", StringComparison.OrdinalIgnoreCase) ? "Light" : "Dark";
            if (string.Equals(_colorMode, normalized, StringComparison.Ordinal)) return;
            var settings = _settingsStore.Load();
            settings.ColorMode = normalized;
            if (!SaveSettings(settings)) return;
            SetProperty(ref _colorMode, normalized);
            ActionStatus = $"{normalized} mode enabled.";
            OnPropertyChanged(nameof(ActionStatus));
        }
    }

    public bool GlassBackdropEnabled
    {
        get => _glassBackdropEnabled;
        set
        {
            if (_glassBackdropEnabled == value) return;
            var settings = _settingsStore.Load();
            settings.GlassBackdropEnabled = value;
            if (!SaveSettings(settings)) return;
            SetProperty(ref _glassBackdropEnabled, value);
        }
    }

    public int MetricsRefreshSeconds
    {
        get => _metricsRefreshSeconds;
        set
        {
            var normalized = MetricsRefreshOptions.Contains(value) ? value : 5;
            if (_metricsRefreshSeconds == normalized) return;
            var settings = _settingsStore.Load();
            settings.MetricsRefreshSeconds = normalized;
            MarkPerformanceModeCustom(settings);
            if (!SaveSettings(settings)) return;
            SetProperty(ref _metricsRefreshSeconds, normalized);
            SetProperty(ref _performanceMode, "Custom", nameof(PerformanceMode));
            NotifyPerformanceSettingsChanged();
        }
    }

    public bool PageAnimationsEnabled
    {
        get => _pageAnimationsEnabled;
        set
        {
            if (_pageAnimationsEnabled == value) return;
            var settings = _settingsStore.Load();
            settings.PageAnimationsEnabled = value;
            MarkPerformanceModeCustom(settings);
            if (!SaveSettings(settings)) return;
            SetProperty(ref _pageAnimationsEnabled, value);
            SetProperty(ref _performanceMode, "Custom", nameof(PerformanceMode));
            NotifyPerformanceSettingsChanged();
        }
    }

    public bool MinimizeToTrayOnClose
    {
        get => _minimizeToTrayOnClose;
        set
        {
            if (_minimizeToTrayOnClose == value) return;
            var settings = _settingsStore.Load();
            settings.MinimizeToTrayOnClose = value;
            if (SaveSettings(settings)) SetProperty(ref _minimizeToTrayOnClose, value);
        }
    }

    public bool RestorePowerPlanOnExit
    {
        get => _restorePowerPlanOnExit;
        set
        {
            if (_restorePowerPlanOnExit == value) return;
            var settings = _settingsStore.Load();
            settings.RestorePowerPlanOnExit = value;
            if (SaveSettings(settings)) SetProperty(ref _restorePowerPlanOnExit, value);
        }
    }

    public bool AutoCheckUpdatesOnStartup
    {
        get => _autoCheckUpdatesOnStartup;
        set
        {
            if (_autoCheckUpdatesOnStartup == value) return;
            var settings = _settingsStore.Load();
            settings.AutoCheckUpdatesOnStartup = value;
            if (SaveSettings(settings)) SetProperty(ref _autoCheckUpdatesOnStartup, value);
        }
    }

    public bool NotificationsEnabled
    {
        get => _notificationsEnabled;
        set
        {
            if (_notificationsEnabled == value) return;
            var settings = _settingsStore.Load();
            settings.NotificationsEnabled = value;
            if (SaveSettings(settings)) SetProperty(ref _notificationsEnabled, value);
        }
    }

    public string PerformanceMode
    {
        get => _performanceMode;
        set
        {
            var normalized = NormalizePerformanceMode(value);
            if (string.Equals(_performanceMode, normalized, StringComparison.Ordinal)) return;
            var settings = _settingsStore.Load();
            settings.PerformanceMode = normalized;
            switch (normalized)
            {
                case "Balanced":
                    settings.AutoRefreshEnabled = true;
                    settings.MetricsRefreshSeconds = 5;
                    settings.PageAnimationsEnabled = true;
                    settings.GamingModeEnabled = false;
                    break;
                case "Gaming":
                    settings.AutoRefreshEnabled = true;
                    settings.MetricsRefreshSeconds = 5;
                    settings.PageAnimationsEnabled = false;
                    settings.GamingModeEnabled = true;
                    break;
                case "Extreme Performance":
                    settings.AutoRefreshEnabled = false;
                    settings.MetricsRefreshSeconds = 30;
                    settings.PageAnimationsEnabled = false;
                    settings.GamingModeEnabled = false;
                    break;
                case "Battery Saver":
                    settings.AutoRefreshEnabled = true;
                    settings.MetricsRefreshSeconds = 30;
                    settings.PageAnimationsEnabled = false;
                    settings.GamingModeEnabled = false;
                    break;
            }

            if (!SaveSettings(settings)) return;
            UpdateSettings(settings);
            NotifyPerformanceSettingsChanged();
            RecordHistory("Mode", $"Performance mode: {normalized}", $"Switched SleepOS performance mode to {normalized}.", isReversible: true);
        }
    }

    public string GamingModeStatus => GamingModeEnabled ? "On" : "Off";
    public string AutoRefreshStatus => AutoRefreshEnabled ? $"Every {MetricsRefreshSeconds}s" : "Paused";
    public string PageAnimationsStatus => PageAnimationsEnabled ? "Enabled" : "Reduced";
    public string PerformanceModeStatus => _performanceMode switch
    {
        "Gaming" => "Focuses background EcoQoS policies on opted-in idle apps during gameplay.",
        "Extreme Performance" => "Pauses background polling and animations to minimize SleepOS overhead.",
        "Battery Saver" => "Extends polling to 30s and favors memory reclamation under pressure.",
        _ => "5s live telemetry with smooth transitions. Automatic process rules remain opt-in."
    };

    [RelayCommand]
    public void Navigate(NavPageId pageId) => CurrentPage = pageId;

    [RelayCommand]
    public void DismissToast() => _notifications.DismissToast();

    [RelayCommand]
    public void MarkNotificationsRead() => _notifications.MarkAllRead();

    [RelayCommand]
    public void ClearNotifications() => _notifications.ClearAll();

    [RelayCommand]
    public void RefreshMetrics() => _ = RefreshMetricsAsync();

    public async Task RefreshMetricsAsync()
    {
        if (_isClosing || Interlocked.CompareExchange(ref _metricsRefreshInFlight, 1, 0) != 0)
        {
            return;
        }

        try
        {
            var settings = _settingsStore.Load();
            var (metrics, powerPlan, runningGames) = await Task.Run(() =>
            {
                var captured = _monitorService.Capture();
                var plan = _systemService.GetActivePowerProfile();
                var games = _gameService.GetRunningGames(settings.GameProfiles ?? []);
                return (captured, plan, games);
            });

            if (_isClosing) return;

            _latestMetrics = metrics;
            _historyBuffer.Add(metrics);

            Greeting = DateTime.Now.Hour switch
            {
                >= 5 and < 12 => "Good morning — live telemetry active",
                >= 12 and < 18 => "Good afternoon — live telemetry active",
                _ => "Good evening — live telemetry active"
            };

            GamingModeEnabled = string.Equals(_performanceMode, "Gaming", StringComparison.Ordinal);
            AutoRefreshEnabled = settings.AutoRefreshEnabled;
            GamingModeText = GamingModeEnabled ? "Gaming mode: On" : "Gaming mode: Off";
            ActivePowerProfile = powerPlan;
            CurrentProfile = settings.LastSelectedProfile;
            UptimeText = metrics.UptimeText;
            ActiveVersion = $"v{_versionService.CurrentVersion?.ToString(3) ?? "1.1.0"}";
            ProcessCountText = $"{metrics.ActiveProcessCount:N0} active";
            ThreadHandleSummaryText = $"{metrics.ThreadCount:N0} threads • {metrics.HandleCount:N0} handles";

            var ramPct = metrics.RamUsedGb is { } ru && metrics.TotalRamGb is { } rt && rt > 0
                ? Math.Clamp(ru * 100d / rt, 0d, 100d)
                : 0d;
            RamUsagePercentValue = ramPct;
            MemorySummaryText = metrics.RamUsedGb is { } u && metrics.TotalRamGb is { } t
                ? $"{u:F1} / {t:F1} GB ({ramPct:F0}%)"
                : "Unavailable";
            MemoryDetailSummaryText = metrics.RamCommittedGb is { } com && metrics.RamCommitLimitGb is { } lim
                ? $"Available: {metrics.RamAvailableGb:F1} GB • Committed: {com:F1}/{lim:F1} GB"
                : $"Available: {metrics.RamAvailableGb?.ToString("F1") ?? "N/A"} GB";

            GpuTelemetryDetailText = BuildGpuDetailText(metrics);

            SystemDrives.Clear();
            foreach (var d in metrics.Drives)
            {
                SystemDrives.Add(d);
            }

            UpdateHardwareCards(metrics, ramPct);
            UpdateMainChart();

            RunningProcesses.Clear();
            foreach (var p in metrics.RunningProcesses)
            {
                RunningProcesses.Add(p);
            }

            ActiveGames.Clear();
            foreach (var g in runningGames)
            {
                ActiveGames.Add(g);
            }

            TrackGameSessions(runningGames, metrics);

            SystemStatus = metrics.CpuUsagePercent is null && metrics.GpuUsagePercent is null
                ? "Limited Sensors"
                : metrics.CpuUsagePercent is >= 88 || metrics.GpuUsagePercent is >= 92 || ramPct >= 90
                    ? "High Load"
                    : "Nominal";
            SystemStatusTone = SystemStatus switch
            {
                "High Load" => "Warning",
                "Limited Sensors" => "Info",
                _ => "Success"
            };

            NotifyDashboardProperties();
            RefreshRecommendations(metrics);
            SchedulePerformanceAutomation(metrics, runningGames);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Metrics refresh cycle failed.");
        }
        finally
        {
            Interlocked.Exchange(ref _metricsRefreshInFlight, 0);
        }
    }

    private void UpdateHardwareCards(SystemMetrics m, double ramPct)
    {
        HardwareCards.Clear();
        HardwareCards.Add(new DashboardMetricCard
        {
            Title = "CPU Load",
            Icon = "\uE9D9",
            Value = m.CpuUsagePercent is { } c ? $"{c:F1}%" : "Unavailable",
            Detail = m.CpuTemperatureC is { } ct ? $"Temp {ct:F0} °C ({m.CpuTemperatureSource})" : "Processor utilization",
            Percent = m.CpuUsagePercent,
            Trend = _historyBuffer.GetSparkline(p => p.CpuPercent),
            TrendSummary = _historyBuffer.GetRangeSummary(p => p.CpuPercent, "%")
        });

        HardwareCards.Add(new DashboardMetricCard
        {
            Title = "Memory (RAM)",
            Icon = "\uE950",
            Value = m.RamUsedGb is { } ru ? $"{ru:F1} GB" : "Unavailable",
            Detail = m.TotalRamGb is { } rt ? $"{ramPct:F0}% of {rt:F1} GB used" : "Memory unavailable",
            Percent = ramPct,
            Trend = _historyBuffer.GetSparkline(p => p.RamPercent),
            TrendSummary = _historyBuffer.GetRangeSummary(p => p.RamPercent, "%")
        });

        HardwareCards.Add(new DashboardMetricCard
        {
            Title = "GPU Engine",
            Icon = "\uE7F4",
            Value = m.GpuUsagePercent is { } g ? $"{g:F0}%" : "Unavailable",
            Detail = BuildGpuCardDetail(m),
            Percent = m.GpuUsagePercent,
            Trend = _historyBuffer.GetSparkline(p => p.GpuPercent),
            TrendSummary = _historyBuffer.GetRangeSummary(p => p.GpuPercent, "%")
        });

        HardwareCards.Add(new DashboardMetricCard
        {
            Title = "GPU Temp",
            Icon = "\uE9CA",
            Value = m.GpuTemperatureC is { } gt ? $"{gt:F0} °C" : "Unavailable",
            Detail = m.GpuPowerWatts is { } pw ? $"{pw:F0} W • {m.GpuClockMhz:F0} MHz" : (m.GpuTelemetrySource ?? "No GPU temp sensor"),
            Percent = m.GpuTemperatureC is { } gtPct ? Math.Clamp(gtPct, 0, 100) : null,
            Trend = _historyBuffer.GetSparkline(p => p.GpuTempC),
            TrendSummary = _historyBuffer.GetRangeSummary(p => p.GpuTempC, " °C")
        });

        HardwareCards.Add(new DashboardMetricCard
        {
            Title = "Storage I/O",
            Icon = "\uEDA2",
            Value = m.DiskActivePercent is { } da ? $"{da:F0}%" : (m.DiskUsagePercent is { } du ? $"{du:F0}% full" : "Unavailable"),
            Detail = m.DiskReadMbPerSec is { } r && m.DiskWriteMbPerSec is { } w
                ? $"R {r:F1} • W {w:F1} MB/s"
                : "Physical disk activity",
            Percent = m.DiskActivePercent ?? m.DiskUsagePercent,
            Trend = _historyBuffer.GetSparkline(p => p.DiskActivePercent),
            TrendSummary = _historyBuffer.GetRangeSummary(p => p.DiskActivePercent, "%")
        });

        var totalNet = (m.DownloadMbps ?? 0) + (m.UploadMbps ?? 0);
        HardwareCards.Add(new DashboardMetricCard
        {
            Title = "Network",
            Icon = "\uE701",
            Value = m.DownloadMbps is { } dl ? $"{dl:F1} Mbps" : "Measuring...",
            Detail = m.UploadMbps is { } ul ? $"Up {ul:F1} Mbps • Active NICs" : "Waiting for delta sample",
            Percent = m.DownloadMbps is not null ? Math.Clamp(totalNet, 0, 100) : null,
            Trend = _historyBuffer.GetSparkline(p => p.DownloadMbps),
            TrendSummary = _historyBuffer.GetRangeSummary(p => p.DownloadMbps, " Mbps")
        });
    }

    private static string BuildGpuCardDetail(SystemMetrics m)
    {
        if (m.VramUsedGb is { } vu && m.TotalVramGb is { } vt)
            return $"VRAM {vu:F1} / {vt:F1} GB";
        if (m.VramUsedGb is { } vuOnly)
            return $"VRAM {vuOnly:F1} GB dedicated";
        return m.GpuTelemetrySource ?? "Engine load";
    }

    private static string BuildGpuDetailText(SystemMetrics m)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(m.GpuTelemetrySource)) parts.Add(m.GpuTelemetrySource);
        if (m.VramUsedGb is { } vu && m.TotalVramGb is { } vt) parts.Add($"VRAM {vu:F2}/{vt:F1} GB");
        if (m.GpuPowerWatts is { } pw) parts.Add($"{pw:F1} W");
        if (m.GpuClockMhz is { } clk) parts.Add($"{clk:F0} MHz");
        return parts.Count > 0 ? string.Join(" • ", parts) : "No GPU telemetry reported";
    }

    private void UpdateMainChart()
    {
        var window = SelectedHistoryRange switch
        {
            "15 minutes" => TimeSpan.FromMinutes(15),
            "1 hour" => TimeSpan.FromHours(1),
            _ => TimeSpan.FromMinutes(5)
        };

        Func<MetricPoint, double?> selector = SelectedChartMetric switch
        {
            "RAM" => p => p.RamPercent,
            "GPU" => p => p.GpuPercent,
            "Disk" => p => p.DiskActivePercent,
            "Network" => p => p.DownloadMbps,
            _ => p => p.CpuPercent
        };

        ChartUnit = SelectedChartMetric == "Network" ? "Mbps" : "%";
        ChartAutoScale = SelectedChartMetric == "Network";

        var points = _historyBuffer.GetRange(window)
            .Select(p => (p.CapturedAt, Value: selector(p)))
            .Where(x => x.Value.HasValue)
            .ToArray();

        ChartValues = points.Select(p => p.Value!.Value).ToArray();
        ChartLabels = points.Select(p => p.CapturedAt.ToLocalTime().ToString("HH:mm:ss")).ToArray();
        ChartCurrentText = points.Length > 0 ? $"{points[^1].Value:F1} {ChartUnit}" : "Waiting...";
        ChartSummaryText = points.Length < 2
            ? $"Collecting real {SelectedChartMetric} samples ({SelectedHistoryRange})..."
            : $"{points.Length:N0} real {SelectedChartMetric} readings • {SelectedHistoryRange} • min {ChartValues.Min():F1} {ChartUnit} • max {ChartValues.Max():F1} {ChartUnit}";

        OnPropertyChanged(nameof(ChartValues));
        OnPropertyChanged(nameof(ChartLabels));
        OnPropertyChanged(nameof(ChartUnit));
        OnPropertyChanged(nameof(ChartAutoScale));
        OnPropertyChanged(nameof(ChartCurrentText));
        OnPropertyChanged(nameof(ChartSummaryText));
    }

    private void NotifyDashboardProperties()
    {
        OnPropertyChanged(nameof(Greeting));
        OnPropertyChanged(nameof(SystemStatus));
        OnPropertyChanged(nameof(SystemStatusTone));
        OnPropertyChanged(nameof(GamingModeText));
        OnPropertyChanged(nameof(ActivePowerProfile));
        OnPropertyChanged(nameof(CurrentProfile));
        OnPropertyChanged(nameof(UptimeText));
        OnPropertyChanged(nameof(ActiveVersion));
        OnPropertyChanged(nameof(ProcessCountText));
        OnPropertyChanged(nameof(ThreadHandleSummaryText));
        OnPropertyChanged(nameof(MemorySummaryText));
        OnPropertyChanged(nameof(MemoryDetailSummaryText));
        OnPropertyChanged(nameof(RamUsagePercentValue));
        OnPropertyChanged(nameof(GpuTelemetryDetailText));
    }

    private void OnPageNavigated(NavPageId page)
    {
        switch (page)
        {
            case NavPageId.ProcessManager when ManageableProcesses.Count == 0:
                _ = ScanAllProcessesAsync();
                break;
            case NavPageId.StartupManager when StartupItems.Count == 0:
                LoadStartupItems();
                break;
            case NavPageId.SystemCleaner when CleanerCategories.Count == 0:
                _ = ScanCleanerAsync();
                break;
            case NavPageId.HistoryRollback:
                RefreshActiveRollbacks();
                break;
            case NavPageId.Hardware when HardwareInventory.Count == 0:
                _ = ScanHardwareAsync();
                break;
            case NavPageId.Network when NetworkAdapters.Count == 0:
                ScanNetworkAdapters();
                break;
        }
    }

    public void RestorePerformancePolicies()
    {
        _isClosing = true;
        try { _processManagementService.RestoreEfficiencyModes(); } catch (Exception ex) { _logger.LogWarning(ex, "EcoQoS restore failed on exit."); }
        try { _processManagementService.RestoreMemoryPriorities(); } catch (Exception ex) { _logger.LogWarning(ex, "Memory priority restore failed on exit."); }
        try { _processManagementService.RestoreProcessPriorities(); } catch (Exception ex) { _logger.LogWarning(ex, "Priority restore failed on exit."); }

        if (RestorePowerPlanOnExit && _previousPowerPlanGuid is { } prevGuid)
        {
            try { _systemService.SetPowerSchemeByGuid(prevGuid); } catch (Exception ex) { _logger.LogWarning(ex, "Power plan restore failed on exit."); }
        }
    }

    private bool SaveSettings(AppSettings settings)
    {
        try
        {
            _settingsStore.Save(settings);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ActionStatus = $"Could not save settings: {ex.Message}";
            OnPropertyChanged(nameof(ActionStatus));
            return false;
        }
    }

    private void UpdateSettings(AppSettings settings)
    {
        _performanceMode = NormalizePerformanceMode(settings.PerformanceMode);
        GamingModeEnabled = string.Equals(_performanceMode, "Gaming", StringComparison.Ordinal);
        AutoRefreshEnabled = settings.AutoRefreshEnabled;
        GamingModeText = GamingModeEnabled ? "Gaming mode: On" : "Gaming mode: Off";
        CurrentProfile = settings.LastSelectedProfile;
        _accentTheme = settings.AccentTheme is "Blue" or "Mint" ? settings.AccentTheme : "Violet";
        _colorMode = string.Equals(settings.ColorMode, "Light", StringComparison.OrdinalIgnoreCase) ? "Light" : "Dark";
        _glassBackdropEnabled = settings.GlassBackdropEnabled;
        _metricsRefreshSeconds = MetricsRefreshOptions.Contains(settings.MetricsRefreshSeconds) ? settings.MetricsRefreshSeconds : 5;
        _pageAnimationsEnabled = settings.PageAnimationsEnabled;
        AutoStartEnabled = settings.AutoStartEnabled;
        _startMinimized = settings.StartMinimized;
        _minimizeToTrayOnClose = settings.MinimizeToTrayOnClose;
        _startupDelaySeconds = StartupDelayOptions.Contains(settings.StartupDelaySeconds) ? settings.StartupDelaySeconds : 0;
        _restorePowerPlanOnExit = settings.RestorePowerPlanOnExit;
        _autoCheckUpdatesOnStartup = settings.AutoCheckUpdatesOnStartup;
        _notificationsEnabled = settings.NotificationsEnabled;
        _cleanupTempMinAgeDays = Math.Clamp(settings.CleanupTempMinAgeDays, 1, 365);
        AutomaticMemorySaverEnabled = settings.AutomaticMemorySaverEnabled;
        _memorySaverLevel = settings.MemorySaverLevel is "Moderate" or "Maximum" ? settings.MemorySaverLevel : "Balanced";
        AutomaticGamingModeEnabled = settings.AutomaticGamingModeEnabled;
        AutomaticHighCpuAnalysisEnabled = settings.AutomaticHighCpuAnalysisEnabled;

        ManagedApplications.Clear();
        foreach (var rule in settings.ManagedApplications ?? [])
        {
            if (!string.IsNullOrWhiteSpace(rule.ExecutablePath)) ManagedApplications.Add(rule);
        }

        UpdateGameProcessProfiles(settings.GameProfiles ?? []);

        BenchmarkHistory.Clear();
        foreach (var record in (settings.BenchmarkHistory ?? []).TakeLast(25).Reverse())
        {
            BenchmarkHistory.Add(record);
        }

        GameSessionHistory.Clear();
        foreach (var session in (settings.GameSessionHistory ?? []).TakeLast(25).Reverse())
        {
            GameSessionHistory.Add(session);
        }
    }

    private static void MarkPerformanceModeCustom(AppSettings settings)
    {
        settings.PerformanceMode = "Custom";
        settings.GamingModeEnabled = false;
    }

    private static string NormalizePerformanceMode(string? mode) => mode?.Trim().ToLowerInvariant() switch
    {
        "balanced" => "Balanced",
        "gaming" or "game focus" => "Gaming",
        "extreme performance" => "Extreme Performance",
        "battery saver" or "low activity" => "Battery Saver",
        "custom" => "Custom",
        _ => "Balanced"
    };

    private void NotifyPerformanceSettingsChanged()
    {
        OnPropertyChanged(nameof(PerformanceMode));
        OnPropertyChanged(nameof(PerformanceModeStatus));
        OnPropertyChanged(nameof(MetricsRefreshSeconds));
        OnPropertyChanged(nameof(AutoRefreshEnabled));
        OnPropertyChanged(nameof(AutoRefreshStatus));
        OnPropertyChanged(nameof(PageAnimationsEnabled));
        OnPropertyChanged(nameof(PageAnimationsStatus));
        OnPropertyChanged(nameof(GamingModeEnabled));
        OnPropertyChanged(nameof(GamingModeStatus));
        OnPropertyChanged(nameof(GamingModeText));
    }

    [RelayCommand]
    public void ToggleGamingMode() => PerformanceMode = GamingModeEnabled ? "Balanced" : "Gaming";

    [RelayCommand]
    public void ToggleAutoRefresh()
    {
        var settings = _settingsStore.Load();
        settings.AutoRefreshEnabled = !settings.AutoRefreshEnabled;
        MarkPerformanceModeCustom(settings);
        if (!SaveSettings(settings)) return;
        AutoRefreshEnabled = settings.AutoRefreshEnabled;
        SetProperty(ref _performanceMode, "Custom", nameof(PerformanceMode));
        NotifyPerformanceSettingsChanged();
    }

    [RelayCommand]
    public void TogglePageAnimations() => PageAnimationsEnabled = !PageAnimationsEnabled;

    [RelayCommand]
    public void ToggleAutomaticHighCpuAnalysis()
    {
        var settings = _settingsStore.Load();
        settings.AutomaticHighCpuAnalysisEnabled = !settings.AutomaticHighCpuAnalysisEnabled;
        if (SaveSettings(settings))
        {
            AutomaticHighCpuAnalysisEnabled = settings.AutomaticHighCpuAnalysisEnabled;
            OnPropertyChanged(nameof(AutomaticHighCpuAnalysisEnabled));
        }
    }

    private static void RunOnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(action);
        }
        else
        {
            action();
        }
    }
}
