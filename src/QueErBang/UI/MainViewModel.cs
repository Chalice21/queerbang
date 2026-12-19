using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using QueErBang.Business;

namespace QueErBang.UI
{
    public sealed class LogItem
    {
        public string Time { get; set; }
        public string Level { get; set; }
        public string Message { get; set; }
    }

    /// <summary>
    /// Presentation state and commands for the single main window. Keeps UI code-behind thin while
    /// all networking/audio work stays in the Business layer.
    /// </summary>
    public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
    {
        private readonly Ts3ClientService service;
        private readonly HotkeyManager hotkey;
        private readonly HotkeyManager muteHotkey;
        private readonly AppConfig config;
        private readonly DispatcherTimer saveTimer;
        private readonly DispatcherTimer pulseTimer;
        private readonly DispatcherTimer qualityTimer;
        private readonly DispatcherTimer audioRecoveryTimer;
        private readonly DispatcherTimer rejoinTimer;
        private readonly DispatcherTimer reconnectCountdownTimer;
        private readonly Dictionary<int, DateTime> speakingUntil = new Dictionary<int, DateTime>();

        private List<UserInfo> allUsers = new List<UserInfo>();
        private ServerSnapshot snapshot;
        private bool loading = true;
        private int currentPage;
        private ConnectionState state = ConnectionState.Disconnected;
        private Action pendingConfirmAction;
        private ChannelNode pendingPasswordChannel;
        private UserInfo selectedUser;
        private bool showAllUsers = true;

        // Connect form
        private string connectHost = string.Empty;
        private string connectPort = "9987";
        private string connectPassword = string.Empty;
        private string connectNickname = string.Empty;
        private bool saveConnection;
        private string connectError = string.Empty;
        private string connectErrorTitle = string.Empty;
        private string connectErrorHint = string.Empty;
        private int connectStep;
        private bool connectCancelledByUser;

        // Session
        private string serverName = "TeamSpeak 服务器";
        private string serverMeta = string.Empty;
        private string connStatusText = "未连接";
        private string connStatusDetail = "填写服务器地址开始";

        // Audio / voice
        private bool micMuted;
        private bool outputMuted;
        private double micGainPercent = 100;
        private double outputVolumePercent = 100;
        private bool isPttMode = true;
        private double inputLevel;
        private double peakLevel;
        private bool isTransmitting;
        private DeviceOption selectedInputDevice;
        private DeviceOption selectedOutputDevice;
        private bool suppressAudioRestart;
        private double vadThreshold = -45;
        private double vadHoldMs = 450;
        private bool noiseSuppression = true;
        private bool isMicTestRunning;
        private int micTestBusy;

        // Hotkey
        private string pttDisplay = "F8";
        private string muteDisplay = "Ctrl + M";
        private bool isCapturingHotkey;
        private bool isCapturingMuteHotkey;
        private string hotkeyNotice = string.Empty;

        // Connection quality (refreshed once per second while connected)
        private string qualityText = "正在测量连接质量…";
        private string qualityShortText = "等待测量…";

        // Session parameters captured when a manual connection starts; auto-reconnect must reuse these
        // instead of reading mutable form fields that could change while we are offline.
        private string sessionHost = string.Empty;
        private int sessionPort = 9987;
        private string sessionPassword = string.Empty;
        private string sessionNickname = "雀儿棒用户";

        // Auto-reconnect after an unexpected network drop
        private CancellationTokenSource reconnectCts;
        private CancellationTokenSource reconnectWaitCts;
        private int reconnectAttempt;
        private int reconnectPlannedAttempt;
        private bool reconnectHandshaking;
        private DateTime reconnectNextAttemptUtc;
        private bool isAutoReconnecting;
        private bool userRequestedDisconnect;
        private bool shuttingDown;
        private int lastChannelId = -1;
        private string lastChannelPassword;
        private int rejoinChannelId = -1;
        private string rejoinChannelPassword;
        private bool rejoinJoinInFlight;
        private DateTime rejoinDeadlineUtc;
        private DateTime rejoinNextAttemptUtc;

        // Track default endpoints so "系统默认设备" selection still reacts to default-device changes.
        private string lastDefaultInputId = string.Empty;
        private string lastDefaultOutputId = string.Empty;

        // Logs: a quiet header on the connect screen, a one-line status strip while connected,
        // and expanded automatically whenever a live error needs attention.
        private bool isLogExpanded;

        // Public chat
        private string chatInput = string.Empty;
        private int chatChannelId = -1;
        private int chatUnreadCount;
        private bool chatAtBottom = true;

        // Layout / panels
        private bool chatPanelOpen = true;
        private bool channelsCollapsed;
        private bool isNarrowWorkspace;
        private bool isChannelsOverlayOpen;
        private bool isVolumePopupOpen;
        private bool isMicPopupOpen;
        private int settingsSection;
        private string currentChannelLabel = "当前频道 · 未加入";

        // Profile editor
        private bool isProfileEditorOpen;
        private Guid? editProfileId;
        private string editName = string.Empty;
        private string editHost = string.Empty;
        private string editPort = "9987";
        private string editPassword = string.Empty;
        private string editNickname = string.Empty;
        private string profileEditorError = string.Empty;
        private string profileEditorTitle = "添加服务器";

        // Overlays
        private bool isConfirmOpen;
        private string confirmTitle = string.Empty;
        private string confirmMessage = string.Empty;
        private string confirmOkText = "确定";
        private bool isChannelPasswordOpen;
        private string channelPasswordText = string.Empty;
        private string channelPasswordTargetName = string.Empty;
        private string channelPasswordError = string.Empty;
        private bool isChannelJoinBusy;

        private string defaultNickname = "雀儿棒用户";

        public event PropertyChangedEventHandler PropertyChanged;

        public MainViewModel()
        {
            config = ConfigStore.Load();
            service = new Ts3ClientService();
            hotkey = new HotkeyManager();
            muteHotkey = new HotkeyManager();

            service.StateChanged += OnServiceStateChanged;
            service.SnapshotChanged += OnSnapshotChanged;
            service.DisconnectedUnexpectedly += OnUnexpectedDisconnect;
            service.InputLevelChanged += OnInputLevel;
            service.SpeakerActive += OnSpeakerActive;
            service.ChatReceived += OnChatReceived;
            service.ConnectProgress += OnConnectProgress;
            service.AudioDeviceLost += OnAudioDeviceLost;
            service.AudioDevicesChanged += OnAudioDevicesChanged;

            AppLog.EntryAdded += OnLogEntry;

            saveTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(450) };
            saveTimer.Tick += (s, e) => { saveTimer.Stop(); SaveConfigNow(); };

            pulseTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
            pulseTimer.Tick += (s, e) => PulseSpeaking();
            // Started on demand while someone is speaking, so idle sessions do no timer work.

            qualityTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            qualityTimer.Tick += (s, e) => UpdateQuality();

            audioRecoveryTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(600) };
            audioRecoveryTimer.Tick += (s, e) =>
            {
                audioRecoveryTimer.Stop();
                if (IsConnected) _ = RestartAudioCoreAsync();
            };

            rejoinTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            rejoinTimer.Tick += (s, e) => OnRejoinTick();

            reconnectCountdownTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
            reconnectCountdownTimer.Tick += (s, e) =>
            {
                if (!isAutoReconnecting || reconnectHandshaking) return;
                OnPropertyChanged(nameof(ReconnectCountdownText));
            };

            // Settings
            var st = config.Settings;
            micGainPercent = st.MicGainPercent;
            outputVolumePercent = st.OutputVolumePercent;
            isPttMode = st.VoiceMode != VoiceMode.VoiceActivation;
            vadThreshold = st.VadThresholdDb;
            vadHoldMs = st.VadHoldMs;
            noiseSuppression = st.NoiseSuppression;
            pttDisplay = string.IsNullOrWhiteSpace(st.PttDisplay) ? "F8" : st.PttDisplay;
            muteDisplay = string.IsNullOrWhiteSpace(st.MuteDisplay) ? "Ctrl + M" : st.MuteDisplay;
            defaultNickname = string.IsNullOrWhiteSpace(st.DefaultNickname) ? "雀儿棒用户" : st.DefaultNickname;
            chatPanelOpen = st.ChatPanelOpen;
            channelsCollapsed = st.ChannelsCollapsed;

            connectHost = string.IsNullOrEmpty(config.LastHost) ? string.Empty : config.LastHost;
            connectPort = (config.LastPort > 0 && config.LastPort <= 65535 ? config.LastPort : 9987).ToString();
            connectNickname = string.IsNullOrEmpty(config.LastNickname) ? defaultNickname : config.LastNickname;

            ReloadProfiles();
            LoadDevices();
            ApplyAudioSettings();

            hotkey.PttChanged += held => { try { service.Audio.PttHeld = held; } catch { } };
            hotkey.Configure(st.PttVirtualKey, st.PttCtrl, st.PttAlt, st.PttShift);
            hotkey.Start();

            muteHotkey.PttChanged += held =>
            {
                if (!held) return;
                try { ToggleMicMuteFromHotkey(); } catch { }
            };
            muteHotkey.Configure(st.MuteVirtualKey, st.MuteCtrl, st.MuteAlt, st.MuteShift);
            muteHotkey.Start();

