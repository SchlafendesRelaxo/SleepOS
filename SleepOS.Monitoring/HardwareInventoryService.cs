using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using SleepOS.Core;

namespace SleepOS.Monitoring;

public interface IHardwareInventoryService
{
    HardwareInventoryReport Capture();
}

[SupportedOSPlatform("windows")]
public sealed class HardwareInventoryService : IHardwareInventoryService
{
    private const uint DisplayDeviceAttachedToDesktop = 0x1;
    private const uint DisplayDevicePrimaryDevice = 0x4;
    private const int EnumCurrentSettings = -1;
    private const ulong WmiAdapterRam32BitOverflowThreshold = 0xFFF0_0000UL;
    private const int MaxDisplayEnumerationCount = 32;

    public HardwareInventoryReport Capture()
    {
        var items = new List<HardwareInventoryItem>();
        var warnings = new List<string>();

        AddCategory(items, warnings, "CPU",
            "SELECT Name, Manufacturer, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed FROM Win32_Processor",
            device => new HardwareInventoryItem("CPU", GetValue(device, "Name"), FormatDetails(
                ("Manufacturer", GetValue(device, "Manufacturer")),
                ("Cores", GetValue(device, "NumberOfCores")),
                ("Logical processors", GetValue(device, "NumberOfLogicalProcessors")),
                ("Maximum reported clock", FormatMegahertz(device, "MaxClockSpeed")))));

        AddCategory(items, warnings, "GPU",
            "SELECT Name, AdapterCompatibility, DriverVersion, DriverDate, CurrentRefreshRate, AdapterRAM, VideoModeDescription FROM Win32_VideoController",
            device => new HardwareInventoryItem("GPU", GetValue(device, "Name"), FormatDetails(
                ("Manufacturer", GetValue(device, "AdapterCompatibility")),
                ("Driver version", GetValue(device, "DriverVersion")),
                ("Driver date", FormatDate(device, "DriverDate")),
                ("Current refresh rate", FormatRefreshRate(device, "CurrentRefreshRate")),
                ("Video mode", GetValue(device, "VideoModeDescription")),
                ("VRAM (WMI)", FormatGpuAdapterRam(device)))));

        AddCategory(items, warnings, "Motherboard",
            "SELECT Product, Manufacturer FROM Win32_BaseBoard",
            device => new HardwareInventoryItem("Motherboard", GetValue(device, "Product"), FormatDetails(
                ("Manufacturer", GetValue(device, "Manufacturer")))));

        AddCategory(items, warnings, "BIOS",
            "SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS",
            device => new HardwareInventoryItem("BIOS", GetValue(device, "SMBIOSBIOSVersion"), FormatDetails(
                ("Manufacturer", GetValue(device, "Manufacturer")),
                ("Release date", FormatDate(device, "ReleaseDate")))));

        AddCategory(items, warnings, "Memory module",
            "SELECT Manufacturer, PartNumber, Capacity, Speed, ConfiguredClockSpeed FROM Win32_PhysicalMemory",
            device => new HardwareInventoryItem(
                "Memory module",
                $"{GetValue(device, "Manufacturer")} {GetValue(device, "PartNumber")}".Trim(),
                FormatDetails(
                    ("Capacity", HardwareInventoryFormatting.FormatCapacity(GetUInt64(device, "Capacity"))),
                    ("Reported speed", FormatMegahertz(device, "Speed")),
                    ("Configured speed", FormatMegahertz(device, "ConfiguredClockSpeed")))));

        AddCategory(items, warnings, "Physical drive",
            "SELECT Model, InterfaceType, MediaType, Size, FirmwareRevision FROM Win32_DiskDrive",
            device => new HardwareInventoryItem("Physical drive", GetValue(device, "Model"),
                FormatDetails(
                    ("Capacity", HardwareInventoryFormatting.FormatCapacity(GetUInt64(device, "Size"))),
                    ("Interface", GetValue(device, "InterfaceType")),
                    ("Media type", GetValue(device, "MediaType")),
                    ("Firmware", GetValue(device, "FirmwareRevision")))));

        AddCategory(items, warnings, "Logical volume",
            "SELECT DeviceID, VolumeName, FileSystem, Size, FreeSpace FROM Win32_LogicalDisk WHERE DriveType = 3",
            device =>
            {
                var deviceId = GetValue(device, "DeviceID");
                var volumeName = GetValue(device, "VolumeName");
                var displayName = volumeName == "Unavailable" ? deviceId : $"{deviceId} ({volumeName})";
                var totalBytes = GetUInt64(device, "Size");
                var freeBytes = GetUInt64(device, "FreeSpace");
                var usedPercent = totalBytes is > 0 && freeBytes is not null
                    ? $"{Math.Clamp((1d - freeBytes.Value / (double)totalBytes.Value) * 100d, 0d, 100d).ToString("F0", CultureInfo.InvariantCulture)}%"
                    : "Unavailable";

                return new HardwareInventoryItem(
                    "Logical volume",
                    displayName,
                    FormatDetails(
                        ("File system", GetValue(device, "FileSystem")),
                        ("Total", HardwareInventoryFormatting.FormatCapacity(totalBytes)),
                        ("Free", HardwareInventoryFormatting.FormatCapacity(freeBytes)),
                        ("Used", usedPercent)));
            });

        AddCategory(items, warnings, "Network adapter",
            "SELECT Name, Manufacturer, NetConnectionID, Speed FROM Win32_NetworkAdapter WHERE NetEnabled = TRUE",
            device => new HardwareInventoryItem("Network adapter", GetValue(device, "Name"), FormatDetails(
                ("Connection name", GetValue(device, "NetConnectionID")),
                ("Manufacturer", GetValue(device, "Manufacturer")),
                ("Link speed reported by Windows", FormatBitsPerSecond(device, "Speed")))));

        AddDisplayItems(items, warnings);

        AddCategory(items, warnings, "Operating system",
            "SELECT Caption, Version, BuildNumber, OSArchitecture FROM Win32_OperatingSystem",
            device => new HardwareInventoryItem("Operating system", GetValue(device, "Caption"), FormatDetails(
                ("Version", GetValue(device, "Version")),
                ("Build", GetValue(device, "BuildNumber")),
                ("Architecture", GetValue(device, "OSArchitecture")))));

        return new HardwareInventoryReport(DateTimeOffset.Now, items, warnings);
    }

