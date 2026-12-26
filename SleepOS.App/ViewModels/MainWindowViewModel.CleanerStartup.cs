using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using SleepOS.Core;
using SleepOS.WindowsSystem;

namespace SleepOS.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    public ObservableCollection<CleanupCategoryPreview> CleanerCategories { get; } = [];
    public ObservableCollection<CleanupFileEntry> CleanerPreviewFiles { get; } = [];
    public ObservableCollection<DesktopShortcutCandidate> DuplicateDesktopShortcuts { get; } = [];
    public ObservableCollection<string> DesktopShortcutWarnings { get; } = [];
    public ObservableCollection<StartupItemInfo> StartupItems { get; } = [];

    private CleanupCategoryPreview? _selectedCleanerCategory;
    private long _lastRecycleBinBytes;
    private string _cleanerStatus = "Scan safe cleanup categories to preview file sizes before deleting anything.";
    private string _desktopShortcutStatus = "Scan your Desktop for duplicate .lnk shortcuts. Only duplicate shortcut links are listed.";
    private string _startupStatus = "Checking SleepOS sign-in registration...";
    private string _startupItemsStatus = "Load Windows startup entries to inspect or toggle current-user items.";
    private bool _isScanningCleaner;

    public IReadOnlyList<int> TempAgeOptions { get; } = [1, 7, 14, 30, 60];

    public int CleanupTempMinAgeDays
    {
        get => _cleanupTempMinAgeDays;
        set
        {
            var clamped = Math.Clamp(value, 1, 365);
            if (_cleanupTempMinAgeDays == clamped) return;
            var settings = _settingsStore.Load();
            settings.CleanupTempMinAgeDays = clamped;
            if (SaveSettings(settings))
            {
                SetProperty(ref _cleanupTempMinAgeDays, clamped);
            }
        }
    }

    public CleanupCategoryPreview? SelectedCleanerCategory
    {
        get => _selectedCleanerCategory;
        set
        {
            if (SetProperty(ref _selectedCleanerCategory, value))
            {
                CleanerPreviewFiles.Clear();
                if (value is not null)
                {
                    foreach (var f in value.SampleFiles) CleanerPreviewFiles.Add(f);
                }

                OnPropertyChanged(nameof(CleanerPreviewFiles));
            }
        }
    }

    public bool IsScanningCleaner
    {
        get => _isScanningCleaner;
        private set => SetProperty(ref _isScanningCleaner, value);
    }

    public string CleanerStatus
    {
        get => _cleanerStatus;
        private set => SetProperty(ref _cleanerStatus, value);
    }

    public long CleanerTotalBytes => CleanerCategories.Where(c => !c.IsAnalysisOnly).Sum(c => c.TotalBytes);
    public long CleanerSelectedBytes => CleanerCategories.Where(c => c.IsSelected && !c.IsAnalysisOnly).Sum(c => c.TotalBytes);
    public bool CanCleanSelectedCategories => CleanerCategories.Any(c => c.IsSelected && !c.IsAnalysisOnly && (c.FileCount > 0 || c.TotalBytes > 0));

    public string DesktopShortcutStatus
    {
        get => _desktopShortcutStatus;
        private set => SetProperty(ref _desktopShortcutStatus, value);
    }

    public bool CanRemoveDuplicateShortcuts => DuplicateDesktopShortcuts.Any(s => s.IsSelected);

    public bool AutoStartEnabled { get; private set; }
    public bool IsStartupDelayEnabled => AutoStartEnabled;

    public string StartupStatus
    {
        get => _startupStatus;
        private set => SetProperty(ref _startupStatus, value);
    }

    public string StartupItemsStatus
    {
        get => _startupItemsStatus;
        private set => SetProperty(ref _startupItemsStatus, value);
    }

    public bool StartMinimized
    {
        get => _startMinimized;
        set
        {
            if (SetProperty(ref _startMinimized, value)) SaveStartupSettings();
        }
    }

    public int StartupDelaySeconds
    {
        get => _startupDelaySeconds;
        set
        {
            var normalized = StartupDelayOptions.Contains(value) ? value : 0;
            if (SetProperty(ref _startupDelaySeconds, normalized)) SaveStartupSettings();
        }
    }

    [RelayCommand]
    public async Task ScanCleanerAsync()
    {
        if (IsScanningCleaner) return;
        IsScanningCleaner = true;
        CleanerStatus = "Scanning temporary files, caches, and Recycle Bin...";

        try
        {
            RefreshDriveList();
            var categories = await _systemCleanerService.ScanCategoriesAsync(CleanupTempMinAgeDays);
            CleanerCategories.Clear();
            foreach (var c in categories) CleanerCategories.Add(c);

            _lastRecycleBinBytes = categories.FirstOrDefault(c => c.Category == CleanupCategoryKind.RecycleBin)?.TotalBytes ?? 0;
            SelectedCleanerCategory = categories.FirstOrDefault();

            OnPropertyChanged(nameof(CleanerTotalBytes));
            OnPropertyChanged(nameof(CleanerSelectedBytes));
            OnPropertyChanged(nameof(CanCleanSelectedCategories));

            CleanerStatus = $"Scan complete: {Converters.BytesToReadableConverter.FormatBytes(CleanerTotalBytes)} eligible across {categories.Count} categories.";
        }
        catch (Exception ex)
        {
            CleanerStatus = $"Cleaner scan failed: {ex.Message}";
        }
        finally
        {
            IsScanningCleaner = false;
        }
    }

    [RelayCommand]
    public async Task CleanSelectedCategoriesAsync()
    {
        var selected = CleanerCategories.Where(c => c.IsSelected && !c.IsAnalysisOnly).ToArray();
        if (selected.Length == 0)
        {
            CleanerStatus = "Select at least one cleanup category first.";
            return;
        }

        var filesToClean = selected
            .Where(c => c.Category != CleanupCategoryKind.RecycleBin)
            .SelectMany(c => c.SampleFiles)
            .ToArray();
        var includeRecycleBin = selected.Any(c => c.Category == CleanupCategoryKind.RecycleBin);

        if (filesToClean.Length == 0 && !includeRecycleBin)
        {
            CleanerStatus = "No removable files found in the selected categories.";
            return;
        }

        var details = string.Join(Environment.NewLine, selected.Select(c =>
            $"• {c.Title}: {c.FileCount:N0} items ({Converters.BytesToReadableConverter.FormatBytes(c.TotalBytes)})"));

        var confirmed = _dialogs.Confirm(
            "Confirm System Cleanup",
            "Only the selected temporary/cache categories will be deleted. Personal documents, downloads, and app profiles are never included.",
            details,
            confirmLabel: "Clean Selected",
            riskLevel: includeRecycleBin ? OptimizationRiskLevel.Medium : OptimizationRiskLevel.Low,
            isDestructive: true);
        if (!confirmed) return;

        long totalFreed = 0;
        var totalFiles = 0;
        var skipped = 0;

        if (filesToClean.Length > 0)
        {
            var res = await _systemCleanerService.CleanSelectedFilesAsync(filesToClean);
            totalFreed += res.Bytes;
            totalFiles += res.Files;
            skipped += res.SkippedItems;
        }

        if (includeRecycleBin)
        {
            var rbBytes = _lastRecycleBinBytes;
            var ok = await Task.Run(_systemCleanerService.EmptyRecycleBin);
            if (ok) totalFreed += rbBytes;
        }

        CleanerStatus = $"Cleaned {totalFiles:N0} file(s), freeing {Converters.BytesToReadableConverter.FormatBytes(totalFreed)}." +
            (skipped > 0 ? $" {skipped:N0} locked/skipped item(s) left untouched." : string.Empty);

        RecordHistory("Cleaner", "System cleanup completed", CleanerStatus, isReversible: false);
        _notifications.Push("Cleanup complete", CleanerStatus, NotificationSeverity.Success);
        await ScanCleanerAsync();
    }

    private void RefreshDriveList()
    {
        var drives = _systemCleanerService.GetDrives();
        SystemDrives.Clear();
        foreach (var d in drives) SystemDrives.Add(d);
    }

    [RelayCommand]
    public async Task ScanDuplicateDesktopShortcutsAsync()
    {
        DesktopShortcutStatus = "Scanning Desktop .lnk shortcuts...";
        DuplicateDesktopShortcuts.Clear();
        DesktopShortcutWarnings.Clear();

        try
        {
            var result = await Task.Run(_desktopShortcutService.FindDuplicates);
            foreach (var d in result.Duplicates) DuplicateDesktopShortcuts.Add(d);
            foreach (var w in result.Warnings) DesktopShortcutWarnings.Add(w);

            DesktopShortcutStatus = result.Duplicates.Count == 0
                ? "No duplicate Desktop shortcuts found."
                : $"Found {result.Duplicates.Count:N0} duplicate shortcut(s). Tick the ones you want to send to the Recycle Bin.";
            OnPropertyChanged(nameof(CanRemoveDuplicateShortcuts));
        }
        catch (Exception ex)
        {
            DesktopShortcutStatus = $"Shortcut scan failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task RemoveSelectedDuplicateDesktopShortcutsAsync()
    {
        var selected = DuplicateDesktopShortcuts.Where(s => s.IsSelected).ToArray();
        if (selected.Length == 0)
        {
            DesktopShortcutStatus = "Select at least one duplicate shortcut first.";
            return;
        }

        var details = string.Join(Environment.NewLine, selected.Take(8).Select(s => $"• {s.Name} → {s.TargetPath}"));
        if (!_dialogs.Confirm(
                $"Move {selected.Length:N0} shortcut(s) to Recycle Bin?",
                "Target applications and files are never deleted. Only the selected .lnk shortcut files are moved to the Recycle Bin.",
                details,
                confirmLabel: "Move to Recycle Bin",
                riskLevel: OptimizationRiskLevel.Low))
        {
            return;
        }

        var res = await Task.Run(() => _desktopShortcutService.RemoveSelectedDuplicates(selected));
        await ScanDuplicateDesktopShortcutsAsync();
        DesktopShortcutStatus = $"Moved {res.RemovedCount:N0} shortcut(s) to the Recycle Bin.";
        RecordHistory("Cleaner", "Duplicate shortcuts removed", DesktopShortcutStatus, isReversible: true);
    }

    [RelayCommand]
    public void LoadStartupItems()
    {
        try
        {
            var items = _startupItemsService.GetStartupItems();
            StartupItems.Clear();
            foreach (var item in items) StartupItems.Add(item);
            StartupItemsStatus = $"Found {items.Count:N0} Windows startup entry(ies) ({items.Count(i => i.IsEnabled):N0} enabled).";
        }
        catch (Exception ex)
        {
            StartupItemsStatus = $"Could not enumerate startup entries: {ex.Message}";
        }
    }

    [RelayCommand]
    public void ToggleStartupItem(StartupItemInfo? item)
    {
        if (item is null) return;
        var targetState = !item.IsEnabled;
        var (success, message) = _startupItemsService.SetItemEnabled(item, targetState);
        StartupItemsStatus = message;

        if (success)
        {
            // Refresh UI binding state
            var idx = StartupItems.IndexOf(item);
            if (idx >= 0)
            {
                StartupItems.RemoveAt(idx);
                StartupItems.Insert(idx, item);
            }

            RecordHistory("Startup", $"{(targetState ? "Enabled" : "Disabled")} {item.Name}", message,
                prevValue: (!targetState).ToString(), newValue: targetState.ToString(), isReversible: true);
            _notifications.Push("Startup updated", message, NotificationSeverity.Success);
        }
        else
        {
            _notifications.Push("Startup entry read-only", message, NotificationSeverity.Warning);
        }
    }

    [RelayCommand]
    public void ToggleAutoStart()
    {
        var settings = _settingsStore.Load();
        var next = !AutoStartEnabled;
        settings.AutoStartEnabled = next;
        try
        {
            _startupService.Configure(next, StartupDelaySeconds, StartMinimized);
            if (!SaveSettings(settings))
            {
                _startupService.Configure(AutoStartEnabled, StartupDelaySeconds, StartMinimized);
                return;
            }

            AutoStartEnabled = next;
            StartupStatus = AutoStartEnabled
                ? $"SleepOS starts at sign-in (delay {StartupDelaySeconds}s{(StartMinimized ? ", minimized" : "")})."
                : "SleepOS will not start automatically at sign-in.";
            RecordHistory("Startup", "SleepOS sign-in startup", StartupStatus, isReversible: true);
        }
        catch (Exception ex)
        {
            StartupStatus = $"Could not update Windows sign-in startup: {ex.Message}";
        }

        OnPropertyChanged(nameof(AutoStartEnabled));
        OnPropertyChanged(nameof(IsStartupDelayEnabled));
    }

    private void SaveStartupSettings()
    {
        var settings = _settingsStore.Load();
        settings.StartMinimized = StartMinimized;
        settings.StartupDelaySeconds = StartupDelaySeconds;
        if (!SaveSettings(settings)) return;

        if (!AutoStartEnabled) return;
        try
        {
            _startupService.Configure(true, StartupDelaySeconds, StartMinimized);
            StartupStatus = $"SleepOS starts at sign-in (delay {StartupDelaySeconds}s{(StartMinimized ? ", minimized" : "")}).";
        }
        catch (Exception ex)
        {
            StartupStatus = $"Could not update sign-in options: {ex.Message}";
        }
    }

    private void RefreshStartupStatus()
    {
        try
        {
            AutoStartEnabled = _startupService.IsEnabled;
            StartupStatus = AutoStartEnabled
                ? $"SleepOS starts at sign-in (delay {StartupDelaySeconds}s{(StartMinimized ? ", minimized" : "")})."
                : "SleepOS is not registered for Windows sign-in startup.";
        }
        catch (Exception ex)
        {
            StartupStatus = $"Could not read Windows sign-in startup: {ex.Message}";
        }

        OnPropertyChanged(nameof(AutoStartEnabled));
        OnPropertyChanged(nameof(IsStartupDelayEnabled));
    }
}
