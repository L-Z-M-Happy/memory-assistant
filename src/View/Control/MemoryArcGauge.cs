using System;
using System.Windows;
using System.Windows.Media;

namespace WinMemoryCleaner
{
    /// <summary>
    /// Lightweight open-arc gauge used by the compact memory summary.
    /// </summary>
    public sealed class MemoryArcGauge : FrameworkElement
    {
        /// <summary>Identifies the <see cref="Value"/> dependency property.</summary>
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
            "Value", typeof(double), typeof(MemoryArcGauge),
            new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>Identifies the <see cref="TrackBrush"/> dependency property.</summary>
        public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
            "TrackBrush", typeof(Brush), typeof(MemoryArcGauge),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>Identifies the <see cref="IndicatorBrush"/> dependency property.</summary>
        public static readonly DependencyProperty IndicatorBrushProperty = DependencyProperty.Register(
            "IndicatorBrush", typeof(Brush), typeof(MemoryArcGauge),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>Identifies the <see cref="StrokeThickness"/> dependency property.</summary>
        public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(
            "StrokeThickness", typeof(double), typeof(MemoryArcGauge),
            new FrameworkPropertyMetadata(6d, FrameworkPropertyMetadataOptions.AffectsRender));

        private const double StartAngle = 150d;
        private const double SweepAngle = 240d;

        /// <summary>Gets or sets the filled percentage, from 0 through 100.</summary>
        public double Value
        {
            get { return (double)GetValue(ValueProperty); }
            set { SetValue(ValueProperty, value); }
        }

        /// <summary>Gets or sets the unfilled arc brush.</summary>
        public Brush TrackBrush
        {
            get { return (Brush)GetValue(TrackBrushProperty); }
            set { SetValue(TrackBrushProperty, value); }
        }

        /// <summary>Gets or sets the filled arc brush.</summary>
        public Brush IndicatorBrush
        {
            get { return (Brush)GetValue(IndicatorBrushProperty); }
            set { SetValue(IndicatorBrushProperty, value); }
        }

        /// <summary>Gets or sets the arc stroke thickness, in device-independent pixels.</summary>
        public double StrokeThickness
        {
            get { return (double)GetValue(StrokeThicknessProperty); }
            set { SetValue(StrokeThicknessProperty, value); }
        }

        /// <summary>Draws the unfilled and filled arc segments.</summary>
        /// <param name="drawingContext">Drawing context supplied by WPF.</param>
        protected override void OnRender(DrawingContext drawingContext)
        {
            base.OnRender(drawingContext);
            var requestedThickness = double.IsNaN(StrokeThickness) || double.IsInfinity(StrokeThickness) ? 6d : StrokeThickness;
            var thickness = Math.Max(1d, requestedThickness);
            // The widest pass is the indicator glow (thickness + 5); radius must reserve that paint.
            var outerThickness = thickness + 5d;
            var availableWidth = Math.Max(0d, ActualWidth - outerThickness);
            var availableHeight = Math.Max(0d, ActualHeight - outerThickness);
            // The arc spans 240 degrees and uses 1.5 radii vertically; reserve room for rounded caps.
            var radius = Math.Min(availableWidth / 2d, availableHeight / 1.52d);
            if (radius <= 1d)
                return;

            var center = new Point(ActualWidth / 2d, outerThickness / 2d + radius);
            var track = TrackBrush ?? Brushes.Gray;
            var indicator = IndicatorBrush ?? Brushes.DodgerBlue;

            DrawArc(drawingContext, center, radius, thickness + 4d, StartAngle, StartAngle + SweepAngle, WithAlpha(track, 34));
            DrawArc(drawingContext, center, radius, thickness, StartAngle, StartAngle + SweepAngle, track);

            var value = Math.Max(0d, Math.Min(100d, double.IsNaN(Value) ? 0d : Value));
            if (value > 0d)
            {
                var end = StartAngle + SweepAngle * value / 100d;
                DrawArc(drawingContext, center, radius, thickness + 5d, StartAngle, end, WithAlpha(indicator, 48));
                DrawArc(drawingContext, center, radius, thickness, StartAngle, end, indicator);
            }
        }

        private static Brush WithAlpha(Brush brush, byte alpha)
        {
            var solid = brush as SolidColorBrush;
            if (solid == null)
                return brush;
            var color = solid.Color;
            var result = new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
            result.Freeze();
            return result;
        }

        private static void DrawArc(DrawingContext drawingContext, Point center, double radius, double thickness, double startAngle, double endAngle, Brush brush)
        {
            var geometry = CreateArc(center, radius, startAngle, endAngle);
            var pen = new Pen(brush, thickness)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            pen.Freeze();
            drawingContext.DrawGeometry(null, pen, geometry);
        }

        private static Geometry CreateArc(Point center, double radius, double startAngle, double endAngle)
        {
            var startRadians = startAngle * Math.PI / 180d;
            var endRadians = endAngle * Math.PI / 180d;
            var start = new Point(center.X + radius * Math.Cos(startRadians), center.Y + radius * Math.Sin(startRadians));
            var end = new Point(center.X + radius * Math.Cos(endRadians), center.Y + radius * Math.Sin(endRadians));
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                context.BeginFigure(start, false, false);
                context.ArcTo(end, new Size(radius, radius), 0d, Math.Abs(endAngle - startAngle) > 180d, SweepDirection.Clockwise, true, true);
            }
            geometry.Freeze();
            return geometry;
        }
    }
}
