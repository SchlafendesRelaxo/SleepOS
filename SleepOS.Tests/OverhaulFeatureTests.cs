using System.Diagnostics;
using SleepOS.Core;
using SleepOS.Games;
using SleepOS.Monitoring;
using SleepOS.Optimizer;
using SleepOS.Overlay;
using SleepOS.Settings;
using SleepOS.WindowsSystem;

namespace SleepOS.Tests;

public sealed class OverhaulFeatureTests
{
    [Fact]
    public void SystemMonitorServiceCapturesRealMetricsAndDisposesCleanly()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var monitor = new SystemMonitorService();
        var first = monitor.Capture();
        Thread.Sleep(150);
        var second = monitor.Capture();

        Assert.True(second.TotalRamGb is > 0);
        Assert.True(second.RamUsedGb is > 0);
        Assert.True(second.ActiveProcessCount > 0);
        Assert.NotEmpty(second.Drives);
        Assert.NotEmpty(second.RunningProcesses);
        Assert.NotNull(second.CpuUsagePercent);
        Assert.InRange(second.CpuUsagePercent!.Value, 0, 100);
        Assert.NotNull(first.UptimeText);
    }

    [Fact]
    public void SystemReportBuilderProducesMarkdownJsonAndText()
    {
        var snapshot = new SystemReportSnapshot
        {
            GeneratedAt = DateTimeOffset.UtcNow,
            AppVersion = "v1.1.0",
            ActivePowerPlan = "Balanced",
            PerformanceMode = "Balanced",
            Metrics = new SystemMetrics
            {
                CpuUsagePercent = 12.5,
                RamUsedGb = 8.0,
                TotalRamGb = 32.0,
                UptimeText = "1d 02:03:04"
            }
        };

        var md = SystemReportBuilder.BuildMarkdown(snapshot);
        var json = SystemReportBuilder.BuildJson(snapshot);
        var txt = SystemReportBuilder.BuildPlainText(snapshot);

        Assert.Contains("SleepOS System Diagnostic Report", md);
        Assert.Contains("12.5%", md);
        Assert.Contains("\"AppVersion\": \"v1.1.0\"", json);
        Assert.DoesNotContain("**", txt);
    }

    [Fact]
    public void RecommendationEngineGeneratesHonestEvidenceBasedItems()
    {
        var ctx = new SystemHealthContext(
            CpuUsagePercent: 45,
            RamUsagePercent: 86,
            SystemDriveFreePercent: 8,
            TempCleanupBytes: 400L * 1024 * 1024,
            RecycleBinBytes: 2L * 1024 * 1024 * 1024,
            StartupEnabledCount: 14,
            HiddenBackgroundAppCount: 15,
            ActivePowerPlan: "Power saver",
            ActiveGameCount: 1,
            AutomaticMemorySaverEnabled: false,
            ManagedAppRuleCount: 0);

        var recs = OptimizationRecommendationEngine.Analyze(ctx);

        Assert.Contains(recs, r => r.Id == "enable-memory-saver" && r.IsReversible);
        Assert.Contains(recs, r => r.Id == "switch-away-power-saver");
        Assert.Contains(recs, r => r.Id == "clean-temp-files");
        Assert.Contains(recs, r => r.Id == "empty-recycle-bin");
        Assert.Contains(recs, r => r.Id == "review-startup-items");
        Assert.Contains(recs, r => r.Id == "low-system-drive-space");
        Assert.Contains(recs, r => r.Id == "review-background-apps");
        Assert.All(recs, r =>
        {
            Assert.False(string.IsNullOrWhiteSpace(r.WhatItChanges));
            Assert.False(string.IsNullOrWhiteSpace(r.ExpectedEffect));
            Assert.False(string.IsNullOrWhiteSpace(r.Risks));
        });
    }

    [Fact]
    public void GameServiceReturnsEmptyWhenNoGameRunningAndValidatesSafePriorities()
    {
        var running = new GameService().GetRunningGames([]);
        Assert.DoesNotContain(running, g => g.Name.Contains("No active game", StringComparison.OrdinalIgnoreCase));

        var validated = GameService.ValidateGameProfile(new GamePerformanceProfile
        {
            ExecutablePath = @"C:\Games\Test\test.exe",
            TargetProcessPriority = "RealTime",
            PerformanceMode = "Gaming"
        });
        Assert.Equal("Normal", validated.TargetProcessPriority);
    }

    [Fact]
    public void GameSessionTrackerTracksStartAndEndDurations()
    {
        var tracker = new GameSessionTracker();
        var t0 = DateTimeOffset.UtcNow;
        var game = new GameSession
        {
            Name = "cs2",
            DisplayName = "Counter-Strike 2",
            Status = "Running",
            Path = @"C:\Games\cs2.exe",
            PerformanceMode = "Gaming"
        };

        var startRes = tracker.StartOrUpdateSessions([game], t0);
        Assert.Single(startRes.StartedSessions);
        Assert.Empty(startRes.EndedSessions);
        Assert.Single(tracker.ActiveSessions);

        var endRes = tracker.StartOrUpdateSessions([], t0.AddSeconds(45));
        Assert.Empty(endRes.StartedSessions);
        var ended = Assert.Single(endRes.EndedSessions);
        Assert.Equal(45, ended.DurationSeconds, precision: 1);
        Assert.Empty(tracker.ActiveSessions);
    }

    [Fact]
    public void CleanupPathSafetyBlocksTraversalAndProtectedRoots()
    {
        var root = Path.Combine(Path.GetTempPath(), "SleepOSRootTest");
        var validFile = Path.Combine(root, "sub", "old.tmp");
        var escapedFile = Path.Combine(root, "..", "outside.tmp");

        Assert.True(CleanupPathSafety.IsPathInsideAllowedRoot(validFile, [root]));
        Assert.False(CleanupPathSafety.IsPathInsideAllowedRoot(escapedFile, [root]));
        Assert.True(CleanupPathSafety.IsProtectedSystemOrRootDirectory(Path.GetPathRoot(Environment.SystemDirectory)!));
        Assert.True(CleanupPathSafety.IsProtectedSystemOrRootDirectory(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)));
    }

    [Fact]
    public void StartupApprovalHelperParsesAndBuildsTaskManagerBytes()
    {
        Assert.True(StartupApprovalHelper.IsEnabled(null));
        var disabled = StartupApprovalHelper.BuildApprovedValue(false, DateTimeOffset.UtcNow);
        Assert.Equal(12, disabled.Length);
        Assert.False(StartupApprovalHelper.IsEnabled(disabled));

        var enabled = StartupApprovalHelper.BuildApprovedValue(true, DateTimeOffset.UtcNow);
        Assert.True(StartupApprovalHelper.IsEnabled(enabled));
    }

    [Fact]
    public void CorruptSettingsFileIsBackedUpAndRecoveredWithoutCrashing()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"sleepos-corrupt-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var filePath = Path.Combine(dir, "settings.json");

        try
        {
            File.WriteAllText(filePath, "{ invalid json !!!");
            var store = new JsonAppSettingsStore(filePath);
            var loaded = store.Load();

            Assert.NotNull(loaded);
            Assert.NotNull(store.LastLoadWarning);
            Assert.NotEmpty(Directory.GetFiles(dir, "settings.json.corrupt-*"));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void OperationHistoryStoreRecordsAndMarksRolledBack()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"sleepos-history-{Guid.NewGuid():N}");
        var filePath = Path.Combine(dir, "history.json");

        try
        {
            var store = new JsonOperationHistoryStore(filePath);
            store.Record(new OperationHistoryEntry
            {
                Category = "Process",
                Title = "Applied EcoQoS",
                Detail = "Test",
                IsReversible = true,
                RollbackKey = "eco:123:456"
            });

            var entries = store.LoadEntries();
            Assert.Single(entries);
            Assert.False(entries[0].IsRolledBack);

            store.MarkRolledBack("eco:123:456");
            Assert.True(store.LoadEntries()[0].IsRolledBack);

            store.Clear();
            Assert.Empty(store.LoadEntries());
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void ProcessManagementServiceRejectsRealTimeAndMarksSelfProtected()
    {
        if (!OperatingSystem.IsWindows()) return;

        var svc = new ProcessManagementService();
        Assert.Throws<ArgumentOutOfRangeException>(() => svc.SetPriority([], ProcessPriorityClass.RealTime));
        Assert.Throws<ArgumentOutOfRangeException>(() => svc.SetPriority([], ProcessPriorityClass.High));

        var all = svc.GetAllProcesses();
        var self = Assert.Single(all.Processes, p => p.ProcessId == Environment.ProcessId);
        Assert.True(self.IsProtected);
    }

    [Fact]
    public void OverlayFormatterProducesReadableTelemetryStrip()
    {
        var text = InAppStatusStripFormatter.Format(new TelemetrySnapshot(24, 52, 61, 12.4, 32, "cs2", "Gaming"));
        Assert.Contains("CPU 24%", text);
        Assert.Contains("GPU 52% (61°C)", text);
        Assert.Contains("cs2 • Gaming", text);
    }
}
