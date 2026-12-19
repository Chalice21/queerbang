using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using QueErBang.Business;
using QueErBang.UI;

namespace QueErBang
{
    public partial class MainWindow : Window
    {
        private readonly MainViewModel vm;
        private System.Windows.Forms.NotifyIcon trayIcon;
        private System.Windows.Forms.ContextMenuStrip trayMenu;
        private System.Windows.Forms.ToolStripMenuItem trayMuteItem;
        private System.Windows.Forms.ToolStripMenuItem trayDisconnectItem;
        private bool exiting;
        private bool exitPrepared;
        private bool trayHintShown;

        public MainWindow()
        {
            InitializeComponent();
            vm = new MainViewModel();
            DataContext = vm;
            vm.PropertyChanged += Vm_PropertyChanged;
            InitTray();
            RestoreWindowPlacement();
            SizeChanged += (s, e) =>
            {
                try { vm.SetWorkspaceWidth(e.NewSize.Width); } catch { }
            };
            Loaded += (s, e) =>
            {
                try
                {
                    if (vm.SavedWindowMaximized) WindowState = WindowState.Maximized;
                    vm.SetWorkspaceWidth(ActualWidth);
                }
                catch { }
            };
            if (Application.Current != null)
            {
                Application.Current.SessionEnding += (s, e) =>
                {
                    // Windows shutdown / logoff: leave the server synchronously, time is short.
                    exiting = true;
                    try { vm.Shutdown(); } catch { }
                    try { trayIcon?.Dispose(); } catch { }
                };
            }
        }

        // ------------------------------------------------------------------ system tray

        private void InitTray()
        {
            try
            {
                System.Drawing.Icon icon;
                try { icon = System.Drawing.Icon.ExtractAssociatedIcon(System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName); }
                catch { icon = System.Drawing.SystemIcons.Application; }

                trayMenu = new System.Windows.Forms.ContextMenuStrip
                {
                    Renderer = new DarkTrayRenderer(),
                    BackColor = System.Drawing.Color.FromArgb(23, 23, 26),
                    ForeColor = System.Drawing.Color.FromArgb(237, 237, 240),
                    ShowImageMargin = false,
                    Font = new System.Drawing.Font("Microsoft YaHei UI", 9f)
                };

                var showItem = new System.Windows.Forms.ToolStripMenuItem("显示主界面");
                showItem.Click += (s, e) => RestoreFromTray();
                trayMuteItem = new System.Windows.Forms.ToolStripMenuItem("麦克风静音");
                trayMuteItem.Click += (s, e) =>
                {
                    try { vm.ToggleMicMute(); } catch { }
                    UpdateTray();
                };
                trayDisconnectItem = new System.Windows.Forms.ToolStripMenuItem("断开连接");
                trayDisconnectItem.Click += async (s, e) =>
                {
                    try
                    {
                        if (vm.IsAutoReconnecting) vm.CancelAutoReconnect();
                        else await vm.DisconnectAsync();
                    }
                    catch { }
                    UpdateTray();
                };
                var exitItem = new System.Windows.Forms.ToolStripMenuItem("退出");
                exitItem.Click += async (s, e) => await ExitApplicationAsync();

                trayMenu.Items.AddRange(new System.Windows.Forms.ToolStripItem[]
                {
                    showItem, trayMuteItem, trayDisconnectItem, new System.Windows.Forms.ToolStripSeparator(), exitItem
                });
                foreach (System.Windows.Forms.ToolStripItem item in trayMenu.Items)
                    item.ForeColor = System.Drawing.Color.FromArgb(237, 237, 240);

                trayIcon = new System.Windows.Forms.NotifyIcon
                {
                    Icon = icon,
                    Text = "雀儿棒",
                    ContextMenuStrip = trayMenu,
                    Visible = true
                };
                trayIcon.DoubleClick += (s, e) => RestoreFromTray();
                UpdateTray();
            }
            catch (Exception ex)
            {
                AppLog.Warn("初始化系统托盘图标失败：" + ex.Message);
            }
        }

