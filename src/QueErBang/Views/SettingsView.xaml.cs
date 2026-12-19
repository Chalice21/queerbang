using System.Windows;
using System.Windows.Controls;
using QueErBang.Business;
using QueErBang.UI;

namespace QueErBang.Views
{
    public partial class SettingsView : UserControl
    {
        public SettingsView()
        {
            InitializeComponent();
        }

        private MainViewModel Vm => DataContext as MainViewModel;

        private void Section_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && int.TryParse(fe.Tag as string, out var index))
                Vm?.SetSettingsSection(index);
        }

        private void RefreshDevices_Click(object sender, RoutedEventArgs e) => Vm?.RefreshDevices();
        private void ModePtt_Click(object sender, RoutedEventArgs e) => Vm?.SetVoiceMode(VoiceMode.PushToTalk);
        private void ModeVad_Click(object sender, RoutedEventArgs e) => Vm?.SetVoiceMode(VoiceMode.VoiceActivation);

        private void BeginHotkeyCapture_Click(object sender, RoutedEventArgs e)
        {
            Vm?.BeginHotkeyCapture();
        }

        private void CancelHotkeyCapture_Click(object sender, RoutedEventArgs e)
        {
            Vm?.CancelHotkeyCapture();
        }

        private void BeginMuteHotkeyCapture_Click(object sender, RoutedEventArgs e)
        {
            Vm?.BeginMuteHotkeyCapture();
        }

        private void ExportDiagnostics_Click(object sender, RoutedEventArgs e)
        {
            Vm?.ExportDiagnostics();
        }

        private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
        {
            Vm?.OpenDataFolder();
        }

        private async void ToggleMicTest_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var vm = Vm;
                if (vm != null) await vm.ToggleMicTestAsync();
            }
            catch { }
        }
    }
}