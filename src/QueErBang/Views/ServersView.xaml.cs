using System.Windows;
using System.Windows.Controls;
using QueErBang.Business;
using QueErBang.UI;

namespace QueErBang.Views
{
    public partial class ServersView : UserControl
    {
        public ServersView()
        {
            InitializeComponent();
        }

        private MainViewModel Vm => DataContext as MainViewModel;

        private ServerProfile ProfileOf(object sender)
        {
            var element = sender as FrameworkElement;
            return element?.DataContext as ServerProfile ?? element?.Tag as ServerProfile;
        }

        private void AddProfile_Click(object sender, RoutedEventArgs e) => Vm?.BeginAddProfile();

        private void EditProfile_Click(object sender, RoutedEventArgs e)
        {
            var profile = ProfileOf(sender);
            if (profile != null) Vm?.BeginEditProfile(profile);
        }

        private void DeleteProfile_Click(object sender, RoutedEventArgs e)
        {
            var profile = ProfileOf(sender);
            if (profile != null) Vm?.RequestDeleteProfile(profile);
        }

        private void ConnectProfile_Click(object sender, RoutedEventArgs e)
        {
            var profile = ProfileOf(sender);
            if (profile != null) Vm?.ConnectToProfile(profile);
        }

        private void CancelProfileEditor_Click(object sender, RoutedEventArgs e) => Vm?.CancelProfileEditor();
        private void SaveProfile_Click(object sender, RoutedEventArgs e) => Vm?.SaveProfileEditor();
    }
}