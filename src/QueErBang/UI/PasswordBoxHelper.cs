using System.Windows;
using System.Windows.Controls;

namespace QueErBang.UI
{
    /// <summary>Attached property that lets a PasswordBox participate in MVVM binding.</summary>
    public static class PasswordBoxHelper
    {
        public static readonly DependencyProperty BoundPasswordProperty = DependencyProperty.RegisterAttached(
            "BoundPassword", typeof(string), typeof(PasswordBoxHelper),
            new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnBoundPasswordChanged));

        public static readonly DependencyProperty BindPasswordProperty = DependencyProperty.RegisterAttached(
            "BindPassword", typeof(bool), typeof(PasswordBoxHelper),
            new PropertyMetadata(false, OnBindPasswordChanged));

        private static readonly DependencyProperty IsUpdatingProperty = DependencyProperty.RegisterAttached(
            "IsUpdating", typeof(bool), typeof(PasswordBoxHelper), new PropertyMetadata(false));

        public static string GetBoundPassword(DependencyObject obj) => (string)obj.GetValue(BoundPasswordProperty);
        public static void SetBoundPassword(DependencyObject obj, string value) => obj.SetValue(BoundPasswordProperty, value);
        public static bool GetBindPassword(DependencyObject obj) => (bool)obj.GetValue(BindPasswordProperty);
        public static void SetBindPassword(DependencyObject obj, bool value) => obj.SetValue(BindPasswordProperty, value);
        private static bool GetIsUpdating(DependencyObject obj) => (bool)obj.GetValue(IsUpdatingProperty);
        private static void SetIsUpdating(DependencyObject obj, bool value) => obj.SetValue(IsUpdatingProperty, value);

        private static void OnBindPasswordChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var box = d as PasswordBox;
            if (box == null) return;
            if ((bool)e.OldValue) box.PasswordChanged -= OnPasswordChanged;
            if ((bool)e.NewValue)
            {
                box.PasswordChanged += OnPasswordChanged;
                var initial = GetBoundPassword(box) ?? string.Empty;
                if (box.Password != initial)
                {
                    SetIsUpdating(box, true);
                    box.Password = initial;
                    SetIsUpdating(box, false);
                }
            }
        }

        private static void OnBoundPasswordChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var box = d as PasswordBox;
            if (box == null || !GetBindPassword(box)) return;
            var newValue = (string)e.NewValue ?? string.Empty;
            if (box.Password == newValue) return;
            SetIsUpdating(box, true);
            box.Password = newValue;
            SetIsUpdating(box, false);
        }

        private static void OnPasswordChanged(object sender, RoutedEventArgs e)
        {
            var box = (PasswordBox)sender;
            if (GetIsUpdating(box)) return;
            SetBoundPassword(box, box.Password);
        }
    }
}