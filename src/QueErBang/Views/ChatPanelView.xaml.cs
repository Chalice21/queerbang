using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using QueErBang.Business;
using QueErBang.UI;

namespace QueErBang.Views
{
    /// <summary>
    /// Right-hand public chat column: grouped bubbles, quiet centered server broadcasts, unread
    /// counter when the user has scrolled up or is looking at the profile drawer, and a multiline
    /// composer (Enter sends, Shift+Enter inserts a newline).
    /// </summary>
    public partial class ChatPanelView : UserControl
    {
        private MainViewModel subscribedVm;
        private bool isNearBottom = true;
        private bool suppressScrollCheck;

        public ChatPanelView()
        {
            InitializeComponent();
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            IsVisibleChanged += OnVisibleChanged;
        }

        private MainViewModel Vm => DataContext as MainViewModel;

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            var vm = Vm;
            if (vm == null || ReferenceEquals(vm, subscribedVm)) return;
            Unsubscribe();
            subscribedVm = vm;
            vm.ChatMessages.CollectionChanged += ChatMessages_CollectionChanged;
            vm.PropertyChanged += Vm_PropertyChanged;
            if (IsVisible) QueueScrollToEnd(true);
        }

        private void OnUnloaded(object sender, RoutedEventArgs e) => Unsubscribe();

        private void Unsubscribe()
        {
            if (subscribedVm == null) return;
            try { subscribedVm.ChatMessages.CollectionChanged -= ChatMessages_CollectionChanged; } catch { }
            try { subscribedVm.PropertyChanged -= Vm_PropertyChanged; } catch { }
            subscribedVm = null;
        }