            loading = false;
            AppLog.Info("雀儿棒 v1.6.1 已启动，等待连接服务器。");
        }

        // ================================================================== infrastructure

        private void OnPropertyChanged([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        private bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            OnPropertyChanged(name);
            return true;
        }

        private void SaveDebounced()
        {
            if (loading) return;
            saveTimer.Stop();
            saveTimer.Start();
        }

        private void SaveConfigNow()
        {
            try
            {
                var st = config.Settings;
                st.InputDeviceId = selectedInputDevice?.Id ?? string.Empty;
                st.OutputDeviceId = selectedOutputDevice?.Id ?? string.Empty;
                st.MicGainPercent = micGainPercent;
                st.OutputVolumePercent = outputVolumePercent;
                st.VoiceMode = isPttMode ? VoiceMode.PushToTalk : VoiceMode.VoiceActivation;
                st.VadThresholdDb = vadThreshold;
                st.VadHoldMs = (int)Math.Round(vadHoldMs);
                st.PttDisplay = pttDisplay;
                st.NoiseSuppression = noiseSuppression;
                st.MuteDisplay = muteDisplay;
                st.DefaultNickname = string.IsNullOrWhiteSpace(defaultNickname) ? "雀儿棒用户" : defaultNickname.Trim();

                config.LastHost = ServerAddressResolver.CleanHost(connectHost ?? string.Empty);
                if (int.TryParse((connectPort ?? string.Empty).Trim(), out var p) && ServerAddressResolver.IsValidPort(p))
                    config.LastPort = p;
                config.LastNickname = string.IsNullOrWhiteSpace(connectNickname) ? string.Empty : connectNickname.Trim();

                ConfigStore.Save(config);
            }
            catch (Exception ex)
            {
                AppLog.Warn("保存设置失败：" + ex.Message);
            }
        }

        // ================================================================== navigation

        public int CurrentPage
        {
            get => currentPage;
            set
            {
                if (currentPage == value) return;
                int previous = currentPage;
                currentPage = value;
                if (value != 0)
                {
                    // Popovers and the narrow-window channel overlay live on the voice page only.
                    IsMicPopupOpen = false;
                    IsVolumePopupOpen = false;
                    CloseChannelsOverlay();
                }
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsVoicePage));
                OnPropertyChanged(nameof(IsServersPage));
                OnPropertyChanged(nameof(IsSettingsPage));
                if (value == 2)
                {
                    // Refresh device list whenever the settings page opens.
                    RefreshDevicesQuietly();
                }
                else if (previous == 2 && isMicTestRunning)
                {
                    _ = StopMicTestAsync();
                }
            }
        }

        public bool IsVoicePage => currentPage == 0;
        public bool IsServersPage => currentPage == 1;
        public bool IsSettingsPage => currentPage == 2;

        // ================================================================== settings sub-navigation

        public int SettingsSection
        {
            get => settingsSection;
            set
            {
                int v = Math.Max(0, Math.Min(3, value));
                if (settingsSection == v) return;
                settingsSection = v;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsSettingsAudio));
                OnPropertyChanged(nameof(IsSettingsVoice));
                OnPropertyChanged(nameof(IsSettingsGeneral));
                OnPropertyChanged(nameof(IsSettingsAbout));
            }
        }

        public bool IsSettingsAudio => settingsSection == 0;
        public bool IsSettingsVoice => settingsSection == 1;
        public bool IsSettingsGeneral => settingsSection == 2;
        public bool IsSettingsAbout => settingsSection == 3;
        public void SetSettingsSection(int section) => SettingsSection = section;

        // ================================================================== panels & window placement

        /// <summary>Right chat column visibility (persisted). Collapsing it leaves a slim rail with an unread badge.</summary>
        public bool IsChatPanelOpen
        {
            get => chatPanelOpen;
            set
            {
                if (!Set(ref chatPanelOpen, value)) return;
                OnPropertyChanged(nameof(IsChatPanelCollapsed));
                config.Settings.ChatPanelOpen = value;
                SaveDebounced();
                if (value && chatAtBottom && !HasSelectedUser) MarkChatRead();
            }
        }

        public bool IsChatPanelCollapsed => !chatPanelOpen;

        public void ToggleChatPanel() => IsChatPanelOpen = !IsChatPanelOpen;

        /// <summary>Collapses the channel column into a narrow rail (persisted).</summary>
        public bool IsChannelsCollapsed
        {
            get => channelsCollapsed;
            set
            {
                if (!Set(ref channelsCollapsed, value)) return;
                if (value) IsChannelsOverlayOpen = false;
                OnPropertyChanged(nameof(IsChannelsExpanded));
                OnPropertyChanged(nameof(IsChannelsRailVisible));
                OnPropertyChanged(nameof(ChannelsToggleToolTip));
                config.Settings.ChannelsCollapsed = value;
                SaveDebounced();
            }
        }

        public bool IsChannelsExpanded => !channelsCollapsed && !isNarrowWorkspace;
        public bool IsChannelsRailVisible => channelsCollapsed || isNarrowWorkspace;

        /// <summary>Window width in DIPs at or above which the channel column may stay docked inline.</summary>
        public const double NarrowWorkspaceThreshold = 1120;

        public bool IsNarrowWorkspace => isNarrowWorkspace;

        /// <summary>Called by MainWindow on resize; narrow windows dock the channel column as a rail and float it on demand.</summary>
        public void SetWorkspaceWidth(double windowWidth)
        {
            bool narrow = windowWidth > 0 && windowWidth < NarrowWorkspaceThreshold;
            if (narrow == isNarrowWorkspace) return;
            isNarrowWorkspace = narrow;
            if (!narrow) IsChannelsOverlayOpen = false;
            OnPropertyChanged(nameof(IsNarrowWorkspace));
            OnPropertyChanged(nameof(IsChannelsExpanded));
            OnPropertyChanged(nameof(IsChannelsRailVisible));
            OnPropertyChanged(nameof(ChannelsToggleToolTip));
        }

        /// <summary>Transient channel drawer used only in narrow windows; never persisted.</summary>
        public bool IsChannelsOverlayOpen
        {
            get => isChannelsOverlayOpen;
            set
            {
                bool v = value && isNarrowWorkspace;
                if (!Set(ref isChannelsOverlayOpen, v)) return;
                OnPropertyChanged(nameof(ChannelsToggleToolTip));
            }
        }

        public string ChannelsToggleToolTip => isNarrowWorkspace
            ? (isChannelsOverlayOpen ? "关闭频道浮层" : "展开频道与成员")
            : (channelsCollapsed ? "展开频道与成员" : "收起频道与成员");

        public void CloseChannelsOverlay() => IsChannelsOverlayOpen = false;

        public void ToggleChannels()
        {
            if (isNarrowWorkspace)
            {
                IsChannelsOverlayOpen = !isChannelsOverlayOpen;
                return;
            }
            IsChannelsCollapsed = !IsChannelsCollapsed;
        }

        public bool IsVolumePopupOpen
        {
            get => isVolumePopupOpen;
            set
            {
                if (!Set(ref isVolumePopupOpen, value)) return;
                if (value && isMicPopupOpen) IsMicPopupOpen = false;
            }
        }

        /// <summary>Microphone settings popover on the connected dock, mirroring the volume popover.</summary>
        public bool IsMicPopupOpen
        {
            get => isMicPopupOpen;
            set
            {
                if (!Set(ref isMicPopupOpen, value)) return;
                if (value && isVolumePopupOpen) IsVolumePopupOpen = false;
            }
        }

        public double SavedWindowWidth => config.Settings.WindowWidth;
        public double SavedWindowHeight => config.Settings.WindowHeight;
        public double? SavedWindowLeft => config.Settings.WindowLeft;
        public double? SavedWindowTop => config.Settings.WindowTop;
        public bool SavedWindowMaximized => config.Settings.WindowMaximized;

        /// <summary>Persists the normal (restored) window bounds so multi-monitor moves survive restarts.</summary>
        public void SaveWindowPlacement(double? left, double? top, double width, double height, bool maximized)
        {
            if (loading) return;
            var st = config.Settings;
            if (!double.IsNaN(width) && !double.IsInfinity(width) && width >= 1000) st.WindowWidth = width;
            if (!double.IsNaN(height) && !double.IsInfinity(height) && height >= 560) st.WindowHeight = height;
            if (left.HasValue && top.HasValue && !double.IsNaN(left.Value) && !double.IsNaN(top.Value)
                && !double.IsInfinity(left.Value) && !double.IsInfinity(top.Value))
            {
                st.WindowLeft = left.Value;
                st.WindowTop = top.Value;
            }
            st.WindowMaximized = maximized;
            SaveDebounced();
        }

        // ================================================================== connection status

        public bool IsConnected => state == ConnectionState.Connected;
        public bool IsConnecting => state == ConnectionState.Connecting;
        public bool IsDisconnected => state == ConnectionState.Disconnected;

        public string ConnStatusText
        {
            get => connStatusText;
            private set => Set(ref connStatusText, value);
        }

        public string ConnStatusDetail
        {
            get => connStatusDetail;
            private set => Set(ref connStatusDetail, value);
        }

        public string ConnectButtonText => IsConnecting ? "正在连接…" : "连接";
        public bool CanConnect => !IsConnected && !IsConnecting && !isAutoReconnecting;

        /// <summary>Shown as a tooltip on the disabled connect button so "why can't I click" is always answerable.</summary>
        public string ConnectDisabledReason
        {
            get
            {
                if (IsConnected) return "已连接到服务器";
                if (IsConnecting) return "正在连接，请稍候或点击取消连接";
                if (isAutoReconnecting) return "正在自动重连，可点击“立即重连”或“取消”";
                if (string.IsNullOrWhiteSpace(connectHost)) return "请先填写服务器地址";
                if (!int.TryParse((connectPort ?? string.Empty).Trim(), out var p) || !ServerAddressResolver.IsValidPort(p))
                    return "端口需为 1–65535 之间的数字（TeamSpeak 默认 9987）";
                return "点击连接到服务器";
            }
        }

        // Connect progress steps: 1 解析地址 → 2 准备身份 → 3 验证并加入频道
        public int ConnectStep
        {
            get => connectStep;
            private set
            {
                int v = Math.Max(0, Math.Min(3, value));
                if (connectStep == v) return;
                connectStep = v;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ConnectStep1Active));
                OnPropertyChanged(nameof(ConnectStep2Active));
                OnPropertyChanged(nameof(ConnectStep3Active));
                OnPropertyChanged(nameof(ConnectStageText));
            }
        }

        public bool ConnectStep1Active => connectStep == 1;
        public bool ConnectStep2Active => connectStep == 2;
        public bool ConnectStep3Active => connectStep == 3;
        public string ConnectStageText => connectStep == 1 ? "正在解析服务器地址（1/3）"
            : connectStep == 2 ? "正在准备本机身份（2/3）"
            : connectStep == 3 ? "正在验证并加入频道（3/3）"
            : string.Empty;

        private void OnConnectProgress(string stage)
        {
            if (!IsConnecting) return;
            if (stage == "resolve") ConnectStep = 1;
            else if (stage == "identity") ConnectStep = 2;
            else if (stage == "auth") ConnectStep = 3;
        }

        private void OnServiceStateChanged(ConnectionState newState, string detail)
        {
            state = newState;
            OnPropertyChanged(nameof(IsConnected));
            OnPropertyChanged(nameof(IsConnecting));
            OnPropertyChanged(nameof(IsDisconnected));
            OnPropertyChanged(nameof(ConnectButtonText));
            OnPropertyChanged(nameof(CanConnect));
            OnPropertyChanged(nameof(ConnectDisabledReason));
            OnPropertyChanged(nameof(TransmitHint));
            OnPropertyChanged(nameof(MicStateText));
            OnPropertyChanged(nameof(OutputStateText));
            OnPropertyChanged(nameof(CanSendChat));
            OnPropertyChanged(nameof(CanSendChatReason));
            OnPropertyChanged(nameof(ChatHeaderHint));
            OnPropertyChanged(nameof(CanTestMic));
            OnPropertyChanged(nameof(CurrentChannelLabel));

            if (newState == ConnectionState.Connecting)
            {
                // Keep the form and progress steps unobstructed during a handshake; failures auto-expand the log.
                IsLogExpanded = false;
                IsMicPopupOpen = false;
                IsVolumePopupOpen = false;
                CloseChannelsOverlay();
                ConnStatusText = "正在连接…";
                ConnStatusDetail = string.IsNullOrEmpty(connectHost) ? "正在解析地址…" : connectHost;
                ConnectError = string.Empty;
                ConnectStep = 1;
                ChatMessages.Clear();
                ResetChatUnread();
                ChatInput = string.Empty;
                chatChannelId = -1;
                rejoinTimer.Stop();
                hotkey.SetSwallow(false);
                IsChannelPasswordOpen = false;
                pendingPasswordChannel = null;
                ChannelPasswordError = string.Empty;
            }
            else if (newState == ConnectionState.Connected)
            {
                var addr = service.ResolvedAddress;
                ConnStatusText = "已连接";
                ConnStatusDetail = string.IsNullOrEmpty(addr) ? connectHost : addr;
                // Give the conversation vertical room: the log folds into a one-line status strip.
                IsLogExpanded = false;
                ConnectError = string.Empty;
                ConnectStep = 0;
                // PTT key is only swallowed while we actually use PTT mode; in voice-activation
                // mode the key must remain available to other applications.
                hotkey.SetSwallow(isPttMode);
                // A pending mic test must never survive into a live session (auto-reconnect can
                // complete while the test was running on the settings page).
                if (isMicTestRunning)
                {
                    isMicTestRunning = false;
                    OnPropertyChanged(nameof(IsMicTestRunning));
                    OnPropertyChanged(nameof(MicTestButtonText));
                }
                ApplyAudioSettings();
                var inId = selectedInputDevice?.Id ?? string.Empty;
                var outId = selectedOutputDevice?.Id ?? string.Empty;
                // Opening WASAPI devices can take a moment; never do it on the UI thread.
                Task.Run(() => service.StartAudio(inId, outId));
                if (!qualityTimer.IsEnabled) qualityTimer.Start();
                if (rejoinChannelId > 0 && !rejoinTimer.IsEnabled) rejoinTimer.Start();
                UpdateQuality();
                SaveConfigNow();
            }
            else
            {
                IsMicPopupOpen = false;
                IsVolumePopupOpen = false;
                CloseChannelsOverlay();
                ConnStatusText = "未连接";
                ConnStatusDetail = "填写服务器地址开始";
                hotkey.SetSwallow(false);
                ResetHotkeyCapture();
                IsTransmitting = false;
                InputLevel = 0;
                PeakLevel = 0;
                rejoinTimer.Stop();
                IsChannelPasswordOpen = false;
                pendingPasswordChannel = null;
                ChannelPasswordError = string.Empty;
                Channels.Clear();
                Users.Clear();
                allUsers.Clear();
                SelectedUser = null;
                ChatMessages.Clear();
                ResetChatUnread();
                ChatInput = string.Empty;
                chatChannelId = -1;
                ConnectStep = 0;
                speakingUntil.Clear();
                pulseTimer.Stop();
                qualityTimer.Stop();
                audioRecoveryTimer.Stop();
                QualityText = "正在测量连接质量…";
                QualityShortText = "等待测量…";
                CurrentChannelLabel = "当前频道 · 未加入";
                if (!string.IsNullOrEmpty(detail) && detail.StartsWith("连接已断开", StringComparison.Ordinal))
                    ConnectError = detail;
            }
            NotifyReconnectUi();
            OnPropertyChanged(nameof(IsLogCompact));
            OnPropertyChanged(nameof(ChannelsHeader));
            OnPropertyChanged(nameof(UsersHeader));
            OnPropertyChanged(nameof(UsersTitle));
        }

        // ================================================================== auto reconnect

        public bool IsAutoReconnecting
        {
            get => isAutoReconnecting;
            private set
            {
                if (!Set(ref isAutoReconnecting, value)) return;
                OnPropertyChanged(nameof(CanConnect));
                OnPropertyChanged(nameof(CanTestMic));
                OnPropertyChanged(nameof(CanReconnectNow));
                OnPropertyChanged(nameof(ShowConnectError));
                OnPropertyChanged(nameof(ConnectDisabledReason));
                NotifyReconnectUi();
            }
        }

        public bool CanReconnectNow => isAutoReconnecting && !IsConnecting;
        public bool ShowConnectError => HasConnectError && !isAutoReconnecting;

        public string ReconnectAttemptText
        {
            get
            {
                if (!isAutoReconnecting) return string.Empty;
                int n = reconnectHandshaking || IsConnecting ? reconnectAttempt : reconnectPlannedAttempt;
                return n > 0 ? "第 " + n + " 次自动重连" : "自动重连";
            }
        }

        public string ReconnectCountdownText
        {
            get
            {
                if (!isAutoReconnecting) return string.Empty;
                if (reconnectHandshaking || IsConnecting) return "正在尝试连接…";
                var remain = (int)Math.Ceiling((reconnectNextAttemptUtc - DateTime.UtcNow).TotalSeconds);
                if (remain < 0) remain = 0;
                return remain + " 秒后重试";
            }
        }

        private void NotifyReconnectUi()
        {
            OnPropertyChanged(nameof(CanReconnectNow));
            OnPropertyChanged(nameof(ReconnectAttemptText));
            OnPropertyChanged(nameof(ReconnectCountdownText));
            OnPropertyChanged(nameof(ShowConnectError));
        }

        /// <summary>Skips the remaining back-off delay and tries to reconnect immediately.</summary>
        public void RetryReconnectNow()
        {
            if (!isAutoReconnecting || IsConnecting) return;
            var wait = reconnectWaitCts;
            reconnectNextAttemptUtc = DateTime.MinValue;
            try { wait?.Cancel(); } catch { }
            OnPropertyChanged(nameof(ReconnectCountdownText));
        }

        /// <summary>Cancels an in-flight automatic reconnect (user clicked "取消自动重连").</summary>
        public void CancelAutoReconnect()
        {
            CancelAutoReconnectInternal();
            ConnectError = "已取消自动重连。";
        }

        private void CancelAutoReconnectInternal()
        {
            bool wasAuto = isAutoReconnecting;
            userRequestedDisconnect = true;
            var cts = reconnectCts;
            reconnectCts = null;
            try { cts?.Cancel(); } catch { }
            var wait = reconnectWaitCts;
            reconnectWaitCts = null;
            try { wait?.Cancel(); } catch { }
            try { reconnectCountdownTimer.Stop(); } catch { }
            reconnectAttempt = 0;
            reconnectPlannedAttempt = 0;
            reconnectHandshaking = false;
            IsAutoReconnecting = false;
            ClearRejoin(null);
            // Abort an in-flight reconnect handshake so the user is not stuck waiting for the 15 s timeout.
            if (wasAuto && IsConnecting && !shuttingDown) _ = service.DisconnectAsync();
        }

        private void OnUnexpectedDisconnect(string reason, bool canReconnect)
        {
            ConnectError = string.IsNullOrEmpty(reason) ? "连接已断开" : "连接已断开：" + reason;
            if (shuttingDown || userRequestedDisconnect || IsConnected || IsConnecting) return;

            // Remember where we were so the client can return to the same channel after reconnecting.
            // If a previous rejoin is still pending, keep the original target instead of the default
            // channel we were placed in by the reconnect.
            int target = rejoinChannelId > 0 ? rejoinChannelId : lastChannelId;
            string pwd = rejoinChannelId > 0 ? rejoinChannelPassword : lastChannelPassword;
            if (target > 0)
            {
                rejoinChannelId = target;
                rejoinChannelPassword = pwd;
                rejoinJoinInFlight = false;
                rejoinDeadlineUtc = DateTime.UtcNow.AddSeconds(15);
                rejoinNextAttemptUtc = DateTime.MinValue;
            }

            if (!canReconnect)
            {
                AppLog.Info("该断开原因不属于网络中断，不进行自动重连。");
                return;
            }
            StartAutoReconnect(reason);
        }

        private void StartAutoReconnect(string reason)
        {
            var cts = new CancellationTokenSource();
            reconnectCts = cts;
            reconnectAttempt = 0;
            reconnectPlannedAttempt = 0;
            reconnectHandshaking = false;
            IsAutoReconnecting = true;
            _ = AutoReconnectLoopAsync(cts.Token, reason);
        }

        private async Task AutoReconnectLoopAsync(CancellationToken ct, string reason)
        {
            int[] delaysMs = { 2000, 4000, 8000, 15000, 30000 };
            while (!ct.IsCancellationRequested && !shuttingDown && !userRequestedDisconnect)
            {
                int planned = reconnectAttempt + 1;
                int delay = delaysMs[Math.Min(reconnectAttempt, delaysMs.Length - 1)];
                reconnectPlannedAttempt = planned;
                reconnectHandshaking = false;
                reconnectNextAttemptUtc = DateTime.UtcNow.AddMilliseconds(delay);
                NotifyReconnectUi();
                if (!reconnectCountdownTimer.IsEnabled) reconnectCountdownTimer.Start();

                // A linked token lets "立即重连" cancel only this back-off wait without stopping the loop.
                var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                reconnectWaitCts = waitCts;
                try { await Task.Delay(delay, waitCts.Token); }
                catch (OperationCanceledException) { }
                if (ReferenceEquals(reconnectWaitCts, waitCts)) reconnectWaitCts = null;
                try { waitCts.Dispose(); } catch { }
                if (ct.IsCancellationRequested || shuttingDown || userRequestedDisconnect) break;
                if (IsConnected || IsConnecting) break;

                reconnectAttempt = planned;
                reconnectHandshaking = true;
                reconnectNextAttemptUtc = DateTime.MinValue;
                reconnectCountdownTimer.Stop();
                NotifyReconnectUi();

                // Never begin a live connection while a local microphone test is running (or still starting).
                if (isMicTestRunning || Volatile.Read(ref micTestBusy) != 0)
                {
                    try { await StopMicTestAsync(false); } catch { }
                    if (ct.IsCancellationRequested || shuttingDown || userRequestedDisconnect) break;
                }

                string host;
                int port;
                string pwd;
                string nick;
                if (!string.IsNullOrEmpty(sessionHost))
                {
                    host = sessionHost;
                    port = sessionPort;
                    pwd = sessionPassword;
                    nick = sessionNickname;
                }
                else
                {
                    host = ServerAddressResolver.CleanHost(connectHost ?? string.Empty);
                    if (!int.TryParse((connectPort ?? string.Empty).Trim(), out port) || !ServerAddressResolver.IsValidPort(port)) port = 9987;
                    pwd = connectPassword;
                    nick = string.IsNullOrWhiteSpace(connectNickname) ? defaultNickname : connectNickname.Trim();
                }
                AppLog.Info("[自动重连] 第 " + reconnectAttempt + " 次尝试连接 " + host + ":" + port + " …");

                var result = await service.ConnectAsync(host, port, pwd, nick);
                if (ct.IsCancellationRequested || shuttingDown || userRequestedDisconnect) break;
                if (result.Ok)
                {
                    AppLog.Ok("[自动重连] 连接成功。");
                    reconnectHandshaking = false;
                    reconnectCountdownTimer.Stop();
                    IsAutoReconnecting = false;
                    reconnectAttempt = 0;
                    reconnectPlannedAttempt = 0;
                    if (ReferenceEquals(reconnectCts, null) || reconnectCts.Token == ct) reconnectCts = null;
                    NotifyReconnectUi();
                    return;
                }
                AppLog.Warn("[自动重连] 第 " + reconnectAttempt + " 次失败：" + result.Message);
                reconnectHandshaking = false;
            }

            try { reconnectCountdownTimer.Stop(); } catch { }
            reconnectHandshaking = false;
            reconnectAttempt = 0;
            reconnectPlannedAttempt = 0;
            if (reconnectCts != null && reconnectCts.Token == ct) reconnectCts = null;
            if (!IsConnected && !IsConnecting) IsAutoReconnecting = false;
            NotifyReconnectUi();
        }

        private void ClearRejoin(string logInfo)
        {
            rejoinTimer?.Stop();
            rejoinChannelId = -1;
            rejoinChannelPassword = null;
            rejoinJoinInFlight = false;
            rejoinDeadlineUtc = default;
            rejoinNextAttemptUtc = default;
            if (logInfo != null) AppLog.Info(logInfo);
        }

        private void OnRejoinTick()
        {
            if (rejoinChannelId <= 0 || !IsConnected)
            {
                rejoinTimer.Stop();
                return;
            }
            if (snapshot != null)
            {
                TryRejoinFromSnapshot(snapshot);
            }
            else if (DateTime.UtcNow > rejoinDeadlineUtc)
            {
                AppLog.Warn("等待服务器频道列表超时，已停留在当前频道。");
                ClearRejoin(null);
            }
        }

        private void TryRejoinFromSnapshot(ServerSnapshot snap)
        {
            if (snap == null || rejoinChannelId <= 0 || rejoinJoinInFlight || !IsConnected) return;
            if (DateTime.UtcNow < rejoinNextAttemptUtc) return;
            if (snap.CurrentChannelId == rejoinChannelId)
            {
                ClearRejoin("已自动回到掉线前的频道。");
                return;
            }

            var target = snap.Channels?.FirstOrDefault(c => c.Id == rejoinChannelId);
            if (target == null)
            {
                if (DateTime.UtcNow > rejoinDeadlineUtc)
                {
                    AppLog.Warn("原频道已不在服务器频道列表中，已停留在当前频道。");
                    ClearRejoin(null);
                }
                return;
            }
            if (target.HasPassword && string.IsNullOrEmpty(rejoinChannelPassword))
            {
                AppLog.Warn("原频道需要密码，无法自动返回，已停留在当前频道。");
                ClearRejoin(null);
                return;
            }

            int cid = rejoinChannelId;
            string pwd = rejoinChannelPassword;
            rejoinJoinInFlight = true;
            _ = RejoinChannelAttemptAsync(cid, pwd);
        }

        private async Task RejoinChannelAttemptAsync(int channelId, string password)
        {
            string error = null;
            try
            {
                error = await service.JoinChannelWithErrorAsync(channelId, password);
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            rejoinJoinInFlight = false;
            if (rejoinChannelId != channelId) return;

            if (error == null)
            {
                ClearRejoin("已自动回到掉线前的频道。");
                return;
            }
            if (DateTime.UtcNow > rejoinDeadlineUtc)
            {
                AppLog.Warn("自动返回原频道失败（" + error + "），已停留在当前频道。");
                ClearRejoin(null);
            }
            else
            {
                rejoinNextAttemptUtc = DateTime.UtcNow.AddMilliseconds(1500);
                AppLog.Warn("自动返回原频道未成功，稍后重试：" + error);
            }
        }

        // ================================================================== connection quality

        public string QualityText
        {
            get => qualityText;
            private set => Set(ref qualityText, value ?? string.Empty);
        }

        /// <summary>Compact badge text for the header; full detail stays in QualityText (popover).</summary>
        public string QualityShortText
        {
            get => qualityShortText;
            private set => Set(ref qualityShortText, value ?? string.Empty);
        }

        private void UpdateQuality()
        {
            if (!IsConnected)
            {
                QualityText = "正在测量连接质量…";
                QualityShortText = "等待测量…";
                return;
            }
            var st = service.GetConnectionStats();
            if (!st.HasPing)
            {
                QualityText = "正在测量连接质量…";
                QualityShortText = "测量中…";
                return;
            }
            double upKbps = st.OutSpeechBytesPerSecond * 8.0 / 1000.0;
            double downKbps = st.InSpeechBytesPerSecond * 8.0 / 1000.0;
            QualityText = "延迟 " + Math.Round(st.PingMs) + " ms · 抖动 " + Math.Round(st.JitterMs) + " ms · 丢包 "
                          + st.PacketLossPercent.ToString("0.0") + "% · 上行 " + Math.Round(upKbps) + " kbps · 下行 "
                          + Math.Round(downKbps) + " kbps";
            QualityShortText = "延迟 " + Math.Round(st.PingMs) + " ms · 丢包 " + st.PacketLossPercent.ToString("0.0") + "%";
        }

        // ================================================================== audio device recovery

        private void OnAudioDeviceLost(bool input)
        {
            if (shuttingDown) return;
            if (!IsConnected)
            {
                if (input && isMicTestRunning) _ = RestartMicTestAsync("麦克风设备已断开，正在重启试音…");
                return;
            }
            AppLog.Warn(input ? "麦克风设备已断开，正在自动恢复音频…" : "扬声器设备已断开，正在自动恢复音频…");
            ScheduleAudioRecovery();
        }

        private void OnAudioDevicesChanged()
        {
            if (shuttingDown) return;
            RefreshDevicesQuietly();
            if (isMicTestRunning) _ = RestartMicTestAsync("检测到音频设备变化，正在重启试音…");
            // Whether the live session must restart is decided by RefreshDevicesAsync after
            // comparing the resolved input/output endpoints (including default-device changes).
        }

        private void ScheduleAudioRecovery()
        {
            if (!IsConnected) return;
            audioRecoveryTimer.Stop();
            audioRecoveryTimer.Start();
        }

        // ================================================================== connect form

        public string ConnectHost
        {
            get => connectHost;
            set
            {
                if (Set(ref connectHost, value ?? string.Empty))
                {
                    SaveDebounced();
                    OnPropertyChanged(nameof(ConnectDisabledReason));
                }
            }
        }

        public string ConnectPort
        {
            get => connectPort;
            set
            {
                if (Set(ref connectPort, value ?? string.Empty))
                {
                    SaveDebounced();
                    OnPropertyChanged(nameof(ConnectDisabledReason));
                }
            }
        }

        public string ConnectPassword
        {
            get => connectPassword;
            set => Set(ref connectPassword, value ?? string.Empty);
        }

        public string ConnectNickname
        {
            get => connectNickname;
            set { if (Set(ref connectNickname, value ?? string.Empty)) SaveDebounced(); }
        }

        public bool SaveConnection
        {
            get => saveConnection;
            set => Set(ref saveConnection, value);
        }

        public string ConnectError
        {
            get => connectError;
            private set
            {
                var v = value ?? string.Empty;
                if (!Set(ref connectError, v)) return;
                ClassifyConnectError(v);
                OnPropertyChanged(nameof(HasConnectError));
                OnPropertyChanged(nameof(ShowConnectError));
            }
        }

        public bool HasConnectError => !string.IsNullOrEmpty(connectError);

        public string ConnectErrorTitle
        {
            get => connectErrorTitle;
            private set => Set(ref connectErrorTitle, value ?? string.Empty);
        }

        public string ConnectErrorHint
        {
            get => connectErrorHint;
            private set => Set(ref connectErrorHint, value ?? string.Empty);
        }

        /// <summary>Maps a raw connection error to a clear title plus a concrete troubleshooting hint.</summary>
        private void ClassifyConnectError(string msg)
        {
            var m = msg ?? string.Empty;
            if (m.Length == 0)
            {
                ConnectErrorTitle = string.Empty;
                ConnectErrorHint = string.Empty;
                return;
            }
            if (m.IndexOf("取消", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                ConnectErrorTitle = "已取消连接";
                ConnectErrorHint = "可重新填写服务器信息并再次点击连接。";
            }
            else if (m.IndexOf("无法解析", StringComparison.OrdinalIgnoreCase) >= 0
                     || m.IndexOf("解析服务器地址", StringComparison.OrdinalIgnoreCase) >= 0
                     || m.IndexOf("域名", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                ConnectErrorTitle = "无法解析服务器地址";
                ConnectErrorHint = "检查域名拼写；也可以直接填写服务器 IP，或在地址中带上端口（如 example.com:9987）。";
            }
            else if (m.IndexOf("密码", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                ConnectErrorTitle = "服务器密码不正确";
                ConnectErrorHint = "密码区分大小写；如果服务器未设置密码，请留空后重试。";
            }
            else if (m.IndexOf("端口无效", StringComparison.OrdinalIgnoreCase) >= 0
                     || m.IndexOf("端口需为", StringComparison.OrdinalIgnoreCase) >= 0
                     || m.IndexOf("端口不正确", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                ConnectErrorTitle = "端口无效或被拒绝";
                ConnectErrorHint = "端口需为 1–65535 之间的数字；TeamSpeak 语音默认使用 UDP 9987。";
            }
            else if (m.IndexOf("拒绝", StringComparison.OrdinalIgnoreCase) >= 0
                     || m.IndexOf("封禁", StringComparison.OrdinalIgnoreCase) >= 0
                     || m.IndexOf("已满", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                ConnectErrorTitle = "服务器拒绝了连接";
                ConnectErrorHint = "可能原因：IP 被服务器封禁、服务器人数已满或端口不对。请联系服务器管理员或稍后重试。";
            }
            else if (m.IndexOf("超时", StringComparison.OrdinalIgnoreCase) >= 0
                     || m.IndexOf("关闭", StringComparison.OrdinalIgnoreCase) >= 0
                     || m.IndexOf("不可达", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                ConnectErrorTitle = "无法连接服务器";
                ConnectErrorHint = "确认服务器在线、端口正确（默认 9987），并检查本机防火墙或路由器是否允许 UDP 流量。";
            }
            else if (m.IndexOf("断开", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                ConnectErrorTitle = "连接已断开";
                ConnectErrorHint = "检查网络后重新连接；若开启了自动重连，客户端会自动尝试恢复。";
            }
            else
            {
                ConnectErrorTitle = "连接失败";
                ConnectErrorHint = "请核对服务器地址、端口、密码与昵称后重试，详细原因可展开底部运行日志查看。";
            }
        }

        public async Task ConnectAsync()
        {
            if (!CanConnect) return;
            CancelAutoReconnectInternal();
            userRequestedDisconnect = false;
            connectCancelledByUser = false;
            ClearRejoin(null);
            lastChannelId = -1;
            lastChannelPassword = null;
            ConnectError = string.Empty;

            var rawHost = ServerAddressResolver.CleanHost(connectHost ?? string.Empty);
            if (rawHost.Length == 0)
            {
                ConnectError = "请输入服务器地址。";
                return;
            }

            int port;
            if (!int.TryParse((connectPort ?? string.Empty).Trim(), out port) || !ServerAddressResolver.IsValidPort(port))
            {
                ConnectError = "端口无效，请输入 1–65535 之间的数字（TeamSpeak 默认端口为 9987）。";
                return;
            }

            // If the host box contains "host:port", let the resolver split it and keep the UI consistent.
            if (ServerAddressResolver.TrySplitHostPort(rawHost, out var splitHost, out var splitPort))
            {
                ConnectHost = splitHost;
                ConnectPort = splitPort.ToString();
                port = splitPort;
            }

            var nick = string.IsNullOrWhiteSpace(connectNickname) ? defaultNickname : connectNickname.Trim();
            // Lock the effective connection parameters for auto-reconnect before we go online.
            sessionHost = ConnectHost;
            sessionPort = port;
            sessionPassword = connectPassword;
            sessionNickname = nick;
            if (isMicTestRunning) await StopMicTestAsync();
            var result = await service.ConnectAsync(ConnectHost, port, connectPassword, nick);
            if (!result.Ok)
            {
                if (connectCancelledByUser)
                {
                    // The user explicitly cancelled; do not present the abort as a failure.
                    connectCancelledByUser = false;
                    ConnectError = string.Empty;
                    return;
                }
                ConnectError = result.Message;
                // Keep the log collapsed by default: the structured error card above already shows the
                // reason and a hint, and expanding the log would push it below the fold.
                return;
            }
            connectCancelledByUser = false;

            ConnStatusDetail = string.IsNullOrEmpty(service.ResolvedAddress) ? ConnectHost + ":" + port : service.ResolvedAddress;
            CurrentPage = 0;

            if (SaveConnection)
                SaveCurrentAsProfileIfNew();
        }

        private void SaveCurrentAsProfileIfNew()
        {
            var host = ServerAddressResolver.CleanHost(ConnectHost);
            int port;
            int.TryParse(ConnectPort, out port);
            if (port <= 0) port = 9987;
            if (config.Servers.Any(p => string.Equals(p.Host, host, StringComparison.OrdinalIgnoreCase) && p.Port == port))
                return;

            config.Servers.Add(new ServerProfile
            {
                Name = host,
                Host = host,
                Port = port,
                Password = ConnectPassword,
                Nickname = string.IsNullOrWhiteSpace(ConnectNickname) ? defaultNickname : ConnectNickname.Trim()
            });
            SaveConfigNow();
            ReloadProfiles();
            AppLog.Info("已保存到常用服务器：" + host + ":" + port);
        }

        /// <summary>Aborts an in-progress manual connection attempt.</summary>
        public async Task CancelConnectAsync()
        {
            if (!IsConnecting) return;
            connectCancelledByUser = true;
            try { await service.DisconnectAsync(); }
            catch (Exception ex) { AppLog.Warn("取消连接时出现异常：" + ex.Message); }
        }

        public async Task DisconnectAsync()
        {
            userRequestedDisconnect = true;
            connectCancelledByUser = false;
            CancelAutoReconnectInternal();
            ConnectError = string.Empty;
            lastChannelId = -1;
            lastChannelPassword = null;
            ClearRejoin(null);
            await service.DisconnectAsync();
        }

        // ================================================================== server snapshot / channels / users

        public ObservableCollection<ChannelNode> Channels { get; } = new ObservableCollection<ChannelNode>();
        public ObservableCollection<UserInfo> Users { get; } = new ObservableCollection<UserInfo>();

        public string ChannelsHeader => Channels.Count + " 个频道 · " + (snapshot?.Users?.Count ?? 0) + " 人在线";
        // 标题只显示数量；频道与成员已合并到同一列，不再有单独的在线用户筛选。
        public string UsersHeader => Users.Count.ToString();
        public string UsersTitle => "在线用户 · " + Users.Count;
        public string UsersEmptyText => showAllUsers ? "服务器上暂无在线用户" : "这个频道还没有其他人";

        /// <summary>Current channel shown as a compact chip beside the server name in the header.</summary>
        public string CurrentChannelLabel
        {
            get => currentChannelLabel;
            private set => Set(ref currentChannelLabel, value ?? string.Empty);
        }

        public string ServerName
        {
            get => serverName;
            private set => Set(ref serverName, value);
        }

        public string ServerMeta
        {
            get => serverMeta;
            private set => Set(ref serverMeta, value);
        }

        public UserInfo SelectedUser
        {
            get => selectedUser;
            set
            {
                var old = selectedUser;
                if (!Set(ref selectedUser, value)) return;
                if (old != null) old.IsSelected = false;
                if (value != null) value.IsSelected = true;
                OnPropertyChanged(nameof(HasSelectedUser));
                // Closing the profile drawer reveals the chat again; treat what is visible as read.
                if (selectedUser == null && chatPanelOpen && chatAtBottom) MarkChatRead();
            }
        }

        public bool HasSelectedUser => selectedUser != null;

        public void ClearSelectedUser() => SelectedUser = null;

        public bool ShowAllUsers
        {
            get => showAllUsers;
            set
            {
                if (!Set(ref showAllUsers, value)) return;
                OnPropertyChanged(nameof(ShowCurrentOnly));
                OnPropertyChanged(nameof(UsersEmptyText));
                RebuildVisibleUsers();
            }
        }

        public bool ShowCurrentOnly
        {
            get => !showAllUsers;
            set => ShowAllUsers = !value;
        }

        public void SetUserFilter(bool all)
        {
            ShowAllUsers = all;
        }

        private void OnSnapshotChanged(ServerSnapshot snap)
        {
            snapshot = snap;
            ServerName = string.IsNullOrWhiteSpace(snap.ServerName) ? "TeamSpeak 服务器" : snap.ServerName;
            var online = snap.Users.Count;
            ServerMeta = (string.IsNullOrEmpty(snap.Address) ? string.Empty : snap.Address + " · ") + online + " 人在线"
                         + (snap.MaxClients > 0 ? " / 上限 " + snap.MaxClients : string.Empty);

            if (snap.CurrentChannelId > 0) lastChannelId = snap.CurrentChannelId;

            // After an automatic reconnect, move back into the channel we were in before the drop.
            // Snapshots and the 1 s retry timer both drive this until it succeeds or expires.
            if (rejoinChannelId > 0) TryRejoinFromSnapshot(snap);

            SyncChannels(snap.Channels);
            OnPropertyChanged(nameof(ChannelsHeader));
            var currentChannel = snap.Channels?.FirstOrDefault(c => c.Id == snap.CurrentChannelId);
            CurrentChannelLabel = "当前频道 · " + (currentChannel != null && !string.IsNullOrWhiteSpace(currentChannel.Name) ? currentChannel.Name : "未加入");

            allUsers = snap.Users ?? new List<UserInfo>();
            foreach (var u in allUsers)
            {
                bool speaking = service.IsSpeaking(u.Id);
                u.Speaking = speaking;
                if (speaking)
                {
                    speakingUntil[u.Id] = DateTime.UtcNow.AddMilliseconds(600);
                    EnsureSpeakingTimer();
                }
            }

            int selectedId = SelectedUser?.Id ?? -1;
            RebuildVisibleUsers(selectedId);

            // Public chat belongs to one channel: clear the transcript when the channel changes.
            if (chatChannelId != snap.CurrentChannelId)
            {
                if (chatChannelId != -1)
                {
                    ChatMessages.Clear();
                    ResetChatUnread();
                }
                chatChannelId = snap.CurrentChannelId;
                ChatInput = string.Empty;
            }
            OnPropertyChanged(nameof(ChatHeaderHint));
        }

        private void SyncChannels(List<ChannelNode> source)
        {
            int count = source?.Count ?? 0;
            int common = Math.Min(Channels.Count, count);
            for (int i = 0; i < common; i++)
            {
                if (!ChannelEquals(Channels[i], source[i])) Channels[i] = source[i];
            }
            while (Channels.Count > count) Channels.RemoveAt(Channels.Count - 1);
            for (int i = common; i < count; i++) Channels.Add(source[i]);
        }

        private static bool ChannelEquals(ChannelNode a, ChannelNode b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.Id == b.Id && a.Depth == b.Depth && a.Occupancy == b.Occupancy
                   && a.HasPassword == b.HasPassword && a.IsCurrent == b.IsCurrent
                   && a.IsSubscribed == b.IsSubscribed
                   && string.Equals(a.Name, b.Name, StringComparison.Ordinal)
                   && string.Equals(a.Topic, b.Topic, StringComparison.Ordinal)
                   && ChannelUsersEqual(a.Users, b.Users);
        }

        private static bool ChannelUsersEqual(List<UserInfo> a, List<UserInfo> b)
        {
            int countA = a?.Count ?? 0;
            int countB = b?.Count ?? 0;
            if (countA != countB) return false;
            for (int i = 0; i < countA; i++)
            {
                if (!UserEquals(a[i], b[i])) return false;
            }
            return true;
        }

        private static bool UserEquals(UserInfo a, UserInfo b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.Id == b.Id && a.ChannelId == b.ChannelId && a.IsSelf == b.IsSelf
                   && a.InputMuted == b.InputMuted && a.OutputMuted == b.OutputMuted
                   && a.Away == b.Away && a.Recording == b.Recording
                   && a.PrioritySpeaker == b.PrioritySpeaker && a.Commander == b.Commander
                   && a.Speaking == b.Speaking
                   && string.Equals(a.Name, b.Name, StringComparison.Ordinal)
                   && string.Equals(a.ChannelName, b.ChannelName, StringComparison.Ordinal)
                   && string.Equals(a.AwayMessage, b.AwayMessage, StringComparison.Ordinal)
                   && string.Equals(a.Version, b.Version, StringComparison.Ordinal)
                   && string.Equals(a.Platform, b.Platform, StringComparison.Ordinal)
                   && string.Equals(a.Description, b.Description, StringComparison.Ordinal)
                   && string.Equals(a.ClientType, b.ClientType, StringComparison.Ordinal)
                   && string.Equals(a.Groups, b.Groups, StringComparison.Ordinal)
                   && string.Equals(a.Country, b.Country, StringComparison.Ordinal)
                   && string.Equals(a.Uid, b.Uid, StringComparison.Ordinal)
                   && string.Equals(a.StatusSummary, b.StatusSummary, StringComparison.Ordinal);
        }

        private void RebuildVisibleUsers(int preferSelectedId = -1)
        {
            if (preferSelectedId < 0 && SelectedUser != null) preferSelectedId = SelectedUser.Id;
            int currentChannel = snapshot?.CurrentChannelId ?? 0;

            List<UserInfo> source;
            if (showAllUsers)
            {
                source = allUsers;
            }
            else
            {
                source = new List<UserInfo>();
                for (int i = 0; i < allUsers.Count; i++)
                {
                    if (allUsers[i].ChannelId == currentChannel) source.Add(allUsers[i]);
                }
            }

            // In-place merge: replace only entries whose visible fields changed, so the ListBox
            // does not recreate every row on each server notification.
            int count = source.Count;
            int common = Math.Min(Users.Count, count);
            for (int i = 0; i < common; i++)
            {
                if (!UserEquals(Users[i], source[i])) Users[i] = source[i];
            }
            while (Users.Count > count) Users.RemoveAt(Users.Count - 1);
            for (int i = common; i < count; i++) Users.Add(source[i]);

            if (preferSelectedId >= 0)
            {
                var selected = Users.FirstOrDefault(u => u.Id == preferSelectedId);
                if (!ReferenceEquals(SelectedUser, selected)) SelectedUser = selected;
            }
            else if (SelectedUser != null)
            {
                SelectedUser = null;
            }

            OnPropertyChanged(nameof(UsersHeader));
            OnPropertyChanged(nameof(UsersTitle));
            OnPropertyChanged(nameof(UsersEmptyText));
        }

        public async Task JoinChannelAsync(ChannelNode node)
        {
            if (!IsConnected || node == null || node.IsCurrent) return;
            if (node.HasPassword)
            {
                pendingPasswordChannel = node;
                ChannelPasswordTargetName = node.Name;
                ChannelPasswordText = string.Empty;
                ChannelPasswordError = string.Empty;
                IsChannelPasswordOpen = true;
                return;
            }
            await JoinChannelCoreAsync(node.Id, null);
        }

        private async Task JoinChannelCoreAsync(int channelId, string password)
        {
            var error = await service.JoinChannelWithErrorAsync(channelId, password);
            if (error == null)
            {
                lastChannelPassword = password;
                ClearRejoin(null);
            }
            else
            {
                ConnectError = string.Empty;
                IsLogExpanded = true;
            }
        }

        public bool IsChannelPasswordOpen
        {
            get => isChannelPasswordOpen;
            set => Set(ref isChannelPasswordOpen, value);
        }

        public string ChannelPasswordTargetName
        {
            get => channelPasswordTargetName;
            private set => Set(ref channelPasswordTargetName, value);
        }

        public string ChannelPasswordText
        {
            get => channelPasswordText;
            set => Set(ref channelPasswordText, value ?? string.Empty);
        }

        public string ChannelPasswordError
        {
            get => channelPasswordError;
            private set
            {
                if (Set(ref channelPasswordError, value ?? string.Empty))
                    OnPropertyChanged(nameof(HasChannelPasswordError));
            }
        }

        public bool HasChannelPasswordError => !string.IsNullOrEmpty(channelPasswordError);

        public bool IsChannelJoinBusy
        {
            get => isChannelJoinBusy;
            private set
            {
                if (!Set(ref isChannelJoinBusy, value)) return;
                OnPropertyChanged(nameof(CanConfirmChannelPassword));
                OnPropertyChanged(nameof(CanCancelChannelPassword));
                OnPropertyChanged(nameof(ConfirmChannelPasswordText));
            }
        }

        public bool CanConfirmChannelPassword => !isChannelJoinBusy;
        public bool CanCancelChannelPassword => !isChannelJoinBusy;
        public string ConfirmChannelPasswordText => isChannelJoinBusy ? "正在进入…" : "进入频道";

        public async Task ConfirmChannelPasswordAsync()
        {
            if (isChannelJoinBusy) return;
            var node = pendingPasswordChannel;
            if (node == null)
            {
                IsChannelPasswordOpen = false;
                return;
            }

            IsChannelJoinBusy = true;
            ChannelPasswordError = string.Empty;
            try
            {
                string error;
                try
                {
                    error = await service.JoinChannelWithErrorAsync(node.Id, ChannelPasswordText);
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }

                if (error == null)
                {
                    lastChannelPassword = ChannelPasswordText;
                    pendingPasswordChannel = null;
                    ChannelPasswordText = string.Empty;
                    ChannelPasswordError = string.Empty;
                    IsChannelPasswordOpen = false;
                    ClearRejoin(null);
                }
                else
                {
                    IsLogExpanded = true;
                    ChannelPasswordError = error.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0
                        ? "频道密码不正确，请重新输入。"
                        : "无法进入频道：" + error;
                }
            }
            finally
            {
                IsChannelJoinBusy = false;
            }
        }

        public void CancelChannelPassword()
        {
            if (isChannelJoinBusy) return;
            IsChannelPasswordOpen = false;
            pendingPasswordChannel = null;
            ChannelPasswordError = string.Empty;
            ChannelPasswordText = string.Empty;
        }

        // ================================================================== speaking indicator

        private void EnsureSpeakingTimer()
        {
            if (!pulseTimer.IsEnabled) pulseTimer.Start();
        }

        private void OnSpeakerActive(int clientId)
        {
            UserInfo user = null;
            for (int i = 0; i < Users.Count; i++)
            {
                if (Users[i].Id == clientId) { user = Users[i]; break; }
            }
            if (user == null) return;
            user.Speaking = true;
            speakingUntil[clientId] = DateTime.UtcNow.AddMilliseconds(550);
            EnsureSpeakingTimer();
        }

        private void PulseSpeaking()
        {
            if (speakingUntil.Count == 0)
            {
                pulseTimer.Stop();
                return;
            }
            var now = DateTime.UtcNow;
            List<int> expired = null;
            foreach (var kv in speakingUntil)
            {
                if (kv.Value <= now)
                {
                    if (expired == null) expired = new List<int>();
                    expired.Add(kv.Key);
                }
            }
            if (expired == null) return;
            foreach (var id in expired)
            {
                speakingUntil.Remove(id);
                if (service.IsSpeaking(id)) continue;
                for (int i = 0; i < Users.Count; i++)
                    if (Users[i].Id == id) Users[i].Speaking = false;
                for (int i = 0; i < allUsers.Count; i++)
                    if (allUsers[i].Id == id) allUsers[i].Speaking = false;
            }
            if (speakingUntil.Count == 0) pulseTimer.Stop();
        }

        // ================================================================== audio controls

        public void ApplyAudioSettings()
        {
            try
            {
                var a = service.Audio;
                a.MicMuted = micMuted;
                a.OutputMuted = outputMuted;
                a.MicGain = micGainPercent / 100.0;
                a.OutputVolume = outputVolumePercent / 100.0;
                a.Mode = isPttMode ? VoiceMode.PushToTalk : VoiceMode.VoiceActivation;
                a.VadThresholdDb = vadThreshold;
                a.VadHoldMs = (int)Math.Round(vadHoldMs);
                a.NoiseSuppression = noiseSuppression;
            }
            catch (Exception ex)
            {
                AppLog.Warn("应用音频设置失败：" + ex.Message);
            }
        }

        /// <summary>Restarts capture/playback off the UI thread (device switch, hot-plug recovery).</summary>
        private Task RestartAudioCoreAsync()
        {
            if (!IsConnected) return Task.CompletedTask;
            ApplyAudioSettings();
            var inId = selectedInputDevice?.Id ?? string.Empty;
            var outId = selectedOutputDevice?.Id ?? string.Empty;
            // StartAudio stops the existing pipeline itself; Ts3ClientService serialises all audio
            // transitions and ignores stale requests, so overlapping recoveries cannot fight.
            return Task.Run(() => service.StartAudio(inId, outId));
        }

        private void RestartAudioIfConnected()
        {
            if (!IsConnected) return;
            _ = RestartAudioCoreAsync();
        }

        // ================================================================== microphone test

        public bool IsMicTestRunning => isMicTestRunning;
        public bool CanTestMic => !IsConnected && !IsConnecting && !isAutoReconnecting;
        public string MicTestButtonText => isMicTestRunning ? "停止测试" : "开始测试";

        public async Task ToggleMicTestAsync()
        {
            if (!CanTestMic) return;
            if (isMicTestRunning)
            {
                await StopMicTestAsync();
                return;
            }
            if (Interlocked.Exchange(ref micTestBusy, 1) != 0) return;
            try
            {
                ApplyAudioSettings();
                var inId = selectedInputDevice?.Id ?? string.Empty;
                await Task.Run(() => service.Audio.StartCaptureOnly(inId));
                if (IsConnected || IsConnecting || isAutoReconnecting)
                {
                    // A live connection took over while the capture device was opening. Its own
                    // StartAudio call owns the pipeline from here; do not stop it from this path.
                    if (!IsConnected && !IsConnecting) await Task.Run(() => service.Audio.Stop());
                    return;
                }
                if (shuttingDown)
                {
                    await Task.Run(() => service.Audio.Stop());
                    return;
                }
                isMicTestRunning = true;
                OnPropertyChanged(nameof(IsMicTestRunning));
                OnPropertyChanged(nameof(MicTestButtonText));
                AppLog.Info("麦克风测试已开始（输入：" + (selectedInputDevice?.Name ?? "系统默认设备") + "）。");
            }
            catch (Exception ex)
            {
                AppLog.Warn("启动麦克风测试失败：" + ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref micTestBusy, 0);
            }
        }

        private async Task StopMicTestAsync(bool log = true)
        {
            if (!isMicTestRunning && Volatile.Read(ref micTestBusy) == 0) return;
            await Task.Run(() => service.Audio.Stop());
            if (isMicTestRunning)
            {
                isMicTestRunning = false;
                InputLevel = 0;
                PeakLevel = 0;
                OnPropertyChanged(nameof(IsMicTestRunning));
                OnPropertyChanged(nameof(MicTestButtonText));
                if (log) AppLog.Info("麦克风测试已停止。");
            }
        }

        private async Task RestartMicTestAsync(string message)
        {
            if (!isMicTestRunning) return;
            AppLog.Info(message);
            await StopMicTestAsync(false);
            await ToggleMicTestAsync();
        }

        public bool MicMuted
        {
            get => micMuted;
            set
            {
                if (!Set(ref micMuted, value)) return;
                service.Audio.MicMuted = value;
                OnPropertyChanged(nameof(MicStateText));
                OnPropertyChanged(nameof(IsMicEnabled));
                OnPropertyChanged(nameof(TransmitHint));
            }
        }

        /// <summary>Inverse of MicMuted for the "开启麦克风" switch in the microphone popover.</summary>
        public bool IsMicEnabled
        {
            get => !micMuted;
            set => MicMuted = !value;
        }

        public bool OutputMuted
        {
            get => outputMuted;
            set
            {
                if (!Set(ref outputMuted, value)) return;
                service.Audio.OutputMuted = value;
                OnPropertyChanged(nameof(OutputStateText));
            }
        }

        public string MicStateText => micMuted ? "已静音" : "已开启";
        public string OutputStateText => outputMuted ? "已静音" : "已开启";

        public double MicGain
        {
            get => micGainPercent;
            set
            {
                var v = Math.Max(0, Math.Min(200, value));
                if (!Set(ref micGainPercent, v)) return;
                service.Audio.MicGain = v / 100.0;
                OnPropertyChanged(nameof(MicGainText));
                SaveDebounced();
            }
        }

        public string MicGainText => Math.Round(micGainPercent) + "%";

        public double OutputVolume
        {
            get => outputVolumePercent;
            set
            {
                var v = Math.Max(0, Math.Min(100, value));
                if (!Set(ref outputVolumePercent, v)) return;
                service.Audio.OutputVolume = v / 100.0;
                OnPropertyChanged(nameof(OutputVolumeText));
                SaveDebounced();
            }
        }

        public string OutputVolumeText => Math.Round(outputVolumePercent) + "%";

        /// <summary>RNNoise neural noise suppression (applied on the capture thread, takes effect immediately).</summary>
        public bool NoiseSuppression
        {
            get => noiseSuppression;
            set
            {
                if (!Set(ref noiseSuppression, value)) return;
                service.Audio.NoiseSuppression = value;
                SaveDebounced();
                AppLog.Info(value ? "已开启 AI 降噪（RNNoise）。" : "已关闭 AI 降噪，发送原始麦克风声音。");
            }
        }

        public bool IsPttMode
        {
            get => isPttMode;
            set
            {
                if (!Set(ref isPttMode, value)) return;
                OnPropertyChanged(nameof(IsVadMode));
                service.Audio.Mode = value ? VoiceMode.PushToTalk : VoiceMode.VoiceActivation;
                service.Audio.PttHeld = false;
                hotkey.SetSwallow(value && IsConnected);
                OnPropertyChanged(nameof(TransmitHint));
                OnPropertyChanged(nameof(MicStateText));
                OnPropertyChanged(nameof(VadThresholdMark));
                SaveDebounced();
            }
        }

        public bool IsVadMode => !isPttMode;

        public void SetVoiceMode(VoiceMode mode)
        {
            IsPttMode = mode == VoiceMode.PushToTalk;
            if (isPttMode) service.Audio.PttHeld = false;
        }

        public double InputLevel
        {
            get => inputLevel;
            private set
            {
                var v = Math.Max(0, Math.Min(100, value));
                if (Set(ref inputLevel, v)) OnPropertyChanged(nameof(InputLevelText));
            }
        }

        public string InputLevelText => Math.Round(inputLevel) + "%";

        /// <summary>Short peak-hold value for the segmented input meter (decays on each 20 Hz update).</summary>
        public double PeakLevel
        {
            get => peakLevel;
            private set
            {
                var v = Math.Max(0, Math.Min(100, value));
                Set(ref peakLevel, v);
            }
        }

        /// <summary>VAD threshold mapped onto the meter scale (dB −60…0 → 0…100); -1 hides the tick in PTT mode.</summary>
        public double VadThresholdMark
        {
            get
            {
                if (isPttMode) return -1;
                return Math.Max(0, Math.Min(100, (vadThreshold + 60.0) / 60.0 * 100.0));
            }
        }

        private void OnInputLevel(float level, bool transmit)
        {
            double v = level * 100.0;
            PeakLevel = Math.Max(v, Math.Max(0, peakLevel - 2.0));
            InputLevel = v;
            IsTransmitting = transmit && IsConnected && !micMuted;
        }

        public bool IsTransmitting
        {
            get => isTransmitting;
            private set
            {
                if (Set(ref isTransmitting, value))
                    OnPropertyChanged(nameof(TransmitHint));
            }
        }

        public string TransmitHint
        {
            get
            {
                if (!IsConnected) return "连接后可开始语音通话";
                if (micMuted) return "麦克风已静音";
                if (isPttMode)
                    return isTransmitting ? "正在发言" : "按住 " + pttDisplay + " 说话";
                return isTransmitting ? "正在发言" : "检测到人声时自动发言（阈值 " + Math.Round(vadThreshold) + " dB）";
            }
        }

        public void SetPttPressed(bool pressed)
        {
            if (!IsConnected || !isPttMode || micMuted)
            {
                service.Audio.PttHeld = false;
                return;
            }
            service.Audio.PttHeld = pressed;
        }

        // ================================================================== devices & settings

        public ObservableCollection<DeviceOption> InputDevices { get; } = new ObservableCollection<DeviceOption>();
        public ObservableCollection<DeviceOption> OutputDevices { get; } = new ObservableCollection<DeviceOption>();

        private void LoadDevices()
        {
            try
            {
                InputDevices.Clear();
                OutputDevices.Clear();
                InputDevices.Add(new DeviceOption { Id = string.Empty, Name = "系统默认设备" });
                foreach (var d in AudioEngine.EnumerateInputDevices()) InputDevices.Add(d);
                OutputDevices.Add(new DeviceOption { Id = string.Empty, Name = "系统默认设备" });
                foreach (var d in AudioEngine.EnumerateOutputDevices()) OutputDevices.Add(d);
                lastDefaultInputId = AudioEngine.GetDefaultInputDeviceId();
                lastDefaultOutputId = AudioEngine.GetDefaultOutputDeviceId();

                var inId = config.Settings.InputDeviceId ?? string.Empty;
                var outId = config.Settings.OutputDeviceId ?? string.Empty;
                selectedInputDevice = InputDevices.FirstOrDefault(d => d.Id == inId) ?? InputDevices[0];
                selectedOutputDevice = OutputDevices.FirstOrDefault(d => d.Id == outId) ?? OutputDevices[0];
                OnPropertyChanged(nameof(SelectedInputDevice));
                OnPropertyChanged(nameof(SelectedOutputDevice));
            }
            catch (Exception ex)
            {
                AppLog.Warn("加载音频设备列表失败：" + ex.Message);
            }
        }

        public void RefreshDevices()
        {
            _ = RefreshDevicesAsync(true);
        }

        private void RefreshDevicesQuietly()
        {
            _ = RefreshDevicesAsync(false);
        }

        private static bool SameDeviceId(string a, string b)
            => string.Equals(a ?? string.Empty, b ?? string.Empty, StringComparison.Ordinal);

        /// <summary>
        /// Re-enumerates audio endpoints off the UI thread. Only restarts audio when the resolved
        /// device id actually changed; selecting a re-created option for the same device is a no-op.
        /// </summary>
        private async Task RefreshDevicesAsync(bool logResult)
        {
            try
            {
                var oldIn = selectedInputDevice?.Id ?? string.Empty;
                var oldOut = selectedOutputDevice?.Id ?? string.Empty;
                var oldDefaultIn = lastDefaultInputId;
                var oldDefaultOut = lastDefaultOutputId;
                var data = await Task.Run(() => new
                {
                    Inputs = AudioEngine.EnumerateInputDevices(),
                    Outputs = AudioEngine.EnumerateOutputDevices(),
                    DefaultInput = AudioEngine.GetDefaultInputDeviceId(),
                    DefaultOutput = AudioEngine.GetDefaultOutputDeviceId()
                });
                var inputs = data.Inputs;
                var outputs = data.Outputs;
                lastDefaultInputId = data.DefaultInput;
                lastDefaultOutputId = data.DefaultOutput;

                bool previousSuppress = suppressAudioRestart;
                suppressAudioRestart = true;
                try
                {
                    InputDevices.Clear();
                    InputDevices.Add(new DeviceOption { Id = string.Empty, Name = "系统默认设备" });
                    foreach (var d in inputs) InputDevices.Add(d);
                    OutputDevices.Clear();
                    OutputDevices.Add(new DeviceOption { Id = string.Empty, Name = "系统默认设备" });
                    foreach (var d in outputs) OutputDevices.Add(d);

                    SelectedInputDevice = InputDevices.FirstOrDefault(d => SameDeviceId(d.Id, oldIn)) ?? InputDevices[0];
                    SelectedOutputDevice = OutputDevices.FirstOrDefault(d => SameDeviceId(d.Id, oldOut)) ?? OutputDevices[0];
                }
                finally
                {
                    suppressAudioRestart = previousSuppress;
                }

                bool inChanged = !SameDeviceId(selectedInputDevice?.Id, oldIn);
                bool outChanged = !SameDeviceId(selectedOutputDevice?.Id, oldOut);
                bool defaultInputChanged = string.IsNullOrEmpty(oldIn) && !SameDeviceId(lastDefaultInputId, oldDefaultIn);
                bool defaultOutputChanged = string.IsNullOrEmpty(oldOut) && !SameDeviceId(lastDefaultOutputId, oldDefaultOut);
                bool changed = inChanged || outChanged || defaultInputChanged || defaultOutputChanged;
                // Device-change events can arrive in bursts; the debounce timer plus the serialized
                // audio lifecycle ensures at most one effective restart and no stale stop wiping it.
                if (changed && IsConnected) ScheduleAudioRecovery();
                if (logResult)
                    AppLog.Info("已刷新音频设备列表（输入 " + (InputDevices.Count - 1) + " 个，输出 " + (OutputDevices.Count - 1) + " 个）。");
            }
            catch (Exception ex)
            {
                AppLog.Warn("刷新音频设备失败：" + ex.Message);
            }
        }

        private void SetSelectedDevice(ref DeviceOption field, DeviceOption value, string propName)
        {
            if (value == null) return;

            // Same physical endpoint: refresh the reference for the bound ComboBox without restarting audio.
            if (field != null && SameDeviceId(field.Id, value.Id))
            {
                if (!ReferenceEquals(field, value))
                {
                    field = value;
                    OnPropertyChanged(propName);
                }
                return;
            }

            field = value;
            OnPropertyChanged(propName);
            if (loading || suppressAudioRestart) return;
            SaveDebounced();
            RestartAudioIfConnected();
        }

        public DeviceOption SelectedInputDevice
        {
            get => selectedInputDevice;
            set => SetSelectedDevice(ref selectedInputDevice, value, nameof(SelectedInputDevice));
        }

        public DeviceOption SelectedOutputDevice
        {
            get => selectedOutputDevice;
            set => SetSelectedDevice(ref selectedOutputDevice, value, nameof(SelectedOutputDevice));
        }

        public double VadThreshold
        {
            get => vadThreshold;
            set
            {
                var v = Math.Max(-60, Math.Min(-10, value));
                if (!Set(ref vadThreshold, v)) return;
                service.Audio.VadThresholdDb = v;
                OnPropertyChanged(nameof(VadThresholdText));
                OnPropertyChanged(nameof(VadThresholdMark));
                OnPropertyChanged(nameof(TransmitHint));
                SaveDebounced();
            }
        }

        public string VadThresholdText => Math.Round(vadThreshold) + " dB";

        public double VadHoldMs
        {
            get => vadHoldMs;
            set
            {
                var v = Math.Max(200, Math.Min(1200, value));
                if (!Set(ref vadHoldMs, v)) return;
                service.Audio.VadHoldMs = (int)Math.Round(v);
                OnPropertyChanged(nameof(VadHoldText));
                SaveDebounced();
            }
        }

        public string VadHoldText => Math.Round(vadHoldMs) + " ms";

        public string DefaultNickname
        {
            get => defaultNickname;
            set
            {
                if (Set(ref defaultNickname, value ?? string.Empty)) SaveDebounced();
            }
        }

        // ================================================================== hotkey capture

        public string PttDisplay
        {
            get => pttDisplay;
            private set
            {
                if (Set(ref pttDisplay, value))
                {
                    OnPropertyChanged(nameof(TransmitHint));
                    OnPropertyChanged(nameof(HotkeyHint));
                }
            }
        }

        public string HotkeyHint => isPttMode ? "按住 " + pttDisplay + " 时向频道发言" : "仅在“按键说话”模式下生效";

        public string MuteDisplay
        {
            get => muteDisplay;
            private set
            {
                if (Set(ref muteDisplay, value)) OnPropertyChanged(nameof(MuteHotkeyHint));
            }
        }

        public string MuteHotkeyHint => "在任意窗口按 " + muteDisplay + " 切换麦克风静音";

        public bool IsCapturingHotkey
        {
            get => isCapturingHotkey;
            private set
            {
                if (!Set(ref isCapturingHotkey, value)) return;
                OnPropertyChanged(nameof(HotkeyCapturePrompt));
            }
        }

        public string HotkeyCapturePrompt => isCapturingHotkey ? "请按下新的按键…（Esc 取消）" : "点击“录制”后按下想用作按键说话的键";

        public bool IsCapturingMuteHotkey
        {
            get => isCapturingMuteHotkey;
            private set
            {
                if (!Set(ref isCapturingMuteHotkey, value)) return;
                OnPropertyChanged(nameof(MuteHotkeyCapturePrompt));
            }
        }

        public string MuteHotkeyCapturePrompt => isCapturingMuteHotkey ? "请按下新的按键…（Esc 取消）" : "点击“录制”后按下想用作静音开关的键";

        public string HotkeyNotice
        {
            get => hotkeyNotice;
            private set
            {
                if (Set(ref hotkeyNotice, value ?? string.Empty))
                    OnPropertyChanged(nameof(HasHotkeyNotice));
            }
        }

        public bool HasHotkeyNotice => !string.IsNullOrEmpty(hotkeyNotice);

        private static bool IsSameHotkey(int vk1, bool c1, bool a1, bool s1, int vk2, bool c2, bool a2, bool s2)
            => vk1 == vk2 && c1 == c2 && a1 == a2 && s1 == s2;

        /// <summary>
        /// Rejects modifier-free non-function keys (letters, Space, Enter, Tab...) because swallowing
        /// them globally would break typing and common shortcuts in every other application.
        /// </summary>
        private static bool IsRiskyHotkey(int vk, bool ctrl, bool alt, bool shift)
        {
            if (ctrl || alt || shift) return false;
            return vk < 0x70 || vk > 0x87; // allow only F1–F24 without modifiers
        }

        public void BeginHotkeyCapture()
        {
            IsCapturingMuteHotkey = false;
            IsCapturingHotkey = true;
            HotkeyNotice = string.Empty;
            hotkey.SetSuppressed(true);
            muteHotkey.SetSuppressed(true);
        }

        public void BeginMuteHotkeyCapture()
        {
            IsCapturingHotkey = false;
            IsCapturingMuteHotkey = true;
            HotkeyNotice = string.Empty;
            hotkey.SetSuppressed(true);
            muteHotkey.SetSuppressed(true);
        }

        public void CancelHotkeyCapture()
        {
            if (!isCapturingHotkey && !isCapturingMuteHotkey) return;
            ResetHotkeyCapture();
        }

        private void ResetHotkeyCapture()
        {
            IsCapturingHotkey = false;
            IsCapturingMuteHotkey = false;
            hotkey.SetSuppressed(false);
            muteHotkey.SetSuppressed(false);
        }

        public void ApplyCapturedHotkey(int virtualKey, bool ctrl, bool alt, bool shift, string display)
        {
            ResetHotkeyCapture();
            if (IsRiskyHotkey(virtualKey, ctrl, alt, shift))
            {
                HotkeyNotice = "为避免影响其他程序打字或快捷键，无修饰键时仅支持 F1–F24；其他按键请搭配 Ctrl / Alt / Shift。";
                return;
            }
            if (IsSameHotkey(virtualKey, ctrl, alt, shift,
                    config.Settings.MuteVirtualKey, config.Settings.MuteCtrl, config.Settings.MuteAlt, config.Settings.MuteShift))
            {
                HotkeyNotice = "按键说话不能与全局静音使用同一个按键，请重新录制。";
                return;
            }
            HotkeyNotice = string.Empty;
            hotkey.Configure(virtualKey, ctrl, alt, shift);
            PttDisplay = display;
            config.Settings.PttVirtualKey = virtualKey;
            config.Settings.PttCtrl = ctrl;
            config.Settings.PttAlt = alt;
            config.Settings.PttShift = shift;
            config.Settings.PttDisplay = display;
            SaveConfigNow();
            AppLog.Info("按键说话热键已设置为：" + display);
        }

        public void ApplyCapturedMuteHotkey(int virtualKey, bool ctrl, bool alt, bool shift, string display)
        {
            ResetHotkeyCapture();
            if (IsRiskyHotkey(virtualKey, ctrl, alt, shift))
            {
                HotkeyNotice = "为避免影响其他程序打字或快捷键，无修饰键时仅支持 F1–F24；其他按键请搭配 Ctrl / Alt / Shift。";
                return;
            }
            if (IsSameHotkey(virtualKey, ctrl, alt, shift,
                    config.Settings.PttVirtualKey, config.Settings.PttCtrl, config.Settings.PttAlt, config.Settings.PttShift))
            {
                HotkeyNotice = "全局静音不能与按键说话使用同一个按键，请重新录制。";
                return;
            }
            HotkeyNotice = string.Empty;
            muteHotkey.Configure(virtualKey, ctrl, alt, shift);
            MuteDisplay = display;
            config.Settings.MuteVirtualKey = virtualKey;
            config.Settings.MuteCtrl = ctrl;
            config.Settings.MuteAlt = alt;
            config.Settings.MuteShift = shift;
            config.Settings.MuteDisplay = display;
            SaveConfigNow();
            AppLog.Info("全局静音热键已设置为：" + display);
        }

        /// <summary>Toggles microphone mute (used by the global hotkey and the tray menu).</summary>
        public void ToggleMicMute()
        {
            MicMuted = !MicMuted;
            AppLog.Info(MicMuted ? "麦克风已静音。" : "麦克风已开启。");
        }

        private void ToggleMicMuteFromHotkey() => ToggleMicMute();

        // ================================================================== logs

        public ObservableCollection<LogItem> Logs { get; } = new ObservableCollection<LogItem>();

        public bool IsLogExpanded
        {
            get => isLogExpanded;
            set
            {
                if (!Set(ref isLogExpanded, value)) return;
                OnPropertyChanged(nameof(LogToggleGlyph));
                OnPropertyChanged(nameof(IsLogCompact));
                OnPropertyChanged(nameof(IsLogListVisible));
            }
        }

        public string LogToggleGlyph => isLogExpanded ? "chevron-down" : "chevron-right";

        /// <summary>Connected + collapsed renders the slim status strip instead of the full drawer header.</summary>
        public bool IsLogCompact => IsConnected && !isLogExpanded;
        public bool IsLogListVisible => isLogExpanded;

        public string LogCountText => Logs.Count + " 条";

        /// <summary>Latest log entry shown in the compact status strip.</summary>
        public string LatestLogLine
        {
            get
            {
                if (Logs.Count == 0) return "暂无运行日志";
                var last = Logs[Logs.Count - 1];
                return "[" + last.Level + "] " + last.Message;
            }
        }

        private void OnLogEntry(AppLog.LogEntry entry)
        {
            // AppLog may fire from background threads; hop to the UI thread safely.
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    Logs.Add(new LogItem
                    {
                        Time = entry.Time.ToString("HH:mm:ss"),
                        Level = entry.Level,
                        Message = entry.Message
                    });
                    while (Logs.Count > 400) Logs.RemoveAt(0);
                    OnPropertyChanged(nameof(LogCountText));
                    OnPropertyChanged(nameof(LatestLogLine));
                    // A live error is worth surfacing immediately: expand the log drawer while connected.
                    // Connect-screen failures already show a structured error card, so the log stays compact there.
                    if (IsConnected && string.Equals(entry.Level, "错误", StringComparison.Ordinal))
                        IsLogExpanded = true;
                }
                catch { }
            }));
        }

        public void ClearLogs()
        {
            Logs.Clear();
            OnPropertyChanged(nameof(LogCountText));
            OnPropertyChanged(nameof(LatestLogLine));
        }

        public void CopyLogs()
        {
            try
            {
                var text = string.Join(Environment.NewLine, Logs.Select(l => "[" + l.Time + "] [" + l.Level + "] " + l.Message));
                Clipboard.SetText(text);
                AppLog.Info("日志已复制到剪贴板。");
            }
            catch (Exception ex)
            {
                AppLog.Warn("复制日志失败：" + ex.Message);
            }
        }

        public void OpenDataFolder()
        {
            try
            {
                Directory.CreateDirectory(ConfigStore.DataDirectory);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + ConfigStore.DataDirectory + "\"")
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                AppLog.Warn("打开数据目录失败：" + ex.Message);
            }
        }

        /// <summary>
        /// Bundles log files and non-sensitive environment info for troubleshooting. Config, identity,
        /// chat transcripts and passwords are intentionally never included.
        /// </summary>
        public void ExportDiagnostics()
        {
            try
            {
                Directory.CreateDirectory(ConfigStore.DataDirectory);
                var zipPath = Path.Combine(ConfigStore.DataDirectory,
                    "diagnostics-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".zip");
                using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                {
                    AddDiagnosticText(zip, "info.txt", BuildDiagnosticInfo());
                    AddDiagnosticFile(zip, "app.log");
                    AddDiagnosticFile(zip, "app.log.1");
                    AddDiagnosticFile(zip, "crash.log");
                    AddDiagnosticFile(zip, "crash.log.1");
                }
                AppLog.Info("诊断包已导出：" + zipPath);
                try
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + zipPath + "\"")
                    {
                        UseShellExecute = true
                    });
                }
                catch { }
            }
            catch (Exception ex)
            {
                AppLog.Warn("导出诊断包失败：" + ex.Message);
            }
        }

        private string BuildDiagnosticInfo()
        {
            var sb = new StringBuilder();
            sb.AppendLine("雀儿棒诊断信息");
            sb.AppendLine("导出时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("版本：" + (Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "unknown"));
            sb.AppendLine("系统：" + Environment.OSVersion.VersionString);
            sb.AppendLine("运行时：" + Environment.Version);
            sb.AppendLine("64 位进程：" + Environment.Is64BitProcess);
            sb.AppendLine("界面语言：" + CultureInfo.CurrentUICulture.Name);
            sb.AppendLine("连接状态：" + connStatusText + (string.IsNullOrEmpty(connStatusDetail) ? "" : "（" + connStatusDetail + "）"));
            sb.AppendLine("自动重连中：" + isAutoReconnecting);
            sb.AppendLine("AI 降噪：" + noiseSuppression);
            sb.AppendLine("语音模式：" + (isPttMode ? "按键说话" : "语音激活"));
            sb.AppendLine("输入设备数：" + Math.Max(0, InputDevices.Count - 1));
            sb.AppendLine("输出设备数：" + Math.Max(0, OutputDevices.Count - 1));
            return sb.ToString();
        }

        private static void AddDiagnosticText(ZipArchive zip, string entryName, string text)
        {
            var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
            using (var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false)))
                writer.Write(text ?? string.Empty);
        }

        private static void AddDiagnosticFile(ZipArchive zip, string fileName)
        {
            try
            {
                var source = Path.Combine(ConfigStore.DataDirectory, fileName);
                if (!File.Exists(source)) return;
                var entry = zip.CreateEntry(fileName, CompressionLevel.Optimal);
                using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var output = entry.Open())
                    input.CopyTo(output);
            }
            catch
            {
                // A locked/missing log file should not abort the export.
            }
        }

        // ================================================================== public chat

        public ObservableCollection<ChatMessage> ChatMessages { get; } = new ObservableCollection<ChatMessage>();

        public string ChatInput
        {
            get => chatInput;
            set
            {
                if (Set(ref chatInput, value ?? string.Empty))
                {
                    OnPropertyChanged(nameof(CanSendChat));
                    OnPropertyChanged(nameof(CanSendChatReason));
                    OnPropertyChanged(nameof(ChatCharCount));
                    OnPropertyChanged(nameof(ChatCharCountText));
                    OnPropertyChanged(nameof(IsChatNearLimit));
                }
            }
        }

        public bool CanSendChat => IsConnected && !string.IsNullOrWhiteSpace(chatInput);
        public string CanSendChatReason => !IsConnected ? "连接后才能发送消息" : "输入消息后可发送";
        public int ChatCharCount => (chatInput ?? string.Empty).Length;
        public string ChatCharCountText => ChatCharCount + " / 1000";
        /// <summary>Character counter appears once the draft approaches the 1000-character limit.</summary>
        public bool IsChatNearLimit => ChatCharCount >= 900;
        public string ChatSendHint => "Enter 发送 · Shift+Enter 换行";

        public int ChatUnreadCount => chatUnreadCount;
        public bool HasChatUnread => chatUnreadCount > 0;
        public string ChatUnreadText => "有 " + chatUnreadCount + " 条新消息";
        public string ChatUnreadBadgeText => chatUnreadCount > 99 ? "99+" : chatUnreadCount.ToString();

        private void ResetChatUnread()
        {
            if (chatUnreadCount == 0) return;
            chatUnreadCount = 0;
            NotifyChatUnread();
        }

        private void NotifyChatUnread()
        {
            OnPropertyChanged(nameof(ChatUnreadCount));
            OnPropertyChanged(nameof(HasChatUnread));
            OnPropertyChanged(nameof(ChatUnreadText));
            OnPropertyChanged(nameof(ChatUnreadBadgeText));
        }

        /// <summary>Called by the chat view when the user scrolls to (or stays at) the bottom.</summary>
        public void SetChatAtBottom(bool atBottom)
        {
            chatAtBottom = atBottom;
            if (atBottom && chatPanelOpen && !HasSelectedUser) MarkChatRead();
        }

        public void MarkChatRead() => ResetChatUnread();

        public string ChatHeaderHint
        {
            get
            {
                if (!IsConnected) return "连接后可用";
                var id = snapshot?.CurrentChannelId ?? 0;
                var current = snapshot?.Channels?.FirstOrDefault(c => c.Id == id);
                return "当前频道 · " + (current != null && !string.IsNullOrWhiteSpace(current.Name) ? current.Name : "未知");
            }
        }

        private const int ChatGroupWindowSeconds = 120;

        private void OnChatReceived(ChatMessage message)
        {
            if (message == null) return;
            var now = DateTime.Now;
            message.ReceivedAt = now;
            message.IsContinuation = false;
            if (!message.IsServerBroadcast && ChatMessages.Count > 0)
            {
                var last = ChatMessages[ChatMessages.Count - 1];
                if (last != null && !last.IsServerBroadcast
                    && last.IsSelf == message.IsSelf
                    && string.Equals(last.Sender ?? string.Empty, message.Sender ?? string.Empty, StringComparison.Ordinal))
                {
                    var delta = (now - last.ReceivedAt).TotalSeconds;
                    if (delta >= 0 && delta <= ChatGroupWindowSeconds) message.IsContinuation = true;
                }
            }
            ChatMessages.Add(message);
            while (ChatMessages.Count > 200) ChatMessages.RemoveAt(0);

            // Messages are "read" only while the chat column is visible, unobstructed by the profile
            // drawer and already scrolled to the bottom; otherwise show the unread counter.
            bool visibleAtBottom = chatPanelOpen && !HasSelectedUser && chatAtBottom;
            if (!visibleAtBottom && !message.IsSelf)
            {
                chatUnreadCount++;
                NotifyChatUnread();
            }
        }

        public async Task SendChatAsync()
        {
            if (!CanSendChat) return;
            var text = (chatInput ?? string.Empty).Trim();
            if (text.Length == 0) return;
            if (text.Length > 1000) text = text.Substring(0, 1000);

            ChatInput = string.Empty;
            try
            {
                var error = await service.SendChannelMessageAsync(text);
                if (!string.IsNullOrEmpty(error))
                {
                    // Give the text back so the user does not lose what was typed.
                    if (string.IsNullOrEmpty(chatInput)) ChatInput = text;
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("公屏消息发送失败：" + ex.Message);
                if (string.IsNullOrEmpty(chatInput)) ChatInput = text;
            }
        }

        // ================================================================== server profiles

        public ObservableCollection<ServerProfile> Profiles { get; } = new ObservableCollection<ServerProfile>();
        public bool HasNoProfiles => Profiles.Count == 0;

        private void ReloadProfiles()
        {
            Profiles.Clear();
            foreach (var p in config.Servers) Profiles.Add(p);
            OnPropertyChanged(nameof(HasNoProfiles));
        }

        public bool IsProfileEditorOpen
        {
            get => isProfileEditorOpen;
            set => Set(ref isProfileEditorOpen, value);
        }

        public string ProfileEditorTitle
        {
            get => profileEditorTitle;
            private set => Set(ref profileEditorTitle, value);
        }

        public string EditName { get => editName; set => Set(ref editName, value ?? string.Empty); }
        public string EditHost { get => editHost; set => Set(ref editHost, value ?? string.Empty); }
        public string EditPort { get => editPort; set => Set(ref editPort, value ?? string.Empty); }
        public string EditPassword { get => editPassword; set => Set(ref editPassword, value ?? string.Empty); }
        public string EditNickname { get => editNickname; set => Set(ref editNickname, value ?? string.Empty); }

        public string ProfileEditorError
        {
            get => profileEditorError;
            private set
            {
                if (Set(ref profileEditorError, value ?? string.Empty))
                    OnPropertyChanged(nameof(HasProfileEditorError));
            }
        }

        public bool HasProfileEditorError => !string.IsNullOrEmpty(profileEditorError);

        public void BeginAddProfile()
        {
            editProfileId = null;
            ProfileEditorTitle = "添加服务器";
            EditName = string.Empty;
            EditHost = string.Empty;
            EditPort = "9987";
            EditPassword = string.Empty;
            EditNickname = defaultNickname;
            ProfileEditorError = string.Empty;
            IsProfileEditorOpen = true;
        }

        public void BeginEditProfile(ServerProfile profile)
        {
            if (profile == null) return;
            editProfileId = profile.Id;
            ProfileEditorTitle = "编辑服务器";
            EditName = profile.Name ?? string.Empty;
            EditHost = profile.Host ?? string.Empty;
            EditPort = profile.Port.ToString();
            EditPassword = profile.Password ?? string.Empty;
            EditNickname = string.IsNullOrEmpty(profile.Nickname) ? defaultNickname : profile.Nickname;
            ProfileEditorError = string.Empty;
            IsProfileEditorOpen = true;
        }

        public void CancelProfileEditor()
        {
            IsProfileEditorOpen = false;
            ProfileEditorError = string.Empty;
        }

        public void SaveProfileEditor()
        {
            var host = ServerAddressResolver.CleanHost(EditHost);
            if (host.Length == 0)
            {
                ProfileEditorError = "请输入服务器地址。";
                return;
            }
            int port;
            if (!int.TryParse((EditPort ?? string.Empty).Trim(), out port) || !ServerAddressResolver.IsValidPort(port))
            {
                ProfileEditorError = "端口无效，请输入 1–65535 之间的数字。";
                return;
            }
            if (ServerAddressResolver.TrySplitHostPort(host, out var splitHost, out var splitPort))
            {
                host = splitHost;
                port = splitPort;
            }

            var name = string.IsNullOrWhiteSpace(EditName) ? host : EditName.Trim();
            var nick = string.IsNullOrWhiteSpace(EditNickname) ? defaultNickname : EditNickname.Trim();

            if (editProfileId.HasValue)
            {
                var existing = config.Servers.FirstOrDefault(p => p.Id == editProfileId.Value);
                if (existing != null)
                {
                    existing.Name = name;
                    existing.Host = host;
                    existing.Port = port;
                    existing.Password = EditPassword ?? string.Empty;
                    existing.Nickname = nick;
                }
            }
            else
            {
                config.Servers.Add(new ServerProfile
                {
                    Name = name,
                    Host = host,
                    Port = port,
                    Password = EditPassword ?? string.Empty,
                    Nickname = nick
                });
            }

            SaveConfigNow();
            ReloadProfiles();
            IsProfileEditorOpen = false;
            AppLog.Info("常用服务器已保存：" + name + "（" + host + ":" + port + "）");
        }

        public void RequestDeleteProfile(ServerProfile profile)
        {
            if (profile == null) return;
            RequestConfirm("删除服务器", "确定要删除常用服务器“" + profile.Name + "”吗？此操作不可撤销。", "删除", () =>
            {
                config.Servers.RemoveAll(p => p.Id == profile.Id);
                if (config.LastServerId == profile.Id) config.LastServerId = null;
                SaveConfigNow();
                ReloadProfiles();
                if (editProfileId == profile.Id) IsProfileEditorOpen = false;
                AppLog.Info("已删除常用服务器：" + profile.Name);
            });
        }

        public void ConnectToProfile(ServerProfile profile)
        {
            if (profile == null || !CanConnect) return;
            ConnectHost = profile.Host ?? string.Empty;
            ConnectPort = (profile.Port > 0 ? profile.Port : 9987).ToString();
            ConnectPassword = profile.Password ?? string.Empty;
            ConnectNickname = string.IsNullOrEmpty(profile.Nickname) ? defaultNickname : profile.Nickname;
            config.LastServerId = profile.Id;
            SaveConfigNow();
            CurrentPage = 0;
            _ = ConnectAsync();
        }

        // ================================================================== confirm overlay

        public bool IsConfirmOpen
        {
            get => isConfirmOpen;
            private set => Set(ref isConfirmOpen, value);
        }

        public string ConfirmTitle
        {
            get => confirmTitle;
            private set => Set(ref confirmTitle, value);
        }

        public string ConfirmMessage
        {
            get => confirmMessage;
            private set => Set(ref confirmMessage, value);
        }

        public string ConfirmOkText
        {
            get => confirmOkText;
            private set => Set(ref confirmOkText, value);
        }

        public void RequestConfirm(string title, string message, string okText, Action onConfirm)
        {
            ConfirmTitle = title;
            ConfirmMessage = message;
            ConfirmOkText = string.IsNullOrEmpty(okText) ? "确定" : okText;
            pendingConfirmAction = onConfirm;
            IsConfirmOpen = true;
        }

        public void ConfirmAccept()
        {
            var action = pendingConfirmAction;
            pendingConfirmAction = null;
            IsConfirmOpen = false;
            try { action?.Invoke(); }
            catch (Exception ex) { AppLog.Error("操作失败：" + ex.Message); }
        }

        public void ConfirmCancel()
        {
            pendingConfirmAction = null;
            IsConfirmOpen = false;
        }

        // ================================================================== shutdown

        /// <summary>
        /// Graceful exit: saves settings, stops audio, sends TS3 Disconnect (waits up to ~0.7 s)
        /// and then releases the scheduler/client so the server never keeps a ghost session.
        /// Safe to call from the UI thread; never blocks the UI thread on audio waits.
        /// </summary>
        public async Task PrepareExitAsync()
        {
            if (shuttingDown) return;
            shuttingDown = true;
            CancelAutoReconnectInternal();
            try { if (isMicTestRunning) await StopMicTestAsync(false); } catch { }
            try { pulseTimer.Stop(); } catch { }
            try { qualityTimer.Stop(); } catch { }
            try { audioRecoveryTimer.Stop(); } catch { }
            try { rejoinTimer.Stop(); } catch { }
            try { reconnectCountdownTimer.Stop(); } catch { }
            try { saveTimer.Stop(); SaveConfigNow(); } catch { }
            try { hotkey.Dispose(); } catch { }
            try { muteHotkey.Dispose(); } catch { }
            try { await Task.WhenAny(service.DisconnectAsync(), Task.Delay(700)); } catch { }
            service.ChatReceived -= OnChatReceived;
            service.ConnectProgress -= OnConnectProgress;
            try { await Task.Run(() => service.Dispose()); } catch { }
            AppLog.EntryAdded -= OnLogEntry;
        }

        /// <summary>Synchronous fallback used by the Windows session-ending path.</summary>
        public void Shutdown()
        {
            shuttingDown = true;
            CancelAutoReconnectInternal();
            try { SaveConfigNow(); } catch { }
            try { pulseTimer.Stop(); } catch { }
            try { qualityTimer.Stop(); } catch { }
            try { audioRecoveryTimer.Stop(); } catch { }
            try { rejoinTimer.Stop(); } catch { }
            try { reconnectCountdownTimer.Stop(); } catch { }
            try { saveTimer.Stop(); } catch { }
            try { hotkey.Dispose(); } catch { }
            try { muteHotkey.Dispose(); } catch { }
            service.ChatReceived -= OnChatReceived;
            service.ConnectProgress -= OnConnectProgress;
            try { service.Dispose(); } catch { }
            AppLog.EntryAdded -= OnLogEntry;
        }

        public void Dispose() => Shutdown();
    }
}
