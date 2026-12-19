using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using QueErBang.Business;
using QueErBang.UI;

namespace QueErBang.Views
{
    /// <summary>
    /// Voice page shell: connect form + reconnect bar, or the connected workspace (header, channels,
    /// users, chat/dock/log sub-views). All chat, dock and log behaviour lives in their own views.
    /// </summary>
    public partial class VoiceView : UserControl
    {
        public VoiceView()
        {
            InitializeComponent();
        }

        private MainViewModel Vm => DataContext as MainViewModel;

        private void RetryReconnect_Click(object sender, RoutedEventArgs e) => Vm?.RetryReconnectNow();

        private void CancelAutoReconnect_Click(object sender, RoutedEventArgs e) => Vm?.CancelAutoReconnect();

        private async void Connect_Click(object sender, RoutedEventArgs e)
        {
            var vm = Vm;
            if (vm == null) return;
            try { await vm.ConnectAsync(); }
            catch (Exception ex) { AppLog.Error("连接失败：" + ex.Message); }
        }

        private async void CancelConnect_Click(object sender, RoutedEventArgs e)
        {
            var vm = Vm;
            if (vm == null) return;
            try
            {
                // During an auto-reconnect handshake the same step strip is visible; cancel the
                // reconnect loop (not just the underlying socket) so no further attempts follow.
                if (vm.IsAutoReconnecting) vm.CancelAutoReconnect();
                else await vm.CancelConnectAsync();
            }
            catch (Exception ex) { AppLog.Warn("取消连接时出现异常：" + ex.Message); }
        }

        private void ManageServers_Click(object sender, RoutedEventArgs e)
        {
            var vm = Vm;
            if (vm != null) vm.CurrentPage = 1;
        }

        private void OpenSettings_Click(object sender, RoutedEventArgs e)
        {
            var vm = Vm;
            if (vm != null) vm.CurrentPage = 2;
        }

        private async void Disconnect_Click(object sender, RoutedEventArgs e)
        {
            var vm = Vm;
            if (vm == null) return;
            try { await vm.DisconnectAsync(); }
            catch (Exception ex) { AppLog.Warn("断开连接时出现异常：" + ex.Message); }
        }

        private void ToggleQuality_MouseDown(object sender, MouseButtonEventArgs e)
        {
            // Toggle on mouse-down so the "click outside closes popup" logic cannot reopen it.
            QualityPopup.IsOpen = !QualityPopup.IsOpen;
            e.Handled = true;
        }

        private void ToggleChannels_Click(object sender, RoutedEventArgs e) => Vm?.ToggleChannels();

        private void ToggleChat_Click(object sender, RoutedEventArgs e) => Vm?.ToggleChatPanel();

        private void ChannelsBackdrop_MouseDown(object sender, MouseButtonEventArgs e)
        {
            Vm?.CloseChannelsOverlay();
            e.Handled = true;
        }
    }
}