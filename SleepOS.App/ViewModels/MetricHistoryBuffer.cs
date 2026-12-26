using SleepOS.Core;

namespace SleepOS.App.ViewModels;

public sealed record MetricPoint(
    DateTimeOffset CapturedAt,
    double? CpuPercent,
    double? RamPercent,
    double? RamUsedGb,
    double? GpuPercent,
    double? CpuTempC,
    double? GpuTempC,
    double? DiskActivePercent,
    double? DownloadMbps,
    double? UploadMbps);

public sealed class MetricHistoryBuffer
{
    private readonly int _maxSamples;
    private readonly Queue<MetricPoint> _samples;

    public MetricHistoryBuffer(int maxSamples = 720)
    {
        _maxSamples = Math.Max(30, maxSamples);
        _samples = new Queue<MetricPoint>(_maxSamples);
    }

    public int Count => _samples.Count;

    public void Add(SystemMetrics metrics)
    {
        double? ramPercent = metrics.RamUsedGb is { } used && metrics.TotalRamGb is { } total && total > 0
            ? Math.Clamp(used * 100d / total, 0d, 100d)
            : null;

        _samples.Enqueue(new MetricPoint(
            metrics.CapturedAt,
            metrics.CpuUsagePercent,
            ramPercent,
            metrics.RamUsedGb,
            metrics.GpuUsagePercent,
            metrics.CpuTemperatureC,
            metrics.GpuTemperatureC,
            metrics.DiskActivePercent,
            metrics.DownloadMbps,
            metrics.UploadMbps));

        while (_samples.Count > _maxSamples)
        {
            _samples.Dequeue();
        }
    }

    public IReadOnlyList<MetricPoint> GetRange(TimeSpan window)
    {
        var cutoff = DateTimeOffset.Now - window;
        return _samples.Where(s => s.CapturedAt >= cutoff).ToArray();
    }

    public IReadOnlyList<double> GetSparkline(Func<MetricPoint, double?> selector, int maxCount = 48) =>
        _samples
            .TakeLast(maxCount)
            .Select(selector)
            .Where(v => v.HasValue)
            .Select(v => v!.Value)
            .ToArray();

    public string GetRangeSummary(Func<MetricPoint, double?> selector, string unit, int maxCount = 48)
    {
        var vals = GetSparkline(selector, maxCount);
        if (vals.Count == 0)
        {
            return "Waiting for real Windows readings.";
        }

        return $"Recent {vals.Count} readings: min {vals.Min():F1}{unit} • max {vals.Max():F1}{unit} • latest {vals[^1]:F1}{unit}";
    }
}
