using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Color = System.Windows.Media.Color;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using UserControl = System.Windows.Controls.UserControl;

namespace SleepOS.App.Controls;

public partial class LiveAreaChart : UserControl
{
    public static readonly DependencyProperty ValuesProperty =
        DependencyProperty.Register(nameof(Values), typeof(IReadOnlyList<double>), typeof(LiveAreaChart),
            new PropertyMetadata(null, OnChartChanged));

    public static readonly DependencyProperty LabelsProperty =
        DependencyProperty.Register(nameof(Labels), typeof(IReadOnlyList<string>), typeof(LiveAreaChart),
            new PropertyMetadata(null, OnChartChanged));

    public static readonly DependencyProperty MaxScaleProperty =
        DependencyProperty.Register(nameof(MaxScale), typeof(double), typeof(LiveAreaChart),
            new PropertyMetadata(100d, OnChartChanged));

    public static readonly DependencyProperty AutoScaleProperty =
        DependencyProperty.Register(nameof(AutoScale), typeof(bool), typeof(LiveAreaChart),
            new PropertyMetadata(false, OnChartChanged));

    public static readonly DependencyProperty UnitProperty =
        DependencyProperty.Register(nameof(Unit), typeof(string), typeof(LiveAreaChart),
            new PropertyMetadata("%", OnChartChanged));

    public static readonly DependencyProperty AccentColorProperty =
        DependencyProperty.Register(nameof(AccentColor), typeof(Color), typeof(LiveAreaChart),
            new PropertyMetadata(Color.FromRgb(0xA0, 0x20, 0xF0), OnChartChanged));

    private double _effectiveMax = 100d;
    private readonly List<Point> _plotPoints = [];

    public LiveAreaChart()
    {
        InitializeComponent();
        Loaded += (_, _) => Redraw();
    }

