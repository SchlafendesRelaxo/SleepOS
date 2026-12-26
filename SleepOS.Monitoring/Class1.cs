using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using SleepOS.Core;

namespace SleepOS.Monitoring;

public interface ISystemMonitorService
{
    SystemMetrics Capture();
}

[SupportedOSPlatform("windows")]
public sealed class SystemMonitorService : ISystemMonitorService, IDisposable
{
    private readonly object _sampleLock = new();
    private readonly Dictionary<(int ProcessId, long StartTimeTicks), (TimeSpan CpuTime, DateTime SampledAt)> _processCpuSamples = [];
    private readonly Dictionary<(int ProcessId, long StartTimeTicks), (ulong ReadBytes, ulong WriteBytes, DateTime SampledAt)> _processIoSamples = [];

    private ulong _prevIdleTime;
    private ulong _prevKernelTime;
    private ulong _prevUserTime;
    private bool _hasCpuSample;

    private long _prevNetBytesReceived;
    private long _prevNetBytesSent;
    private DateTime _prevNetSampleUtc;
    private bool _hasNetSample;

    private DateTime _cpuTempBackoffUntilUtc = DateTime.MinValue;
    private DateTime _gpuWmiBackoffUntilUtc = DateTime.MinValue;
    private DateTime _diskWmiBackoffUntilUtc = DateTime.MinValue;

    private readonly NvmlGpuProvider _nvml = new();
    private bool _disposed;

    public SystemMetrics Capture()
    {
        var memory = GetMemoryUsage();
        var cpuPercent = GetSystemCpuUsage();
        var cpuTemp = GetCpuTemperature();
        var gpu = GetGpuTelemetry();
        var network = GetNetworkThroughput();
        var diskPerf = GetDiskActivity();
        var drives = GetDrives();
        var sysDrive = drives.FirstOrDefault(d =>
            string.Equals(d.Name, Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase));

        var (processes, totalCount, totalThreads, totalHandles) = GetProcessesAndCounts();
        var uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);