    private static void AddDisplayItems(ICollection<HardwareInventoryItem> items, ICollection<string> warnings)
    {
        var addedDisplays = 0;

        try
        {
            for (uint index = 0; index < MaxDisplayEnumerationCount; index++)
            {
                var adapter = new DisplayDevice { Cb = (uint)Marshal.SizeOf<DisplayDevice>() };
                if (!EnumDisplayDevicesW(null, index, ref adapter, 0))
                {
                    break;
                }

                if ((adapter.StateFlags & DisplayDeviceAttachedToDesktop) == 0)
                {
                    continue;
                }

                var devMode = new DevMode { DmSize = (ushort)Marshal.SizeOf<DevMode>() };
                if (!EnumDisplaySettingsW(adapter.DeviceName, EnumCurrentSettings, ref devMode))
                {
                    continue;
                }

                var monitorName = adapter.DeviceString?.Trim();
                var monitor = new DisplayDevice { Cb = (uint)Marshal.SizeOf<DisplayDevice>() };
                if (EnumDisplayDevicesW(adapter.DeviceName, 0, ref monitor, 0) &&
                    !string.IsNullOrWhiteSpace(monitor.DeviceString))
                {
                    monitorName = monitor.DeviceString.Trim();
                }

                var displayName = string.IsNullOrWhiteSpace(monitorName)
                    ? adapter.DeviceName
                    : monitorName;

                var resolution = devMode.DmPelsWidth > 0 && devMode.DmPelsHeight > 0
                    ? $"{devMode.DmPelsWidth} × {devMode.DmPelsHeight}"
                    : "Unavailable";
                var refreshRate = devMode.DmDisplayFrequency > 0
                    ? $"{devMode.DmDisplayFrequency} Hz"
                    : "Unavailable";
                var colorDepth = devMode.DmBitsPerPel > 0
                    ? $"{devMode.DmBitsPerPel}-bit"
                    : "Unavailable";
                var role = (adapter.StateFlags & DisplayDevicePrimaryDevice) != 0 ? "Primary" : "Secondary";

                items.Add(new HardwareInventoryItem(
                    "Display",
                    displayName,
                    FormatDetails(
                        ("Resolution", resolution),
                        ("Refresh rate", refreshRate),
                        ("Color depth", colorDepth),
                        ("Role", role),
                        ("Adapter", string.IsNullOrWhiteSpace(adapter.DeviceString) ? "Unavailable" : adapter.DeviceString.Trim()))));
                addedDisplays++;
            }
        }
        catch (DllNotFoundException)
        {
            // Fall back to Win32_DesktopMonitor below.
        }
        catch (EntryPointNotFoundException)
        {
            // Fall back to Win32_DesktopMonitor below.
        }

        if (addedDisplays > 0)
        {
            return;
        }

        AddCategory(items, warnings, "Display",
            "SELECT Name, MonitorManufacturer, ScreenWidth, ScreenHeight FROM Win32_DesktopMonitor",
            device => new HardwareInventoryItem("Display", GetValue(device, "Name"),
                FormatDetails(
                    ("Resolution", FormatResolution(device)),
                    ("Refresh rate", "Unavailable"),
                    ("Manufacturer", GetValue(device, "MonitorManufacturer")))));
    }

    private static void AddCategory(
        ICollection<HardwareInventoryItem> items,
        ICollection<string> warnings,
        string category,
        string query,
        Func<ManagementObject, HardwareInventoryItem> map)
    {
        var count = 0;
        try
        {
            using var searcher = new ManagementObjectSearcher(query);
            using var results = searcher.Get();
            foreach (ManagementObject device in results)
            {
                using (device)
                {
                    items.Add(map(device));
                    count++;
                }
            }

            if (count == 0)
            {
                warnings.Add($"{category}: Windows returned no device information.");
            }
        }
        catch (ManagementException exception)
        {
            warnings.Add($"{category}: {exception.Message}");
        }
        catch (COMException exception)
        {
            warnings.Add($"{category}: {exception.Message}");
        }
        catch (UnauthorizedAccessException exception)
        {
            warnings.Add($"{category}: {exception.Message}");
        }
        catch (SecurityException exception)
        {
            warnings.Add($"{category}: {exception.Message}");
        }
    }

