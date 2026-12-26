using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32.SafeHandles;
using SleepOS.Core;

namespace SleepOS.WindowsSystem;

public sealed class ManagedProcessCandidate
{
    public int ProcessId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string ExecutablePath { get; init; } = string.Empty;
    public string ProductDescription { get; init; } = string.Empty;
    public string Publisher { get; init; } = string.Empty;
    public string FileVersion { get; init; } = string.Empty;
    public long StartTimeUtcTicks { get; init; }
    public double MemoryMb { get; init; }
    public double PrivateMemoryMb { get; init; }
    public bool HasVisibleWindow { get; init; }
    public bool IsForeground { get; init; }
    public TimeSpan InactiveFor { get; init; }
    public string WindowActivity => IsProtected ? "Protected" : IsForeground ? "Foreground" : HasVisibleWindow ? "Background" : "No visible window";
    public double? CpuUsagePercent { get; init; }
    public double? DiskReadKbPerSec { get; init; }
    public double? DiskWriteKbPerSec { get; init; }
    public string CpuUsageText => CpuUsagePercent is { } cpu ? $"{cpu:F1}% CPU" : "CPU N/A";
    public string DiskIoText => DiskReadKbPerSec is { } r && DiskWriteKbPerSec is { } w
        ? $"{r + w:F0} KB/s"
        : "—";
    public string Priority { get; init; } = "Unavailable";
    public int ThreadCount { get; init; }
    public int HandleCount { get; init; }
    public bool HasPublisherMetadata { get; init; }
    public string Recommendation { get; init; } = string.Empty;
    public string RecommendationDetails { get; init; } = string.Empty;
    public bool IsSuggestedForReview { get; init; }
    public bool IsProtected { get; init; }
    public string ProtectionReason { get; init; } = string.Empty;
    public bool HasEcoQoS { get; init; }
    public uint? MemoryPriorityLevel { get; init; }
    public bool IsSelected { get; set; }
    public bool IsMemorySaverManaged { get; set; }
}

public sealed record ProcessScanResult(IReadOnlyList<ManagedProcessCandidate> Processes, int SkippedProcesses);

public sealed record ProcessStopResult(int StoppedCount, IReadOnlyList<string> Failures);
public sealed record ProcessEfficiencyResult(int UpdatedCount, IReadOnlyList<string> Failures);
public sealed record ProcessMemoryTrimResult(int TrimmedCount, double ObservedReductionMb, IReadOnlyList<string> Failures);
public sealed record ProcessPriorityResult(int UpdatedCount, IReadOnlyList<string> Failures);
public sealed record ProcessMemoryPriorityResult(int UpdatedCount, IReadOnlyList<string> Failures);

public sealed record ProcessRecommendation(string Title, string Details, bool IsSuggestedForReview);

public static class ProcessRecommendationRules
{
    public static ProcessRecommendation Evaluate(
        bool isRecognizedGame,
        bool hasVisibleWindow,
        bool hasPublisherMetadata)
    {
        if (isRecognizedGame)
        {
            return new ProcessRecommendation(
                "Active game",
                "Not recommended to close while you are playing.",
                false);
        }

        if (hasVisibleWindow)
        {
            return new ProcessRecommendation(
                "Visible app",
                "This app has a visible window, so it is not suggested for review. Memory use alone does not make an app unnecessary.",
                false);
        }

        return hasPublisherMetadata
            ? new ProcessRecommendation(
                "Hidden background app",
                "No visible window. It may still be needed by another app; review its name and path before closing.",
                true)
            : new ProcessRecommendation(
                "Unknown background app",
                "No visible window and publisher metadata is missing. This does not mean it is unsafe or unnecessary; check its description and path before closing.",
                true);
    }

    public static bool CanAdjustBackgroundMemory(bool isRecognizedGame, bool isForeground) =>
        !isRecognizedGame && !isForeground;
}

public interface IProcessManagementService
{
    ProcessScanResult GetStoppableProcesses(IReadOnlySet<string>? activeGameProcessNames = null);
    ProcessScanResult GetAllProcesses(IReadOnlySet<string>? activeGameProcessNames = null, CancellationToken cancellationToken = default);
    ProcessStopResult StopSelectedProcesses(IEnumerable<ManagedProcessCandidate> candidates);
    ProcessMemoryTrimResult TrimWorkingSets(IEnumerable<ManagedProcessCandidate> candidates);
    ProcessMemoryPriorityResult SetMemoryPriority(IEnumerable<ManagedProcessCandidate> candidates, bool enabled);
    ProcessMemoryPriorityResult RestoreMemoryPriorities();
    ProcessEfficiencyResult SetEfficiencyMode(IEnumerable<ManagedProcessCandidate> candidates, bool enabled);
    ProcessEfficiencyResult RestoreEfficiencyModes();
    ProcessPriorityResult SetPriority(IEnumerable<ManagedProcessCandidate> candidates, ProcessPriorityClass? priorityClass);
    ProcessPriorityResult RestoreProcessPriorities();
    IReadOnlyList<RollbackEntry> GetActiveModifications();
    bool RestoreModification(string key);
}

public sealed class ProcessManagementService : IProcessManagementService
{
    private const uint ProcessSetInformation = 0x0200;
    private const uint ProcessSetQuota = 0x0100;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint ProcessTerminate = 0x0001;
    private const uint ProcessSynchronize = 0x00100000;
    private const uint ExecutionSpeedThrottling = 0x1;
    private const uint LowMemoryPriority = 2;
    private const int ProcessMemoryPriorityInformationClass = 0;
    private const int ProcessPowerThrottlingInformation = 4;

    private const uint ScManagerEnumerateService = 0x0004;
    private const uint ServiceWin32 = 0x00000030;
    private const uint ServiceStateAll = 0x00000003;
    private const int ScEnumProcessInfo = 0;
    private const int ErrorMoreData = 234;

    private readonly object _cpuSamplesLock = new();
    private readonly Dictionary<int, (long StartTimeTicks, TimeSpan CpuTime, DateTime SampledAt)> _cpuSamples = [];
    private readonly Dictionary<(int ProcessId, long StartTimeTicks), (ulong ReadBytes, ulong WriteBytes, DateTime SampledAt)> _ioSamples = [];
    private readonly Dictionary<(int ProcessId, long StartTimeTicks), DateTime> _inactiveSince = [];

    private readonly object _powerStatesLock = new();
    private readonly Dictionary<(int ProcessId, long StartTimeTicks), (string Name, bool HadControl, bool HadState, DateTimeOffset AppliedAt)> _originalPowerStates = [];
    private readonly Dictionary<(int ProcessId, long StartTimeTicks), (string Name, uint OriginalPriority, uint AppliedPriority, DateTimeOffset AppliedAt)> _originalMemoryPriorities = [];
    private readonly Dictionary<(int ProcessId, long StartTimeTicks), (string Name, ProcessPriorityClass OriginalPriority, ProcessPriorityClass AppliedPriority, DateTimeOffset AppliedAt)> _originalPriorities = [];

    private readonly ConcurrentDictionary<(string Path, long LastWriteTicks), CachedFileMetadata> _metadataCache = new();
    private readonly object _serviceCacheLock = new();
    private HashSet<int> _cachedServicePids = [];
    private DateTime _serviceCacheExpiresUtc = DateTime.MinValue;

