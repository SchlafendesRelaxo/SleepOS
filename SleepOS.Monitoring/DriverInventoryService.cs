using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using SleepOS.Core;

namespace SleepOS.Monitoring;

public interface IDriverInventoryService
{
    DriverInventoryReport Capture(CancellationToken cancellationToken = default);
}

[SupportedOSPlatform("windows")]
public sealed class DriverInventoryService : IDriverInventoryService
{
    private static readonly HashSet<string> RelevantClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Display", "Net", "MEDIA", "DiskDrive", "SCSIAdapter", "Bluetooth", "Processor", "System", "USB"
    };

    public DriverInventoryReport Capture(CancellationToken cancellationToken = default)
    {
        var drivers = new List<DriverInfo>();
        var warnings = new List<string>();

        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT DeviceName, DeviceClass, DriverProviderName, DriverVersion, DriverDate, IsSigned FROM Win32_PnPSignedDriver");
            using var results = searcher.Get();

            foreach (ManagementObject obj in results)
            {
                using (obj)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var deviceClass = obj["DeviceClass"]?.ToString()?.Trim() ?? string.Empty;
                    var deviceName = obj["DeviceName"]?.ToString()?.Trim() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(deviceName) || !RelevantClasses.Contains(deviceClass))
                    {
                        continue;
                    }

                    var provider = obj["DriverProviderName"]?.ToString()?.Trim();
                    var version = obj["DriverVersion"]?.ToString()?.Trim();
                    var date = FormatWmiDate(obj["DriverDate"]?.ToString());
                    var isSigned = obj["IsSigned"] is bool b && b;

                    drivers.Add(new DriverInfo(
                        deviceName,
                        deviceClass,
                        string.IsNullOrWhiteSpace(provider) ? "Unknown" : provider,
                        string.IsNullOrWhiteSpace(version) ? "Unavailable" : version,
                        date,
                        isSigned));
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException or SecurityException)
        {
            warnings.Add($"Driver inventory unavailable: {ex.Message}");
        }

        return new DriverInventoryReport(
            DateTimeOffset.Now,
            drivers.OrderBy(d => d.DeviceClass, StringComparer.OrdinalIgnoreCase)
                .ThenBy(d => d.DeviceName, StringComparer.OrdinalIgnoreCase)
                .DistinctBy(d => (d.DeviceName, d.DriverVersion))
                .ToArray(),
            warnings);
    }

    private static string FormatWmiDate(string? raw)
    {
        if (!string.IsNullOrWhiteSpace(raw) && raw.Length >= 8 &&
            DateOnly.TryParseExact(raw[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        return "Unavailable";
    }
}
