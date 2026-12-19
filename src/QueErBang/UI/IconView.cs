using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace QueErBang.UI
{
    /// <summary>
    /// Minimal vector icon control: all icons share one 24x24 grid, rounded line caps and a single
    /// stroke color so the whole UI keeps a consistent monochrome line-icon language.
    /// </summary>
    public sealed class IconView : FrameworkElement
    {
        public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
            nameof(Kind), typeof(string), typeof(IconView),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
            nameof(Stroke), typeof(Brush), typeof(IconView),
            new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(
            nameof(Thickness), typeof(double), typeof(IconView),
            new FrameworkPropertyMetadata(1.7, FrameworkPropertyMetadataOptions.AffectsRender));

        public string Kind
        {
            get => (string)GetValue(KindProperty);
            set => SetValue(KindProperty, value);
        }

        public Brush Stroke
        {
            get => (Brush)GetValue(StrokeProperty);
            set => SetValue(StrokeProperty, value);
        }

        public double Thickness
        {
            get => (double)GetValue(ThicknessProperty);
            set => SetValue(ThicknessProperty, value);
        }

        private static readonly Dictionary<string, Geometry> Cache = new Dictionary<string, Geometry>(StringComparer.OrdinalIgnoreCase);

        // All paths live in a 24x24 coordinate space.
        private static readonly Dictionary<string, string> Paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "mic", "M12 3.5 a3 3 0 0 1 3 3 V11 a3 3 0 0 1 -6 0 V6.5 a3 3 0 0 1 3 -3 Z M5.5 11 a6.5 6.5 0 0 0 13 0 M12 17.5 V21 M8.5 21 H15.5" },
            { "mic-off", "M9 9 V6.5 a3 3 0 0 1 5.7 -1.3 M15 11.8 V11 M5.5 11 a6.5 6.5 0 0 0 11.3 4.4 M12 17.5 V21 M8.5 21 H15.5 M3.5 3.5 L20.5 20.5" },
            { "speaker", "M4 9.5 H7.5 L12.5 5.5 V18.5 L7.5 14.5 H4 Z M16 9 a4 4 0 0 1 0 6 M18.5 6.5 a7.5 7.5 0 0 1 0 11" },
            { "speaker-off", "M4 9.5 H7.5 L12.5 5.5 V18.5 L7.5 14.5 H4 Z M16 9.5 L21 14.5 M21 9.5 L16 14.5" },
            { "users", "M9 11 a3.5 3.5 0 1 0 0 -7 a3.5 3.5 0 0 0 0 7 Z M2.5 20 a6.5 6.5 0 0 1 13 0 M16.5 4.6 a3.5 3.5 0 0 1 0 6.8 M18 13.5 a6 6 0 0 1 3.5 6.5" },
            { "user", "M12 12 a4 4 0 1 0 0 -8 a4 4 0 0 0 0 8 Z M4.5 20.5 a7.5 7.5 0 0 1 15 0" },
            { "server", "M4 5 H20 V9 H4 Z M4 15 H20 V19 H4 Z M7 7 H7.01 M7 17 H7.01 M10.5 7 H15 M10.5 17 H15" },
            { "settings", "M12 15 a3 3 0 1 0 0 -6 a3 3 0 0 0 0 6 Z M12 2.5 V5 M12 19 V21.5 M2.5 12 H5 M19 12 H21.5 M5.3 5.3 L7 7 M17 17 L18.7 18.7 M18.7 5.3 L17 7 M7 17 L5.3 18.7" },
            { "power", "M12 3 V11 M6.5 6.5 a8 8 0 1 0 11 0" },
            { "plus", "M12 5 V19 M5 12 H19" },
            { "edit", "M4 20 H8 L19 9 L15 5 L4 16 Z M13.5 6.5 L17.5 10.5" },
            { "trash", "M4 7 H20 M9 7 V4.5 H15 V7 M6.5 7 L7.5 20 H16.5 L17.5 7 M10 11 V16 M14 11 V16" },
            { "lock", "M7 11 V8 a5 5 0 0 1 10 0 V11 M5.5 11 H18.5 V20 H5.5 Z M12 14.5 V16.5" },
            { "refresh", "M20 12 a8 8 0 1 1 -2.5 -5.8 M20 4 V8.5 H15.5" },
            { "copy", "M9 9 H19 V20 H9 Z M5 15 V4 H15" },
            { "chevron-down", "M6 9 L12 15 L18 9" },
            { "chevron-right", "M9 6 L15 12 L9 18" },
            { "close", "M6 6 L18 18 M18 6 L6 18" },
            { "check", "M5 12.5 L10 17.5 L19 7" },
            { "hash", "M9 4 L7.5 20 M16.5 4 L15 20 M4.5 9 H20 M3.5 15 H19" },
            { "terminal", "M5 7 L9 11 L5 15 M12 16 H19" },
            { "info", "M12 21 a9 9 0 1 0 0 -18 a9 9 0 0 0 0 18 Z M12 11 V16 M12 7.5 H12.01" },
            { "arrow-right", "M5 12 H19 M13 6 L19 12 L13 18" },
            { "arrow-left", "M19 12 H5 M11 6 L5 12 L11 18" },
            { "keyboard", "M3.5 6.5 H20.5 V17.5 H3.5 Z M7 10 H7.01 M10 10 H10.01 M13 10 H13.01 M16 10 H16.01 M7 14 H15" },
            { "wave", "M4 10 V14 M8 7 V17 M12 4 V20 M16 8 V16 M20 10 V14" },
            { "dot", "M12 12 H12.01" },
            { "minus", "M5 12 H19" },
            { "chat", "M4.5 5.5 H19.5 V16 H11.5 L7.5 19.8 V16 H4.5 Z M8 9.3 H16 M8 12.3 H13.5" },
            { "send", "M4.5 11.8 L20 4.5 L13.6 20 L11 13.2 Z M11 13.2 L20 4.5" },
            { "panel-left", "M4 5 H20 V19 H4 Z M9 5 V19" },
            { "panel-right", "M4 5 H20 V19 H4 Z M15 5 V19" },
            { "chevron-up", "M6 15 L12 9 L18 15" },
            { "pulse", "M3 12 H7 L10 6 L14 18 L17 12 H21" },
            { "alert", "M12 4 L21 19.5 H3 Z M12 10 V14.5 M12 17 H12.01" }
        };

        private static Geometry GetGeometry(string kind)
        {
            if (string.IsNullOrEmpty(kind)) return null;
            Geometry geometry;
            if (Cache.TryGetValue(kind, out geometry)) return geometry;
            string data;
            if (!Paths.TryGetValue(kind, out data)) return null;
            try
            {
                geometry = Geometry.Parse(data);
                geometry.Freeze();
            }
            catch
            {
                geometry = null;
            }
            Cache[kind] = geometry;
            return geometry;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double w = double.IsNaN(Width) ? 18 : Width;
            double h = double.IsNaN(Height) ? 18 : Height;
            return new Size(w, h);
        }

        protected override void OnRender(DrawingContext dc)
        {
            var geometry = GetGeometry(Kind);
            if (geometry == null) return;
            double w = ActualWidth, h = ActualHeight;
            double size = Math.Min(w, h);
            if (size <= 0) return;

            double scale = size / 24.0;
            double ox = (w - size) / 2.0, oy = (h - size) / 2.0;
            var pen = new Pen(Stroke ?? Brushes.Black, Thickness / scale)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            pen.Freeze();

            dc.PushTransform(new TranslateTransform(ox, oy));
            dc.PushTransform(new ScaleTransform(scale, scale));
            dc.DrawGeometry(null, pen, geometry);
            dc.Pop();
            dc.Pop();
        }
    }
}