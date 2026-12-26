namespace SleepOS.Core;

public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 2;
    public bool GamingModeEnabled { get; set; }
    public bool AutoRefreshEnabled { get; set; } = true;
    public string LastSelectedProfile { get; set; } = "Balanced";
    public string? LastPowerPlanGuid { get; set; }
    public string AccentTheme { get; set; } = "Violet";
    public string ColorMode { get; set; } = "Dark";
    public bool GlassBackdropEnabled { get; set; } = true;
    public int MetricsRefreshSeconds { get; set; } = 5;
    public bool PageAnimationsEnabled { get; set; } = true;
    public string PerformanceMode { get; set; } = "Balanced";
    public bool AutoStartEnabled { get; set; }
    public bool StartMinimized { get; set; }
    public bool MinimizeToTrayOnClose { get; set; }
    public int StartupDelaySeconds { get; set; }
    public bool AutomaticMemorySaverEnabled { get; set; }
    public string MemorySaverLevel { get; set; } = "Balanced";
    public bool AutomaticGamingModeEnabled { get; set; }
    public bool AutomaticHighCpuAnalysisEnabled { get; set; }
    public bool RestorePowerPlanOnExit { get; set; }
    public bool AutoCheckUpdatesOnStartup { get; set; }
    public bool NotificationsEnabled { get; set; } = true;
    public bool ShowProtectedProcesses { get; set; }
    public int CleanupTempMinAgeDays { get; set; } = 30;
    public string DefaultReportFormat { get; set; } = "Markdown";
    public List<ApplicationPerformanceRule> ManagedApplications { get; set; } = [];
    public List<GamePerformanceProfile> GameProfiles { get; set; } = [];
    public List<PerformanceBenchmarkRecord> BenchmarkHistory { get; set; } = [];
    public List<GameSessionRecord> GameSessionHistory { get; set; } = [];
}

public sealed class ApplicationPerformanceRule
{
    public string ExecutablePath { get; set; } = string.Empty;
    public string ProcessName { get; set; } = string.Empty;
    public int InactivityMinutes { get; set; } = 10;
    public bool Enabled { get; set; } = true;
    public bool TrimWorkingSetOnHighMemory { get; set; } = true;
    public bool LowerCpuPriorityWhenIdle { get; set; }
    public string Notes { get; set; } = string.Empty;
}

