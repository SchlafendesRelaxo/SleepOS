using System.Windows;
using UserControl = System.Windows.Controls.UserControl;

namespace SleepOS.App.Controls;

public partial class MetricCard : UserControl
{
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(MetricCard), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty IconGlyphProperty =
        DependencyProperty.Register(nameof(IconGlyph), typeof(string), typeof(MetricCard), new PropertyMetadata("\uE9D9"));

    public static readonly DependencyProperty ValueTextProperty =
        DependencyProperty.Register(nameof(ValueText), typeof(string), typeof(MetricCard), new PropertyMetadata("—"));

    public static readonly DependencyProperty SubtitleProperty =
        DependencyProperty.Register(nameof(Subtitle), typeof(string), typeof(MetricCard), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty BadgeTextProperty =
        DependencyProperty.Register(nameof(BadgeText), typeof(string), typeof(MetricCard), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty BarValueProperty =
        DependencyProperty.Register(nameof(BarValue), typeof(double?), typeof(MetricCard), new PropertyMetadata(null));

    public static readonly DependencyProperty ShowBarProperty =
        DependencyProperty.Register(nameof(ShowBar), typeof(bool), typeof(MetricCard), new PropertyMetadata(false));

    public static readonly DependencyProperty ShowSparklineProperty =
        DependencyProperty.Register(nameof(ShowSparkline), typeof(bool), typeof(MetricCard), new PropertyMetadata(true));

    public static readonly DependencyProperty TrendPointsProperty =
        DependencyProperty.Register(nameof(TrendPoints), typeof(IReadOnlyList<double>), typeof(MetricCard), new PropertyMetadata(null));

    public static readonly DependencyProperty TrendTooltipProperty =
        DependencyProperty.Register(nameof(TrendTooltip), typeof(string), typeof(MetricCard), new PropertyMetadata("Waiting for real Windows readings."));

    public MetricCard()
    {
        InitializeComponent();
    }

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string IconGlyph { get => (string)GetValue(IconGlyphProperty); set => SetValue(IconGlyphProperty, value); }
    public string ValueText { get => (string)GetValue(ValueTextProperty); set => SetValue(ValueTextProperty, value); }
    public string Subtitle { get => (string)GetValue(SubtitleProperty); set => SetValue(SubtitleProperty, value); }
    public string BadgeText { get => (string)GetValue(BadgeTextProperty); set => SetValue(BadgeTextProperty, value); }
    public double? BarValue { get => (double?)GetValue(BarValueProperty); set => SetValue(BarValueProperty, value); }
    public bool ShowBar { get => (bool)GetValue(ShowBarProperty); set => SetValue(ShowBarProperty, value); }
    public bool ShowSparkline { get => (bool)GetValue(ShowSparklineProperty); set => SetValue(ShowSparklineProperty, value); }
    public IReadOnlyList<double>? TrendPoints { get => (IReadOnlyList<double>?)GetValue(TrendPointsProperty); set => SetValue(TrendPointsProperty, value); }
    public string TrendTooltip { get => (string)GetValue(TrendTooltipProperty); set => SetValue(TrendTooltipProperty, value); }
}
