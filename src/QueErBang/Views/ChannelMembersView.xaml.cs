using System;
using System.Windows;
using System.Windows.Controls;
using QueErBang.Business;
using QueErBang.UI;

namespace QueErBang.Views
{
    /// <summary>Channel tree with nested channel members; shared by the inline column and narrow overlay.</summary>
    public partial class ChannelMembersView : UserControl
    {
        public ChannelMembersView()
        {
            InitializeComponent();
        }

        private MainViewModel Vm => DataContext as MainViewModel;

        private void Collapse_Click(object sender, RoutedEventArgs e) => Vm?.ToggleChannels();

        private async void Channel_Click(object sender, RoutedEventArgs e)
        {
            var vm = Vm;
            var element = sender as FrameworkElement;
            var node = element?.DataContext as ChannelNode;
            if (vm == null || node == null) return;
            try
            {
                await vm.JoinChannelAsync(node);
                if (node.IsCurrent || vm.IsNarrowWorkspace) vm.CloseChannelsOverlay();
            }
            catch (Exception ex) { AppLog.Error("切换频道异常：" + ex.Message); }
        }

        private void Member_Click(object sender, RoutedEventArgs e)
        {
            var vm = Vm;
            var user = (sender as FrameworkElement)?.DataContext as UserInfo;
            if (vm != null && user != null) vm.SelectedUser = user;
        }
    }
}