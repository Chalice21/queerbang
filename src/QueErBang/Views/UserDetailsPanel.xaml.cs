using System.Windows;
using System.Windows.Controls;
using QueErBang.UI;

namespace QueErBang.Views
{
    public partial class UserDetailsPanel : UserControl
    {
        public UserDetailsPanel()
        {
            InitializeComponent();
        }

        private MainViewModel Vm => DataContext as MainViewModel;

        private void CloseDetails_Click(object sender, RoutedEventArgs e)
        {
            Vm?.ClearSelectedUser();
        }

        private void JumpToUnread_Click(object sender, RoutedEventArgs e)
        {
            // Closing the drawer lets the chat view scroll to the newest message and mark it read.
            Vm?.ClearSelectedUser();
        }
    }
}