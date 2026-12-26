using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using SleepOS.Core;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Binding = System.Windows.Data.Binding;

namespace SleepOS.App.Converters;

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var flag = value is true;
        if (Invert || string.Equals(parameter as string, "Invert", StringComparison.OrdinalIgnoreCase))
        {
            flag = !flag;
        }

        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var isEmpty = value is null || (value is string text && string.IsNullOrWhiteSpace(text));
        var invert = string.Equals(parameter as string, "Invert", StringComparison.OrdinalIgnoreCase);
        return (invert ? isEmpty : !isEmpty) ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class IntToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var count = value is int i ? i : 0;
        var invert = string.Equals(parameter as string, "Invert", StringComparison.OrdinalIgnoreCase);
        var visible = count > 0;
        return (invert ? !visible : visible) ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class BytesToReadableConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        long bytes = value switch
        {
            long l => l,
            int i => i,
            ulong ul => (long)Math.Min(ul, long.MaxValue),
            double d => (long)Math.Max(0, d),
            _ => 0
        };

        return FormatBytes(bytes);
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) return "Unavailable";
        const double kb = 1024d;
        const double mb = kb * 1024d;
        const double gb = mb * 1024d;
        if (bytes >= gb) return $"{bytes / gb:F2} GB";
        if (bytes >= mb) return $"{bytes / mb:F1} MB";
        if (bytes >= kb) return $"{bytes / kb:F0} KB";
        return $"{bytes} B";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class HexToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is string hex)
        {
            try
            {
                var color = (Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                return brush;
            }
            catch (FormatException)
            {
                // Fallback below.
            }
        }

        var fallback = new SolidColorBrush(Color.FromRgb(0xA0, 0x20, 0xF0));
        fallback.Freeze();
        return fallback;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class RiskLevelBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var risk = value is OptimizationRiskLevel r ? r : OptimizationRiskLevel.Low;
        var mode = parameter as string ?? "Fg";
        Color color = (risk, mode) switch
        {
            (OptimizationRiskLevel.High, "Bg") => Color.FromRgb(0x2D, 0x14, 0x1C),
            (OptimizationRiskLevel.High, _) => Color.FromRgb(0xF4, 0x3F, 0x5E),
            (OptimizationRiskLevel.Medium, "Bg") => Color.FromRgb(0x2A, 0x1F, 0x0D),
            (OptimizationRiskLevel.Medium, _) => Color.FromRgb(0xF5, 0x9E, 0x0B),
            (_, "Bg") => Color.FromRgb(0x12, 0x26, 0x1C),
            _ => Color.FromRgb(0x22, 0xC5, 0x5E)
        };
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class NotificationSeverityBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var severity = value is NotificationSeverity s ? s : NotificationSeverity.Info;
        Color color = severity switch
        {
            NotificationSeverity.Success => Color.FromRgb(0x22, 0xC5, 0x5E),
            NotificationSeverity.Warning => Color.FromRgb(0xF5, 0x9E, 0x0B),
            NotificationSeverity.Error => Color.FromRgb(0xF4, 0x3F, 0x5E),
            _ => Color.FromRgb(0x38, 0xBD, 0xF8)
        };
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class PercentToWidthConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values.Length >= 2 && values[0] is double percent && values[1] is double maxWidth && maxWidth > 0)
        {
            return Math.Clamp(percent / 100d, 0d, 1d) * maxWidth;
        }

        return 0d;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
