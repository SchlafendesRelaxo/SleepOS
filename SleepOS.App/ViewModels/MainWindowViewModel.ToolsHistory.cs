using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.Input;
using SleepOS.Core;
using SleepOS.Monitoring;

namespace SleepOS.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    public ObservableCollection<HardwareInventoryItem> HardwareInventory { get; } = [];
    public ObservableCollection<string> HardwareInventoryWarnings { get; } = [];
    public ObservableCollection<DriverInfo> DriverInventory { get; } = [];
    public ObservableCollection<string> DriverWarnings { get; } = [];
    public ObservableCollection<NetworkAdapterInfo> NetworkAdapters { get; } = [];
    public ObservableCollection<string> NetworkAdapterWarnings { get; } = [];
    public ObservableCollection<NetworkPingSample> NetworkPingSamples { get; } = [];
    public ObservableCollection<NetworkPingSummary> NetworkPingHistory { get; } = [];
    public ObservableCollection<OperationHistoryEntry> OperationHistory { get; } = [];
    public ObservableCollection<RollbackEntry> ActiveRollbacks { get; } = [];

    private string _driverFilterText = string.Empty;
    private CancellationTokenSource? _pingCts;
    private bool _isPinging;
    private bool _isScanningHardware;
    private bool _isScanningDrivers;
    private string _hardwareInventoryStatus = "Scan to read hardware details reported by Windows.";
    private string _driverInventoryStatus = "Scan to inspect signed Windows device drivers.";
    private string _networkAdapterStatus = "Scan to inspect active network adapters.";
    private string _networkPingStatus = "Enter a host or IP (e.g. 1.1.1.1) and start a test.";
    private string _networkPingTarget = "1.1.1.1";
    private string _networkAverageText = "N/A";
    private string _networkJitterText = "N/A";
    private string _networkPacketLossText = "N/A";
    private string _updateStatus = "Updates are available when installed via SleepOS-Setup.exe.";

    public string HardwareInventoryStatus { get => _hardwareInventoryStatus; private set => SetProperty(ref _hardwareInventoryStatus, value); }
    public string DriverInventoryStatus { get => _driverInventoryStatus; private set => SetProperty(ref _driverInventoryStatus, value); }
    public string NetworkAdapterStatus { get => _networkAdapterStatus; private set => SetProperty(ref _networkAdapterStatus, value); }
    public string NetworkPingStatus { get => _networkPingStatus; private set => SetProperty(ref _networkPingStatus, value); }
    public string NetworkPingTarget { get => _networkPingTarget; set => SetProperty(ref _networkPingTarget, value); }
    public string NetworkAverageText { get => _networkAverageText; private set => SetProperty(ref _networkAverageText, value); }
    public string NetworkJitterText { get => _networkJitterText; private set => SetProperty(ref _networkJitterText, value); }
    public string NetworkPacketLossText { get => _networkPacketLossText; private set => SetProperty(ref _networkPacketLossText, value); }
    public string UpdateStatus { get => _updateStatus; private set => SetProperty(ref _updateStatus, value); }
    public bool IsPinging { get => _isPinging; private set => SetProperty(ref _isPinging, value); }
    public bool IsScanningHardware { get => _isScanningHardware; private set => SetProperty(ref _isScanningHardware, value); }
    public bool IsScanningDrivers { get => _isScanningDrivers; private set => SetProperty(ref _isScanningDrivers, value); }

    public string DriverFilterText
    {
        get => _driverFilterText;
        set
        {
            if (SetProperty(ref _driverFilterText, value))
            {
                OnPropertyChanged(nameof(FilteredDrivers));
            }
        }
    }

    public IEnumerable<DriverInfo> FilteredDrivers => string.IsNullOrWhiteSpace(_driverFilterText)
        ? DriverInventory
        : DriverInventory.Where(d =>
            d.DeviceName.Contains(_driverFilterText, StringComparison.OrdinalIgnoreCase) ||
            d.DeviceClass.Contains(_driverFilterText, StringComparison.OrdinalIgnoreCase) ||
            d.Provider.Contains(_driverFilterText, StringComparison.OrdinalIgnoreCase));

    [RelayCommand]
    public async Task ScanHardwareAsync()
    {
        if (IsScanningHardware) return;
        IsScanningHardware = true;
        HardwareInventoryStatus = "Reading hardware details from Windows...";
        HardwareInventory.Clear();
        HardwareInventoryWarnings.Clear();

        try
        {
            var report = await Task.Run(_hardwareInventoryService.Capture);
            foreach (var item in report.Items) HardwareInventory.Add(item);
            foreach (var w in report.Warnings) HardwareInventoryWarnings.Add(w);
            HardwareInventoryStatus = $"Read {report.Items.Count:N0} hardware record(s) at {report.CapturedAt.ToLocalTime():t}.";
        }
        catch (Exception ex)
        {
            HardwareInventoryStatus = $"Hardware scan failed: {ex.Message}";
        }
        finally
        {
            IsScanningHardware = false;
        }
    }

    [RelayCommand]
    public async Task ScanDriversAsync()
    {
        if (IsScanningDrivers) return;
        IsScanningDrivers = true;
        DriverInventoryStatus = "Querying signed Windows PnP drivers...";
        DriverInventory.Clear();
        DriverWarnings.Clear();

        try
        {
            var report = await Task.Run(() => _driverInventoryService.Capture());
            foreach (var d in report.Drivers) DriverInventory.Add(d);
            foreach (var w in report.Warnings) DriverWarnings.Add(w);
            DriverInventoryStatus = $"Listed {report.Drivers.Count:N0} signed driver(s) at {report.CapturedAt.ToLocalTime():t}.";
            OnPropertyChanged(nameof(FilteredDrivers));
        }
        catch (Exception ex)
        {
            DriverInventoryStatus = $"Driver scan failed: {ex.Message}";
        }
        finally
        {
            IsScanningDrivers = false;
        }
    }

    [RelayCommand]
    public void ScanNetworkAdapters()
    {
        var result = _networkDiagnosticsService.GetAdapters();
        NetworkAdapters.Clear();
        NetworkAdapterWarnings.Clear();
        foreach (var a in result.Adapters) NetworkAdapters.Add(a);
        foreach (var w in result.Warnings) NetworkAdapterWarnings.Add(w);
        NetworkAdapterStatus = $"Found {result.Adapters.Count:N0} network adapter(s).";
    }

    [RelayCommand]
    public void SetPingPreset(string? preset)
    {
        if (!string.IsNullOrWhiteSpace(preset)) NetworkPingTarget = preset;
    }

    [RelayCommand]
    public async Task RunNetworkPingTestAsync()
    {
        if (IsPinging)
        {
            _pingCts?.Cancel();
            return;
        }

        string target;
        try
        {
            target = NetworkDiagnosticsService.ValidateTarget(NetworkPingTarget);
        }
        catch (ArgumentException ex)
        {
            NetworkPingStatus = $"Invalid target: {ex.Message}";
            return;
        }

        _pingCts?.Dispose();
        _pingCts = new CancellationTokenSource();
        IsPinging = true;
        NetworkPingStatus = $"Sending 5 ICMP probes to {target}...";
        NetworkPingSamples.Clear();

        try
        {
            var result = await _networkDiagnosticsService.TestPingAsync(target, _pingCts.Token);
            foreach (var s in result.Samples) NetworkPingSamples.Add(s);

            NetworkAverageText = result.Summary.AverageMilliseconds is { } avg ? $"{avg:F1} ms" : "N/A";
            NetworkJitterText = result.Summary.JitterMilliseconds is { } jit ? $"{jit:F1} ms" : "N/A";
            NetworkPacketLossText = result.Summary.PacketLossPercent is { } loss ? $"{loss:F0}%" : "N/A";
            NetworkPingStatus = $"{result.Summary.PacketsReceived} of {result.Summary.PacketsSent} replies from {target}.";
            NetworkPingHistory.Insert(0, result.Summary);
            while (NetworkPingHistory.Count > 12) NetworkPingHistory.RemoveAt(NetworkPingHistory.Count - 1);
        }
        catch (OperationCanceledException)
        {
            NetworkPingStatus = "Ping test cancelled.";
        }
        catch (Exception ex)
        {
            NetworkPingStatus = $"Ping test failed: {ex.Message}";
        }
        finally
        {
            IsPinging = false;
        }
    }

    [RelayCommand]
    public void ClearDnsCache()
    {
        try
        {
            _systemService.ClearDnsCache();
            ActionStatus = "Windows DNS resolver cache cleared.";
            RecordHistory("Network", "Cleared DNS cache", ActionStatus, isReversible: false);
            _notifications.Push("DNS cache cleared", ActionStatus, NotificationSeverity.Success);
        }
        catch (Exception ex)
        {
            ActionStatus = $"Could not clear DNS cache: {ex.Message}";
            _notifications.Push("DNS flush failed", ActionStatus, NotificationSeverity.Warning);
        }

        OnPropertyChanged(nameof(ActionStatus));
    }

    [RelayCommand]
    public void RestartExplorer()
    {
        if (!_dialogs.Confirm(
                "Restart Windows File Explorer?",
                "This restarts explorer.exe in your current user session. Open Explorer windows will close and any active file copy dialogs may be interrupted.",
                confirmLabel: "Restart Explorer",
                riskLevel: OptimizationRiskLevel.Medium))
        {
            return;
        }

        try
        {
            _systemService.RestartExplorer();
            ActionStatus = "File Explorer restarted.";
            RecordHistory("Maintenance", "Restarted File Explorer", ActionStatus, isReversible: false);
            _notifications.Push("Explorer restarted", ActionStatus, NotificationSeverity.Success);
        }
        catch (Exception ex)
        {
            ActionStatus = $"Could not restart File Explorer: {ex.Message}";
            _notifications.Push("Explorer restart failed", ActionStatus, NotificationSeverity.Error);
        }

        OnPropertyChanged(nameof(ActionStatus));
    }

    [RelayCommand] public void OpenWindowsUpdateSettings() => LaunchWindowsTool(_systemService.OpenWindowsUpdateSettings, "Windows Update");
    [RelayCommand] public void OpenWindowsStorageSettings() => LaunchWindowsTool(_systemService.OpenWindowsStorageSettings, "Storage Settings");
    [RelayCommand] public void OpenWindowsPowerSettings() => LaunchWindowsTool(_systemService.OpenWindowsPowerSettings, "Power & Sleep");
    [RelayCommand] public void OpenWindowsTaskManager() => LaunchWindowsTool(_systemService.OpenWindowsTaskManager, "Task Manager");
    [RelayCommand] public void OpenWindowsStartupSettings() => LaunchWindowsTool(_systemService.OpenWindowsStartupSettings, "Windows Startup Apps");
    [RelayCommand] public void OpenWindowsDeviceManager() => LaunchWindowsTool(_systemService.OpenWindowsDeviceManager, "Device Manager");
    [RelayCommand] public void OpenWindowsDiskCleanup() => LaunchWindowsTool(_systemService.OpenWindowsDiskCleanup, "Disk Cleanup");
    [RelayCommand] public void OpenWindowsNetworkSettings() => LaunchWindowsTool(_systemService.OpenWindowsNetworkSettings, "Network Settings");
    [RelayCommand] public void OpenWindowsSystemInfo() => LaunchWindowsTool(_systemService.OpenWindowsSystemInfo, "System Information");
    [RelayCommand] public void OpenWindowsDefenderSettings() => LaunchWindowsTool(_systemService.OpenWindowsDefenderSettings, "Windows Security");
    [RelayCommand] public void OpenWindowsDisplaySettings() => LaunchWindowsTool(_systemService.OpenWindowsDisplaySettings, "Display Settings");

    private void LaunchWindowsTool(Action action, string name)
    {
        try
        {
            action();
            ActionStatus = $"Opened {name}.";
        }
        catch (Exception ex)
        {
            ActionStatus = $"Could not open {name}: {ex.Message}";
            _notifications.Push("Launch failed", ActionStatus, NotificationSeverity.Warning);
        }

        OnPropertyChanged(nameof(ActionStatus));
    }

    [RelayCommand]
    public async Task ExportSystemReportAsync(string? format)
    {
        var fmt = string.IsNullOrWhiteSpace(format) ? "Markdown" : format;
        var (ext, filter) = fmt switch
        {
            "JSON" => ("json", "JSON files (*.json)|*.json"),
            "Text" => ("txt", "Text files (*.txt)|*.txt"),
            _ => ("md", "Markdown files (*.md)|*.md")
        };

        var fileName = $"SleepOS-Report-{DateTime.Now:yyyyMMdd-HHmm}.{ext}";
        var path = _dialogs.PickSaveReportPath(fileName, filter);
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            var hw = HardwareInventory.Count > 0 ? new HardwareInventoryReport(DateTimeOffset.Now, HardwareInventory.ToArray(), HardwareInventoryWarnings.ToArray()) : await Task.Run(_hardwareInventoryService.Capture);
            var drv = DriverInventory.Count > 0 ? new DriverInventoryReport(DateTimeOffset.Now, DriverInventory.ToArray(), DriverWarnings.ToArray()) : null;

            var snapshot = new SystemReportSnapshot
            {
                GeneratedAt = DateTimeOffset.Now,
                AppVersion = ActiveVersion,
                ActivePowerPlan = ActivePowerProfile,
                PerformanceMode = PerformanceMode,
                Metrics = _latestMetrics,
                Hardware = hw,
                Drivers = drv,
                RecentOperations = OperationHistory.Take(30).ToArray(),
                Benchmarks = BenchmarkHistory.Take(10).ToArray()
            };

            var content = fmt switch
            {
                "JSON" => SystemReportBuilder.BuildJson(snapshot),
                "Text" => SystemReportBuilder.BuildPlainText(snapshot),
                _ => SystemReportBuilder.BuildMarkdown(snapshot)
            };

            await File.WriteAllTextAsync(path, content);
            ActionStatus = $"Exported system report to {path}.";
            RecordHistory("Report", $"Exported {fmt} report", ActionStatus, isReversible: false);
            _notifications.Push("Report exported", Path.GetFileName(path), NotificationSeverity.Success);
        }
        catch (Exception ex)
        {
            _notifications.Push("Export failed", ex.Message, NotificationSeverity.Error);
        }
    }

    [RelayCommand]
    public void OpenLogsFolder()
    {
        try
        {
            Directory.CreateDirectory(LogDirectoryPath);
            using var proc = Process.Start(new ProcessStartInfo { FileName = LogDirectoryPath, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _notifications.Push("Could not open logs folder", ex.Message, NotificationSeverity.Warning);
        }
    }

    [RelayCommand]
    public void RefreshActiveRollbacks()
    {
        ActiveRollbacks.Clear();
        foreach (var item in _processManagementService.GetActiveModifications())
        {
            ActiveRollbacks.Add(item);
        }

        OnPropertyChanged(nameof(ActiveRollbacks));
    }

    [RelayCommand]
    public void RestoreSingleModification(RollbackEntry? entry)
    {
        if (entry is null) return;
        if (_processManagementService.RestoreModification(entry.Key))
        {
            _historyStore.MarkRolledBack(entry.Key);
            RefreshActiveRollbacks();
            LoadOperationHistory();
            _notifications.Push("Rolled back", $"{entry.Kind} restored for {entry.TargetName}.", NotificationSeverity.Success);
        }
        else
        {
            RefreshActiveRollbacks();
            _notifications.Push("Rollback skipped", $"{entry.TargetName} may have already exited or changed.", NotificationSeverity.Warning);
        }
    }

    [RelayCommand]
    public void RestoreAllModifications()
    {
        RestorePerformancePolicies();
        _isClosing = false; // RestorePerformancePolicies sets _isClosing for shutdown; reset for live use
        RefreshActiveRollbacks();
        RecordHistory("Rollback", "Restored all active SleepOS process policies", "All tracked EcoQoS, memory-priority, and CPU-priority changes were reverted.", isReversible: false);
        _notifications.Push("All policies restored", "Active SleepOS process modifications have been reverted.", NotificationSeverity.Success);
    }

    [RelayCommand]
    public void ClearOperationHistory()
    {
        if (!_dialogs.Confirm("Clear Operation History?", "This clears the saved local operation log. Active Windows settings are not changed.", confirmLabel: "Clear Log", riskLevel: OptimizationRiskLevel.Low))
            return;

        _historyStore.Clear();
        OperationHistory.Clear();
    }

    [RelayCommand]
    public async Task UpdateAppAsync()
    {
        if (!_versionService.CanUpdate)
        {
            UpdateStatus = "Install SleepOS via SleepOS-Setup.exe to enable in-app updates.";
            return;
        }

        UpdateStatus = "Checking GitHub Releases...";
        try
        {
            var available = await _versionService.CheckForUpdateAsync();
            if (available is null)
            {
                UpdateStatus = $"SleepOS ({ActiveVersion}) is up to date.";
                return;
            }

            if (!_dialogs.Confirm(
                    $"Update SleepOS to v{available}?",
                    "SleepOS will restore any temporary process policies, download the release package, and restart.",
                    confirmLabel: "Download & Restart",
                    riskLevel: OptimizationRiskLevel.Low))
            {
                UpdateStatus = $"Update v{available} available (skipped).";
                return;
            }

            UpdateStatus = $"Downloading v{available}...";
            RestorePerformancePolicies();
            await _versionService.DownloadAndRestartAsync();
        }
        catch (Exception ex)
        {
            UpdateStatus = $"Update check failed: {ex.Message}";
        }
    }

    private void LoadOperationHistory()
    {
        OperationHistory.Clear();
        foreach (var entry in _historyStore.LoadEntries())
        {
            OperationHistory.Add(entry);
        }

        RecentOptimizations.Clear();
        foreach (var entry in OperationHistory.Take(6))
        {
            RecentOptimizations.Add(new RecentOptimizationEntry
            {
                Title = entry.Title,
                Detail = entry.Detail,
                Timestamp = entry.Timestamp,
                Category = entry.Category
            });
        }
    }

    private void RecordHistory(
        string category,
        string title,
        string detail,
        string whatChanged = "",
        string prevValue = "",
        string newValue = "",
        bool isReversible = false,
        string rollbackKey = "")
    {
        var entry = new OperationHistoryEntry
        {
            Timestamp = DateTimeOffset.Now,
            Category = category,
            Title = title,
            Detail = detail,
            WhatChanged = whatChanged,
            PreviousValue = prevValue,
            NewValue = newValue,
            IsReversible = isReversible,
            RollbackKey = rollbackKey,
            Status = "Applied"
        };

        _historyStore.Record(entry);
        RunOnUi(() =>
        {
            OperationHistory.Insert(0, entry);
            while (OperationHistory.Count > 250) OperationHistory.RemoveAt(OperationHistory.Count - 1);

            RecentOptimizations.Insert(0, new RecentOptimizationEntry
            {
                Title = title,
                Detail = detail,
                Timestamp = entry.Timestamp,
                Category = category
            });
            while (RecentOptimizations.Count > 6) RecentOptimizations.RemoveAt(RecentOptimizations.Count - 1);
        });
    }
}
