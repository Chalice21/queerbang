using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using QueErBang.UI;

namespace QueErBang.Views
{
    /// <summary>Collapsible bottom log drawer: connection events and troubleshooting hints.</summary>
    public partial class LogPanelView : UserControl
    {
        private MainViewModel subscribedVm;

        public LogPanelView()
        {
            InitializeComponent();
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            LogList.IsVisibleChanged += (s, e) => { if (e.NewValue is bool visible && visible) ScrollLogsToEnd(); };
        }

        private MainViewModel Vm => DataContext as MainViewModel;

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            var vm = Vm;
            if (vm == null || ReferenceEquals(vm, subscribedVm)) return;
            Unsubscribe();
            subscribedVm = vm;
            vm.Logs.CollectionChanged += Logs_CollectionChanged;
        }

        private void OnUnloaded(object sender, RoutedEventArgs e) => Unsubscribe();

        private void Unsubscribe()
        {
            if (subscribedVm == null) return;
            try { subscribedVm.Logs.CollectionChanged -= Logs_CollectionChanged; } catch { }
            subscribedVm = null;
        }

        private void Logs_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action != NotifyCollectionChangedAction.Add || LogList.Items.Count == 0) return;
            var vm = Vm;
            if (vm == null || !vm.IsLogExpanded || !IsVisible) return;
            ScrollLogsToEnd();
        }

        private void ScrollLogsToEnd()
        {
            if (!LogList.IsVisible || LogList.Items.Count == 0) return;
            try { LogList.ScrollIntoView(LogList.Items[LogList.Items.Count - 1]); } catch { }
        }

        private void ToggleLog_Click(object sender, RoutedEventArgs e)
        {
            var vm = Vm;
            if (vm != null) vm.IsLogExpanded = !vm.IsLogExpanded;
        }

        private void CopyLogs_Click(object sender, RoutedEventArgs e) => Vm?.CopyLogs();
        private void ClearLogs_Click(object sender, RoutedEventArgs e) => Vm?.ClearLogs();
    }
}