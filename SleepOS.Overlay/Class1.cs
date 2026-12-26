namespace SleepOS.Overlay;

public interface IOverlayService
{
    void Show(string message);
    void Hide();
    bool IsVisible { get; }
    string LastMessage { get; }
}

public sealed class OverlayService : IOverlayService
{
    public bool IsVisible { get; private set; }
    public string LastMessage { get; private set; } = string.Empty;

    public void Show(string message)
    {
        IsVisible = true;
        LastMessage = message;
    }

    public void Hide()
    {
        IsVisible = false;
        LastMessage = string.Empty;
    }
}

public sealed record TelemetrySnapshot(
    double? CpuPercent,
    double? GpuPercent,
    double? GpuTempC,
    double? RamUsedGb,
    double? TotalRamGb,
    string ActiveGameName,
    string PerformanceMode);

public static class InAppStatusStripFormatter
{
    public static string Format(TelemetrySnapshot snapshot)
    {
        var cpu = snapshot.CpuPercent is { } c ? $"CPU {c:F0}%" : "CPU N/A";
        var gpu = snapshot.GpuPercent is { } g ? $"GPU {g:F0}%" : "GPU N/A";
        var temp = snapshot.GpuTempC is { } t ? $" ({t:F0}°C)" : string.Empty;
        var ram = snapshot.RamUsedGb is { } ru && snapshot.TotalRamGb is { } rt
            ? $"RAM {ru:F1}/{rt:F0} GB"
            : "RAM N/A";
        var game = string.IsNullOrWhiteSpace(snapshot.ActiveGameName)
            ? snapshot.PerformanceMode
            : $"{snapshot.ActiveGameName} • {snapshot.PerformanceMode}";
        return $"{cpu}  •  {gpu}{temp}  •  {ram}  •  {game}";
    }
}