    public IReadOnlyList<double>? Values
    {
        get => (IReadOnlyList<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public IReadOnlyList<string>? Labels
    {
        get => (IReadOnlyList<string>?)GetValue(LabelsProperty);
        set => SetValue(LabelsProperty, value);
    }

    public double MaxScale
    {
        get => (double)GetValue(MaxScaleProperty);
        set => SetValue(MaxScaleProperty, value);
    }

    public bool AutoScale
    {
        get => (bool)GetValue(AutoScaleProperty);
        set => SetValue(AutoScaleProperty, value);
    }

    public string Unit
    {
        get => (string)GetValue(UnitProperty);
        set => SetValue(UnitProperty, value);
    }

    public Color AccentColor
    {
        get => (Color)GetValue(AccentColorProperty);
        set => SetValue(AccentColorProperty, value);
    }

    private static void OnChartChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((LiveAreaChart)d).Redraw();

    private void PlotCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => Redraw();

    private void Redraw()
    {
        var width = PlotCanvas.ActualWidth;
        var height = PlotCanvas.ActualHeight;
        if (width <= 10 || height <= 10) return;

        GridLine25.X1 = 0; GridLine25.X2 = width; GridLine25.Y1 = height * 0.25; GridLine25.Y2 = height * 0.25;
        GridLine50.X1 = 0; GridLine50.X2 = width; GridLine50.Y1 = height * 0.50; GridLine50.Y2 = height * 0.50;
        GridLine75.X1 = 0; GridLine75.X2 = width; GridLine75.Y1 = height * 0.75; GridLine75.Y2 = height * 0.75;

        var values = Values;
        _plotPoints.Clear();

        if (values is null || values.Count < 2)
        {
            AreaPath.Data = Geometry.Empty;
            LinePath.Points = new PointCollection();
            EmptyText.Visibility = Visibility.Visible;
            Canvas.SetLeft(EmptyText, Math.Max(12, (width - 210) / 2));
            Canvas.SetTop(EmptyText, Math.Max(12, height / 2 - 8));
            StartTimeText.Text = string.Empty;
            EndTimeText.Text = string.Empty;
            TopLabel.Text = FormatScaleLabel(AutoScale ? 1 : MaxScale);
            MidLabel.Text = FormatScaleLabel((AutoScale ? 1 : MaxScale) / 2);
            BottomLabel.Text = FormatScaleLabel(0);
            return;
        }

        EmptyText.Visibility = Visibility.Collapsed;
        var dataMax = values.Max();
        _effectiveMax = AutoScale ? Math.Max(1d, dataMax * 1.18) : Math.Max(1d, MaxScale);

        TopLabel.Text = FormatScaleLabel(_effectiveMax);
        MidLabel.Text = FormatScaleLabel(_effectiveMax / 2);
        BottomLabel.Text = FormatScaleLabel(0);

        const double padTop = 8;
        const double padBottom = 4;
        var usableHeight = Math.Max(1, height - padTop - padBottom);
        var lineCollection = new PointCollection(values.Count);

        for (var i = 0; i < values.Count; i++)
        {
            var x = width * i / (values.Count - 1);
            var clamped = Math.Clamp(values[i], 0, _effectiveMax);
            var y = padTop + usableHeight * (1d - clamped / _effectiveMax);
            var pt = new Point(x, y);
            _plotPoints.Add(pt);
            lineCollection.Add(pt);
        }

        var accent = AccentColor;
        var lineBrush = new SolidColorBrush(accent);
        lineBrush.Freeze();
        LinePath.Stroke = lineBrush;
        LinePath.Points = lineCollection;

        var figure = new PathFigure { StartPoint = new Point(0, height), IsClosed = true, IsFilled = true };
        foreach (var pt in _plotPoints)
        {
            figure.Segments.Add(new LineSegment(pt, true));
        }

        figure.Segments.Add(new LineSegment(new Point(width, height), true));
        var areaGeo = new PathGeometry([figure]);
        areaGeo.Freeze();

        var fillBrush = new LinearGradientBrush(
            Color.FromArgb(0x5A, accent.R, accent.G, accent.B),
            Color.FromArgb(0x04, accent.R, accent.G, accent.B),
            new Point(0, 0),
            new Point(0, 1));
        fillBrush.Freeze();

        AreaPath.Fill = fillBrush;
        AreaPath.Data = areaGeo;

        var labels = Labels;
        if (labels is not null && labels.Count > 0)
        {
            StartTimeText.Text = labels[0];
            EndTimeText.Text = labels[^1];
        }
        else
        {
            StartTimeText.Text = $"{values.Count} samples";
            EndTimeText.Text = "Now";
        }
    }

    private string FormatScaleLabel(double value) => Unit switch
    {
        "%" => $"{value:F0}%",
        "Mbps" => value >= 10 ? $"{value:F0}" : $"{value:F1}",
        _ => $"{value:F0}{Unit}"
    };

    private void RootGrid_MouseMove(object sender, MouseEventArgs e)
    {
        var values = Values;
        if (values is null || values.Count < 2 || _plotPoints.Count < 2)
        {
            return;
        }

        var pos = e.GetPosition(PlotCanvas);
        if (pos.X < 0 || pos.X > PlotCanvas.ActualWidth || pos.Y < 0 || pos.Y > PlotCanvas.ActualHeight)
        {
            HideHover();
            return;
        }

        var ratio = Math.Clamp(pos.X / Math.Max(1, PlotCanvas.ActualWidth), 0, 1);
        var idx = (int)Math.Round(ratio * (values.Count - 1));
        idx = Math.Clamp(idx, 0, values.Count - 1);
        var pt = _plotPoints[idx];

        var dotBrush = new SolidColorBrush(AccentColor);
        dotBrush.Freeze();
        HoverDot.Fill = dotBrush;
        HoverDot.Visibility = Visibility.Visible;
        HoverLine.Visibility = Visibility.Visible;
        HoverTooltip.Visibility = Visibility.Visible;

        HoverLine.X1 = pt.X; HoverLine.X2 = pt.X;
        HoverLine.Y1 = 0; HoverLine.Y2 = PlotCanvas.ActualHeight;
        Canvas.SetLeft(HoverDot, pt.X - 4);
        Canvas.SetTop(HoverDot, pt.Y - 4);

        var label = Labels is not null && idx < Labels.Count ? $"{Labels[idx]}  •  " : string.Empty;
        HoverTooltipText.Text = $"{label}{values[idx]:F1} {Unit}";

        var left = pt.X + 10;
        if (left + 140 > PlotCanvas.ActualWidth) left = Math.Max(6, pt.X - 132);
        var top = Math.Max(6, Math.Min(PlotCanvas.ActualHeight - 30, pt.Y - 26));
        HoverTooltip.Margin = new Thickness(left, top, 0, 0);
    }

    private void RootGrid_MouseLeave(object sender, MouseEventArgs e) => HideHover();

    private void HideHover()
    {
        HoverLine.Visibility = Visibility.Collapsed;
        HoverDot.Visibility = Visibility.Collapsed;
        HoverTooltip.Visibility = Visibility.Collapsed;
    }
}
