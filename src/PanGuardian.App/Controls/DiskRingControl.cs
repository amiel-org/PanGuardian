using System.Windows;
using System.Windows.Media;

namespace PanGuardian.App.Controls;

public sealed class DiskRingControl : FrameworkElement
{
    public static readonly DependencyProperty PercentageProperty = DependencyProperty.Register(
        nameof(Percentage), typeof(double), typeof(DiskRingControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AccentBrushProperty = DependencyProperty.Register(
        nameof(AccentBrush), typeof(Brush), typeof(DiskRingControl),
        new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(37, 99, 235)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
        nameof(TrackBrush), typeof(Brush), typeof(DiskRingControl),
        new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(226, 232, 240)), FrameworkPropertyMetadataOptions.AffectsRender));

    public double Percentage
    {
        get => (double)GetValue(PercentageProperty);
        set => SetValue(PercentageProperty, value);
    }

    public Brush AccentBrush
    {
        get => (Brush)GetValue(AccentBrushProperty);
        set => SetValue(AccentBrushProperty, value);
    }

    public Brush TrackBrush
    {
        get => (Brush)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 16) return;

        const double thickness = 14.0;
        var radius = (size - thickness) / 2.0;
        var center = new Point(ActualWidth / 2.0, ActualHeight / 2.0);

        var trackPen = new Pen(TrackBrush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawEllipse(null, trackPen, center, radius, radius);

        var pct = Math.Clamp(Percentage, 0, 100);
        if (pct <= 0.1) return;

        var brush = pct >= 88
            ? new SolidColorBrush(Color.FromRgb(220, 38, 38))
            : pct >= 75
                ? new SolidColorBrush(Color.FromRgb(217, 119, 6))
                : AccentBrush;

        var accentPen = new Pen(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (pct >= 99.9)
        {
            dc.DrawEllipse(null, accentPen, center, radius, radius);
            return;
        }

        var angleRad = (pct / 100.0) * 2.0 * Math.PI;
        var startPt = new Point(center.X, center.Y - radius);
        var endPt = new Point(
            center.X + radius * Math.Sin(angleRad),
            center.Y - radius * Math.Cos(angleRad));

        var figure = new PathFigure { StartPoint = startPt, IsClosed = false };
        figure.Segments.Add(new ArcSegment
        {
            Point = endPt,
            Size = new Size(radius, radius),
            IsLargeArc = pct > 50,
            SweepDirection = SweepDirection.Clockwise
        });

        var geo = new PathGeometry();
        geo.Figures.Add(figure);
        dc.DrawGeometry(null, accentPen, geo);
    }
}