        return new SystemMetrics
        {
            CapturedAt = DateTimeOffset.Now,
            CpuUsagePercent = cpuPercent,
            CpuTemperatureC = cpuTemp.TemperatureC,
            CpuTemperatureSource = cpuTemp.Source,
            GpuUsagePercent = gpu.UsagePercent,
            GpuTemperatureC = gpu.TemperatureC,
            GpuTelemetrySource = gpu.Source,
            GpuPowerWatts = gpu.PowerWatts,
            GpuClockMhz = gpu.ClockMhz,
            VramUsedGb = gpu.VramUsedGb,
            TotalVramGb = gpu.TotalVramGb,
            RamUsedGb = memory.UsedGb,
            RamAvailableGb = memory.AvailableGb,
            TotalRamGb = memory.TotalGb,
            RamCommittedGb = memory.CommittedGb,
            RamCommitLimitGb = memory.CommitLimitGb,
            PagefileUsedGb = memory.PagefileUsedGb,
            PagefileTotalGb = memory.PagefileTotalGb,
            DiskUsagePercent = sysDrive?.UsedPercent,
            DiskActivePercent = diskPerf.ActivePercent,
            DiskReadMbPerSec = diskPerf.ReadMbPerSec,
            DiskWriteMbPerSec = diskPerf.WriteMbPerSec,
            DownloadMbps = network.DownloadMbps,
            UploadMbps = network.UploadMbps,
            ActiveProcessCount = totalCount,
            ThreadCount = totalThreads,
            HandleCount = totalHandles,
            Uptime = uptime,
            UptimeText = $"{(int)uptime.TotalDays}d {uptime.Hours:D2}:{uptime.Minutes:D2}:{uptime.Seconds:D2}",
            Drives = drives,
            RunningProcesses = processes
        };
    }

    private double? GetSystemCpuUsage()
    {
        if (!GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
        {
            return null;
        }

        var idle = FileTimeToUInt64(idleFt);
        var kernel = FileTimeToUInt64(kernelFt);
        var user = FileTimeToUInt64(userFt);

        lock (_sampleLock)
        {
            if (!_hasCpuSample)
            {
                _prevIdleTime = idle;
                _prevKernelTime = kernel;
                _prevUserTime = user;
                _hasCpuSample = true;
                return null;
            }

            var idleDelta = idle - _prevIdleTime;
            var kernelDelta = kernel - _prevKernelTime;
            var userDelta = user - _prevUserTime;

            _prevIdleTime = idle;
            _prevKernelTime = kernel;
            _prevUserTime = user;

            var total = kernelDelta + userDelta;
            if (total == 0)
            {
                return null;
            }

            var busy = total > idleDelta ? total - idleDelta : 0;
            return Math.Clamp(busy * 100d / total, 0d, 100d);
        }
    }

    private static (double? UsedGb, double? AvailableGb, double? TotalGb, double? CommittedGb, double? CommitLimitGb, double? PagefileUsedGb, double? PagefileTotalGb) GetMemoryUsage()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status) || status.TotalPhys == 0)
        {
            return (null, null, null, null, null, null, null);
        }

        const double bytesPerGb = 1024d * 1024d * 1024d;
        var totalGb = status.TotalPhys / bytesPerGb;
        var availGb = status.AvailPhys / bytesPerGb;
        var usedGb = (status.TotalPhys - status.AvailPhys) / bytesPerGb;

        double? committedGb = null;
        double? commitLimitGb = null;
        var perf = new PerformanceInformation { Cb = (uint)Marshal.SizeOf<PerformanceInformation>() };
        if (GetPerformanceInfo(out perf, perf.Cb) && perf.PageSize > 0)
        {
            var pageSize = (double)perf.PageSize;
            committedGb = perf.CommitTotal * pageSize / bytesPerGb;
            commitLimitGb = perf.CommitLimit * pageSize / bytesPerGb;
        }

        double? pagefileTotalGb = status.TotalPageFile > status.TotalPhys
            ? (status.TotalPageFile - status.TotalPhys) / bytesPerGb
            : null;
        double? pagefileUsedGb = null;
        if (pagefileTotalGb is > 0 && status.TotalPageFile >= status.AvailPageFile)
        {
            var totalCommitUsed = status.TotalPageFile - status.AvailPageFile;
            var physUsed = status.TotalPhys - status.AvailPhys;
            if (totalCommitUsed > physUsed)
            {
                pagefileUsedGb = Math.Min(pagefileTotalGb.Value, (totalCommitUsed - physUsed) / bytesPerGb);
            }
            else
            {
                pagefileUsedGb = 0;
            }
        }

        return (usedGb, availGb, totalGb, committedGb, commitLimitGb, pagefileUsedGb, pagefileTotalGb);
    }

    private (double? TemperatureC, string? Source) GetCpuTemperature()
    {
        if (DateTime.UtcNow < _cpuTempBackoffUntilUtc)
        {
            return (null, null);
        }

        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\WMI",
                "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
            using var results = searcher.Get();
            double? bestTemp = null;
            foreach (ManagementObject item in results)
            {
                using (item)
                {
                    if (TryGetDouble(item["CurrentTemperature"], out var rawTenthsKelvin))
                    {
                        var celsius = rawTenthsKelvin / 10d - 273.15;
                        if (celsius is > 0 and < 125)
                        {
                            bestTemp = bestTemp is null ? celsius : Math.Max(bestTemp.Value, celsius);
                        }
                    }
                }
            }

            if (bestTemp is not null)
            {
                return (Math.Round(bestTemp.Value, 1), "ACPI Thermal Zone");
            }
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
            // Thermal zone requires elevated/driver support on some systems; back off to avoid polling spam.
        }

        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT HighPrecisionTemperature, Temperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation");
            using var results = searcher.Get();
            double? bestTemp = null;
            foreach (ManagementObject item in results)
            {
                using (item)
                {
                    if (TryGetDouble(item["HighPrecisionTemperature"], out var hp) && hp > 2000)
                    {
                        var celsius = hp / 10d - 273.15;
                        if (celsius is > 0 and < 125)
                        {
                            bestTemp = bestTemp is null ? celsius : Math.Max(bestTemp.Value, celsius);
                        }
                    }
                    else if (TryGetDouble(item["Temperature"], out var t) && t > 200)
                    {
                        var celsius = t - 273.15;
                        if (celsius is > 0 and < 125)
                        {
                            bestTemp = bestTemp is null ? celsius : Math.Max(bestTemp.Value, celsius);
                        }
                    }
                }
            }

            if (bestTemp is not null)
            {
                return (Math.Round(bestTemp.Value, 1), "Windows Thermal Zone");
            }
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
            // Ignored; backoff applied below.
        }

        _cpuTempBackoffUntilUtc = DateTime.UtcNow.AddMinutes(5);
        return (null, null);
    }

    private (double? UsagePercent, double? TemperatureC, double? VramUsedGb, double? TotalVramGb, double? PowerWatts, double? ClockMhz, string? Source) GetGpuTelemetry()
    {
        if (_nvml.TryRead(out var nvmlSample))
        {
            return (
                nvmlSample.UsagePercent,
                nvmlSample.TemperatureC,
                nvmlSample.VramUsedGb,
                nvmlSample.TotalVramGb,
                nvmlSample.PowerWatts,
                nvmlSample.ClockMhz,
                $"NVML ({nvmlSample.DeviceName})");
        }

        if (DateTime.UtcNow < _gpuWmiBackoffUntilUtc)
        {
            return (null, null, null, null, null, null, null);
        }

        double? usage = null;
        double? vramUsedGb = null;

        try
        {
            var engineBuckets = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, UtilizationPercentage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine");
            using var results = searcher.Get();
            foreach (ManagementObject item in results)
            {
                using (item)
                {
                    if (!TryGetDouble(item["UtilizationPercentage"], out var pct))
                    {
                        continue;
                    }

                    var name = item["Name"]?.ToString() ?? string.Empty;
                    var engIdx = name.IndexOf("engtype_", StringComparison.OrdinalIgnoreCase);
                    var luidIdx = name.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
                    var bucketKey = (luidIdx >= 0 && engIdx >= 0)
                        ? name[luidIdx..]
                        : name;
                    engineBuckets[bucketKey] = engineBuckets.GetValueOrDefault(bucketKey) + pct;
                }
            }

            if (engineBuckets.Count > 0)
            {
                usage = Math.Clamp(engineBuckets.Values.Max(), 0d, 100d);
            }
        }
        catch (Exception ex) when (ex is ManagementException or COMException)
        {
            _gpuWmiBackoffUntilUtc = DateTime.UtcNow.AddMinutes(2);
        }

        try
        {
            ulong maxDedicatedBytes = 0;
            using var memSearcher = new ManagementObjectSearcher(
                "SELECT DedicatedUsage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUAdapterMemory");
            using var memResults = memSearcher.Get();
            foreach (ManagementObject item in memResults)
            {
                using (item)
                {
                    if (ulong.TryParse(item["DedicatedUsage"]?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var bytes) &&
                        bytes > maxDedicatedBytes)
                    {
                        maxDedicatedBytes = bytes;
                    }
                }
            }

            if (maxDedicatedBytes > 0)
            {
                vramUsedGb = maxDedicatedBytes / (1024d * 1024d * 1024d);
            }
        }
        catch (Exception ex) when (ex is ManagementException or COMException)
        {
            // Dedicated VRAM counter unavailable on some drivers.
        }

        var source = usage is not null || vramUsedGb is not null ? "Windows GPU Counters" : null;
        return (usage, null, vramUsedGb, null, null, null, source);
    }

    private (double? DownloadMbps, double? UploadMbps) GetNetworkThroughput()
    {
        try
        {
            long totalReceived = 0;
            long totalSent = 0;
            var hasActive = false;

            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                var stats = nic.GetIPStatistics();
                totalReceived += stats.BytesReceived;
                totalSent += stats.BytesSent;
                hasActive = true;
            }

            if (!hasActive)
            {
                return (null, null);
            }

            var now = DateTime.UtcNow;
            lock (_sampleLock)
            {
                if (!_hasNetSample || now <= _prevNetSampleUtc)
                {
                    _prevNetBytesReceived = totalReceived;
                    _prevNetBytesSent = totalSent;
                    _prevNetSampleUtc = now;
                    _hasNetSample = true;
                    return (null, null);
                }

                var elapsedSeconds = (now - _prevNetSampleUtc).TotalSeconds;
                var rxDelta = Math.Max(0, totalReceived - _prevNetBytesReceived);
                var txDelta = Math.Max(0, totalSent - _prevNetBytesSent);

                _prevNetBytesReceived = totalReceived;
                _prevNetBytesSent = totalSent;
                _prevNetSampleUtc = now;

                if (elapsedSeconds <= 0.05)
                {
                    return (null, null);
                }

                return (
                    rxDelta * 8d / elapsedSeconds / (1024d * 1024d),
                    txDelta * 8d / elapsedSeconds / (1024d * 1024d));
            }
        }
        catch (NetworkInformationException)
        {
            return (null, null);
        }
    }

    private (double? ActivePercent, double? ReadMbPerSec, double? WriteMbPerSec) GetDiskActivity()
    {
        if (DateTime.UtcNow < _diskWmiBackoffUntilUtc)
        {
            return (null, null, null);
        }

        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT PercentDiskTime, DiskReadBytesPersec, DiskWriteBytesPersec FROM Win32_PerfFormattedData_PerfDisk_PhysicalDisk WHERE Name = '_Total'");
            using var results = searcher.Get();
            foreach (ManagementObject item in results)
            {
                using (item)
                {
                    double? active = TryGetDouble(item["PercentDiskTime"], out var p) ? Math.Clamp(p, 0d, 100d) : null;
                    double? read = TryGetDouble(item["DiskReadBytesPersec"], out var r) ? r / (1024d * 1024d) : null;
                    double? write = TryGetDouble(item["DiskWriteBytesPersec"], out var w) ? w / (1024d * 1024d) : null;
                    return (active, read, write);
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or COMException)
        {
            _diskWmiBackoffUntilUtc = DateTime.UtcNow.AddMinutes(2);
        }

        return (null, null, null);
    }

    private static IReadOnlyList<DriveStatusInfo> GetDrives()
    {
        var list = new List<DriveStatusInfo>();
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (!drive.IsReady || drive.DriveType is not (DriveType.Fixed or DriveType.Removable) || drive.TotalSize <= 0)
                    {
                        continue;
                    }

                    list.Add(new DriveStatusInfo(
                        drive.Name,
                        string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "Local Disk" : drive.VolumeLabel,
                        drive.DriveFormat,
                        drive.DriveType.ToString(),
                        drive.TotalSize,
                        drive.AvailableFreeSpace));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Skip inaccessible drive.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Drive enumeration unavailable.
        }

        return list;
    }

    private (IReadOnlyList<ProcessPerformance> TopProcesses, int TotalCount, int TotalThreads, int TotalHandles) GetProcessesAndCounts()
    {
        var processes = new List<(ProcessPerformance Info, long StartTicks, TimeSpan CpuTime, int Handles, int Threads)>();
        var totalCount = 0;
        var totalThreads = 0;
        var totalHandles = 0;
        var observedKeys = new HashSet<(int, long)>();

        foreach (var process in Process.GetProcesses())
        {
            try
            {
                totalCount++;
                var threads = process.Threads.Count;
                var handles = process.HandleCount;
                totalThreads += threads;
                totalHandles += handles;

                if (string.IsNullOrWhiteSpace(process.ProcessName) || process.ProcessName.Length <= 1)
                {
                    continue;
                }

                long startTicks = 0;
                TimeSpan cpuTime = TimeSpan.Zero;
                try
                {
                    startTicks = process.StartTime.ToUniversalTime().Ticks;
                    cpuTime = process.TotalProcessorTime;
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
                {
                    // Some protected processes do not expose start time or CPU time.
                }

                var key = (process.Id, startTicks);
                observedKeys.Add(key);

                var info = new ProcessPerformance
                {
                    Name = process.ProcessName,
                    ProcessId = process.Id,
                    MemoryMb = Math.Round(process.WorkingSet64 / (1024d * 1024d), 1),
                    PrivateMemoryMb = Math.Round(process.PrivateMemorySize64 / (1024d * 1024d), 1),
                    HasVisibleWindow = process.MainWindowHandle != IntPtr.Zero
                };

                processes.Add((info, startTicks, cpuTime, handles, threads));
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                // Process exited or access denied.
            }
            finally
            {
                process.Dispose();
            }
        }

        var top = processes
            .OrderByDescending(p => p.Info.MemoryMb)
            .Take(16)
            .ToArray();

        var now = DateTime.UtcNow;
        foreach (var item in top)
        {
            var key = (item.Info.ProcessId, item.StartTicks);
            if (item.StartTicks > 0)
            {
                item.Info.CpuUsagePercent = ComputeProcessCpuDelta(key, item.CpuTime, now);
            }

            try
            {
                using var proc = Process.GetProcessById(item.Info.ProcessId);
                item.Info.Priority = GetProcessPriority(proc);
                try
                {
                    item.Info.ExecutablePath = proc.MainModule?.FileName ?? string.Empty;
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
                {
                    item.Info.ExecutablePath = string.Empty;
                }

                if (item.StartTicks > 0 && GetProcessIoCounters(proc.Handle, out var io))
                {
                    var (readKb, writeKb) = ComputeProcessIoDelta(key, io.ReadTransferCount, io.WriteTransferCount, now);
                    item.Info.DiskReadKbPerSec = readKb;
                    item.Info.DiskWriteKbPerSec = writeKb;
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
            {
                // Process exited or denied handle access.
            }
        }

        lock (_sampleLock)
        {
            foreach (var staleKey in _processCpuSamples.Keys.Where(k => !observedKeys.Contains(k)).ToArray())
            {
                _processCpuSamples.Remove(staleKey);
            }

            foreach (var staleKey in _processIoSamples.Keys.Where(k => !observedKeys.Contains(k)).ToArray())
            {
                _processIoSamples.Remove(staleKey);
            }
        }

        return (top.Select(t => t.Info).ToArray(), totalCount, totalThreads, totalHandles);
    }

    private double? ComputeProcessCpuDelta((int ProcessId, long StartTimeTicks) key, TimeSpan cpuTime, DateTime now)
    {
        lock (_sampleLock)
        {
            if (_processCpuSamples.TryGetValue(key, out var previous) && now > previous.SampledAt)
            {
                var elapsedMs = (now - previous.SampledAt).TotalMilliseconds;
                var cpuMs = Math.Max(0, (cpuTime - previous.CpuTime).TotalMilliseconds);
                _processCpuSamples[key] = (cpuTime, now);
                return Math.Clamp(cpuMs / elapsedMs / Environment.ProcessorCount * 100d, 0d, 100d);
            }

            _processCpuSamples[key] = (cpuTime, now);
            return null;
        }
    }

    private (double? ReadKbPerSec, double? WriteKbPerSec) ComputeProcessIoDelta(
        (int ProcessId, long StartTimeTicks) key,
        ulong readBytes,
        ulong writeBytes,
        DateTime now)
    {
        lock (_sampleLock)
        {
            if (_processIoSamples.TryGetValue(key, out var prev) && now > prev.SampledAt)
            {
                var elapsedSec = (now - prev.SampledAt).TotalSeconds;
                var rDelta = readBytes >= prev.ReadBytes ? readBytes - prev.ReadBytes : 0;
                var wDelta = writeBytes >= prev.WriteBytes ? writeBytes - prev.WriteBytes : 0;
                _processIoSamples[key] = (readBytes, writeBytes, now);
                if (elapsedSec > 0.05)
                {
                    return (Math.Round(rDelta / 1024d / elapsedSec, 1), Math.Round(wDelta / 1024d / elapsedSec, 1));
                }

                return (null, null);
            }

            _processIoSamples[key] = (readBytes, writeBytes, now);
            return (null, null);
        }
    }

    private static string GetProcessPriority(Process process)
    {
        try
        {
            return process.PriorityClass.ToString();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            return "Unavailable";
        }
    }

    private static bool TryGetDouble(object? value, out double result) =>
        double.TryParse(value?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out result);

    private static ulong FileTimeToUInt64(System.Runtime.InteropServices.ComTypes.FILETIME ft) =>
        ((ulong)(uint)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _nvml.Dispose();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(
        out System.Runtime.InteropServices.ComTypes.FILETIME idleTime,
        out System.Runtime.InteropServices.ComTypes.FILETIME kernelTime,
        out System.Runtime.InteropServices.ComTypes.FILETIME userTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPerformanceInfo(out PerformanceInformation pPerformanceInformation, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessIoCounters(IntPtr hProcess, out IoCounters lpIoCounters);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PerformanceInformation
    {
        public uint Cb;
        public nuint CommitTotal;
        public nuint CommitLimit;
        public nuint CommitPeak;
        public nuint PhysicalTotal;
        public nuint PhysicalAvailable;
        public nuint SystemCache;
        public nuint KernelTotal;
        public nuint KernelPaged;
        public nuint KernelNonpaged;
        public nuint PageSize;
        public uint HandleCount;
        public uint ProcessCount;
        public uint ThreadCount;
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

    private sealed class NvmlGpuProvider : IDisposable
    {
        private IntPtr _libHandle;
        private bool _initAttempted;
        private bool _initialized;
        private IntPtr _deviceHandle;
        private string _deviceName = "NVIDIA GPU";

        private delegate int NvmlInitDelegate();
        private delegate int NvmlShutdownDelegate();
        private delegate int NvmlDeviceGetHandleByIndexDelegate(uint index, out IntPtr device);
        private delegate int NvmlDeviceGetNameDelegate(IntPtr device, byte[] name, uint length);
        private delegate int NvmlDeviceGetUtilizationRatesDelegate(IntPtr device, out NvmlUtilization utilization);
        private delegate int NvmlDeviceGetTemperatureDelegate(IntPtr device, uint sensorType, out uint temp);
        private delegate int NvmlDeviceGetMemoryInfoDelegate(IntPtr device, out NvmlMemory memory);
        private delegate int NvmlDeviceGetPowerUsageDelegate(IntPtr device, out uint milliWatts);
        private delegate int NvmlDeviceGetClockInfoDelegate(IntPtr device, uint clockType, out uint clockMhz);

        private NvmlShutdownDelegate? _shutdown;
        private NvmlDeviceGetUtilizationRatesDelegate? _getUtil;
        private NvmlDeviceGetTemperatureDelegate? _getTemp;
        private NvmlDeviceGetMemoryInfoDelegate? _getMem;
        private NvmlDeviceGetPowerUsageDelegate? _getPower;
        private NvmlDeviceGetClockInfoDelegate? _getClock;

        public bool TryRead(out NvmlSample sample)
        {
            sample = default;
            if (!EnsureInitialized())
            {
                return false;
            }

            double? util = null;
            double? temp = null;
            double? vramUsed = null;
            double? vramTotal = null;
            double? power = null;
            double? clock = null;

            if (_getUtil is not null && _getUtil(_deviceHandle, out var u) == 0)
            {
                util = Math.Clamp((double)u.Gpu, 0d, 100d);
            }

            if (_getTemp is not null && _getTemp(_deviceHandle, 0, out var t) == 0)
            {
                temp = t;
            }

            if (_getMem is not null && _getMem(_deviceHandle, out var mem) == 0 && mem.Total > 0)
            {
                const double gb = 1024d * 1024d * 1024d;
                vramUsed = mem.Used / gb;
                vramTotal = mem.Total / gb;
            }

            if (_getPower is not null && _getPower(_deviceHandle, out var mw) == 0)
            {
                power = mw / 1000d;
            }

            if (_getClock is not null && _getClock(_deviceHandle, 0, out var mhz) == 0)
            {
                clock = mhz;
            }

            sample = new NvmlSample(_deviceName, util, temp, vramUsed, vramTotal, power, clock);
            return util is not null || temp is not null || vramUsed is not null;
        }

        private bool EnsureInitialized()
        {
            if (_initialized) return true;
            if (_initAttempted) return false;
            _initAttempted = true;

            try
            {
                if (!NativeLibrary.TryLoad("nvml.dll", out _libHandle))
                {
                    var systemNvml = Path.Combine(Environment.SystemDirectory, "nvml.dll");
                    if (!File.Exists(systemNvml) || !NativeLibrary.TryLoad(systemNvml, out _libHandle))
                    {
                        return false;
                    }
                }

                var init = GetDelegate<NvmlInitDelegate>("nvmlInit_v2") ?? GetDelegate<NvmlInitDelegate>("nvmlInit");
                _shutdown = GetDelegate<NvmlShutdownDelegate>("nvmlShutdown");
                var getDevice = GetDelegate<NvmlDeviceGetHandleByIndexDelegate>("nvmlDeviceGetHandleByIndex_v2")
                                ?? GetDelegate<NvmlDeviceGetHandleByIndexDelegate>("nvmlDeviceGetHandleByIndex");
                var getName = GetDelegate<NvmlDeviceGetNameDelegate>("nvmlDeviceGetName");
                _getUtil = GetDelegate<NvmlDeviceGetUtilizationRatesDelegate>("nvmlDeviceGetUtilizationRates");
                _getTemp = GetDelegate<NvmlDeviceGetTemperatureDelegate>("nvmlDeviceGetTemperature");
                _getMem = GetDelegate<NvmlDeviceGetMemoryInfoDelegate>("nvmlDeviceGetMemoryInfo");
                _getPower = GetDelegate<NvmlDeviceGetPowerUsageDelegate>("nvmlDeviceGetPowerUsage");
                _getClock = GetDelegate<NvmlDeviceGetClockInfoDelegate>("nvmlDeviceGetClockInfo");

                if (init is null || getDevice is null || init() != 0 || getDevice(0, out _deviceHandle) != 0)
                {
                    CleanupNative();
                    return false;
                }

                if (getName is not null)
                {
                    var buf = new byte[96];
                    if (getName(_deviceHandle, buf, (uint)buf.Length) == 0)
                    {
                        var len = Array.IndexOf(buf, (byte)0);
                        _deviceName = System.Text.Encoding.ASCII.GetString(buf, 0, len >= 0 ? len : buf.Length).Trim();
                    }
                }

                _initialized = true;
                return true;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                CleanupNative();
                return false;
            }
        }

        private T? GetDelegate<T>(string name) where T : Delegate =>
            NativeLibrary.TryGetExport(_libHandle, name, out var addr)
                ? Marshal.GetDelegateForFunctionPointer<T>(addr)
                : null;

        private void CleanupNative()
        {
            if (_initialized && _shutdown is not null)
            {
                try { _shutdown(); } catch { /* ignore shutdown error */ }
            }

            _initialized = false;
            if (_libHandle != IntPtr.Zero)
            {
                NativeLibrary.Free(_libHandle);
                _libHandle = IntPtr.Zero;
            }
        }

        public void Dispose() => CleanupNative();

        [StructLayout(LayoutKind.Sequential)]
        private struct NvmlUtilization
        {
            public uint Gpu;
            public uint Memory;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NvmlMemory
        {
            public ulong Total;
            public ulong Free;
            public ulong Used;
        }
    }

    private readonly record struct NvmlSample(
        string DeviceName,
        double? UsagePercent,
        double? TemperatureC,
        double? VramUsedGb,
        double? TotalVramGb,
        double? PowerWatts,
        double? ClockMhz);
}
