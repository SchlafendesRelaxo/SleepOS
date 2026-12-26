using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Data;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SleepOS.Core;
using SleepOS.WindowsSystem;
using Application = System.Windows.Application;

namespace SleepOS.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    public ObservableCollection<ManagedProcessCandidate> ManageableProcesses { get; } = [];
    public ICollectionView ManageableProcessesView { get; private set; } = null!;
    public ObservableCollection<ApplicationPerformanceRule> ManagedApplications { get; } = [];

    private ManagedProcessCandidate? _selectedProcess;
    private string _processFilterText = string.Empty;
    private string _processCategoryFilter = "All";
    private string _processSortBy = "Memory";
    private string _processManagementStatus = "Scan to inspect running processes, resource consumption, and safety protections.";
    private string _memorySaverStatus = "Memory Saver is opt-in. Lowering page priority lets Windows reclaim idle app pages first under pressure; working-set trims are temporary.";
    private bool _isScanningProcesses;

    public IReadOnlyList<string> ProcessSortOptions { get; } = ["Memory", "CPU", "Disk", "Name"];
    public IReadOnlyList<string> ProcessCategoryFilterOptions { get; } = ["All", "Apps", "Background", "High Memory", "Protected"];

    public ManagedProcessCandidate? SelectedProcess
    {
        get => _selectedProcess;
        set => SetProperty(ref _selectedProcess, value);
    }

    public string ProcessFilterText
    {
        get => _processFilterText;
        set
        {
            if (SetProperty(ref _processFilterText, value))
            {
                ManageableProcessesView.Refresh();
                OnPropertyChanged(nameof(ShownProcessCount));
            }
        }
    }

    public string ProcessCategoryFilter
    {
        get => _processCategoryFilter;
        set
        {
            if (SetProperty(ref _processCategoryFilter, value))
            {
                ManageableProcessesView.Refresh();
                OnPropertyChanged(nameof(ShownProcessCount));
            }
        }
    }

    public string ProcessSortBy
    {
        get => _processSortBy;
        set
        {
            var normalized = ProcessSortOptions.Contains(value) ? value : "Memory";
            if (SetProperty(ref _processSortBy, normalized))
            {
                ApplyProcessSort();
            }
        }
    }

    public bool IsScanningProcesses
    {
        get => _isScanningProcesses;
        private set => SetProperty(ref _isScanningProcesses, value);
    }

    public string ProcessManagementStatus
    {
        get => _processManagementStatus;
        private set => SetProperty(ref _processManagementStatus, value);
    }

    public string MemorySaverStatus
    {
        get => _memorySaverStatus;
        private set => SetProperty(ref _memorySaverStatus, value);
    }

    public bool AutomaticMemorySaverEnabled { get; private set; }
    public string MemorySaverLevel
    {
        get => _memorySaverLevel;
        set
        {
            var normalized = value is "Moderate" or "Maximum" ? value : "Balanced";
            if (string.Equals(_memorySaverLevel, normalized, StringComparison.Ordinal)) return;
            var settings = _settingsStore.Load();
            settings.MemorySaverLevel = normalized;
            if (!SaveSettings(settings)) return;
            _memorySaverLevel = normalized;
            _lastAutomationRunUtc = DateTime.MinValue;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MemorySaverLevelDescription));
        }
    }

    public string MemorySaverLevelDescription => MemorySaverLevel switch
    {
        "Moderate" => "Waits 2× longer before applying page-priority reduction.",
        "Maximum" => "Applies page-priority reduction sooner (0.5× idle delay, min 1 min).",
        _ => "Uses each app's configured idle delay (1×)."
    };

    public int ManageableProcessCount => ManageableProcesses.Count;
    public int ShownProcessCount => ManageableProcessesView.Cast<object>().Count();
    public int RecommendedProcessCount => ManageableProcesses.Count(p => p.IsSuggestedForReview);
    public int ProtectedProcessCount => ManageableProcesses.Count(p => p.IsProtected);
    public string ManageableProcessWorkingSetText => $"{ManageableProcesses.Sum(p => p.MemoryMb):N0} MB";
    public IReadOnlyList<ManagedProcessCandidate> SelectedStoppableProcesses =>
        ManageableProcesses.Where(p => p.IsSelected && !p.IsProtected).ToArray();

    private void InitializeProcessView()
    {
        ManageableProcessesView = CollectionViewSource.GetDefaultView(ManageableProcesses);
        ManageableProcessesView.Filter = MatchesProcessFilter;
        ApplyProcessSort();
    }

    private bool MatchesProcessFilter(object item)
    {
        if (item is not ManagedProcessCandidate process) return false;

        var categoryMatch = _processCategoryFilter switch
        {
            "Apps" => !process.IsProtected && process.HasVisibleWindow,
            "Background" => !process.IsProtected && !process.HasVisibleWindow,
            "High Memory" => process.MemoryMb >= 250,
            "Protected" => process.IsProtected,
            _ => true
        };
        if (!categoryMatch) return false;

        if (string.IsNullOrWhiteSpace(_processFilterText)) return true;
        var terms = _processFilterText.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return terms.All(term =>
            process.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            process.ExecutablePath.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            process.ProductDescription.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            process.Publisher.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            process.ProcessId.ToString().Contains(term, StringComparison.OrdinalIgnoreCase));
    }

    private void ApplyProcessSort()
    {
        ManageableProcessesView.SortDescriptions.Clear();
        var propertyName = _processSortBy switch
        {
            "CPU" => nameof(ManagedProcessCandidate.CpuUsagePercent),
            "Disk" => nameof(ManagedProcessCandidate.DiskReadKbPerSec),
            "Name" => nameof(ManagedProcessCandidate.Name),
            _ => nameof(ManagedProcessCandidate.MemoryMb)
        };
        var direction = _processSortBy == "Name" ? ListSortDirection.Ascending : ListSortDirection.Descending;
        ManageableProcessesView.SortDescriptions.Add(new SortDescription(propertyName, direction));
        ManageableProcessesView.Refresh();
    }

    [RelayCommand]
    public Task ScanStoppableProcessesAsync() => ScanAllProcessesAsync();

    [RelayCommand]
    public async Task ScanAllProcessesAsync()
    {
        if (IsScanningProcesses) return;
        IsScanningProcesses = true;
        ProcessManagementStatus = "Scanning running Windows processes...";

        try
        {
            var settings = _settingsStore.Load();
            var result = await Task.Run(() =>
            {
                var gameNames = _gameService.GetRunningGames(settings.GameProfiles ?? [])
                    .Where(g => string.Equals(g.Status, "Running", StringComparison.OrdinalIgnoreCase))
                    .Select(g => g.Name)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                return _processManagementService.GetAllProcesses(gameNames);
            });

            var managedPaths = (settings.ManagedApplications ?? [])
                .Where(r => r.Enabled)
                .Select(r => r.ExecutablePath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var selectedPid = SelectedProcess?.ProcessId;
            ManageableProcesses.Clear();
            foreach (var p in result.Processes)
            {
                p.IsMemorySaverManaged = !p.IsProtected && managedPaths.Contains(p.ExecutablePath);
                ManageableProcesses.Add(p);
            }

            if (selectedPid is { } pid)
            {
                SelectedProcess = ManageableProcesses.FirstOrDefault(p => p.ProcessId == pid);
            }

            ProcessManagementStatus = $"{result.Processes.Count:N0} processes inspected ({ProtectedProcessCount:N0} protected, {RecommendedProcessCount:N0} hidden background apps).";
            if (result.SkippedProcesses > 0)
            {
                ProcessManagementStatus += $" {result.SkippedProcesses:N0} inaccessible process(es) skipped.";
            }
        }
        catch (Exception ex)
        {
            ProcessManagementStatus = $"Process scan failed: {ex.Message}";
        }
        finally
        {
            IsScanningProcesses = false;
            OnPropertyChanged(nameof(ManageableProcessCount));
            OnPropertyChanged(nameof(ShownProcessCount));
            OnPropertyChanged(nameof(RecommendedProcessCount));
            OnPropertyChanged(nameof(ProtectedProcessCount));
            OnPropertyChanged(nameof(ManageableProcessWorkingSetText));
        }
    }

    private IReadOnlyList<ManagedProcessCandidate> GetActionTargets()
    {
        var checkedItems = SelectedStoppableProcesses;
        if (checkedItems.Count > 0) return checkedItems;
        if (SelectedProcess is { IsProtected: false } single) return [single];
        return Array.Empty<ManagedProcessCandidate>();
    }

    [RelayCommand]
    public async Task StopSelectedProcessesAsync()
    {
        var targets = GetActionTargets();
        if (targets.Count == 0)
        {
            ProcessManagementStatus = "Select at least one non-protected app process first.";
            return;
        }

        var details = string.Join(Environment.NewLine, targets.Take(6).Select(p =>
            $"• {p.Name} (PID {p.ProcessId}) — {p.MemoryMb:F0} MB • {p.ExecutablePath}"));
        if (targets.Count > 6) details += $"{Environment.NewLine}...and {targets.Count - 6} more.";

        var confirmed = _dialogs.Confirm(
            $"End {targets.Count:N0} selected process(es)?",
            "Force-stopping a process terminates it immediately. Any unsaved work in those apps may be lost. Protected Windows and service processes are excluded.",
            details,
            confirmLabel: "End Task",
            riskLevel: OptimizationRiskLevel.High,
            isDestructive: true);
        if (!confirmed) return;

        var result = await Task.Run(() => _processManagementService.StopSelectedProcesses(targets));
        ProcessManagementStatus = $"Stopped {result.StoppedCount:N0} process(es)." +
            (result.Failures.Count > 0 ? $" {result.Failures.Count} failed: {string.Join(" ", result.Failures.Take(2))}" : string.Empty);

        RecordHistory("Process", "Ended selected processes", ProcessManagementStatus, isReversible: false);
        _notifications.Push("Process termination", ProcessManagementStatus,
            result.Failures.Count > 0 ? NotificationSeverity.Warning : NotificationSeverity.Success);
        await ScanAllProcessesAsync();
    }

    [RelayCommand]
    public async Task TrimSelectedProcessesMemoryAsync()
    {
        var targets = GetActionTargets();
        if (targets.Count == 0)
        {
            ProcessManagementStatus = "Select at least one non-protected background process first.";
            return;
        }

        var details = string.Join(Environment.NewLine, targets.Take(6).Select(p =>
            $"• {p.Name} (PID {p.ProcessId}) — {p.MemoryMb:F0} MB working set"));
        var confirmed = _dialogs.Confirm(
            $"Trim working set for {targets.Count:N0} process(es)?",
            "Requests Windows to temporarily remove resident pages from RAM. Apps may reload pages if needed (possible brief stutter). Committed memory is unchanged.",
            details,
            confirmLabel: "Trim Working Set",
            riskLevel: OptimizationRiskLevel.Low);
        if (!confirmed) return;

        var result = await Task.Run(() => _processManagementService.TrimWorkingSets(targets));
        ProcessManagementStatus = $"Trimmed {result.TrimmedCount:N0} process(es); observed reduction {result.ObservedReductionMb:F1} MB (temporary).";
        RecordHistory("Memory", "Working-set trim", ProcessManagementStatus, isReversible: false);
        await ScanAllProcessesAsync();
    }

    [RelayCommand]
    public async Task ApplyEfficiencyModeToSelectedAsync()
    {
        var targets = GetActionTargets();
        if (targets.Count == 0) { ProcessManagementStatus = "Select one or more non-protected processes first."; return; }

        var result = await Task.Run(() => _processManagementService.SetEfficiencyMode(targets, true));
        ProcessManagementStatus = $"{result.UpdatedCount:N0} process(es) set to Windows EcoQoS (reversible).";
        RefreshActiveRollbacks();
        RecordHistory("Process", "Applied EcoQoS", ProcessManagementStatus, isReversible: true);
        await ScanAllProcessesAsync();
    }

    [RelayCommand]
    public async Task RestoreEfficiencyModeForSelectedAsync()
    {
        var targets = GetActionTargets();
        if (targets.Count == 0) { ProcessManagementStatus = "Select one or more non-protected processes first."; return; }

        var result = await Task.Run(() => _processManagementService.SetEfficiencyMode(targets, false));
        ProcessManagementStatus = $"{result.UpdatedCount:N0} EcoQoS policy(ies) restored.";
        RefreshActiveRollbacks();
        await ScanAllProcessesAsync();
    }

    [RelayCommand]
    public Task SetSelectedProcessesToIdleAsync() => SetSelectedProcessPriorityAsync(ProcessPriorityClass.Idle);

    [RelayCommand]
    public Task SetSelectedProcessesToBelowNormalAsync() => SetSelectedProcessPriorityAsync(ProcessPriorityClass.BelowNormal);

    [RelayCommand]
    public Task SetSelectedProcessesToNormalAsync() => SetSelectedProcessPriorityAsync(ProcessPriorityClass.Normal);

    [RelayCommand]
    public async Task SetSelectedProcessesToAboveNormalAsync()
    {
        var targets = GetActionTargets();
        if (targets.Count == 0) { ProcessManagementStatus = "Select one or more non-protected processes first."; return; }
        if (!_dialogs.Confirm(
                "Raise CPU priority to AboveNormal?",
                "Raising CPU priority above Normal can reduce responsiveness for other apps if the target process is CPU-heavy. High and RealTime remain blocked.",
                confirmLabel: "Set AboveNormal",
                riskLevel: OptimizationRiskLevel.Medium))
        {
            return;
        }

        await SetSelectedProcessPriorityAsync(ProcessPriorityClass.AboveNormal);
    }

    [RelayCommand]
    public async Task RestoreSelectedProcessPrioritiesAsync()
    {
        var targets = GetActionTargets();
        if (targets.Count == 0) { ProcessManagementStatus = "Select one or more non-protected processes first."; return; }

        var result = await Task.Run(() => _processManagementService.SetPriority(targets, null));
        ProcessManagementStatus = $"{result.UpdatedCount:N0} process priority(ies) restored.";
        RefreshActiveRollbacks();
        await ScanAllProcessesAsync();
    }

    private async Task SetSelectedProcessPriorityAsync(ProcessPriorityClass priority)
    {
        var targets = GetActionTargets();
        if (targets.Count == 0) { ProcessManagementStatus = "Select one or more non-protected processes first."; return; }

        var result = await Task.Run(() => _processManagementService.SetPriority(targets, priority));
        ProcessManagementStatus = $"{result.UpdatedCount:N0} process(es) set to {priority} priority (reversible).";
        RefreshActiveRollbacks();
        RecordHistory("Process", $"Priority: {priority}", ProcessManagementStatus, isReversible: true);
        await ScanAllProcessesAsync();
    }

    [RelayCommand]
    public void AddSelectedToMemorySaver()
    {
        var targets = GetActionTargets().Where(p => !string.IsNullOrWhiteSpace(p.ExecutablePath)).ToArray();
        if (targets.Length == 0)
        {
            MemorySaverStatus = "Select one or more non-protected processes in Process Manager first.";
            return;
        }

        foreach (var p in targets)
        {
            if (ManagedApplications.Any(r => string.Equals(r.ExecutablePath, p.ExecutablePath, StringComparison.OrdinalIgnoreCase)))
                continue;

            ManagedApplications.Add(new ApplicationPerformanceRule
            {
                ExecutablePath = p.ExecutablePath,
                ProcessName = p.Name,
                InactivityMinutes = 10,
                Enabled = true,
                TrimWorkingSetOnHighMemory = true
            });
            p.IsMemorySaverManaged = true;
        }

        SaveMemorySaverRules();
    }

    [RelayCommand]
    public void RemoveMemorySaverRule(ApplicationPerformanceRule? rule)
    {
        if (rule is not null && ManagedApplications.Remove(rule))
        {
            SaveMemorySaverRules();
        }
    }

    [RelayCommand]
    public void SaveMemorySaverRules()
    {
        var settings = _settingsStore.Load();
        settings.ManagedApplications = ManagedApplications
            .Where(r => !string.IsNullOrWhiteSpace(r.ExecutablePath))
            .Select(r => new ApplicationPerformanceRule
            {
                ExecutablePath = System.IO.Path.GetFullPath(r.ExecutablePath),
                ProcessName = r.ProcessName,
                InactivityMinutes = MemorySaverInactivityOptions.Contains(r.InactivityMinutes) ? r.InactivityMinutes : 10,
                Enabled = r.Enabled,
                TrimWorkingSetOnHighMemory = r.TrimWorkingSetOnHighMemory,
                LowerCpuPriorityWhenIdle = r.LowerCpuPriorityWhenIdle,
                Notes = r.Notes ?? string.Empty
            })
            .DistinctBy(r => r.ExecutablePath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!SaveSettings(settings)) return;

        foreach (var p in ManageableProcesses)
        {
            p.IsMemorySaverManaged = settings.ManagedApplications.Any(r =>
                r.Enabled && string.Equals(r.ExecutablePath, p.ExecutablePath, StringComparison.OrdinalIgnoreCase));
        }

        MemorySaverStatus = $"Saved {settings.ManagedApplications.Count(r => r.Enabled):N0} active Memory Saver rule(s).";
        _notifications.Push("Memory Saver rules saved", MemorySaverStatus, NotificationSeverity.Success);
    }

    [RelayCommand]
    public void ToggleAutomaticMemorySaver()
    {
        var settings = _settingsStore.Load();
        settings.AutomaticMemorySaverEnabled = !settings.AutomaticMemorySaverEnabled;
        if (!SaveSettings(settings)) return;

        AutomaticMemorySaverEnabled = settings.AutomaticMemorySaverEnabled;
        if (!AutomaticMemorySaverEnabled) _automaticWorkingSetTrimmedAtUtc.Clear();
        MemorySaverStatus = AutomaticMemorySaverEnabled
            ? "Automatic Memory Saver is ON for opted-in idle apps."
            : "Automatic Memory Saver is OFF. Active policies will be restored.";
        OnPropertyChanged(nameof(AutomaticMemorySaverEnabled));
        RecordHistory("Memory Saver", AutomaticMemorySaverEnabled ? "Enabled Automatic Memory Saver" : "Disabled Automatic Memory Saver", MemorySaverStatus, isReversible: true);
    }

    private void SchedulePerformanceAutomation(SystemMetrics metrics, IReadOnlyList<GameSession> runningGames)
    {
        var hasAutomation = AutomaticMemorySaverEnabled || AutomaticGamingModeEnabled ||
            AutomaticHighCpuAnalysisEnabled || _automaticEfficiencyProcesses.Count > 0 || _automaticMemoryPriorityProcesses.Count > 0;
        if (_isClosing || !hasAutomation ||
            DateTime.UtcNow - _lastAutomationRunUtc < TimeSpan.FromSeconds(30) ||
            Interlocked.CompareExchange(ref _automationInProgress, 1, 0) != 0)
        {
            return;
        }

        var settings = _settingsStore.Load();
        var games = runningGames
            .Where(g => string.Equals(g.Status, "Running", StringComparison.OrdinalIgnoreCase))
            .Select(g => g.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var gameActive = games.Count > 0;

        _lastAutomationRunUtc = DateTime.UtcNow;
        _ = Task.Run(() =>
        {
            try
            {
                var scan = _processManagementService.GetStoppableProcesses(games);
                if (settings.AutomaticHighCpuAnalysisEnabled && metrics.CpuUsagePercent is >= 85)
                {
                    var top = scan.Processes
                        .Where(p => p.CpuUsagePercent is not null)
                        .OrderByDescending(p => p.CpuUsagePercent)
                        .Take(3)
                        .Select(p => $"{p.Name} {p.CpuUsagePercent:F1}%")
                        .ToArray();
                    if (top.Length > 0)
                    {
                        RunOnUi(() =>
                        {
                            MemorySaverStatus = $"High CPU ({metrics.CpuUsagePercent:F0}%). Top consumers: {string.Join(", ", top)}.";
                        });
                    }
                }

                var policyName = settings.AutomaticGamingModeEnabled && gameActive
                    ? runningGames.First().PerformanceMode
                    : _performanceMode;
                var policy = PerformancePolicyRules.GetMode(policyName);
                var memoryLoad = metrics.RamUsedGb is { } u && metrics.TotalRamGb is { } t && t > 0 ? u / t * 100d : (double?)null;
                var seen = new HashSet<(int, long)>();
                var trimCandidates = new List<ManagedProcessCandidate>();

                foreach (var process in scan.Processes)
                {
                    if (_isClosing) break;
                    var key = (process.ProcessId, process.StartTimeUtcTicks);
                    seen.Add(key);

                    var rule = (settings.ManagedApplications ?? []).FirstOrDefault(r =>
                        r.Enabled && string.Equals(r.ExecutablePath, process.ExecutablePath, StringComparison.OrdinalIgnoreCase));
                    var userOptedIn = rule is not null &&
                        (settings.AutomaticGamingModeEnabled && gameActive || settings.AutomaticMemorySaverEnabled && policy.Name != "Gaming");

                    var shouldEco = rule is not null && PerformancePolicyRules.ShouldEnableEfficiencyMode(
                        policy, userOptedIn, false, games.Contains(process.Name),
                        process.HasVisibleWindow, process.IsForeground, memoryLoad,
                        process.InactiveFor, rule.InactivityMinutes, metrics.CpuUsagePercent);

                    if (shouldEco)
                    {
                        if (_processManagementService.SetEfficiencyMode([process], true).UpdatedCount > 0)
                            _automaticEfficiencyProcesses[key] = process;
                    }
                    else if (_automaticEfficiencyProcesses.TryRemove(key, out _))
                    {
                        _processManagementService.SetEfficiencyMode([process], false);
                    }

                    var shouldMemPrio = rule is not null && PerformancePolicyRules.ShouldLowerMemoryPriority(
                        settings.AutomaticMemorySaverEnabled && policy.Name != "Gaming",
                        rule.TrimWorkingSetOnHighMemory, games.Contains(process.Name),
                        process.HasVisibleWindow, process.IsForeground, process.InactiveFor,
                        rule.InactivityMinutes, settings.MemorySaverLevel);

                    if (shouldMemPrio && !_automaticMemoryPriorityProcesses.ContainsKey(key))
                    {
                        if (_processManagementService.SetMemoryPriority([process], true).UpdatedCount > 0)
                            _automaticMemoryPriorityProcesses[key] = process;
                    }
                    else if (!shouldMemPrio && _automaticMemoryPriorityProcesses.TryRemove(key, out _))
                    {
                        _processManagementService.SetMemoryPriority([process], false);
                    }

                    var lastTrim = _automaticWorkingSetTrimmedAtUtc.TryGetValue(key, out var dt) ? dt : (DateTime?)null;
                    if (rule is not null && PerformancePolicyRules.ShouldTrimWorkingSet(
                            policy, settings.AutomaticMemorySaverEnabled, rule.TrimWorkingSetOnHighMemory,
                            games.Contains(process.Name), process.HasVisibleWindow, process.IsForeground,
                            memoryLoad, process.InactiveFor, rule.InactivityMinutes, lastTrim, DateTime.UtcNow,
                            AutomaticWorkingSetTrimCooldown, settings.MemorySaverLevel))
                    {
                        trimCandidates.Add(process);
                    }
                }

                if (!_isClosing && trimCandidates.Count > 0)
                {
                    var trimRes = _processManagementService.TrimWorkingSets(trimCandidates);
                    if (trimRes.TrimmedCount > 0)
                    {
                        var now = DateTime.UtcNow;
                        foreach (var c in trimCandidates) _automaticWorkingSetTrimmedAtUtc[(c.ProcessId, c.StartTimeUtcTicks)] = now;
                    }
                }

                foreach (var stale in _automaticEfficiencyProcesses.Keys.Where(k => !seen.Contains(k)).ToArray())
                    _automaticEfficiencyProcesses.TryRemove(stale, out _);
                foreach (var stale in _automaticMemoryPriorityProcesses.Keys.Where(k => !seen.Contains(k)).ToArray())
                    _automaticMemoryPriorityProcesses.TryRemove(stale, out _);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Background performance automation cycle failed.");
            }
            finally
            {
                if (_isClosing)
                {
                    _processManagementService.RestoreEfficiencyModes();
                    _processManagementService.RestoreMemoryPriorities();
                }

                Interlocked.Exchange(ref _automationInProgress, 0);
            }
        });
    }
}
