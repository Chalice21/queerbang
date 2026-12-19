using System;
using System.Windows;
using System.Windows.Media;

namespace QueErBang.UI
{
    /// <summary>
    /// Lightweight segmented level meter drawn directly with DrawingContext.
    /// Shows the current input level, a short peak-hold marker and (in voice-activation mode)
    /// the VAD threshold tick. Strictly monochrome; brushes fall back to built-in grays.
    /// </summary>
    public sealed class LevelMeter : FrameworkElement
    {
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
            nameof(Value), typeof(double), typeof(LevelMeter),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty PeakProperty = DependencyProperty.Register(
            nameof(Peak), typeof(double), typeof(LevelMeter),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>-1 hides the threshold tick (push-to-talk mode); otherwise 0–100.</summary>
        public static readonly DependencyProperty ThresholdProperty = DependencyProperty.Register(
            nameof(Threshold), typeof(double), typeof(LevelMeter),
            new FrameworkPropertyMetadata(-1.0, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(
            nameof(IsActive), typeof(bool), typeof(LevelMeter),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

        public double Value
        {
            get => (double)GetValue(ValueProperty);
            set => SetValue(ValueProperty, value);
        }

        public double Peak
        {
            get => (double)GetValue(PeakProperty);
            set => SetValue(PeakProperty, value);
        }

        public double Threshold
        {
            get => (double)GetValue(ThresholdProperty);
            set => SetValue(ThresholdProperty, value);
        }

        public bool IsActive
        {
            get => (bool)GetValue(IsActiveProperty);
            set => SetValue(IsActiveProperty, value);
        }

        private Brush idleBrush;
        private Brush lowBrush;
        private Brush midBrush;
        private Brush highBrush;
        private Brush activeLowBrush;
        private Brush activeMidBrush;
        private Brush peakBrush;
        private Brush thresholdBrush;

        private void EnsureBrushes()
        {
            idleBrush ??= FindBrush("MeterSegIdle", Color.FromRgb(0x2B, 0x2B, 0x33));
            lowBrush ??= FindBrush("MeterSegLow", Color.FromRgb(0x9C, 0x9C, 0xA5));
            midBrush ??= FindBrush("MeterSegMid", Color.FromRgb(0xD3, 0xD3, 0xDA));
            highBrush ??= FindBrush("MeterSegHigh", Colors.White);
            activeLowBrush ??= FindBrush("MeterSegActiveLow", Color.FromRgb(0xC8, 0xC8, 0xCF));
            activeMidBrush ??= FindBrush("MeterSegActiveMid", Color.FromRgb(0xED, 0xED, 0xF1));
            peakBrush ??= FindBrush("MeterPeak", Colors.White);
            thresholdBrush ??= FindBrush("MeterThreshold", Color.FromRgb(0xE8, 0xE8, 0xED));
        }

        private Brush FindBrush(string key, Color fallback)
        {
            var found = TryFindResource(key) as Brush;
            if (found != null) return found;
            var solid = new SolidColorBrush(fallback);
            solid.Freeze();
            return solid;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double width = ActualWidth;
            double height = ActualHeight;
            if (width <= 1 || height <= 1) return;
            EnsureBrushes();

            // ~7 DIP per segment with a 2 DIP gap; keep the count bounded for very wide windows.
            const double gap = 2.0;
            int segments = (int)Math.Round((width + gap) / 7.0);
            if (segments < 12) segments = 12;
            if (segments > 56) segments = 56;
            double segWidth = Math.Max(1.5, (width - gap * (segments - 1)) / segments);
            double radius = Math.Min(1.5, segWidth / 2.0);

            double value = ClampPercent(Value);
            double litCount = value / 100.0 * segments;
            bool active = IsActive;

            for (int i = 0; i < segments; i++)
            {
                double x = i * (segWidth + gap);
                double ratio = (i + 0.5) / segments;
                Brush brush;
                if (i + 0.5 <= litCount)
                {
                    brush = ratio >= 0.86 ? highBrush
                          : ratio >= 0.68 ? (active ? activeMidBrush : midBrush)
                          : (active ? activeLowBrush : lowBrush);
                }
                else
                {
                    brush = idleBrush;
                }
                dc.DrawRoundedRectangle(brush, null, new Rect(x, 0, segWidth, height), radius, radius);
            }

            // Peak-hold marker: a crisp 2 DIP bright bar at the last observed maximum.
            double peak = ClampPercent(Peak);
            if (peak > 0.5)
            {
                double px = Math.Max(0, Math.Min(width - 2, peak / 100.0 * width - 1));
                dc.DrawRoundedRectangle(peakBrush, null, new Rect(px, 0, 2, height), 1, 1);
            }

            // VAD threshold tick (only visible in voice-activation mode where Threshold >= 0).
            double threshold = Threshold;
            if (threshold >= 0 && threshold <= 100)
            {
                double tx = Math.Max(0, Math.Min(width - 2, threshold / 100.0 * width - 1));
                dc.DrawRoundedRectangle(thresholdBrush, null, new Rect(tx, 0, 2, height), 1, 1);
            }
        }

        private static double ClampPercent(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return 0;
            return Math.Max(0, Math.Min(100, v));
        }
    }
}