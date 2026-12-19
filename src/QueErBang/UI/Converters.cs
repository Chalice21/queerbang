using System;
using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace QueErBang.UI
{
    public sealed class BoolToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool flag = value is bool b && b;
            if (parameter is string s && s.Equals("invert", StringComparison.OrdinalIgnoreCase)) flag = !flag;
            return flag ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value is Visibility v && v == Visibility.Visible;
        }
    }

    public sealed class InverseBoolConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => !(value is bool b && b);
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => !(value is bool b && b);
    }

    public sealed class NullToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool notNull = value != null;
            if (parameter is string s && s.Equals("invert", StringComparison.OrdinalIgnoreCase)) notNull = !notNull;
            return notNull ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }

    public sealed class CountToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            int count = 0;
            if (value is int i) count = i;
            else if (value is ICollection c) count = c.Count;
            bool zero = count == 0;
            if (parameter is string s && s.Equals("invert", StringComparison.OrdinalIgnoreCase)) zero = !zero;
            return zero ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }

    /// <summary>Converts channel tree depth into a left margin for visual indentation.</summary>
    public sealed class DepthToMarginConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            int depth = value is int i ? i : 0;
            return new Thickness(Math.Min(depth, 6) * 14.0, 0, 0, 0);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }

    /// <summary>Indents channel members beneath the channel name (channel padding + icon width).</summary>
    public sealed class MemberIndentConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            int depth = value is int i ? i : 0;
            return new Thickness(Math.Min(depth, 6) * 14.0 + 28.0, 0, 0, 0);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }

    /// <summary>Converts the chat card width into a reading-column width: full width below 880 px, capped at 880 px above.</summary>
    public sealed class ClampChatWidthConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            double width = value is double d && !double.IsNaN(d) && !double.IsInfinity(d) ? d : 0;
            double inset = 2; // card border on both sides
            if (parameter is string s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)) inset = parsed;
            return Math.Min(880, Math.Max(0, width - inset));
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }

    /// <summary>Keeps the expanded log list shallow on short windows so the chat transcript stays visible.</summary>
    public sealed class ResponsiveLogHeightConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            double h = value is double d && !double.IsNaN(d) && !double.IsInfinity(d) ? d : 760;
            return h <= 680 ? 56.0 : 122.0;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
}