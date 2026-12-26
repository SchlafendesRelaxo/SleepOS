using System.Globalization;
using System.Text;
using System.Text.Json;
using SleepOS.Core;

namespace SleepOS.Monitoring;

public static class SystemReportBuilder
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string BuildMarkdown(SystemReportSnapshot snapshot)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# SleepOS System Diagnostic Report");
        sb.AppendLine($"- **Generated:** {snapshot.GeneratedAt:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"- **SleepOS Version:** {snapshot.AppVersion}");
        sb.AppendLine($"- **Active Power Plan:** {snapshot.ActivePowerPlan}");
        sb.AppendLine($"- **Performance Mode:** {snapshot.PerformanceMode}");
        sb.AppendLine();

        if (snapshot.Metrics is { } m)
        {
            sb.AppendLine("## Live System Telemetry");
            sb.AppendLine($"- **CPU Usage:** {(m.CpuUsagePercent is { } cpu ? $"{cpu.ToString("F1", CultureInfo.InvariantCulture)}%" : "Unavailable")}");
            sb.AppendLine($"- **CPU Temp:** {(m.CpuTemperatureC is { } ct ? $"{ct.ToString("F1", CultureInfo.InvariantCulture)} °C ({m.CpuTemperatureSource})" : "Unavailable")}");
            sb.AppendLine($"- **GPU Usage:** {(m.GpuUsagePercent is { } gpu ? $"{gpu.ToString("F1", CultureInfo.InvariantCulture)}% ({m.GpuTelemetrySource ?? "Windows"})" : "Unavailable")}");
            sb.AppendLine($"- **GPU Temp:** {(m.GpuTemperatureC is { } gt ? $"{gt.ToString("F1", CultureInfo.InvariantCulture)} °C" : "Unavailable")}");
            sb.AppendLine($"- **VRAM:** {(m.VramUsedGb is { } vu && m.TotalVramGb is { } vt ? $"{vu.ToString("F2", CultureInfo.InvariantCulture)} / {vt.ToString("F2", CultureInfo.InvariantCulture)} GB" : m.VramUsedGb is { } vuOnly ? $"{vuOnly.ToString("F2", CultureInfo.InvariantCulture)} GB used" : "Unavailable")}");
            sb.AppendLine($"- **RAM:** {(m.RamUsedGb is { } ru && m.TotalRamGb is { } rt ? $"{ru.ToString("F2", CultureInfo.InvariantCulture)} / {rt.ToString("F2", CultureInfo.InvariantCulture)} GB" : "Unavailable")}");
            sb.AppendLine($"- **System Uptime:** {m.UptimeText}");
            sb.AppendLine($"- **Processes / Threads / Handles:** {m.ActiveProcessCount} / {m.ThreadCount} / {m.HandleCount}");
            sb.AppendLine();

            if (m.Drives.Count > 0)
            {
                sb.AppendLine("### Storage Drives");
                foreach (var d in m.Drives)
                {
                    sb.AppendLine($"- `{d.Name}` ({d.Label}, {d.Format}): {d.SummaryText}");
                }

                sb.AppendLine();
            }
        }

        if (snapshot.Hardware is { Items.Count: > 0 } hw)
        {
            sb.AppendLine("## Hardware Inventory");
            foreach (var item in hw.Items)
            {
                sb.AppendLine($"- **{item.Category}:** {item.Name} — {item.Details}");
            }

            sb.AppendLine();
        }

        if (snapshot.Drivers is { Drivers.Count: > 0 } drv)
        {
            sb.AppendLine($"## Signed Drivers ({drv.Drivers.Count} entries)");
            foreach (var d in drv.Drivers.Take(60))
            {
                sb.AppendLine($"- [{d.DeviceClass}] {d.DeviceName} — v{d.DriverVersion} ({d.DriverDate}, {d.Provider})");
            }

            sb.AppendLine();
        }

        if (snapshot.Benchmarks.Count > 0)
        {
            sb.AppendLine("## Recent Benchmarks");
            foreach (var b in snapshot.Benchmarks.Take(10))
            {
                sb.AppendLine($"- {b.CapturedAt:yyyy-MM-dd HH:mm:ss} | {b.Label} | CPU {(b.CpuUsagePercent is { } c ? $"{c:F1}%" : "N/A")} | RAM {(b.RamUsedGb is { } r ? $"{r:F2} GB" : "N/A")} | {b.SystemState}");
            }

            sb.AppendLine();
        }

        if (snapshot.RecentOperations.Count > 0)
        {
            sb.AppendLine("## Recent SleepOS Operations");
            foreach (var op in snapshot.RecentOperations.Take(25))
            {
                sb.AppendLine($"- [{op.Timestamp:yyyy-MM-dd HH:mm:ss}] [{op.Category}] {op.Title}: {op.Detail} (Status: {op.Status})");
            }
        }

        return sb.ToString();
    }

    public static string BuildJson(SystemReportSnapshot snapshot) =>
        JsonSerializer.Serialize(snapshot, JsonOptions);

    public static string BuildPlainText(SystemReportSnapshot snapshot) =>
        BuildMarkdown(snapshot).Replace("# ", string.Empty).Replace("**", string.Empty);
}
