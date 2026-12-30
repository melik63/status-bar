using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace StatusBar
{
    // Colour weather icons drawn on a 32x32 canvas.
    static class WeatherIcon
    {
        static readonly Dictionary<string, ImageSource> Cache = new Dictionary<string, ImageSource>();
        static readonly Brush Sun = Gradient("#FFD75E", "#FF9F1C"), Moon = Gradient("#FFF3C4", "#F2CE6B"), LightCloud = Gradient("#FFFFFF", "#BFD0E4"), DarkCloud = Gradient("#AEBBCB", "#76869B");
        static readonly Brush Water = Solid("#3FA9F5"), Ice = Solid("#A9DBFF"), Bolt = Gradient("#FFE36B", "#FFB300"), Mist = Solid("#A9B8C9");

        static Brush Solid(string color)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            return brush;
        }

        static Brush Gradient(string from, string to)
        {
            var brush = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(from), (Color)ColorConverter.ConvertFromString(to), 60);
            brush.Freeze();
            return brush;
        }

        public static ImageSource Get(int code, bool day)
        {
            var sky = WeatherText.Sky(code);
            string key = sky + (day ? "d" : "n");
            ImageSource image;
            if (Cache.TryGetValue(key, out image)) return image;
            var group = new DrawingGroup();
            using (var g = group.Open())
            {
                g.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 32, 32));
                Draw(g, sky, day);
            }
            image = new DrawingImage(group);
            image.Freeze();
            return Cache[key] = image;
        }

        static void Draw(DrawingContext g, Sky sky, bool day)
        {
            switch (sky)
            {
                case Sky.Clear: Star(g, day, 16, 16, 1); return;
                case Sky.PartlyCloudy: Star(g, day, 20.5, 11.5, 0.72); Cloud(g, LightCloud, 1, 3); return;
                case Sky.Cloudy: Cloud(g, DarkCloud, 5, -4); Cloud(g, LightCloud, -1, 2); return;
                case Sky.Fog:
                    Cloud(g, LightCloud, 0, -5);
                    Line(g, Mist, 2.4, 6, 23, 26, 23);
                    Line(g, Mist, 2.4, 9, 27.5, 23, 27.5);
                    return;
                case Sky.Drizzle: Star(g, day, 21, 9.5, 0.6); Cloud(g, LightCloud, 0, -3); Drops(g, 4, 11, 19); return;
                case Sky.Rain: Cloud(g, DarkCloud, 0, -5); Drops(g, 5.5, 9, 15.5, 22); return;
                case Sky.HeavyRain: Cloud(g, DarkCloud, 0, -5); Drops(g, 7.5, 7, 12, 17, 22, 27); return;
                case Sky.Sleet: Cloud(g, DarkCloud, 0, -5); Drops(g, 5.5, 9.5, 23); Flake(g, 16, 26, 3.4); return;
                case Sky.Snow: Cloud(g, LightCloud, 0, -5); Flake(g, 10.5, 25.5, 3.6); Flake(g, 21, 27, 3.6); return;
                case Sky.HeavySnow: Cloud(g, DarkCloud, 0, -6); Flake(g, 7, 24, 3.4); Flake(g, 16, 27.5, 3.4); Flake(g, 25, 24, 3.4); return;
                case Sky.Thunder:
                    Cloud(g, DarkCloud, 0, -5);
                    g.DrawGeometry(Bolt, null, Geometry.Parse("M17,17 L10.5,25 L15,25 L13,31.5 L21.5,22.5 L16.5,22.5 L19.5,17 Z"));
                    Drops(g, 4.5, 8, 26);
                    return;
            }
        }

        static void Star(DrawingContext g, bool day, double x, double y, double size)
        {
            if (!day)
            {
                g.PushTransform(new TranslateTransform(x - 16 * size, y - 16 * size));
                g.PushTransform(new ScaleTransform(size, size));
                g.DrawGeometry(Moon, null, Geometry.Parse("M20.5,4.5 A12,12 0 1 0 28,20.5 A10.5,10.5 0 0 1 20.5,4.5 Z"));
                g.Pop();
                g.Pop();
                return;
            }
            g.DrawEllipse(Sun, null, new Point(x, y), 7 * size, 7 * size);
            for (int i = 0; i < 8; i++)
            {
                double a = i * Math.PI / 4, c = Math.Cos(a), s = Math.Sin(a);
                Line(g, Sun, 2.4 * size, x + c * 10.5 * size, y + s * 10.5 * size, x + c * 14 * size, y + s * 14 * size);
            }
        }

        static void Cloud(DrawingContext g, Brush brush, double dx, double dy)
        {
            g.PushTransform(new TranslateTransform(dx, dy));
            g.DrawGeometry(brush, null, Geometry.Parse("M8.5,25 A6,6 0 0 1 8,13.05 A8,8 0 0 1 23,11.6 A6.8,6.8 0 0 1 23.5,25 Z"));
            g.Pop();
        }

        static void Drops(DrawingContext g, double length, params double[] xs)
        {
            for (int i = 0; i < xs.Length; i++)
            {
                double y = 23 + (i % 2) * 1.5;
                Line(g, Water, 2.2, xs[i], y, xs[i] - length * 0.35, y + length);
            }
        }

        static void Flake(DrawingContext g, double x, double y, double r)
        {
            for (int i = 0; i < 3; i++)
            {
                double a = Math.PI / 6 + i * Math.PI / 3, c = Math.Cos(a) * r, s = Math.Sin(a) * r;
                Line(g, Ice, 1.5, x - c, y - s, x + c, y + s);
            }
        }

        static void Line(DrawingContext g, Brush brush, double width, double x1, double y1, double x2, double y2)
        {
            g.DrawLine(new Pen(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, new Point(x1, y1), new Point(x2, y2));
        }
    }
}