        private void Vm_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.HasSelectedUser) && sender is MainViewModel vm && !vm.HasSelectedUser && IsVisible)
            {
                // Profile drawer closed: chat is visible again, catch up to the newest message.
                isNearBottom = true;
                QueueScrollToEnd(true);
            }
        }

        private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is bool visible)
            {
                if (visible)
                {
                    isNearBottom = true;
                    QueueScrollToEnd(true);
                }
                else
                {
                    // Collapsed rail or window hidden to tray: new messages should count as unread.
                    Vm?.SetChatAtBottom(false);
                }
            }
        }

        private void ChatMessages_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action != NotifyCollectionChangedAction.Add) return;
            var vm = Vm;
            if (vm == null) return;
            // While hidden (collapsed rail) or covered by the profile drawer, unread state is owned by
            // the view model; do not force-scroll behind the overlay.
            if (IsVisible && !vm.HasSelectedUser && isNearBottom) QueueScrollToEnd(false);
        }

        private void QueueScrollToEnd(bool markRead)
        {
            if (!IsVisible) return;
            suppressScrollCheck = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                ScrollChatToEndCore();
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    suppressScrollCheck = false;
                    if (!IsVisible) return;
                    isNearBottom = true;
                    var vm = Vm;
                    if (vm == null) return;
                    vm.SetChatAtBottom(true);
                    if (markRead) vm.MarkChatRead();
                }), DispatcherPriority.ContextIdle);
            }), DispatcherPriority.Loaded);
        }

        private void ScrollChatToEndCore()
        {
            try
            {
                if (ChatList.Items.Count == 0) return;
                ChatList.ScrollIntoView(ChatList.Items[ChatList.Items.Count - 1]);
                var sv = FindScrollViewer(ChatList);
                sv?.ScrollToEnd();
            }
            catch { }
        }

        private void ChatList_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (suppressScrollCheck || !IsVisible) return;
            var sv = sender as ScrollViewer;
            if (sv == null) return;
            bool near = sv.ScrollableHeight <= 0.5 || sv.ScrollableHeight - (sv.VerticalOffset + sv.ViewportHeight) <= 24;
            if (near == isNearBottom) return;
            isNearBottom = near;
            Vm?.SetChatAtBottom(near);
        }

        private static ScrollViewer FindScrollViewer(DependencyObject root)
        {
            if (root == null) return null;
            int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (child is ScrollViewer sv) return sv;
                var found = FindScrollViewer(child);
                if (found != null) return found;
            }
            return null;
        }

        private void Collapse_Click(object sender, RoutedEventArgs e)
        {
            Vm?.ToggleChatPanel();
        }

        private void JumpToUnread_Click(object sender, RoutedEventArgs e)
        {
            isNearBottom = true;
            QueueScrollToEnd(true);
        }

        private void ChatBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateChatBoxHeight();

        private void ChatBox_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateChatBoxHeight();

        /// <summary>
        /// Keeps the composer compact (one line) until the user actually writes multiple lines, then
        /// grows smoothly up to the style's MaxHeight instead of reserving a tall box at all times.
        /// </summary>
        private void UpdateChatBoxHeight()
        {
            if (ChatBox == null) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (ChatBox == null) return;
                int lines = string.IsNullOrEmpty(ChatBox.Text) ? 1 : Math.Max(1, ChatBox.LineCount);
                double target = Math.Min(96, Math.Max(42, lines * 18 + 21));
                ChatBox.VerticalContentAlignment = lines > 1 ? VerticalAlignment.Top : VerticalAlignment.Center;
                if (Math.Abs(ChatBox.Height - target) > 0.5)
                {
                    bool shrinkToSingleLine = lines <= 1;
                    ChatBox.Height = target;
                    // The native TextBox keeps an internal scroll offset after shrinking; reset it
                    // so a single-line draft never renders above the visible content area.
                    if (shrinkToSingleLine)
                    {
                        ChatBox.ScrollToHome();
                        ChatBox.ScrollToHorizontalOffset(0);
                    }
                }
            }), DispatcherPriority.Background);
        }

        private void MessageText_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            var tb = sender as TextBox;
            var menu = tb?.ContextMenu;
            if (tb == null || menu == null || menu.Items.Count < 2) return;
            // "复制选中内容" is only meaningful when there is a selection; "复制整条消息" needs text.
            if (menu.Items[0] is MenuItem copySelection) copySelection.IsEnabled = tb.SelectionLength > 0;
            if (menu.Items[1] is MenuItem copyAll) copyAll.IsEnabled = !string.IsNullOrEmpty(tb.Text);
        }

        private static TextBox GetMenuTarget(object sender)
        {
            var item = sender as MenuItem;
            if (item == null) return null;
            var menu = ItemsControl.ItemsControlFromItemContainer(item) as ContextMenu ?? item.Parent as ContextMenu;
            return menu?.PlacementTarget as TextBox;
        }

        private static void CopyTextSafe(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            try { Clipboard.SetText(text); }
            catch (Exception ex) { AppLog.Warn("复制聊天消息到剪贴板失败：" + ex.Message); }
        }

        private void CopySelected_Click(object sender, RoutedEventArgs e)
        {
            var tb = GetMenuTarget(sender);
            if (tb == null || tb.SelectionLength <= 0) return;
            CopyTextSafe(tb.SelectedText);
        }

        private void CopyWholeMessage_Click(object sender, RoutedEventArgs e)
        {
            var tb = GetMenuTarget(sender);
            if (tb != null) CopyTextSafe(tb.Text);
        }

        private void MessageText_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            // Read-only message text boxes do not scroll themselves; forward the wheel to the chat list
            // so scrolling over a bubble never gets swallowed by the text control.
            var sv = FindScrollViewer(ChatList);
            if (sv == null) return;
            sv.ScrollToVerticalOffset(sv.VerticalOffset - e.Delta * 0.5);
            e.Handled = true;
        }

        private async void SendChat_Click(object sender, RoutedEventArgs e) => await SendChatCoreAsync();

        private async void ChatBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Return) return;
            // Shift+Enter falls through so the multiline TextBox inserts a newline.
            if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift) return;
            e.Handled = true;
            await SendChatCoreAsync();
        }

        private async Task SendChatCoreAsync()
        {
            var vm = Vm;
            if (vm == null) return;
            try { await vm.SendChatAsync(); }
            catch (Exception ex) { AppLog.Error("发送聊天消息异常：" + ex.Message); }
            try
            {
                ChatBox.Focus();
                ChatBox.CaretIndex = ChatBox.Text.Length;
            }
            catch { }
        }
    }
}