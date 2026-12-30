using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace StatusBar
{
    // A circle that fills clockwise from the top.
    class Ring : FrameworkElement
    {
        public static readonly DependencyProperty TrackProperty = DependencyProperty.Register("Track", typeof(Brush), typeof(Ring), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        readonly double thickness;
        double value;
        Color color;

        public Ring(double size, double line)
        {
            Width = Height = size;
            thickness = line;
            SetResourceReference(TrackProperty, "RingTrack");
        }

        public void Set(double newValue, Color newColor)
        {
            newValue = Math.Max(0, Math.Min(1, newValue));
            if (Math.Abs(newValue - value) < 0.0005 && newColor == color) return;
            value = newValue;
            color = newColor;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext g)
        {
            double r = (Width - thickness) / 2, c = Width / 2;
            var center = new Point(c, c);
            g.DrawEllipse(null, new Pen((Brush)GetValue(TrackProperty), thickness), center, r, r);
            if (value <= 0) return;
            var pen = new Pen(new SolidColorBrush(color), thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            if (value >= 0.999) { g.DrawEllipse(null, pen, center, r, r); return; }
            double a = value * 2 * Math.PI;
            var figure = new PathFigure { StartPoint = new Point(c, c - r) };
            figure.Segments.Add(new ArcSegment(new Point(c + r * Math.Sin(a), c - r * Math.Cos(a)), new Size(r, r), 0, value > 0.5, SweepDirection.Clockwise, true));
            g.DrawGeometry(null, pen, new PathGeometry(new[] { figure }));
        }
    }

    // A circle divided into equal parts, clockwise from the top. A part without a colour is grey.
    class PartRing : FrameworkElement
    {
        readonly double thickness;
        Color?[] parts = new Color?[0];

        public PartRing(double size, double line)
        {
            Width = Height = size;
            thickness = line;
            SetResourceReference(TrackProperty, "RingTrack");
        }

        public static readonly DependencyProperty TrackProperty = Ring.TrackProperty.AddOwner(typeof(PartRing), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public void Set(Color?[] colors)
        {
            if (parts.SequenceEqual(colors)) return;
            parts = colors;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext g)
        {
            double r = (Width - thickness) / 2, c = Width / 2;
            var track = (Brush)GetValue(TrackProperty);
            if (parts.Length < 2)
            {
                g.DrawEllipse(null, new Pen(parts.Length == 1 && parts[0] != null ? new SolidColorBrush(parts[0].Value) : track, thickness), new Point(c, c), r, r);
                return;
            }
            double step = 2 * Math.PI / parts.Length, gap = Math.Min(2 / r, step * 0.35);
            for (int i = 0; i < parts.Length; i++)
            {
                double a = i * step + gap / 2, b = (i + 1) * step - gap / 2;
                var figure = new PathFigure { StartPoint = new Point(c + r * Math.Sin(a), c - r * Math.Cos(a)) };
                figure.Segments.Add(new ArcSegment(new Point(c + r * Math.Sin(b), c - r * Math.Cos(b)), new Size(r, r), 0, false, SweepDirection.Clockwise, true));
                g.DrawGeometry(null, new Pen(parts[i] == null ? track : new SolidColorBrush(parts[i].Value), thickness), new PathGeometry(new[] { figure }));
            }
        }
    }
}