        private void UpdateTray()
        {
            if (trayIcon == null) return;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(UpdateTray));
                return;
            }
            try
            {
                string status = vm.IsConnected ? "已连接" : (vm.IsConnecting || vm.IsAutoReconnecting ? "正在连接" : "未连接");
                string tip = "雀儿棒 · " + status + (vm.MicMuted ? " · 麦克风已静音" : "");
                trayIcon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;

                if (trayMuteItem != null)
                {
                    trayMuteItem.Text = vm.MicMuted ? "取消麦克风静音" : "麦克风静音";
                    trayMuteItem.Checked = vm.MicMuted;
                }
                if (trayDisconnectItem != null)
                {
                    trayDisconnectItem.Text = vm.IsAutoReconnecting ? "取消自动重连" : "断开连接";
                    trayDisconnectItem.Enabled = vm.IsConnected || vm.IsAutoReconnecting || vm.IsConnecting;
                }
            }
            catch { }
        }

        // ------------------------------------------------------------------ window placement

        /// <summary>
        /// Restores the saved normal bounds. If a monitor was disconnected (or the saved rectangle is
        /// completely outside the current virtual desktop) the window is clamped back into view.
        /// </summary>
        private void RestoreWindowPlacement()
        {
            try
            {
                double minW = MinWidth > 0 ? MinWidth : 1000;
                double minH = MinHeight > 0 ? MinHeight : 560;
                double w = Math.Max(minW, vm.SavedWindowWidth);
                double h = Math.Max(minH, vm.SavedWindowHeight);

                double vsLeft = SystemParameters.VirtualScreenLeft;
                double vsTop = SystemParameters.VirtualScreenTop;
                double vsWidth = SystemParameters.VirtualScreenWidth;
                double vsHeight = SystemParameters.VirtualScreenHeight;
                if (vsWidth > 0 && !double.IsNaN(vsWidth)) w = Math.Min(w, vsWidth);
                if (vsHeight > 0 && !double.IsNaN(vsHeight)) h = Math.Min(h, vsHeight);
                Width = w;
                Height = h;

                if (!vm.SavedWindowLeft.HasValue || !vm.SavedWindowTop.HasValue ||
                    !(vsWidth > 0) || !(vsHeight > 0)) return;

                double left = vm.SavedWindowLeft.Value;
                double top = vm.SavedWindowTop.Value;
                if (double.IsNaN(left) || double.IsNaN(top) || double.IsInfinity(left) || double.IsInfinity(top)) return;

                // Clamp so the entire window sits inside the virtual screen (all connected monitors).
                if (left + w > vsLeft + vsWidth) left = vsLeft + vsWidth - w;
                if (left < vsLeft) left = vsLeft;
                if (top + h > vsTop + vsHeight) top = vsTop + vsHeight - h;
                if (top < vsTop) top = vsTop;

                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = left;
                Top = top;
            }
            catch { }
        }

        private void SaveWindowPlacement()
        {
            try
            {
                if (!IsLoaded) return;
                bool maximized = WindowState == WindowState.Maximized;
                Rect bounds = WindowState == WindowState.Normal
                    ? new Rect(Left, Top, ActualWidth, ActualHeight)
                    : RestoreBounds;
                if (double.IsNaN(bounds.Width) || double.IsNaN(bounds.Height) || bounds.Width < 10 || bounds.Height < 10) return;
                vm.SaveWindowPlacement(bounds.Left, bounds.Top, bounds.Width, bounds.Height, maximized);
            }
            catch { }
        }

        private void HideToTray()
        {
            SaveWindowPlacement();
            try
            {
                Hide();
                if (!trayHintShown && trayIcon != null)
                {
                    trayHintShown = true;
                    trayIcon.ShowBalloonTip(2500, "雀儿棒仍在运行",
                        "窗口已收起到系统托盘，语音连接保持。右键托盘图标可退出。",
                        System.Windows.Forms.ToolTipIcon.None);
                }
            }
            catch { }
        }

        private void RestoreFromTray()
        {
            try
            {
                Show();
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                Activate();
                Focus();
            }
            catch { }
        }

        private async Task ExitApplicationAsync()
        {
            if (exiting) return;
            exiting = true;
            SaveWindowPlacement();
            try { if (trayIcon != null) trayIcon.Visible = false; } catch { }
            try { await vm.PrepareExitAsync(); } catch { }
            exitPrepared = true;
            try { trayIcon?.Dispose(); trayIcon = null; } catch { }
            try { trayMenu?.Dispose(); trayMenu = null; } catch { }
            Application.Current.Shutdown();
        }

        /// <summary>Dark monochrome renderer for the tray context menu.</summary>
        private sealed class DarkTrayRenderer : System.Windows.Forms.ToolStripProfessionalRenderer
        {
            public DarkTrayRenderer() : base(new DarkColorTable()) { RoundedEdges = false; }
        }

        private sealed class DarkColorTable : System.Windows.Forms.ProfessionalColorTable
        {
            private static readonly System.Drawing.Color Bg = System.Drawing.Color.FromArgb(23, 23, 26);
            private static readonly System.Drawing.Color Hover = System.Drawing.Color.FromArgb(52, 52, 58);
            private static readonly System.Drawing.Color Border = System.Drawing.Color.FromArgb(48, 48, 54);
            public override System.Drawing.Color ToolStripDropDownBackground => Bg;
            public override System.Drawing.Color MenuBorder => Border;
            public override System.Drawing.Color MenuItemSelected => Hover;
            public override System.Drawing.Color MenuItemBorder => Hover;
            public override System.Drawing.Color ImageMarginGradientBegin => Bg;
            public override System.Drawing.Color ImageMarginGradientMiddle => Bg;
            public override System.Drawing.Color ImageMarginGradientEnd => Bg;
            public override System.Drawing.Color SeparatorDark => Border;
            public override System.Drawing.Color SeparatorLight => Border;
        }

        // ------------------------------------------------------------------ native chrome

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            ApplyMonochromeChrome();
        }

        /// <summary>
        /// Switches the native title bar to the dark monochrome variant to match the sidebar.
        /// Unknown DWM attributes are ignored by Windows, so this is a safe no-op on older builds.
        /// </summary>
        private void ApplyMonochromeChrome()
        {
            try
            {
                var handle = new WindowInteropHelper(this).Handle;
                if (handle == IntPtr.Zero) return;
                int enabled = 1;
                int useDark = DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE (Win10 1909+ / Win11)
                int captionColor = 0x000E0C0C; // #0C0C0E in COLORREF (0x00BBGGRR)
                int colorResult = DwmSetWindowAttribute(handle, 35, ref captionColor, sizeof(int)); // DWMWA_CAPTION_COLOR (Win11+)
                int textColor = 0x00FAFAFC;
                DwmSetWindowAttribute(handle, 36, ref textColor, sizeof(int)); // DWMWA_TEXT_COLOR (Win11+)
                if (useDark != 0 && colorResult != 0)
                {
                    // Older Windows 10 builds (1809) only know the legacy attribute number.
                    DwmSetWindowAttribute(handle, 19, ref enabled, sizeof(int));
                }
            }
            catch
            {
                // Custom title bar colors are cosmetic only.
            }
        }

        private void Vm_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.MicMuted) ||
                e.PropertyName == nameof(MainViewModel.IsConnected) ||
                e.PropertyName == nameof(MainViewModel.IsConnecting) ||
                e.PropertyName == nameof(MainViewModel.IsAutoReconnecting) ||
                e.PropertyName == nameof(MainViewModel.ConnStatusText))
            {
                UpdateTray();
            }
            if (e.PropertyName != nameof(MainViewModel.IsChannelPasswordOpen)) return;
            if (!vm.IsChannelPasswordOpen) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try { ChannelPwBox.Focus(); Keyboard.Focus(ChannelPwBox); } catch { }
            }), DispatcherPriority.Input);
        }

        private async void ConfirmChannelPassword_Click(object sender, RoutedEventArgs e)
        {
            try { await vm.ConfirmChannelPasswordAsync(); } catch { }
        }

        private void CancelChannelPassword_Click(object sender, RoutedEventArgs e) => vm.CancelChannelPassword();

        private async void ChannelPwBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Return) return;
            e.Handled = true;
            try { await vm.ConfirmChannelPasswordAsync(); } catch { }
        }

        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            if (!(DataContext is MainViewModel model)) return;
            var element = sender as FrameworkElement;
            if (element == null) return;
            int page;
            if (int.TryParse(element.Tag as string ?? string.Empty, out page))
                model.CurrentPage = page;
        }

        private async void ExitApp_Click(object sender, RoutedEventArgs e) => await ExitApplicationAsync();

        private void ConfirmAccept_Click(object sender, RoutedEventArgs e) => vm.ConfirmAccept();
        private void ConfirmCancel_Click(object sender, RoutedEventArgs e) => vm.ConfirmCancel();

        private void Window_Deactivated(object sender, EventArgs e)
        {
            if (vm.IsCapturingHotkey || vm.IsCapturingMuteHotkey) vm.CancelHotkeyCapture();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (vm.IsChannelPasswordOpen)
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    vm.CancelChannelPassword();
                }
                return;
            }
            if (vm.IsCapturingHotkey || vm.IsCapturingMuteHotkey)
            {
                HandleHotkeyCapture(e);
                return;
            }

            // Esc closes the topmost transient UI first:
            // confirm dialog → profile drawer → channel drawer → volume popover → microphone popover.
            if (e.Key == Key.Escape)
            {
                if (vm.IsConfirmOpen) { e.Handled = true; vm.ConfirmCancel(); return; }
                if (vm.HasSelectedUser) { e.Handled = true; vm.ClearSelectedUser(); return; }
                if (vm.IsChannelsOverlayOpen) { e.Handled = true; vm.CloseChannelsOverlay(); return; }
                if (vm.IsVolumePopupOpen) { e.Handled = true; vm.IsVolumePopupOpen = false; return; }
                if (vm.IsMicPopupOpen) { e.Handled = true; vm.IsMicPopupOpen = false; return; }
            }

            // Ctrl+1/2/3 switch pages (voice / servers / settings).
            if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift)) == ModifierKeys.Control)
            {
                int page = e.Key == Key.D1 || e.Key == Key.NumPad1 ? 0
                    : e.Key == Key.D2 || e.Key == Key.NumPad2 ? 1
                    : e.Key == Key.D3 || e.Key == Key.NumPad3 ? 2
                    : -1;
                if (page >= 0)
                {
                    e.Handled = true;
                    if (vm.CurrentPage != page) vm.CurrentPage = page;
                }
            }
        }

        private void HandleHotkeyCapture(KeyEventArgs e)
        {
            e.Handled = true;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;

            if (key == Key.Escape)
            {
                vm.CancelHotkeyCapture();
                return;
            }

            // Ignore lone modifier presses; wait for the actual trigger key.
            if (key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftAlt || key == Key.RightAlt ||
                key == Key.LeftShift || key == Key.RightShift || key == Key.LWin || key == Key.RWin ||
                key == Key.None || key == Key.ImeProcessed || key == Key.DeadCharProcessed)
                return;

            int vk = KeyInterop.VirtualKeyFromKey(key);
            if (vk <= 0) return;

            var mods = Keyboard.Modifiers;
            bool ctrl = (mods & ModifierKeys.Control) != 0;
            bool alt = (mods & ModifierKeys.Alt) != 0;
            bool shift = (mods & ModifierKeys.Shift) != 0;

            var keyName = FormatKeyName(key);
            var display = (ctrl ? "Ctrl + " : string.Empty) + (alt ? "Alt + " : string.Empty) +
                          (shift ? "Shift + " : string.Empty) + keyName;

            if (vm.IsCapturingMuteHotkey) vm.ApplyCapturedMuteHotkey(vk, ctrl, alt, shift, display);
            else vm.ApplyCapturedHotkey(vk, ctrl, alt, shift, display);
        }

        private static string FormatKeyName(Key key)
        {
            if (key >= Key.F1 && key <= Key.F24) return key.ToString();
            if (key >= Key.D0 && key <= Key.D9) return ((int)(key - Key.D0)).ToString();
            if (key >= Key.NumPad0 && key <= Key.NumPad9) return "Num " + ((int)(key - Key.NumPad0));
            switch (key)
            {
                case Key.Space: return "Space";
                case Key.Return: return "Enter";
                case Key.Back: return "Backspace";
                case Key.Capital: return "CapsLock";
                case Key.Prior: return "PageUp";
                case Key.Next: return "PageDown";
                case Key.Oem3: return "`";
                case Key.OemMinus: return "-";
                case Key.OemPlus: return "=";
                case Key.OemOpenBrackets: return "[";
                case Key.Oem6: return "]";
                case Key.Oem5: return "\\";
                case Key.Oem1: return ";";
                case Key.OemQuotes: return "'";
                case Key.OemComma: return ",";
                case Key.OemPeriod: return ".";
                case Key.OemQuestion: return "/";
                default: return key.ToString();
            }
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            // Closing the window keeps the client running in the tray so the voice session stays alive.
            // A real exit goes through ExitApplicationAsync() (tray menu), which flips 'exiting' first.
            if (!exiting)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            SaveWindowPlacement();
            base.OnClosing(e);
        }

        protected override void OnClosed(EventArgs e)
        {
            if (!exitPrepared)
            {
                try { vm.Shutdown(); } catch { }
            }
            try { trayIcon?.Dispose(); trayIcon = null; } catch { }
            base.OnClosed(e);
        }
    }
}
