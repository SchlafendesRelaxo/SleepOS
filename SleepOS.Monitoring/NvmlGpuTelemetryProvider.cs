using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace SleepOS.Monitoring;

internal readonly record struct GpuTelemetryReading(
    double? UtilizationPercent,
    double? TemperatureC,
    double? VramUsedGb,
    double? TotalVramGb,
    double? PowerWatts,
    double? ClockMhz,
    string Source);

/// <summary>
/// Read-only, zero-process-spawning NVIDIA NVML telemetry provider via dynamic nvml.dll loading.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class NvmlGpuTelemetryProvider : IDisposable
{
    private const int NvmlSuccess = 0;
    private const int NvmlTemperatureGpu = 0;
    private const int NvmlClockGraphics = 0;
    private const int DeviceNameBufferSize = 96;
    private const double BytesPerGibibyte = 1024d * 1024d * 1024d;

    private readonly object _sync = new();
    private nint _libraryHandle;
    private bool _initialized;
    private bool _unavailable;
    private bool _disposed;
    private nint _selectedDevice;
    private string? _selectedDeviceName;

    private NvmlNoArgDelegate? _nvmlShutdown;
    private NvmlGetCountDelegate? _getCount;
    private NvmlGetHandleByIndexDelegate? _getHandleByIndex;
    private NvmlGetNameDelegate? _getName;
    private NvmlGetUtilizationRatesDelegate? _getUtilizationRates;
    private NvmlGetTemperatureDelegate? _getTemperature;
    private NvmlGetMemoryInfoDelegate? _getMemoryInfo;
    private NvmlGetPowerUsageDelegate? _getPowerUsage;
    private NvmlGetClockInfoDelegate? _getClockInfo;

    public bool TryRead(out GpuTelemetryReading reading)
    {
        reading = default;

        lock (_sync)
        {
            if (_disposed || _unavailable)
            {
                return false;
            }

            if (!_initialized && !TryInitializeLocked())
            {
                _unavailable = true;
                return false;
            }

            if (_selectedDevice == 0)
            {
                return false;
            }

            double? utilization = null;
            double? temperature = null;
            double? vramUsedGb = null;
            double? totalVramGb = null;
            double? powerWatts = null;
            double? clockMhz = null;

            if (_getUtilizationRates is not null &&
                _getUtilizationRates(_selectedDevice, out var util) == NvmlSuccess &&
                util.Gpu <= 100)
            {
                utilization = util.Gpu;
            }

            if (_getTemperature is not null &&
                _getTemperature(_selectedDevice, NvmlTemperatureGpu, out var temp) == NvmlSuccess &&
                temp <= 150)
            {
                temperature = temp;
            }

            if (_getMemoryInfo is not null &&
                _getMemoryInfo(_selectedDevice, out var memory) == NvmlSuccess &&
                memory.Total > 0)
            {
                totalVramGb = memory.Total / BytesPerGibibyte;
                vramUsedGb = Math.Min(memory.Used, memory.Total) / BytesPerGibibyte;
            }

            if (_getPowerUsage is not null &&
                _getPowerUsage(_selectedDevice, out var powerMilliwatts) == NvmlSuccess &&
                powerMilliwatts > 0 &&
                powerMilliwatts <= 2_000_000)
            {
                powerWatts = powerMilliwatts / 1000d;
            }

            if (_getClockInfo is not null &&
                _getClockInfo(_selectedDevice, NvmlClockGraphics, out var clock) == NvmlSuccess &&
                clock > 0 &&
                clock <= 10_000)
            {
                clockMhz = clock;
            }

            if (utilization is null && temperature is null && vramUsedGb is null &&
                totalVramGb is null && powerWatts is null && clockMhz is null)
            {
                return false;
            }

            var sourceLabel = string.IsNullOrWhiteSpace(_selectedDeviceName)
                ? "NVML"
                : $"NVML ({_selectedDeviceName})";

            reading = new GpuTelemetryReading(
                utilization,
                temperature,
                vramUsedGb,
                totalVramGb,
                powerWatts,
                clockMhz,
                sourceLabel);
            return true;
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ShutdownLocked();
        }
    }

    private bool TryInitializeLocked()
    {
        if (!TryLoadNvmlLibrary(out var handle))
        {
            return false;
        }

        _libraryHandle = handle;

        try
        {
            var init = TryBindDelegate<NvmlNoArgDelegate>(handle, "nvmlInit_v2")
                       ?? TryBindDelegate<NvmlNoArgDelegate>(handle, "nvmlInit");
            var shutdown = TryBindDelegate<NvmlNoArgDelegate>(handle, "nvmlShutdown");
            var getCount = TryBindDelegate<NvmlGetCountDelegate>(handle, "nvmlDeviceGetCount_v2")
                           ?? TryBindDelegate<NvmlGetCountDelegate>(handle, "nvmlDeviceGetCount");
            var getHandleByIndex = TryBindDelegate<NvmlGetHandleByIndexDelegate>(handle, "nvmlDeviceGetHandleByIndex_v2")
                                   ?? TryBindDelegate<NvmlGetHandleByIndexDelegate>(handle, "nvmlDeviceGetHandleByIndex");

            if (init is null || shutdown is null || getCount is null || getHandleByIndex is null)
            {
                FreeLibraryLocked();
                return false;
            }

            if (init() != NvmlSuccess)
            {
                FreeLibraryLocked();
                return false;
            }

            _initialized = true;
            _nvmlShutdown = shutdown;
            _getCount = getCount;
            _getHandleByIndex = getHandleByIndex;
            _getName = TryBindDelegate<NvmlGetNameDelegate>(handle, "nvmlDeviceGetName");
            _getUtilizationRates = TryBindDelegate<NvmlGetUtilizationRatesDelegate>(handle, "nvmlDeviceGetUtilizationRates");
            _getTemperature = TryBindDelegate<NvmlGetTemperatureDelegate>(handle, "nvmlDeviceGetTemperature");
            _getMemoryInfo = TryBindDelegate<NvmlGetMemoryInfoDelegate>(handle, "nvmlDeviceGetMemoryInfo");
            _getPowerUsage = TryBindDelegate<NvmlGetPowerUsageDelegate>(handle, "nvmlDeviceGetPowerUsage");
            _getClockInfo = TryBindDelegate<NvmlGetClockInfoDelegate>(handle, "nvmlDeviceGetClockInfo");

            if (_getCount(out var deviceCount) != NvmlSuccess || deviceCount == 0)
            {
                ShutdownLocked();
                return false;
            }

            nint bestHandle = 0;
            ulong bestMemory = 0;
            string? bestName = null;

            for (uint index = 0; index < deviceCount; index++)
            {
                if (_getHandleByIndex(index, out var deviceHandle) != NvmlSuccess || deviceHandle == 0)
                {
                    continue;
                }

                ulong deviceMemory = 0;
                if (_getMemoryInfo is not null && _getMemoryInfo(deviceHandle, out var memory) == NvmlSuccess)
                {
                    deviceMemory = memory.Total;
                }

                if (bestHandle == 0 || deviceMemory > bestMemory)
                {
                    bestHandle = deviceHandle;
                    bestMemory = deviceMemory;
                    bestName = ReadDeviceNameLocked(deviceHandle);
                }
            }

            if (bestHandle == 0)
            {
                ShutdownLocked();
                return false;
            }

            _selectedDevice = bestHandle;
            _selectedDeviceName = bestName;
            return true;
        }
        catch (EntryPointNotFoundException)
        {
            ShutdownLocked();
            return false;
        }
        catch (BadImageFormatException)
        {
            ShutdownLocked();
            return false;
        }
        catch (DllNotFoundException)
        {
            ShutdownLocked();
            return false;
        }
    }

    private string? ReadDeviceNameLocked(nint deviceHandle)
    {
        if (_getName is null)
        {
            return null;
        }

        var buffer = new byte[DeviceNameBufferSize];
        if (_getName(deviceHandle, buffer, (uint)buffer.Length) != NvmlSuccess)
        {
            return null;
        }

        var nullIndex = Array.IndexOf(buffer, (byte)0);
        var length = nullIndex >= 0 ? nullIndex : buffer.Length;
        var name = Encoding.UTF8.GetString(buffer, 0, length).Trim();
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    private void ShutdownLocked()
    {
        if (_initialized && _nvmlShutdown is not null)
        {
            try
            {
                _ = _nvmlShutdown();
            }
            catch (DllNotFoundException)
            {
                // Ignore shutdown failure if the native module was already unloaded externally.
            }
            catch (SEHException)
            {
                // Ignore native shutdown exception during teardown.
            }
        }

        _initialized = false;
        _selectedDevice = 0;
        _selectedDeviceName = null;
        _nvmlShutdown = null;
        _getCount = null;
        _getHandleByIndex = null;
        _getName = null;
        _getUtilizationRates = null;
        _getTemperature = null;
        _getMemoryInfo = null;
        _getPowerUsage = null;
        _getClockInfo = null;

        FreeLibraryLocked();
    }

    private void FreeLibraryLocked()
    {
        if (_libraryHandle != 0)
        {
            NativeLibrary.Free(_libraryHandle);
            _libraryHandle = 0;
        }
    }

    private static bool TryLoadNvmlLibrary(out nint handle)
    {
        if (NativeLibrary.TryLoad("nvml.dll", out handle))
        {
            return true;
        }

        var legacyPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "NVIDIA Corporation",
            "NVSMI",
            "nvml.dll");

        return File.Exists(legacyPath) && NativeLibrary.TryLoad(legacyPath, out handle);
    }

    private static TDelegate? TryBindDelegate<TDelegate>(nint libraryHandle, string exportName)
        where TDelegate : Delegate
    {
        return NativeLibrary.TryGetExport(libraryHandle, exportName, out var address)
            ? Marshal.GetDelegateForFunctionPointer<TDelegate>(address)
            : null;
    }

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

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlNoArgDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlGetCountDelegate(out uint deviceCount);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlGetHandleByIndexDelegate(uint index, out nint device);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlGetNameDelegate(nint device, [Out] byte[] name, uint length);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlGetUtilizationRatesDelegate(nint device, out NvmlUtilization utilization);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlGetTemperatureDelegate(nint device, int sensorType, out uint temperature);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlGetMemoryInfoDelegate(nint device, out NvmlMemory memory);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlGetPowerUsageDelegate(nint device, out uint powerMilliwatts);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlGetClockInfoDelegate(nint device, int clockType, out uint clockMhz);
}