    private static readonly HashSet<string> ProtectedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "audiodg", "conhost", "consent", "csrss", "ctfmon", "dashost", "dllhost",
        "dwm", "explorer", "fontdrvhost", "idle", "lockapp", "logonui", "lsaiso",
        "lsass", "memory compression", "msmpeng", "mssense", "nissrv", "registry",
        "runtimebroker", "searchindexer", "secure system", "securityhealthservice",
        "services", "shellexperiencehost", "sihost", "smartscreen", "smss",
        "spoolsv", "startmenuexperiencehost", "svchost", "system", "taskhostw",
        "taskmgr", "textinputhost", "update", "wininit", "winlogon", "wmiprvse"
    };

    public ProcessScanResult GetStoppableProcesses(IReadOnlySet<string>? activeGameProcessNames = null) =>
        ScanProcesses(activeGameProcessNames, includeProtected: false, CancellationToken.None);

    public ProcessScanResult GetAllProcesses(
        IReadOnlySet<string>? activeGameProcessNames = null,
        CancellationToken cancellationToken = default) =>
        ScanProcesses(activeGameProcessNames, includeProtected: true, cancellationToken);

    private ProcessScanResult ScanProcesses(
        IReadOnlySet<string>? activeGameProcessNames,
        bool includeProtected,
        CancellationToken cancellationToken)
    {
        var candidates = new List<ManagedProcessCandidate>();
        var skipped = 0;
        var observedProcessIds = new HashSet<int>();
        var serviceProcessIds = GetRunningServiceProcessIds();
        var foregroundProcessId = GetForegroundProcessId();
        var currentSessionId = Process.GetCurrentProcess().SessionId;

        foreach (var process in Process.GetProcesses())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                observedProcessIds.Add(process.Id);
                var (isProtected, protectionReason, canonicalPath) = EvaluateProtection(
                    process,
                    serviceProcessIds,
                    currentSessionId);

                if (isProtected && !includeProtected)
                {
                    continue;
                }

                if (!isProtected && string.IsNullOrWhiteSpace(canonicalPath))
                {
                    continue;
                }

                var memoryMb = Math.Round(process.WorkingSet64 / (1024d * 1024d), 1);
                var privateMemoryMb = Math.Round(process.PrivateMemorySize64 / (1024d * 1024d), 1);
                var hasVisibleWindow = process.MainWindowHandle != IntPtr.Zero;
                var startTimeTicks = SafeGetStartTimeTicks(process);
                var isForeground = process.Id == foregroundProcessId;
                var inactiveFor = startTimeTicks > 0
                    ? GetInactiveDuration(process.Id, startTimeTicks, isForeground)
                    : TimeSpan.Zero;

                var meta = GetCachedMetadata(canonicalPath ?? string.Empty, process.ProcessName);
                var isGame = !isProtected && activeGameProcessNames?.Contains(process.ProcessName) == true;
                var recommendation = isProtected
                    ? new ProcessRecommendation("Protected system / service process", protectionReason, false)
                    : ProcessRecommendationRules.Evaluate(isGame, hasVisibleWindow, meta.HasPublisherMetadata);

                var (readKb, writeKb) = startTimeTicks > 0
                    ? GetDiskIoRates(process, startTimeTicks)
                    : (null, null);

                var (hasEco, memPriority) = ReadPolicyHints(process.Id);

                candidates.Add(new ManagedProcessCandidate
                {
                    ProcessId = process.Id,
                    Name = process.ProcessName,
                    ExecutablePath = canonicalPath ?? string.Empty,
                    ProductDescription = meta.ProductDescription,
                    Publisher = meta.Publisher,
                    FileVersion = meta.FileVersion,
                    StartTimeUtcTicks = startTimeTicks,
                    MemoryMb = memoryMb,
                    PrivateMemoryMb = privateMemoryMb,
                    HasVisibleWindow = hasVisibleWindow,
                    IsForeground = isForeground,
                    InactiveFor = inactiveFor,
                    CpuUsagePercent = startTimeTicks > 0 ? GetCpuUsage(process, startTimeTicks) : null,
                    DiskReadKbPerSec = readKb,
                    DiskWriteKbPerSec = writeKb,
                    Priority = GetPriority(process),
                    ThreadCount = SafeGetThreadCount(process),
                    HandleCount = SafeGetHandleCount(process),
                    HasPublisherMetadata = meta.HasPublisherMetadata,
                    Recommendation = recommendation.Title,
                    RecommendationDetails = recommendation.Details,
                    IsSuggestedForReview = !isProtected && recommendation.IsSuggestedForReview,
                    IsProtected = isProtected,
                    ProtectionReason = protectionReason,
                    HasEcoQoS = hasEco,
                    MemoryPriorityLevel = memPriority
                });
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException or ArgumentException or IOException)
            {
                skipped++;
            }
            finally
            {
                process.Dispose();
            }
        }

        lock (_cpuSamplesLock)
        {
            foreach (var processId in _cpuSamples.Keys.Where(pid => !observedProcessIds.Contains(pid)).ToArray())
            {
                _cpuSamples.Remove(processId);
            }

            foreach (var key in _inactiveSince.Keys.Where(k => !observedProcessIds.Contains(k.ProcessId)).ToArray())
            {
                _inactiveSince.Remove(key);
            }

            foreach (var key in _ioSamples.Keys.Where(k => !observedProcessIds.Contains(k.ProcessId)).ToArray())
            {
                _ioSamples.Remove(key);
            }
        }

        return new ProcessScanResult(
            candidates.OrderByDescending(c => c.IsSuggestedForReview)
                .ThenBy(c => c.IsProtected)
                .ThenByDescending(c => c.MemoryMb)
                .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            skipped);
    }

    public ProcessStopResult StopSelectedProcesses(IEnumerable<ManagedProcessCandidate> candidates)
    {
        var stopped = 0;
        var failures = new List<string>();
        var serviceProcessIds = GetRunningServiceProcessIds();

        foreach (var candidate in candidates.DistinctBy(c => (c.ProcessId, c.StartTimeUtcTicks)))
        {
            try
            {
                if (candidate.ProcessId <= 4 ||
                    candidate.ProcessId == Environment.ProcessId ||
                    ProtectedProcessNames.Contains(candidate.Name) ||
                    serviceProcessIds.Contains(candidate.ProcessId))
                {
                    failures.Add($"{candidate.Name}: protected system or service process.");
                    continue;
                }

                using var handle = OpenVerifiedProcessHandle(
                    candidate,
                    ProcessTerminate | ProcessQueryLimitedInformation | ProcessSynchronize,
                    serviceProcessIds,
                    out var failureReason);
                if (handle is null)
                {
                    failures.Add($"{candidate.Name}: {failureReason}");
                    continue;
                }

                if (!TerminateProcess(handle, 1))
                {
                    failures.Add($"{candidate.Name}: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
                    continue;
                }

                const uint waitTimeoutMs = 3000;
                var waitResult = WaitForSingleObject(handle, waitTimeoutMs);
                if (waitResult != 0)
                {
                    failures.Add($"{candidate.Name}: did not exit in time.");
                    continue;
                }

                stopped++;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException or ArgumentException or IOException)
            {
                failures.Add($"{candidate.Name}: {ex.Message}");
            }
        }

        return new ProcessStopResult(stopped, failures);
    }

    [SupportedOSPlatform("windows")]
    public ProcessMemoryTrimResult TrimWorkingSets(IEnumerable<ManagedProcessCandidate> candidates)
    {
        var trimmed = 0;
        var observedReductionMb = 0d;
        var failures = new List<string>();
        var serviceProcessIds = GetRunningServiceProcessIds();
        var foregroundProcessId = GetForegroundProcessId();

        foreach (var candidate in candidates.DistinctBy(c => (c.ProcessId, c.StartTimeUtcTicks)))
        {
            try
            {
                if (candidate.ProcessId <= 4 ||
                    candidate.ProcessId == Environment.ProcessId ||
                    ProtectedProcessNames.Contains(candidate.Name) ||
                    serviceProcessIds.Contains(candidate.ProcessId))
                {
                    failures.Add($"{candidate.Name}: protected system or service process.");
                    continue;
                }

                var isRecognizedGame = string.Equals(candidate.Recommendation, "Active game", StringComparison.Ordinal);
                if (!ProcessRecommendationRules.CanAdjustBackgroundMemory(isRecognizedGame, candidate.ProcessId == foregroundProcessId))
                {
                    failures.Add($"{candidate.Name}: the active game or foreground process is protected.");
                    continue;
                }

                using var handle = OpenVerifiedProcessHandle(
                    candidate,
                    ProcessSetQuota | ProcessQueryLimitedInformation,
                    serviceProcessIds,
                    out var failureReason);
                if (handle is null)
                {
                    failures.Add($"{candidate.Name}: {failureReason}");
                    continue;
                }

                long beforeBytes = 0;
                try
                {
                    using var p = Process.GetProcessById(candidate.ProcessId);
                    beforeBytes = p.WorkingSet64;
                }
                catch { /* best-effort delta */ }

                if (!EmptyWorkingSet(handle))
                {
                    failures.Add($"{candidate.Name}: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
                    continue;
                }

                try
                {
                    using var p = Process.GetProcessById(candidate.ProcessId);
                    var afterBytes = p.WorkingSet64;
                    if (beforeBytes > 0)
                    {
                        observedReductionMb += Math.Max(0, beforeBytes - afterBytes) / (1024d * 1024d);
                    }
                }
                catch { /* best-effort delta */ }

                trimmed++;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
            {
                failures.Add($"{candidate.Name}: {ex.Message}");
            }
        }

        return new ProcessMemoryTrimResult(trimmed, observedReductionMb, failures);
    }

    [SupportedOSPlatform("windows")]
    public ProcessMemoryPriorityResult SetMemoryPriority(IEnumerable<ManagedProcessCandidate> candidates, bool enabled)
    {
        var updated = 0;
        var failures = new List<string>();
        var serviceProcessIds = GetRunningServiceProcessIds();
        var foregroundProcessId = GetForegroundProcessId();

        foreach (var candidate in candidates.DistinctBy(c => (c.ProcessId, c.StartTimeUtcTicks)))
        {
            var key = (candidate.ProcessId, candidate.StartTimeUtcTicks);
            try
            {
                if (candidate.ProcessId <= 4 ||
                    candidate.ProcessId == Environment.ProcessId ||
                    ProtectedProcessNames.Contains(candidate.Name) ||
                    serviceProcessIds.Contains(candidate.ProcessId))
                {
                    failures.Add($"{candidate.Name}: protected system or service process.");
                    continue;
                }

                var isRecognizedGame = string.Equals(candidate.Recommendation, "Active game", StringComparison.Ordinal);
                if (enabled && !ProcessRecommendationRules.CanAdjustBackgroundMemory(isRecognizedGame, candidate.ProcessId == foregroundProcessId))
                {
                    failures.Add($"{candidate.Name}: the active game or foreground process is protected.");
                    continue;
                }

                using var handle = OpenVerifiedProcessHandle(
                    candidate,
                    ProcessSetInformation | ProcessQueryLimitedInformation,
                    serviceProcessIds,
                    out var failureReason);
                if (handle is null)
                {
                    if (!enabled) RemoveSavedMemoryPriority(key);
                    failures.Add($"{candidate.Name}: {failureReason}");
                    continue;
                }

                var state = new ProcessMemoryPriorityInformation();
                if (!GetProcessInformation(
                        handle,
                        ProcessMemoryPriorityInformationClass,
                        ref state,
                        (uint)Marshal.SizeOf<ProcessMemoryPriorityInformation>()))
                {
                    failures.Add($"{candidate.Name}: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
                    continue;
                }

                uint targetPriority;
                if (enabled)
                {
                    targetPriority = Math.Min(state.MemoryPriority, LowMemoryPriority);
                    lock (_powerStatesLock)
                    {
                        _originalMemoryPriorities.TryAdd(
                            key,
                            (candidate.Name, state.MemoryPriority, targetPriority, DateTimeOffset.Now));
                    }
                }
                else
                {
                    lock (_powerStatesLock)
                    {
                        if (!_originalMemoryPriorities.TryGetValue(key, out var saved))
                        {
                            continue;
                        }

                        if (state.MemoryPriority != saved.AppliedPriority)
                        {
                            _originalMemoryPriorities.Remove(key);
                            continue;
                        }

                        targetPriority = saved.OriginalPriority;
                    }
                }

                if (state.MemoryPriority == targetPriority)
                {
                    if (!enabled) RemoveSavedMemoryPriority(key);
                    updated++;
                    continue;
                }

                var target = new ProcessMemoryPriorityInformation { MemoryPriority = targetPriority };
                if (!SetProcessInformation(
                        handle,
                        ProcessMemoryPriorityInformationClass,
                        ref target,
                        (uint)Marshal.SizeOf<ProcessMemoryPriorityInformation>()))
                {
                    failures.Add($"{candidate.Name}: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
                    continue;
                }

                if (!enabled) RemoveSavedMemoryPriority(key);
                updated++;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
            {
                if (!enabled) RemoveSavedMemoryPriority(key);
                failures.Add($"{candidate.Name}: {ex.Message}");
            }
        }

        return new ProcessMemoryPriorityResult(updated, failures);
    }

    [SupportedOSPlatform("windows")]
    public ProcessMemoryPriorityResult RestoreMemoryPriorities()
    {
        KeyValuePair<(int ProcessId, long StartTimeTicks), (string Name, uint OriginalPriority, uint AppliedPriority, DateTimeOffset AppliedAt)>[] items;
        lock (_powerStatesLock)
        {
            items = _originalMemoryPriorities.ToArray();
        }

        var restored = 0;
        var failures = new List<string>();
        var serviceProcessIds = GetRunningServiceProcessIds();

        foreach (var (key, saved) in items)
        {
            try
            {
                if (key.ProcessId == Environment.ProcessId || serviceProcessIds.Contains(key.ProcessId))
                {
                    RemoveSavedMemoryPriority(key);
                    continue;
                }

                using var handle = OpenVerifiedHandleByKey(key, ProcessSetInformation | ProcessQueryLimitedInformation, serviceProcessIds);
                if (handle is null)
                {
                    RemoveSavedMemoryPriority(key);
                    continue;
                }

                var current = new ProcessMemoryPriorityInformation();
                if (!GetProcessInformation(handle, ProcessMemoryPriorityInformationClass, ref current, (uint)Marshal.SizeOf<ProcessMemoryPriorityInformation>()))
                {
                    failures.Add($"{saved.Name}: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
                    continue;
                }

                if (current.MemoryPriority != saved.AppliedPriority)
                {
                    RemoveSavedMemoryPriority(key);
                    continue;
                }

                var target = new ProcessMemoryPriorityInformation { MemoryPriority = saved.OriginalPriority };
                if (!SetProcessInformation(handle, ProcessMemoryPriorityInformationClass, ref target, (uint)Marshal.SizeOf<ProcessMemoryPriorityInformation>()))
                {
                    failures.Add($"{saved.Name}: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
                    continue;
                }

                restored++;
                RemoveSavedMemoryPriority(key);
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
            {
                failures.Add($"{saved.Name}: {ex.Message}");
            }
        }

        return new ProcessMemoryPriorityResult(restored, failures);
    }

    [SupportedOSPlatform("windows")]
    public ProcessEfficiencyResult SetEfficiencyMode(IEnumerable<ManagedProcessCandidate> candidates, bool enabled)
    {
        var updated = 0;
        var failures = new List<string>();
        var serviceProcessIds = GetRunningServiceProcessIds();

        foreach (var candidate in candidates.DistinctBy(c => (c.ProcessId, c.StartTimeUtcTicks)))
        {
            var key = (candidate.ProcessId, candidate.StartTimeUtcTicks);
            try
            {
                if (candidate.ProcessId <= 4 ||
                    candidate.ProcessId == Environment.ProcessId ||
                    ProtectedProcessNames.Contains(candidate.Name) ||
                    serviceProcessIds.Contains(candidate.ProcessId))
                {
                    failures.Add($"{candidate.Name}: protected system or service process.");
                    continue;
                }

                using var handle = OpenVerifiedProcessHandle(
                    candidate,
                    ProcessSetInformation | ProcessQueryLimitedInformation,
                    serviceProcessIds,
                    out var failureReason);
                if (handle is null)
                {
                    failures.Add($"{candidate.Name}: {failureReason}");
                    continue;
                }

                var state = new ProcessPowerThrottlingState { Version = 1 };
                if (!GetProcessInformation(handle, ProcessPowerThrottlingInformation, ref state, (uint)Marshal.SizeOf<ProcessPowerThrottlingState>()))
                {
                    failures.Add($"{candidate.Name}: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
                    continue;
                }

                ProcessPowerThrottlingState target = state;
                var hasPrevious = false;
                lock (_powerStatesLock)
                {
                    if (enabled)
                    {
                        var hadControl = (state.ControlMask & ExecutionSpeedThrottling) != 0;
                        var hadState = (state.StateMask & ExecutionSpeedThrottling) != 0;
                        _originalPowerStates.TryAdd(key, (candidate.Name, hadControl, hadState, DateTimeOffset.Now));
                        target.ControlMask |= ExecutionSpeedThrottling;
                        target.StateMask |= ExecutionSpeedThrottling;
                    }
                    else if (_originalPowerStates.TryGetValue(key, out var previous))
                    {
                        hasPrevious = true;
                        if (previous.HadControl)
                        {
                            target.ControlMask |= ExecutionSpeedThrottling;
                        }
                        else
                        {
                            target.ControlMask &= ~ExecutionSpeedThrottling;
                        }

                        if (previous.HadState)
                        {
                            target.StateMask |= ExecutionSpeedThrottling;
                        }
                        else
                        {
                            target.StateMask &= ~ExecutionSpeedThrottling;
                        }
                    }
                    else
                    {
                        failures.Add($"{candidate.Name}: no SleepOS efficiency policy is available to restore.");
                        continue;
                    }
                }

                if (!SetProcessInformation(handle, ProcessPowerThrottlingInformation, ref target, (uint)Marshal.SizeOf<ProcessPowerThrottlingState>()))
                {
                    failures.Add($"{candidate.Name}: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
                    continue;
                }

                updated++;
                if (!enabled && hasPrevious)
                {
                    lock (_powerStatesLock)
                    {
                        _originalPowerStates.Remove(key);
                    }
                }
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
            {
                failures.Add($"{candidate.Name}: {ex.Message}");
            }
        }

        return new ProcessEfficiencyResult(updated, failures);
    }

    [SupportedOSPlatform("windows")]
    public ProcessEfficiencyResult RestoreEfficiencyModes()
    {
        KeyValuePair<(int ProcessId, long StartTimeTicks), (string Name, bool HadControl, bool HadState, DateTimeOffset AppliedAt)>[] states;
        lock (_powerStatesLock)
        {
            states = _originalPowerStates.ToArray();
        }

        var restored = 0;
        var failures = new List<string>();
        var serviceProcessIds = GetRunningServiceProcessIds();

        foreach (var (key, prev) in states)
        {
            try
            {
                if (key.ProcessId == Environment.ProcessId || serviceProcessIds.Contains(key.ProcessId))
                {
                    lock (_powerStatesLock) { _originalPowerStates.Remove(key); }
                    continue;
                }

                using var handle = OpenVerifiedHandleByKey(key, ProcessSetInformation | ProcessQueryLimitedInformation, serviceProcessIds);
                if (handle is null)
                {
                    lock (_powerStatesLock) { _originalPowerStates.Remove(key); }
                    continue;
                }

                var current = new ProcessPowerThrottlingState { Version = 1 };
                if (!GetProcessInformation(handle, ProcessPowerThrottlingInformation, ref current, (uint)Marshal.SizeOf<ProcessPowerThrottlingState>()))
                {
                    failures.Add($"{prev.Name}: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
                    continue;
                }

                if (prev.HadControl) current.ControlMask |= ExecutionSpeedThrottling;
                else current.ControlMask &= ~ExecutionSpeedThrottling;

                if (prev.HadState) current.StateMask |= ExecutionSpeedThrottling;
                else current.StateMask &= ~ExecutionSpeedThrottling;

                if (!SetProcessInformation(handle, ProcessPowerThrottlingInformation, ref current, (uint)Marshal.SizeOf<ProcessPowerThrottlingState>()))
                {
                    failures.Add($"{prev.Name}: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
                    continue;
                }

                restored++;
                lock (_powerStatesLock) { _originalPowerStates.Remove(key); }
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
            {
                failures.Add($"{prev.Name}: {ex.Message}");
            }
        }

        return new ProcessEfficiencyResult(restored, failures);
    }

    [SupportedOSPlatform("windows")]
    public ProcessPriorityResult SetPriority(IEnumerable<ManagedProcessCandidate> candidates, ProcessPriorityClass? priorityClass)
    {
        if (priorityClass is not null &&
            priorityClass is not (ProcessPriorityClass.Idle or ProcessPriorityClass.BelowNormal or ProcessPriorityClass.Normal or ProcessPriorityClass.AboveNormal))
        {
            throw new ArgumentOutOfRangeException(nameof(priorityClass), "SleepOS blocks High and RealTime priorities for system stability.");
        }

        var updated = 0;
        var failures = new List<string>();
        var serviceProcessIds = GetRunningServiceProcessIds();

        foreach (var candidate in candidates.DistinctBy(c => (c.ProcessId, c.StartTimeUtcTicks)))
        {
            try
            {
                if (candidate.ProcessId <= 4 ||
                    candidate.ProcessId == Environment.ProcessId ||
                    ProtectedProcessNames.Contains(candidate.Name) ||
                    serviceProcessIds.Contains(candidate.ProcessId))
                {
                    failures.Add($"{candidate.Name}: protected system or service process.");
                    continue;
                }

                using var handle = OpenVerifiedProcessHandle(candidate, ProcessQueryLimitedInformation, serviceProcessIds, out var reason);
                if (handle is null)
                {
                    failures.Add($"{candidate.Name}: {reason}");
                    continue;
                }

                using var process = Process.GetProcessById(candidate.ProcessId);
                var key = (candidate.ProcessId, candidate.StartTimeUtcTicks);
                if (priorityClass is null)
                {
                    ProcessPriorityClass originalPriority;
                    lock (_powerStatesLock)
                    {
                        if (!_originalPriorities.TryGetValue(key, out var saved))
                        {
                            failures.Add($"{candidate.Name}: no SleepOS priority change is available to restore.");
                            continue;
                        }

                        originalPriority = saved.OriginalPriority;
                    }

                    process.PriorityClass = originalPriority;
                    lock (_powerStatesLock) { _originalPriorities.Remove(key); }
                }
                else
                {
                    var currentPriority = process.PriorityClass;
                    lock (_powerStatesLock)
                    {
                        _originalPriorities.TryAdd(key, (candidate.Name, currentPriority, priorityClass.Value, DateTimeOffset.Now));
                    }

                    process.PriorityClass = priorityClass.Value;
                }

                updated++;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
            {
                failures.Add($"{candidate.Name}: {ex.Message}");
            }
        }

        return new ProcessPriorityResult(updated, failures);
    }

    [SupportedOSPlatform("windows")]
    public ProcessPriorityResult RestoreProcessPriorities()
    {
        KeyValuePair<(int ProcessId, long StartTimeTicks), (string Name, ProcessPriorityClass OriginalPriority, ProcessPriorityClass AppliedPriority, DateTimeOffset AppliedAt)>[] priorities;
        lock (_powerStatesLock)
        {
            priorities = _originalPriorities.ToArray();
        }

        var restored = 0;
        var failures = new List<string>();
        var serviceProcessIds = GetRunningServiceProcessIds();

        foreach (var (key, saved) in priorities)
        {
            try
            {
                if (key.ProcessId == Environment.ProcessId || serviceProcessIds.Contains(key.ProcessId))
                {
                    lock (_powerStatesLock) { _originalPriorities.Remove(key); }
                    continue;
                }

                using var process = Process.GetProcessById(key.ProcessId);
                if (process.HasExited || SafeGetStartTimeTicks(process) != key.StartTimeTicks)
                {
                    lock (_powerStatesLock) { _originalPriorities.Remove(key); }
                    continue;
                }

                process.PriorityClass = saved.OriginalPriority;
                restored++;
                lock (_powerStatesLock) { _originalPriorities.Remove(key); }
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                lock (_powerStatesLock) { _originalPriorities.Remove(key); }
            }
            catch (Exception ex) when (ex is Win32Exception or UnauthorizedAccessException)
            {
                failures.Add($"{saved.Name}: {ex.Message}");
            }
        }

        return new ProcessPriorityResult(restored, failures);
    }

    public IReadOnlyList<RollbackEntry> GetActiveModifications()
    {
        var list = new List<RollbackEntry>();
        lock (_powerStatesLock)
        {
            foreach (var (key, v) in _originalPowerStates)
            {
                list.Add(new RollbackEntry(
                    $"eco:{key.ProcessId}:{key.StartTimeTicks}",
                    "EcoQoS",
                    v.Name,
                    key.ProcessId,
                    v.HadState ? "Enabled" : "Default",
                    "EcoQoS Enabled",
                    v.AppliedAt,
                    $"PID {key.ProcessId} Windows Power Throttling"));
            }

            foreach (var (key, v) in _originalMemoryPriorities)
            {
                list.Add(new RollbackEntry(
                    $"mem:{key.ProcessId}:{key.StartTimeTicks}",
                    "MemoryPriority",
                    v.Name,
                    key.ProcessId,
                    $"Level {v.OriginalPriority}",
                    $"Level {v.AppliedPriority}",
                    v.AppliedAt,
                    $"PID {key.ProcessId} Memory Priority"));
            }

            foreach (var (key, v) in _originalPriorities)
            {
                list.Add(new RollbackEntry(
                    $"prio:{key.ProcessId}:{key.StartTimeTicks}",
                    "ProcessPriority",
                    v.Name,
                    key.ProcessId,
                    v.OriginalPriority.ToString(),
                    v.AppliedPriority.ToString(),
                    v.AppliedAt,
                    $"PID {key.ProcessId} CPU Priority"));
            }
        }

        return list.OrderByDescending(e => e.AppliedAt).ToArray();
    }

    [SupportedOSPlatform("windows")]
    public bool RestoreModification(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        var parts = key.Split(':');
        if (parts.Length != 3 || !int.TryParse(parts[1], out var pid) || !long.TryParse(parts[2], out var ticks))
        {
            return false;
        }

        var dictKey = (pid, ticks);
        var serviceProcessIds = GetRunningServiceProcessIds();
        if (parts[0] == "eco")
        {
            (string Name, bool HadControl, bool HadState, DateTimeOffset AppliedAt) saved;
            lock (_powerStatesLock)
            {
                if (!_originalPowerStates.TryGetValue(dictKey, out saved)) return false;
            }

            using var handle = OpenVerifiedHandleByKey(dictKey, ProcessSetInformation | ProcessQueryLimitedInformation, serviceProcessIds);
            if (handle is null)
            {
                lock (_powerStatesLock) { _originalPowerStates.Remove(dictKey); }
                return false;
            }

            var current = new ProcessPowerThrottlingState { Version = 1 };
            if (!GetProcessInformation(handle, ProcessPowerThrottlingInformation, ref current, (uint)Marshal.SizeOf<ProcessPowerThrottlingState>()))
                return false;
            if (saved.HadControl) current.ControlMask |= ExecutionSpeedThrottling; else current.ControlMask &= ~ExecutionSpeedThrottling;
            if (saved.HadState) current.StateMask |= ExecutionSpeedThrottling; else current.StateMask &= ~ExecutionSpeedThrottling;
            if (!SetProcessInformation(handle, ProcessPowerThrottlingInformation, ref current, (uint)Marshal.SizeOf<ProcessPowerThrottlingState>()))
                return false;
            lock (_powerStatesLock) { _originalPowerStates.Remove(dictKey); }
            return true;
        }

        if (parts[0] == "mem")
        {
            (string Name, uint OriginalPriority, uint AppliedPriority, DateTimeOffset AppliedAt) saved;
            lock (_powerStatesLock)
            {
                if (!_originalMemoryPriorities.TryGetValue(dictKey, out saved)) return false;
            }

            using var handle = OpenVerifiedHandleByKey(dictKey, ProcessSetInformation | ProcessQueryLimitedInformation, serviceProcessIds);
            if (handle is null)
            {
                RemoveSavedMemoryPriority(dictKey);
                return false;
            }

            var target = new ProcessMemoryPriorityInformation { MemoryPriority = saved.OriginalPriority };
            if (!SetProcessInformation(handle, ProcessMemoryPriorityInformationClass, ref target, (uint)Marshal.SizeOf<ProcessMemoryPriorityInformation>()))
                return false;
            RemoveSavedMemoryPriority(dictKey);
            return true;
        }

        if (parts[0] == "prio")
        {
            (string Name, ProcessPriorityClass OriginalPriority, ProcessPriorityClass AppliedPriority, DateTimeOffset AppliedAt) saved;
            lock (_powerStatesLock)
            {
                if (!_originalPriorities.TryGetValue(dictKey, out saved)) return false;
            }

            try
            {
                using var proc = Process.GetProcessById(pid);
                if (SafeGetStartTimeTicks(proc) == ticks)
                {
                    proc.PriorityClass = saved.OriginalPriority;
                }

                lock (_powerStatesLock) { _originalPriorities.Remove(dictKey); }
                return true;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        return false;
    }

    private SafeProcessHandle? OpenVerifiedProcessHandle(
        ManagedProcessCandidate candidate,
        uint accessMask,
        HashSet<int> serviceProcessIds,
        out string failureReason)
    {
        var handle = OpenProcess(accessMask, false, candidate.ProcessId);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            failureReason = new Win32Exception(Marshal.GetLastWin32Error()).Message;
            return null;
        }

        if (GetProcessId(handle) != (uint)candidate.ProcessId ||
            candidate.ProcessId == Environment.ProcessId ||
            serviceProcessIds.Contains(candidate.ProcessId))
        {
            handle.Dispose();
            failureReason = "process is protected.";
            return null;
        }

        if (IsProcessCritical(handle, out var isCritical) && isCritical)
        {
            handle.Dispose();
            failureReason = "critical Windows process is protected.";
            return null;
        }

        var actualStartTicks = GetHandleStartTimeTicks(handle);
        if (actualStartTicks == 0 || actualStartTicks != candidate.StartTimeUtcTicks)
        {
            handle.Dispose();
            failureReason = "process exited or PID was reused.";
            return null;
        }

        var actualPath = QueryProcessImagePath(handle);
        if (string.IsNullOrWhiteSpace(actualPath) ||
            IsProtectedSystemPath(actualPath) ||
            !string.Equals(actualPath, candidate.ExecutablePath, StringComparison.OrdinalIgnoreCase))
        {
            handle.Dispose();
            failureReason = "process path changed or belongs to Windows.";
            return null;
        }

        failureReason = string.Empty;
        return handle;
    }

    private SafeProcessHandle? OpenVerifiedHandleByKey(
        (int ProcessId, long StartTimeTicks) key,
        uint accessMask,
        HashSet<int> serviceProcessIds)
    {
        var handle = OpenProcess(accessMask, false, key.ProcessId);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            return null;
        }

        if (GetProcessId(handle) != (uint)key.ProcessId ||
            key.ProcessId == Environment.ProcessId ||
            serviceProcessIds.Contains(key.ProcessId) ||
            (IsProcessCritical(handle, out var isCritical) && isCritical))
        {
            handle.Dispose();
            return null;
        }

        var actualTicks = GetHandleStartTimeTicks(handle);
        if (actualTicks == 0 || actualTicks != key.StartTimeTicks)
        {
            handle.Dispose();
            return null;
        }

        var actualPath = QueryProcessImagePath(handle);
        if (string.IsNullOrWhiteSpace(actualPath) || IsProtectedSystemPath(actualPath))
        {
            handle.Dispose();
            return null;
        }

        return handle;
    }

    private static (bool IsProtected, string Reason, string? CanonicalPath) EvaluateProtection(
        Process process,
        HashSet<int> serviceProcessIds,
        int currentSessionId)
    {
        if (process.Id <= 4)
            return (true, "Windows kernel/system process.", null);
        if (process.Id == Environment.ProcessId)
            return (true, "SleepOS application process.", null);
        if (ProtectedProcessNames.Contains(process.ProcessName))
            return (true, "Critical Windows system or security process.", null);
        if (serviceProcessIds.Contains(process.Id))
            return (true, "Hosts an active Windows service.", null);

        try
        {
            if (process.SessionId != currentSessionId && process.SessionId == 0)
                return (true, "Session 0 system process.", null);
        }
        catch { /* ignore */ }

        string? fullPath = null;
        try
        {
            fullPath = process.MainModule?.FileName;
        }
        catch { /* inaccessible */ }

        if (string.IsNullOrWhiteSpace(fullPath))
            return (true, "Protected or inaccessible executable path.", null);

        try
        {
            var canonical = Path.GetFullPath(fullPath);
            if (IsProtectedSystemPath(canonical))
                return (true, "Located inside a protected Windows or Defender directory.", canonical);

            return (false, string.Empty, canonical);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return (true, "Unresolvable executable path.", null);
        }
    }

    private static bool IsProtectedSystemPath(string path)
    {
        var canonical = Path.GetFullPath(path);
        var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(windowsDir))
        {
            var winRoot = Path.GetFullPath(windowsDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (canonical.StartsWith(winRoot, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        var commonAppData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (!string.IsNullOrWhiteSpace(commonAppData))
        {
            var defenderRoot = Path.Combine(Path.GetFullPath(commonAppData), "Microsoft", "Windows Defender") + Path.DirectorySeparatorChar;
            if (canonical.StartsWith(defenderRoot, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private CachedFileMetadata GetCachedMetadata(string executablePath, string fallbackName)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            return new CachedFileMetadata(fallbackName, "Not listed in file metadata", string.Empty, false);
        }

        try
        {
            var ticks = File.GetLastWriteTimeUtc(executablePath).Ticks;
            var key = (executablePath, ticks);
            return _metadataCache.GetOrAdd(key, k =>
            {
                var info = FileVersionInfo.GetVersionInfo(k.Path);
                var desc = FirstNonEmpty(info.ProductName, info.FileDescription, fallbackName);
                var hasPub = !string.IsNullOrWhiteSpace(info.CompanyName);
                var pub = hasPub ? info.CompanyName! : "Not listed in file metadata";
                var ver = info.FileVersion ?? string.Empty;
                return new CachedFileMetadata(desc, pub, ver, hasPub);
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new CachedFileMetadata(fallbackName, "Not listed in file metadata", string.Empty, false);
        }
    }

    private (bool HasEcoQoS, uint? MemoryPriority) ReadPolicyHints(int pid)
    {
        using var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle.IsInvalid)
        {
            return (false, null);
        }

        var hasEco = false;
        var powerState = new ProcessPowerThrottlingState { Version = 1 };
        if (GetProcessInformation(handle, ProcessPowerThrottlingInformation, ref powerState, (uint)Marshal.SizeOf<ProcessPowerThrottlingState>()))
        {
            hasEco = (powerState.ControlMask & ExecutionSpeedThrottling) != 0 &&
                     (powerState.StateMask & ExecutionSpeedThrottling) != 0;
        }

        uint? memPriority = null;
        var memState = new ProcessMemoryPriorityInformation();
        if (GetProcessInformation(handle, ProcessMemoryPriorityInformationClass, ref memState, (uint)Marshal.SizeOf<ProcessMemoryPriorityInformation>()))
        {
            memPriority = memState.MemoryPriority;
        }

        return (hasEco, memPriority);
    }

    private (double? ReadKb, double? WriteKb) GetDiskIoRates(Process process, long startTimeTicks)
    {
        try
        {
            if (!GetProcessIoCounters(process.Handle, out var counters))
            {
                return (null, null);
            }

            var now = DateTime.UtcNow;
            var key = (process.Id, startTimeTicks);
            lock (_cpuSamplesLock)
            {
                if (_ioSamples.TryGetValue(key, out var prev) && now > prev.SampledAt)
                {
                    var elapsed = (now - prev.SampledAt).TotalSeconds;
                    var rDelta = counters.ReadTransferCount >= prev.ReadBytes ? counters.ReadTransferCount - prev.ReadBytes : 0;
                    var wDelta = counters.WriteTransferCount >= prev.WriteBytes ? counters.WriteTransferCount - prev.WriteBytes : 0;
                    _ioSamples[key] = (counters.ReadTransferCount, counters.WriteTransferCount, now);
                    if (elapsed > 0.05)
                    {
                        return (Math.Round(rDelta / 1024d / elapsed, 1), Math.Round(wDelta / 1024d / elapsed, 1));
                    }

                    return (null, null);
                }

                _ioSamples[key] = (counters.ReadTransferCount, counters.WriteTransferCount, now);
                return (null, null);
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            return (null, null);
        }
    }

    private double? GetCpuUsage(Process process, long startTimeTicks)
    {
        var now = DateTime.UtcNow;
        var cpuTime = process.TotalProcessorTime;
        lock (_cpuSamplesLock)
        {
            if (_cpuSamples.TryGetValue(process.Id, out var previous) &&
                previous.StartTimeTicks == startTimeTicks &&
                now > previous.SampledAt)
            {
                var elapsed = (now - previous.SampledAt).TotalMilliseconds;
                var cpuMilliseconds = Math.Max(0, (cpuTime - previous.CpuTime).TotalMilliseconds);
                _cpuSamples[process.Id] = (startTimeTicks, cpuTime, now);
                return Math.Clamp(cpuMilliseconds / elapsed / Environment.ProcessorCount * 100d, 0d, 100d);
            }

            _cpuSamples[process.Id] = (startTimeTicks, cpuTime, now);
            return null;
        }
    }

    private void RemoveSavedMemoryPriority((int ProcessId, long StartTimeTicks) key)
    {
        lock (_powerStatesLock) { _originalMemoryPriorities.Remove(key); }
    }

    private TimeSpan GetInactiveDuration(int processId, long startTimeTicks, bool isForeground)
    {
        var key = (processId, startTimeTicks);
        var now = DateTime.UtcNow;
        lock (_cpuSamplesLock)
        {
            if (isForeground)
            {
                _inactiveSince[key] = now;
                return TimeSpan.Zero;
            }

            if (!_inactiveSince.TryGetValue(key, out var inactiveSince))
            {
                inactiveSince = now;
                _inactiveSince[key] = inactiveSince;
            }

            return now - inactiveSince;
        }
    }

    private static int GetForegroundProcessId()
    {
        var foregroundWindow = GetForegroundWindow();
        return foregroundWindow == IntPtr.Zero ||
            GetWindowThreadProcessId(foregroundWindow, out var processId) == 0
                ? 0
                : unchecked((int)processId);
    }

    private static long SafeGetStartTimeTicks(Process process)
    {
        try { return process.StartTime.ToUniversalTime().Ticks; }
        catch { return 0; }
    }

    private static int SafeGetThreadCount(Process process)
    {
        try { return process.Threads.Count; }
        catch { return 0; }
    }

    private static int SafeGetHandleCount(Process process)
    {
        try { return process.HandleCount; }
        catch { return 0; }
    }

    private static string GetPriority(Process process)
    {
        try { return process.PriorityClass.ToString(); }
        catch { return "Unavailable"; }
    }

    private HashSet<int> GetRunningServiceProcessIds()
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        lock (_serviceCacheLock)
        {
            if (DateTime.UtcNow < _serviceCacheExpiresUtc && _cachedServicePids.Count > 0)
            {
                return _cachedServicePids;
            }
        }

        if (TryEnumerateServicePidsViaScm(out var scmPids))
        {
            lock (_serviceCacheLock)
            {
                _cachedServicePids = scmPids;
                _serviceCacheExpiresUtc = DateTime.UtcNow.AddSeconds(5);
            }

            return scmPids;
        }

        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT ProcessId FROM Win32_Service WHERE ProcessId > 0");
            using var services = searcher.Get();
            var processIds = new HashSet<int>();
            foreach (ManagementObject service in services)
            {
                using (service)
                {
                    if (service["ProcessId"] is uint pid && pid > 0 && pid <= int.MaxValue)
                    {
                        processIds.Add((int)pid);
                    }
                }
            }

            lock (_serviceCacheLock)
            {
                _cachedServicePids = processIds;
                _serviceCacheExpiresUtc = DateTime.UtcNow.AddSeconds(5);
            }

            return processIds;
        }
        catch (ManagementException exception)
        {
            // Fail closed: never allow process actions if service PIDs cannot be verified.
            throw new InvalidOperationException("Windows could not verify running service processes.", exception);
        }
    }

    private static bool TryEnumerateServicePidsViaScm(out HashSet<int> pids)
    {
        pids = [];
        var scm = OpenSCManagerW(null, null, ScManagerEnumerateService);
        if (scm == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            uint bytesNeeded = 0;
            uint servicesReturned = 0;
            uint resumeHandle = 0;

            EnumServicesStatusExW(scm, ScEnumProcessInfo, ServiceWin32, ServiceStateAll, IntPtr.Zero, 0,
                out bytesNeeded, out servicesReturned, ref resumeHandle, null);

            if (bytesNeeded == 0 && Marshal.GetLastWin32Error() != ErrorMoreData)
            {
                return false;
            }

            var buffer = Marshal.AllocHGlobal((int)bytesNeeded);
            try
            {
                resumeHandle = 0;
                if (!EnumServicesStatusExW(scm, ScEnumProcessInfo, ServiceWin32, ServiceStateAll, buffer, bytesNeeded,
                        out _, out servicesReturned, ref resumeHandle, null))
                {
                    return false;
                }

                var structSize = Marshal.SizeOf<EnumServiceStatusProcess>();
                for (var i = 0; i < servicesReturned; i++)
                {
                    var itemPtr = IntPtr.Add(buffer, i * structSize);
                    var item = Marshal.PtrToStructure<EnumServiceStatusProcess>(itemPtr);
                    if (item.ServiceStatusProcess.dwProcessId > 0 && item.ServiceStatusProcess.dwProcessId <= int.MaxValue)
                    {
                        pids.Add((int)item.ServiceStatusProcess.dwProcessId);
                    }
                }

                return true;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    private static long GetHandleStartTimeTicks(SafeProcessHandle handle)
    {
        if (!GetProcessTimes(handle, out var creationTime, out _, out _, out _))
        {
            return 0;
        }

        var fileTime = ((long)(uint)creationTime.dwHighDateTime << 32) | (uint)creationTime.dwLowDateTime;
        return DateTime.FromFileTimeUtc(fileTime).Ticks;
    }

    private static string? QueryProcessImagePath(SafeProcessHandle handle)
    {
        var capacity = 1024;
        var sb = new StringBuilder(capacity);
        var size = (uint)capacity;
        if (!QueryFullProcessImageNameW(handle, 0, sb, ref size))
        {
            return null;
        }

        var raw = sb.ToString(0, (int)size);
        return string.IsNullOrWhiteSpace(raw) ? null : Path.GetFullPath(raw);
    }

    private static string FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "No file description available";

    private sealed record CachedFileMetadata(string ProductDescription, string Publisher, string FileVersion, bool HasPublisherMetadata);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetProcessId(SafeProcessHandle process);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsProcessCritical(SafeProcessHandle hProcess, [MarshalAs(UnmanagedType.Bool)] out bool critical);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(
        SafeProcessHandle hProcess,
        out System.Runtime.InteropServices.ComTypes.FILETIME lpCreationTime,
        out System.Runtime.InteropServices.ComTypes.FILETIME lpExitTime,
        out System.Runtime.InteropServices.ComTypes.FILETIME lpKernelTime,
        out System.Runtime.InteropServices.ComTypes.FILETIME lpUserTime);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(SafeProcessHandle hProcess, uint uExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessIoCounters(IntPtr hProcess, out IoCounters lpIoCounters);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessInformation(
        SafeProcessHandle process,
        int processInformationClass,
        ref ProcessPowerThrottlingState processInformation,
        uint processInformationSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessInformation(
        SafeProcessHandle process,
        int processInformationClass,
        ref ProcessMemoryPriorityInformation processInformation,
        uint processInformationSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessInformation(
        SafeProcessHandle process,
        int processInformationClass,
        ref ProcessPowerThrottlingState processInformation,
        uint processInformationSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessInformation(
        SafeProcessHandle process,
        int processInformationClass,
        ref ProcessMemoryPriorityInformation processInformation,
        uint processInformationSize);

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyWorkingSet(SafeProcessHandle process);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManagerW(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumServicesStatusExW(
        IntPtr hSCManager,
        int infoLevel,
        uint dwServiceType,
        uint dwServiceState,
        IntPtr lpServices,
        uint cbBufSize,
        out uint pcbBytesNeeded,
        out uint lpServicesReturned,
        ref uint lpResumeHandle,
        string? pszGroupName);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessPowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryPriorityInformation
    {
        public uint MemoryPriority;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EnumServiceStatusProcess
    {
        public IntPtr lpServiceName;
        public IntPtr lpDisplayName;
        public ServiceStatusProcess ServiceStatusProcess;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatusProcess
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
        public uint dwProcessId;
        public uint dwServiceFlags;
    }
}

public sealed class DesktopShortcutCandidate
{
    public string Name { get; init; } = string.Empty;
    public string ShortcutPath { get; init; } = string.Empty;
    public string TargetPath { get; init; } = string.Empty;
    public string Arguments { get; init; } = string.Empty;
    public string WorkingDirectory { get; init; } = string.Empty;
    public long LastWriteTimeUtcTicks { get; init; }
    public bool IsSelected { get; set; }
}

public sealed record DesktopShortcutScanResult(
    IReadOnlyList<DesktopShortcutCandidate> Duplicates,
    IReadOnlyList<string> Warnings);

public sealed record DesktopShortcutCleanupResult(int RemovedCount, IReadOnlyList<string> Failures);

public static class DesktopShortcutRules
{
    public static IReadOnlyList<DesktopShortcutCandidate> FindDuplicateCandidates(
        IEnumerable<DesktopShortcutCandidate> shortcuts) =>
        shortcuts
            .Where(shortcut =>
                !string.IsNullOrWhiteSpace(shortcut.ShortcutPath) &&
                !string.IsNullOrWhiteSpace(shortcut.TargetPath))
            .GroupBy(shortcut => (
                Target: shortcut.TargetPath,
                Args: shortcut.Arguments.Trim(),
                WorkDir: shortcut.WorkingDirectory.Trim()),
                new ShortcutTupleComparer())
            .Where(group => group.Count() > 1)
            .SelectMany(group => group
                .OrderBy(shortcut => shortcut.ShortcutPath, StringComparer.OrdinalIgnoreCase)
                .Skip(1))
            .OrderBy(shortcut => shortcut.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private sealed class ShortcutTupleComparer : IEqualityComparer<(string Target, string Args, string WorkDir)>
    {
        public bool Equals((string Target, string Args, string WorkDir) x, (string Target, string Args, string WorkDir) y) =>
            string.Equals(x.Target, y.Target, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.Args, y.Args, StringComparison.Ordinal) &&
            string.Equals(x.WorkDir, y.WorkDir, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Target, string Args, string WorkDir) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Target),
                StringComparer.Ordinal.GetHashCode(obj.Args),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.WorkDir));
    }
}

public interface IDesktopShortcutService
{
    DesktopShortcutScanResult FindDuplicates();
    DesktopShortcutCleanupResult RemoveSelectedDuplicates(IEnumerable<DesktopShortcutCandidate> candidates);
}

[SupportedOSPlatform("windows")]
public sealed class DesktopShortcutService : IDesktopShortcutService
{
    public DesktopShortcutScanResult FindDuplicates()
    {
        var shortcuts = new List<DesktopShortcutCandidate>();
        var warnings = new List<string>();
        var desktopFolders = GetDesktopFolders();

        foreach (var folder in desktopFolders)
        {
            if (!Directory.Exists(folder)) continue;

            try
            {
                if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                {
                    warnings.Add($"Skipped reparse point folder: {folder}");
                    continue;
                }

                foreach (var shortcutPath in Directory.EnumerateFiles(folder, "*.lnk", System.IO.SearchOption.TopDirectoryOnly))
                {
                    try
                    {
                        if ((File.GetAttributes(shortcutPath) & FileAttributes.ReparsePoint) != 0)
                        {
                            continue;
                        }

                        var details = ReadShortcut(shortcutPath);
                        if (!string.IsNullOrWhiteSpace(details.TargetPath))
                        {
                            shortcuts.Add(new DesktopShortcutCandidate
                            {
                                Name = Path.GetFileNameWithoutExtension(shortcutPath),
                                ShortcutPath = shortcutPath,
                                TargetPath = ResolveTargetPath(shortcutPath, details.TargetPath),
                                Arguments = details.Arguments,
                                WorkingDirectory = details.WorkingDirectory,
                                LastWriteTimeUtcTicks = File.GetLastWriteTimeUtc(shortcutPath).Ticks,
                                IsSelected = false
                            });
                        }
                    }
                    catch (Exception exception) when (
                        exception is COMException or IOException or UnauthorizedAccessException or InvalidOperationException or
                            PlatformNotSupportedException or ArgumentException)
                    {
                        warnings.Add($"{Path.GetFileName(shortcutPath)} could not be inspected: {exception.Message}");
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"{folder} could not be scanned: {exception.Message}");
            }
        }

        var duplicates = DesktopShortcutRules.FindDuplicateCandidates(shortcuts);
        return new DesktopShortcutScanResult(duplicates, warnings);
    }

    public DesktopShortcutCleanupResult RemoveSelectedDuplicates(IEnumerable<DesktopShortcutCandidate> candidates)
    {
        var removed = 0;
        var failures = new List<string>();
        var allowedFolders = GetDesktopFolders().ToArray();

        foreach (var candidate in candidates
                     .Where(c => c.IsSelected)
                     .DistinctBy(c => c.ShortcutPath, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (!CleanupPathSafety.IsPathInsideAllowedRoot(candidate.ShortcutPath, allowedFolders) ||
                    !candidate.ShortcutPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    failures.Add($"{candidate.Name}: shortcut path is outside Desktop directories.");
                    continue;
                }

                if (!File.Exists(candidate.ShortcutPath) ||
                    (File.GetAttributes(candidate.ShortcutPath) & FileAttributes.ReparsePoint) != 0 ||
                    File.GetLastWriteTimeUtc(candidate.ShortcutPath).Ticks != candidate.LastWriteTimeUtcTicks)
                {
                    failures.Add($"{candidate.Name}: shortcut changed since the scan; scan again before removing it.");
                    continue;
                }

                var details = ReadShortcut(candidate.ShortcutPath);
                if (!string.Equals(ResolveTargetPath(candidate.ShortcutPath, details.TargetPath), candidate.TargetPath, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(details.Arguments.Trim(), candidate.Arguments.Trim(), StringComparison.Ordinal))
                {
                    failures.Add($"{candidate.Name}: shortcut changed since the scan; scan again before removing it.");
                    continue;
                }

                FileSystem.DeleteFile(
                    candidate.ShortcutPath,
                    UIOption.OnlyErrorDialogs,
                    RecycleOption.SendToRecycleBin);
                removed++;
            }
            catch (Exception exception) when (
                exception is COMException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                failures.Add($"{candidate.Name}: {exception.Message}");
            }
        }

        return new DesktopShortcutCleanupResult(removed, failures);
    }

    private static IEnumerable<string> GetDesktopFolders() =>
        new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
        }.Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase);

    private static string ResolveTargetPath(string shortcutPath, string targetPath)
    {
        var shortcutDirectory = Path.GetDirectoryName(shortcutPath)
            ?? throw new InvalidOperationException("Shortcut directory is unavailable.");
        return Path.GetFullPath(targetPath, shortcutDirectory);
    }

    private static ShortcutDetails ReadShortcut(string shortcutPath)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new PlatformNotSupportedException("Windows Script Host is unavailable.");
        object? shell = null;
        object? shortcut = null;
        try
        {
            shell = Activator.CreateInstance(shellType)
                ?? throw new InvalidOperationException("Windows could not create the shortcut reader.");
            dynamic shellObject = shell;
            shortcut = shellObject.CreateShortcut(shortcutPath);
            dynamic shortcutObject = shortcut;
            return new ShortcutDetails(
                (string?)shortcutObject.TargetPath ?? string.Empty,
                (string?)shortcutObject.Arguments ?? string.Empty,
                (string?)shortcutObject.WorkingDirectory ?? string.Empty);
        }
        finally
        {
            if (shortcut is not null && Marshal.IsComObject(shortcut)) Marshal.FinalReleaseComObject(shortcut);
            if (shell is not null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
        }
    }

    private sealed record ShortcutDetails(string TargetPath, string Arguments, string WorkingDirectory);
}