public sealed class PerformanceBenchmarkRecord
{
    public DateTimeOffset CapturedAt { get; set; }
    public string Label { get; set; } = string.Empty;
    public double? CpuUsagePercent { get; set; }
    public double? GpuUsagePercent { get; set; }
    public double? GpuTemperatureC { get; set; }
    public double? DiskUsagePercent { get; set; }
    public double? RamUsedGb { get; set; }
    public double? TotalRamGb { get; set; }
    public int TotalProcessCount { get; set; }
    public int BackgroundProcessCount { get; set; }
    public int UninspectedProcessCount { get; set; }
    public string SystemState { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
}

public sealed class GamePerformanceProfile
{
    public string ExecutablePath { get; set; } = string.Empty;
    public string ProcessName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Source { get; set; } = "Manual";
    public string PerformanceMode { get; set; } = "Gaming";
    public string? PowerPlanGuid { get; set; }
    public bool EnableBackgroundEcoQoS { get; set; } = true;
    public bool EnableMemoryPriorityReduction { get; set; }
    public bool EnableWorkingSetTrimOnLaunch { get; set; }
    public string TargetProcessPriority { get; set; } = "Normal";
    public bool AutoActivate { get; set; } = true;
    public bool Enabled { get; set; } = true;
    public string Notes { get; set; } = string.Empty;
    public DateTimeOffset? LastPlayedAt { get; set; }
    public double? LastSessionDurationSeconds { get; set; }
}

public sealed class InstalledGameInfo
{
    public string DisplayName { get; set; } = string.Empty;
    public string StoreSource { get; set; } = "Manual";
    public string InstallDirectory { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    public string ProcessName { get; set; } = string.Empty;
    public string AppId { get; set; } = string.Empty;
    public long? SizeBytes { get; set; }
    public bool HasProfile { get; set; }
}

public sealed class GameSessionRecord
{
    public string GameName { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    public string PerformanceMode { get; set; } = "Gaming";
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public double DurationSeconds { get; set; }
    public PerformanceBenchmarkRecord? BeforeSnapshot { get; set; }
    public PerformanceBenchmarkRecord? AfterSnapshot { get; set; }
    public string AppliedActionsSummary { get; set; } = string.Empty;
}

public sealed class SystemMetrics
{
    public DateTimeOffset CapturedAt { get; set; } = DateTimeOffset.Now;
    public double? CpuUsagePercent { get; set; }
    public double? CpuTemperatureC { get; set; }
    public string? CpuTemperatureSource { get; set; }
    public double? GpuUsagePercent { get; set; }
    public double? GpuTemperatureC { get; set; }
    public string? GpuTelemetrySource { get; set; }
    public double? GpuPowerWatts { get; set; }
    public double? GpuClockMhz { get; set; }
    public double? RamUsedGb { get; set; }
    public double? RamAvailableGb { get; set; }
    public double? TotalRamGb { get; set; }
    public double? RamCommittedGb { get; set; }
    public double? RamCommitLimitGb { get; set; }
    public double? PagefileUsedGb { get; set; }
    public double? PagefileTotalGb { get; set; }
    public double? VramUsedGb { get; set; }
    public double? TotalVramGb { get; set; }
    public double? DiskUsagePercent { get; set; }
    public double? DiskActivePercent { get; set; }
    public double? DiskReadMbPerSec { get; set; }
    public double? DiskWriteMbPerSec { get; set; }
    public double? DownloadMbps { get; set; }
    public double? UploadMbps { get; set; }
    public int ActiveProcessCount { get; set; }
    public int ThreadCount { get; set; }
    public int HandleCount { get; set; }
    public string UptimeText { get; set; } = "0:00:00";
    public TimeSpan Uptime { get; set; }
    public IReadOnlyList<DriveStatusInfo> Drives { get; set; } = Array.Empty<DriveStatusInfo>();
    public IReadOnlyList<ProcessPerformance> RunningProcesses { get; set; } = Array.Empty<ProcessPerformance>();
}

public sealed record DriveStatusInfo(
    string Name,
    string Label,
    string Format,
    string DriveType,
    long TotalBytes,
    long FreeBytes)
{
    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);
    public double UsedPercent => TotalBytes <= 0 ? 0 : Math.Clamp(UsedBytes * 100d / TotalBytes, 0d, 100d);
    public double TotalGb => TotalBytes / (1024d * 1024d * 1024d);
    public double FreeGb => FreeBytes / (1024d * 1024d * 1024d);
    public double UsedGb => UsedBytes / (1024d * 1024d * 1024d);
    public string SummaryText => TotalBytes <= 0
        ? "Unavailable"
        : $"{UsedGb:F1} / {TotalGb:F1} GB ({UsedPercent:F0}%)";
}

public sealed class ProcessPerformance
{
    public string Name { get; set; } = string.Empty;
    public int ProcessId { get; set; }
    public double MemoryMb { get; set; }
    public double PrivateMemoryMb { get; set; }
    public double? CpuUsagePercent { get; set; }
    public double? DiskReadKbPerSec { get; set; }
    public double? DiskWriteKbPerSec { get; set; }
    public string CpuUsageText => CpuUsagePercent is { } cpu ? $"{cpu:F1}% CPU" : "CPU N/A";
    public string Priority { get; set; } = "Unavailable";
    public string ExecutablePath { get; set; } = string.Empty;
    public bool HasVisibleWindow { get; set; }
    public bool IsProtected { get; set; }
    public bool HasEcoQoS { get; set; }
}

public sealed class OptimizationProfile
{
    public string Name { get; set; } = string.Empty;
    public string PlanName { get; set; } = string.Empty;
    public string? SchemeGuid { get; set; }
    public string Description { get; set; } = string.Empty;
    public string ExpectedImpact { get; set; } = string.Empty;
    public string ChangeSummary { get; set; } = string.Empty;
    public string Risks { get; set; } = string.Empty;
    public bool IsReversible { get; set; } = true;
    public bool IsBuiltIn { get; set; } = true;
}

public sealed record PowerSchemeInfo(
    Guid SchemeGuid,
    string Name,
    string Description,
    bool IsActive);

public enum OptimizationRiskLevel
{
    Low,
    Medium,
    High
}

public sealed record OptimizationRecommendation(
    string Id,
    string Category,
    string Title,
    string Reason,
    string WhatItChanges,
    string ExpectedEffect,
    string Risks,
    OptimizationRiskLevel RiskLevel,
    bool RequiresConfirmation,
    bool IsReversible,
    string ActionId,
    string ActionLabel);

public enum CleanupCategoryKind
{
    UserTemp,
    WindowsErrorReports,
    ShaderCache,
    ThumbnailCache,
    BrowserCacheAnalysis,
    RecycleBin
}

public sealed record CleanupFileEntry(
    string FilePath,
    string FileName,
    long SizeBytes,
    DateTimeOffset LastModifiedUtc,
    CleanupCategoryKind Category);

public sealed class CleanupCategoryPreview
{
    public CleanupCategoryKind Category { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string SafetyNote { get; init; } = string.Empty;
    public bool IsSelected { get; set; }
    public bool RequiresExplicitConsent { get; init; }
    public bool IsAnalysisOnly { get; init; }
    public long TotalBytes { get; init; }
    public int FileCount { get; init; }
    public int SkippedItems { get; init; }
    public IReadOnlyList<CleanupFileEntry> SampleFiles { get; init; } = Array.Empty<CleanupFileEntry>();
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

public sealed record RecycleBinStatus(long SizeBytes, long ItemCount, bool IsAvailable, string? Warning = null);

public enum StartupItemScope
{
    CurrentUserRegistry,
    LocalMachineRegistry,
    CurrentUserFolder,
    CommonFolder
}

public sealed class StartupItemInfo
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Command { get; init; } = string.Empty;
    public string ExecutablePath { get; init; } = string.Empty;
    public string Publisher { get; init; } = string.Empty;
    public StartupItemScope Scope { get; init; }
    public string ScopeLabel { get; init; } = string.Empty;
    public string ImpactEstimate { get; init; } = "Unknown";
    public bool IsEnabled { get; set; }
    public bool CanModify { get; init; }
    public string ReadOnlyReason { get; init; } = string.Empty;
}

public sealed class OperationHistoryEntry
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
    public string Category { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public string WhatChanged { get; init; } = string.Empty;
    public string PreviousValue { get; init; } = string.Empty;
    public string NewValue { get; init; } = string.Empty;
    public bool IsReversible { get; init; }
    public bool IsRolledBack { get; set; }
    public string RollbackKey { get; init; } = string.Empty;
    public string Status { get; init; } = "Applied";
}

public sealed record RollbackEntry(
    string Key,
    string Kind,
    string TargetName,
    int? ProcessId,
    string PreviousState,
    string CurrentState,
    DateTimeOffset AppliedAt,
    string Detail);

public enum NotificationSeverity
{
    Info,
    Success,
    Warning,
    Error
}

public sealed class AppNotification
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
    public NotificationSeverity Severity { get; init; } = NotificationSeverity.Info;
    public string Title { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public bool IsRead { get; set; }
}

public sealed class DashboardMetricCard
{
    public string Title { get; set; } = string.Empty;
    public string Icon { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public string Accent { get; set; } = "#A020F0";
    public double? Percent { get; set; }
    public IReadOnlyList<double> Trend { get; set; } = Array.Empty<double>();
    public string TrendSummary { get; set; } = "Waiting for readings.";
}

public sealed class RecentOptimizationEntry
{
    public string Title { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
    public string Category { get; set; } = "System";
}

public sealed class GameSession
{
    public string Name { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Status { get; set; } = "Running";
    public string Path { get; set; } = string.Empty;
    public string PerformanceMode { get; set; } = "Gaming";
    public int? ProcessId { get; set; }
    public DateTimeOffset? DetectedAt { get; set; }
    public bool IsCustomProfile { get; set; }
}

public sealed record HardwareInventoryItem(string Category, string Name, string Details);

public sealed record HardwareInventoryReport(
    DateTimeOffset CapturedAt,
    IReadOnlyList<HardwareInventoryItem> Items,
    IReadOnlyList<string> Warnings);

public sealed record DriverInfo(
    string DeviceName,
    string DeviceClass,
    string Provider,
    string DriverVersion,
    string DriverDate,
    bool IsSigned);

public sealed record DriverInventoryReport(
    DateTimeOffset CapturedAt,
    IReadOnlyList<DriverInfo> Drivers,
    IReadOnlyList<string> Warnings);

public sealed class SystemReportSnapshot
{
    public DateTimeOffset GeneratedAt { get; init; } = DateTimeOffset.Now;
    public string AppVersion { get; init; } = string.Empty;
    public string ActivePowerPlan { get; init; } = string.Empty;
    public string PerformanceMode { get; init; } = string.Empty;
    public SystemMetrics? Metrics { get; init; }
    public HardwareInventoryReport? Hardware { get; init; }
    public DriverInventoryReport? Drivers { get; init; }
    public IReadOnlyList<OperationHistoryEntry> RecentOperations { get; init; } = Array.Empty<OperationHistoryEntry>();
    public IReadOnlyList<PerformanceBenchmarkRecord> Benchmarks { get; init; } = Array.Empty<PerformanceBenchmarkRecord>();
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
}
