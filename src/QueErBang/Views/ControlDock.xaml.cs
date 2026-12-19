using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using QueErBang.Business;
using QueErBang.UI;

namespace QueErBang.Views
{
    public partial class ControlDock : UserControl
    {
        private Window hostWindow;

        public ControlDock()
        {
            InitializeComponent();
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        private MainViewModel Vm => DataContext as MainViewModel;

        // The two dock sheets use StaysOpen=True so they never fight WPF's light-dismiss ordering.
        // Outside clicks are handled here from the host Window's tunnelling preview: a click in the
        // popup itself (separate HWND) never reaches this handler, while every click on the main
        // window closes the open sheet. Clicking the same anchor also suppresses its Click so the
        // sheet stays closed; clicking the other anchor falls through and switches in one click.
        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            hostWindow = Window.GetWindow(this);
            if (hostWindow == null) return;
            hostWindow.PreviewMouseDown += HostWindow_PreviewMouseDown;
            hostWindow.Deactivated += HostWindow_Deactivated;
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            if (hostWindow == null) return;
            hostWindow.PreviewMouseDown -= HostWindow_PreviewMouseDown;
            hostWindow.Deactivated -= HostWindow_Deactivated;
            hostWindow = null;
        }

        private void HostWindow_Deactivated(object sender, EventArgs e) => CloseSheets();

        private void HostWindow_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            var vm = Vm;
            if (vm == null || (!vm.IsMicPopupOpen && !vm.IsVolumePopupOpen)) return;
            var source = e.OriginalSource as DependencyObject;
            // Tunnelling events from the popup content still travel through the host window, so
            // ignore clicks that originate inside either sheet (sliders, checkboxes, links).
            if (IsInside(source, MicPopup.Child) || IsInside(source, VolumePopup.Child)) return;
            bool onMicAnchor = IsInside(source, MicToggle) || IsInside(source, LevelButton);
            bool onVolumeAnchor = IsInside(source, VolumeToggle);
            if (vm.IsMicPopupOpen)
            {
                vm.IsMicPopupOpen = false;
                if (onMicAnchor && e.ChangedButton == MouseButton.Left) e.Handled = true;
            }
            if (vm.IsVolumePopupOpen)
            {
                vm.IsVolumePopupOpen = false;
                if (onVolumeAnchor && e.ChangedButton == MouseButton.Left) e.Handled = true;
            }
        }

        private void CloseSheets()
        {
            var vm = Vm;
            if (vm == null) return;
            vm.IsMicPopupOpen = false;
            vm.IsVolumePopupOpen = false;
        }

        private void PopupCard_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            CloseSheets();
            e.Handled = true;
        }

        private static bool IsInside(DependencyObject source, DependencyObject ancestor)
        {
            while (source != null)
            {
                if (ReferenceEquals(source, ancestor)) return true;
                if (source is Visual || source is Visual3D)
                    source = VisualTreeHelper.GetParent(source);
                else
                    source = LogicalTreeHelper.GetParent(source);
            }
            return false;
        }

        private void MicToggle_Click(object sender, RoutedEventArgs e)
        {
            var vm = Vm;
            if (vm == null) return;
            vm.IsMicPopupOpen = !vm.IsMicPopupOpen;
        }

        private void VolumeToggle_Click(object sender, RoutedEventArgs e)
        {
            var vm = Vm;
            if (vm == null) return;
            vm.IsVolumePopupOpen = !vm.IsVolumePopupOpen;
        }

        private void LevelButton_Click(object sender, RoutedEventArgs e)
        {
            if (Vm != null) Vm.IsMicPopupOpen = true;
        }

        private void ModePtt_Click(object sender, RoutedEventArgs e) => Vm?.SetVoiceMode(VoiceMode.PushToTalk);
        private void ModeVad_Click(object sender, RoutedEventArgs e) => Vm?.SetVoiceMode(VoiceMode.VoiceActivation);

        private void PttHold_Down(object sender, MouseButtonEventArgs e)
        {
            var vm = Vm;
            if (vm == null) return;
            try { (sender as Button)?.CaptureMouse(); } catch { }
            vm.SetPttPressed(true);
            e.Handled = true;
        }

        private void PttHold_Up(object sender, MouseButtonEventArgs e)
        {
            var vm = Vm;
            if (vm == null) return;
            try { (sender as Button)?.ReleaseMouseCapture(); } catch { }
            vm.SetPttPressed(false);
            e.Handled = true;
        }

        private void PttHold_Leave(object sender, MouseEventArgs e)
        {
            var vm = Vm;
            if (vm == null) return;
            if (e.LeftButton == MouseButtonState.Released || sender is Button b && !b.IsMouseCaptured)
                vm.SetPttPressed(false);
            if (e is MouseButtonEventArgs)
                vm.SetPttPressed(false);
        }

        private void OpenSettings_Click(object sender, RoutedEventArgs e)
        {
            CloseSheets();
            if (Vm != null) Vm.CurrentPage = 2;
        }

        private void OpenAudioSettings_Click(object sender, RoutedEventArgs e)
        {
            CloseSheets();
            var vm = Vm;
            if (vm == null) return;
            vm.SetSettingsSection(0);
            vm.CurrentPage = 2;
        }
    }
}