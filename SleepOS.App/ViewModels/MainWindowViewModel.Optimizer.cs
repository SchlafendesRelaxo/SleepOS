using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SleepOS.Core;
using SleepOS.Optimizer;

namespace SleepOS.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    public ObservableCollection<OptimizationProfile> Profiles { get; } = [];
    public ObservableCollection<PowerSchemeInfo> PowerSchemes { get; } = [];
    public ObservableCollection<OptimizationRecommendation> Recommendations { get; } = [];
    public ObservableCollection<PerformanceBenchmarkRecord> BenchmarkHistory { get; } = [];

    public string BenchmarkStatus { get; private set; } = "Capture a baseline, apply a change, then capture another reading to compare real deltas.";
    public bool CanRestorePreviousPowerPlan => _previousPowerPlanGuid.HasValue;
    public int RecommendationCount => Recommendations.Count;

    private void LoadProfiles()
    {
        try
        {
            var schemes = _systemService.GetPowerSchemes();
            PowerSchemes.Clear();
            foreach (var s in schemes) PowerSchemes.Add(s);

            Profiles.Clear();
            foreach (var p in OptimizationProfiles.FromPowerSchemes(schemes))
            {
                Profiles.Add(p);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not enumerate Windows power schemes.");
            Profiles.Clear();
            foreach (var p in OptimizationProfiles.GetProfiles()) Profiles.Add(p);
        }
    }

    [RelayCommand]
    public void ApplyProfile(string? profileName)
    {
        if (string.IsNullOrWhiteSpace(profileName)) return;
        var profile = Profiles.FirstOrDefault(p => string.Equals(p.Name, profileName, StringComparison.OrdinalIgnoreCase));
        if (profile is null) return;

        var confirmed = _dialogs.Confirm(
            $"Switch Windows Power Plan to {profile.Name}?",
            $"{profile.ChangeSummary}\n\nExpected effect: {profile.ExpectedImpact}",
            $"Risks: {profile.Risks}\nReversible: {(profile.IsReversible ? "Yes" : "No")}",
            confirmLabel: "Switch Plan",
            riskLevel: OptimizationRiskLevel.Low);
        if (!confirmed) return;

        var currentGuid = _systemService.GetActivePowerSchemeGuid();
        var applied = Guid.TryParse(profile.SchemeGuid, out var targetGuid)
            ? _systemService.SetPowerSchemeByGuid(targetGuid)
            : _systemService.SetPowerProfile(profile.Name);

        if (!applied)
        {
            ActionStatus = $"Windows could not switch to {profile.Name}.";
            OnPropertyChanged(nameof(ActionStatus));
            _notifications.Push("Power plan change failed", ActionStatus, NotificationSeverity.Warning);
            return;
        }

        if (currentGuid is { } prev && prev != targetGuid)
        {
            _previousPowerPlanGuid ??= prev;
            OnPropertyChanged(nameof(CanRestorePreviousPowerPlan));
        }

        var settings = _settingsStore.Load();
        settings.LastSelectedProfile = profile.Name;
        if (targetGuid != Guid.Empty) settings.LastPowerPlanGuid = targetGuid.ToString("D");
        SaveSettings(settings);

        LoadProfiles();
        _ = RefreshMetricsAsync();
        ActionStatus = $"Windows power plan switched to {profile.Name}.";
        OnPropertyChanged(nameof(ActionStatus));
        RecordHistory("Power Plan", $"Applied {profile.Name}", ActionStatus,
            whatChanged: profile.ChangeSummary,
            prevValue: currentGuid?.ToString("D") ?? string.Empty,
            newValue: profile.Name,
            isReversible: true,
            rollbackKey: "power-plan");
        _notifications.Push("Power plan updated", ActionStatus, NotificationSeverity.Success);
    }

    [RelayCommand]
    public void RestorePreviousPowerPlan()
    {
        if (_previousPowerPlanGuid is not { } prevGuid) return;
        if (!_systemService.SetPowerSchemeByGuid(prevGuid))
        {
            _notifications.Push("Restore failed", "Could not restore the previous Windows power plan.", NotificationSeverity.Warning);
            return;
        }

        _previousPowerPlanGuid = null;
        OnPropertyChanged(nameof(CanRestorePreviousPowerPlan));
        LoadProfiles();
        _ = RefreshMetricsAsync();
        RecordHistory("Power Plan", "Restored previous power plan", $"Reverted Windows power scheme to {prevGuid:D}.", isReversible: false);
        _notifications.Push("Power plan restored", $"Active Windows plan: {ActivePowerProfile}.", NotificationSeverity.Success);
    }

    [RelayCommand]
    public void ExecuteRecommendation(OptimizationRecommendation? rec)
    {
        if (rec is null) return;
        if (rec.RequiresConfirmation && !_dialogs.Confirm(
                rec.Title,
                $"{rec.WhatItChanges}\n\nExpected effect: {rec.ExpectedEffect}",
                $"Reason: {rec.Reason}\nRisks: {rec.Risks}\nReversible: {(rec.IsReversible ? "Yes" : "No")}",
                confirmLabel: rec.ActionLabel,
                riskLevel: rec.RiskLevel))
        {
            return;
        }

        switch (rec.ActionId)
        {
            case "toggle_memory_saver":
                if (!AutomaticMemorySaverEnabled) ToggleAutomaticMemorySaver();
                break;
            case "set_balanced_power":
                if (_systemService.SetPowerProfile("Balanced"))
                {
                    LoadProfiles();
                    _ = RefreshMetricsAsync();
                    RecordHistory("Power Plan", "Switched to Balanced", rec.Reason, isReversible: true);
                }
                break;
            case "open_cleaner":
                CurrentPage = NavPageId.SystemCleaner;
                break;
            case "open_startup":
                CurrentPage = NavPageId.StartupManager;
                break;
            case "open_processes":
                CurrentPage = NavPageId.ProcessManager;
                break;
        }
    }

    private void RefreshRecommendations(SystemMetrics metrics)
    {
        var ramPct = metrics.RamUsedGb is { } ru && metrics.TotalRamGb is { } rt && rt > 0
            ? Math.Clamp(ru * 100d / rt, 0d, 100d)
            : (double?)null;
        var sysDriveFree = metrics.Drives
            .FirstOrDefault(d => string.Equals(d.Name, Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase))
            ?.FreeGb is { } freeGb &&
            metrics.Drives.FirstOrDefault(d => string.Equals(d.Name, Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase)) is { TotalGb: > 0 } sys
                ? freeGb * 100d / sys.TotalGb
                : (double?)null;

        var ctx = new SystemHealthContext(
            metrics.CpuUsagePercent,
            ramPct,
            sysDriveFree,
            CleanerTotalBytes,
            _lastRecycleBinBytes,
            StartupItems.Count(s => s.IsEnabled),
            ManageableProcesses.Count(p => p.IsSuggestedForReview),
            ActivePowerProfile,
            ActiveGamesCount,
            AutomaticMemorySaverEnabled,
            ManagedApplications.Count(m => m.Enabled));

        var recs = OptimizationRecommendationEngine.Analyze(ctx);
        Recommendations.Clear();
        foreach (var r in recs) Recommendations.Add(r);
        OnPropertyChanged(nameof(Recommendations));
        OnPropertyChanged(nameof(RecommendationCount));
    }

    [RelayCommand]
    public async Task CapturePerformanceBenchmarkAsync()
    {
        BenchmarkStatus = "Capturing real Windows CPU, GPU, RAM, and process readings...";
        OnPropertyChanged(nameof(BenchmarkStatus));

        try
        {
            var sample = await Task.Run(CaptureBenchmarkSnapshot);
            var settings = _settingsStore.Load();
            settings.BenchmarkHistory ??= [];
            var previous = settings.BenchmarkHistory.LastOrDefault();
            sample.Label = $"Snapshot {settings.BenchmarkHistory.Count + 1:N0}";
            settings.BenchmarkHistory.Add(sample);
            settings.BenchmarkHistory = settings.BenchmarkHistory.TakeLast(25).ToList();
            if (!SaveSettings(settings)) return;

            BenchmarkHistory.Insert(0, sample);
            while (BenchmarkHistory.Count > 25) BenchmarkHistory.RemoveAt(BenchmarkHistory.Count - 1);

            BenchmarkStatus = previous is null
                ? $"Baseline captured at {sample.CapturedAt.ToLocalTime():t}: CPU {FormatPercent(sample.CpuUsagePercent)}, RAM {FormatGigabytes(sample.RamUsedGb)} / {FormatGigabytes(sample.TotalRamGb)}, {sample.BackgroundProcessCount:N0} background processes."
                : FormatBenchmarkDifference(previous, sample);

            RecordHistory("Benchmark", sample.Label, BenchmarkStatus, isReversible: false);
            _notifications.Push("Benchmark captured", sample.Label, NotificationSeverity.Success);
        }
        catch (Exception ex)
        {
            BenchmarkStatus = $"Benchmark capture failed: {ex.Message}";
        }

        OnPropertyChanged(nameof(BenchmarkStatus));
        OnPropertyChanged(nameof(BenchmarkHistory));
    }

    private PerformanceBenchmarkRecord CaptureBenchmarkSnapshot()
    {
        var metrics = _monitorService.Capture();
        var backgroundProcesses = 0;
        var uninspectedProcesses = 0;
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (process.Id != Environment.ProcessId && process.MainWindowHandle == IntPtr.Zero)
                    backgroundProcesses++;
            }
            catch
            {
                uninspectedProcesses++;
            }
            finally
            {
                process.Dispose();
            }
        }

        var memLoad = metrics.RamUsedGb is { } u && metrics.TotalRamGb is { } t && t > 0 ? u * 100d / t : (double?)null;
        var state = metrics.CpuUsagePercent is >= 85
            ? "High CPU load"
            : memLoad is >= 85 ? "High memory load" : "Nominal";

        return new PerformanceBenchmarkRecord
        {
            CapturedAt = DateTimeOffset.Now,
            CpuUsagePercent = metrics.CpuUsagePercent,
            GpuUsagePercent = metrics.GpuUsagePercent,
            GpuTemperatureC = metrics.GpuTemperatureC,
            DiskUsagePercent = metrics.DiskUsagePercent,
            RamUsedGb = metrics.RamUsedGb,
            TotalRamGb = metrics.TotalRamGb,
            TotalProcessCount = metrics.ActiveProcessCount,
            BackgroundProcessCount = backgroundProcesses,
            UninspectedProcessCount = uninspectedProcesses,
            SystemState = $"{state}; {ActivePowerProfile}"
        };
    }

    private static string FormatBenchmarkDifference(PerformanceBenchmarkRecord before, PerformanceBenchmarkRecord after)
    {
        var elapsed = after.CapturedAt - before.CapturedAt;
        var cpuDiff = before.CpuUsagePercent is { } bc && after.CpuUsagePercent is { } ac
            ? $"{ac - bc:+0.0;-0.0;0.0} pp CPU"
            : "CPU N/A";
        var ramDiff = before.RamUsedGb is { } br && after.RamUsedGb is { } ar
            ? $"{ar - br:+0.00;-0.00;0.00} GB RAM"
            : "RAM N/A";
        var procDiff = after.BackgroundProcessCount - before.BackgroundProcessCount;
        return $"Delta vs {before.CapturedAt.ToLocalTime():t} ({elapsed.TotalMinutes:F0} min): {cpuDiff}, {ramDiff}, {procDiff:+0;-0;0} background processes. Observed measurements only.";
    }

    private static string FormatPercent(double? v) => v is { } p ? $"{p:F0}%" : "N/A";
    private static string FormatGigabytes(double? v) => v is { } g ? $"{g:F1} GB" : "N/A";
}