    private static string GetValue(ManagementBaseObject device, string property)
    {
        var value = device[property];
        if (value is null or DBNull)
        {
            return "Unavailable";
        }

        var text = Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim();
        return string.IsNullOrWhiteSpace(text) ? "Unavailable" : text;
    }

    private static ulong? GetUInt64(ManagementBaseObject device, string property)
    {
        return ulong.TryParse(GetValue(device, property), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    private static string FormatMegahertz(ManagementBaseObject device, string property)
    {
        var value = GetValue(device, property);
        return uint.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var megahertz)
            ? $"{megahertz.ToString("N0", CultureInfo.InvariantCulture)} MHz"
            : "Unavailable";
    }

    private static string FormatHertz(ManagementBaseObject device, string property)
    {
        var value = GetValue(device, property);
        return uint.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hz) && hz > 0
            ? $"{hz.ToString("N0", CultureInfo.InvariantCulture)} Hz"
            : "Unavailable";
    }

    private static string FormatRefreshRate(ManagementBaseObject device, string property)
    {
        var value = GetValue(device, property);
        return uint.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hertz) && hertz > 0
            ? $"{hertz.ToString("N0", CultureInfo.InvariantCulture)} Hz"
            : "Unavailable";
    }

    private static string FormatGpuAdapterRam(ManagementBaseObject device)
    {
        var adapterRam = GetUInt64(device, "AdapterRAM");
        if (adapterRam is null or 0)
        {
            return "Unavailable";
        }

        if (adapterRam.Value >= WmiAdapterRam32BitOverflowThreshold)
        {
            return "Exceeds 32-bit WMI limit (use NVML/DXGI for exact capacity)";
        }

        return HardwareInventoryFormatting.FormatCapacity(adapterRam);
    }

    private static string FormatBitsPerSecond(ManagementBaseObject device, string property)
    {
        var value = GetValue(device, property);
        return ulong.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bitsPerSecond)
            ? $"{(bitsPerSecond / 1_000_000_000d).ToString("F1", CultureInfo.InvariantCulture)} Gbps"
            : "Unavailable";
    }

    private static string FormatResolution(ManagementBaseObject device)
    {
        var width = GetValue(device, "ScreenWidth");
        var height = GetValue(device, "ScreenHeight");
        return width == "Unavailable" || height == "Unavailable"
            ? "Resolution unavailable"
            : $"{width} × {height} reported by Windows";
    }

    private static string FormatDate(ManagementBaseObject device, string property)
    {
        var value = GetValue(device, property);
        return value.Length >= 8 && DateOnly.TryParseExact(value[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : "Unavailable";
    }

    private static string FormatDetails(params (string Label, string Value)[] values)
    {
        var details = values
            .Where(item => !string.Equals(item.Value, "Unavailable", StringComparison.OrdinalIgnoreCase))
            .Select(item => $"{item.Label}: {item.Value}");
        var result = string.Join(" • ", details);
        return result.Length == 0 ? "No additional details reported by Windows." : result;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevicesW(
        string? lpDevice,
        uint iDevNum,
        ref DisplayDevice lpDisplayDevice,
        uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettingsW(
        string? lpszDeviceName,
        int iModeNum,
        ref DevMode lpDevMode);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public uint Cb;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;

        public uint StateFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DmDeviceName;

        public ushort DmSpecVersion;
        public ushort DmDriverVersion;
        public ushort DmSize;
        public ushort DmDriverExtra;
        public uint DmFields;
        public int DmPositionX;
        public int DmPositionY;
        public uint DmDisplayOrientation;
        public uint DmDisplayFixedOutput;
        public short DmColor;
        public short DmDuplex;
        public short DmYResolution;
        public short DmTTOption;
        public short DmCollate;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DmFormName;

        public ushort DmLogPixels;
        public uint DmBitsPerPel;
        public uint DmPelsWidth;
        public uint DmPelsHeight;
        public uint DmDisplayFlags;
        public uint DmDisplayFrequency;
        public uint DmICMMethod;
        public uint DmICMIntent;
        public uint DmMediaType;
        public uint DmDitherType;
        public uint DmReserved1;
        public uint DmReserved2;
        public uint DmPanningWidth;
        public uint DmPanningHeight;
    }
}

public static class HardwareInventoryFormatting
{
    public static string FormatCapacity(ulong? bytes)
    {
        if (bytes is null or 0)
        {
            return "Unavailable";
        }

        const double bytesPerGibibyte = 1024d * 1024d * 1024d;
        return $"{(bytes.Value / bytesPerGibibyte).ToString("F1", CultureInfo.InvariantCulture)} GiB";
    }
}
