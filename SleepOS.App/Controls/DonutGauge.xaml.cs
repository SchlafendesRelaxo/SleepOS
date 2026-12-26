using System.Windows;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Point = System.Windows.Point;
using Size = System.Windows.Size;
using UserControl = System.Windows.Controls.UserControl;

namespace SleepOS.App.Controls;

public partial class DonutGauge : UserControl
{
    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(double?), typeof(DonutGauge),
            new PropertyMetadata(null, OnVisualPropertyChanged));

    public static readonly DependencyProperty StrokeBrushProperty =
        DependencyProperty.Register(nameof(StrokeBrush), typeof(Brush), typeof(DonutGauge),
            new PropertyMetadata(null, OnVisualPropertyChanged));

    public static readonly DependencyProperty DisplayTextProperty =
        DependencyProperty.Register(nameof(DisplayText), typeof(string), typeof(DonutGauge),
            new PropertyMetadata(string.Empty, OnVisualPropertyChanged));

    public DonutGauge()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Redraw();
        Loaded += (_, _) => Redraw();
    }

    public double? Value
    {
        get => (double?)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public Brush? StrokeBrush
    {
        get => (Brush?)GetValue(StrokeBrushProperty);
        set => SetValue(StrokeBrushProperty, value);
    }

    public string DisplayText
    {
        get => (string)GetValue(DisplayTextProperty);
        set => SetValue(DisplayTextProperty, value);
    }

    private static void OnVisualPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((DonutGauge)d).Redraw();

    private void Redraw()
    {
        var size = Math.Min(ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height);
        if (size <= 14) return;

        if (StrokeBrush is not null)
        {
            ArcPath.Stroke = StrokeBrush;
        }

        if (Value is not { } raw)
        {
            ArcPath.Data = Geometry.Empty;
            CenterLabel.Text = string.IsNullOrEmpty(DisplayText) ? "—" : DisplayText;
            return;
        }

        var pct = Math.Clamp(raw, 0, 100);
        CenterLabel.Text = string.IsNullOrEmpty(DisplayText) ? $"{pct:F0}%" : DisplayText;

        if (pct <= 0.1)
        {
            ArcPath.Data = Geometry.Empty;
            return;
        }

        var radius = (size - 10) / 2d;
        var center = new Point(size / 2d, size / 2d);
        var angleDeg = pct >= 99.9 ? 359.9 : pct * 3.6;
        var startAngle = -90d * Math.PI / 180d;
        var endAngle = (angleDeg - 90d) * Math.PI / 180d;

        var startPoint = new Point(center.X + radius * Math.Cos(startAngle), center.Y + radius * Math.Sin(startAngle));
        var endPoint = new Point(center.X + radius * Math.Cos(endAngle), center.Y + radius * Math.Sin(endAngle));

        var figure = new PathFigure { StartPoint = startPoint, IsClosed = false, IsFilled = false };
        figure.Segments.Add(new ArcSegment
        {
            Point = endPoint,
            Size = new Size(radius, radius),
            IsLargeArc = angleDeg > 180,
            SweepDirection = SweepDirection.Clockwise,
            IsStroked = true
        });
        var geometry = new PathGeometry([figure]);
        geometry.Freeze();
        ArcPath.Data = geometry;
    }
}
