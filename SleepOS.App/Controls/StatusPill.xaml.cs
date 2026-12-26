using System.Windows;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using UserControl = System.Windows.Controls.UserControl;

namespace SleepOS.App.Controls;

public partial class StatusPill : UserControl
{
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(nameof(Text), typeof(string), typeof(StatusPill),
            new PropertyMetadata(string.Empty, (d, _) => ((StatusPill)d).UpdateVisuals()));

    public static readonly DependencyProperty ToneProperty =
        DependencyProperty.Register(nameof(Tone), typeof(string), typeof(StatusPill),
            new PropertyMetadata("Accent", (d, _) => ((StatusPill)d).UpdateVisuals()));

    public StatusPill()
    {
        InitializeComponent();
        Loaded += (_, _) => UpdateVisuals();
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public string Tone
    {
        get => (string)GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    private void UpdateVisuals()
    {
        LabelText.Text = Text;
        var (bg, border, dot) = Tone?.ToLowerInvariant() switch
        {
            "success" => ("SuccessSurfaceBrush", "SuccessBorderBrush", "SuccessBrush"),
            "warning" => ("WarningSurfaceBrush", "WarningBorderBrush", "WarningBrush"),
            "danger" => ("DangerSurfaceBrush", "DangerBorderBrush", "DangerBrush"),
            "info" => ("InfoSurfaceBrush", "InfoBorderBrush", "InfoBrush"),
            "muted" => ("SurfaceSubtleBrush", "BorderSubtleBrush", "TextTertiaryBrush"),
            _ => ("AccentMutedBrush", "AccentBorderBrush", "AccentSoftBrush")
        };

        if (TryFindResource(bg) is Brush bgBrush) PillBorder.Background = bgBrush;
        if (TryFindResource(border) is Brush borderBrush) PillBorder.BorderBrush = borderBrush;
        if (TryFindResource(dot) is Brush dotBrush) Dot.Fill = dotBrush;
    }
}
