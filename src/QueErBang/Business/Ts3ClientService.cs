using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TSLib;
using TSLib.Full;
using TSLib.Full.Book;
using TSLib.Helper;
using TSLib.Messages;
using TSLib.Scheduler;

namespace QueErBang.Business
{
    public enum ConnectionState
    {
        Disconnected,
        Connecting,
        Connected
    }

    public sealed class ConnectResult
    {
        public bool Ok { get; set; }
        public string Message { get; set; } = string.Empty;
    }

    /// <summary>
    /// Connection/session layer on top of TSLib's full TS3 client. Owns the TSLib scheduler, client,
    /// identity, snapshot building and audio engine. All UI notifications are marshalled through the
    /// captured <see cref="SynchronizationContext"/>.
    /// </summary>
    public sealed class Ts3ClientService : IDisposable
    {
        private readonly SynchronizationContext ui;
        private readonly AudioEngine audio;
        private readonly AudioDeviceWatcher deviceWatcher;
        private readonly object gate = new object();
        // Serialises all AudioEngine Start/Attach/Stop/Dispose calls. Without this, overlapping
        // device-recovery attempts could stop the audio that a newer attempt just started.
        private readonly SemaphoreSlim audioGate = new SemaphoreSlim(1, 1);
        private int audioEpoch;
        private int connectGeneration;
        private int activeConnectId;

        private DedicatedTaskScheduler scheduler;
        private TsFullClient client;
        private ConnectionState state = ConnectionState.Disconnected;
        private string resolvedAddress = string.Empty;
        // Set while a connection attempt is in progress; signalled if the socket closes or the user
        // cancels mid-handshake so ConnectAsync stops waiting and the UI never stays stuck.
        private TaskCompletionSource<string> connectAbort;
        private CancellationTokenSource connectCts;
        private int refreshPending;
        private int refreshRunning;
        private string lastSnapshotSignature;
        private readonly ConcurrentDictionary<int, long> speakers = new ConcurrentDictionary<int, long>();

        public ConnectionState State { get { lock (gate) return state; } }
        public AudioEngine Audio => audio;
        public string ResolvedAddress => resolvedAddress;

        /// <summary>(new state, human readable detail)</summary>
        public event Action<ConnectionState, string> StateChanged;
        public event Action<ServerSnapshot> SnapshotChanged;
        /// <summary>Raised when an established connection drops unexpectedly (reason, whether auto-reconnect makes sense).</summary>
        public event Action<string, bool> DisconnectedUnexpectedly;
        public event Action<float, bool> InputLevelChanged;
        public event Action<int> SpeakerActive;
        /// <summary>True for microphone loss, false for speaker loss. Always raised on the UI context.</summary>
        public event Action<bool> AudioDeviceLost;
        /// <summary>Raised on the UI context when Windows reports audio endpoint changes.</summary>
        public event Action AudioDevicesChanged;
        /// <summary>Public channel / server-broadcast text message. Always raised on the UI context.</summary>
        public event Action<ChatMessage> ChatReceived;
        /// <summary>Coarse connection stages ("resolve" / "identity" / "auth"), raised on the UI context.</summary>
        public event Action<string> ConnectProgress;

        public Ts3ClientService()
        {
            ui = SynchronizationContext.Current ?? new SynchronizationContext();
            audio = new AudioEngine();
            audio.InputLevelChanged += (level, transmit) => Post(() => InputLevelChanged?.Invoke(level, transmit));
            audio.SpeakerActive += id =>
            {
                speakers[id] = Environment.TickCount;
                Post(() => SpeakerActive?.Invoke(id));
            };
            audio.InputDeviceLost += () => Post(() => AudioDeviceLost?.Invoke(true));
            audio.OutputDeviceLost += () => Post(() => AudioDeviceLost?.Invoke(false));
            deviceWatcher = new AudioDeviceWatcher();
            deviceWatcher.DevicesChanged += () => Post(() => AudioDevicesChanged?.Invoke());
        }

        private void Post(Action action)
        {
            try { ui.Post(_ => { try { action(); } catch { } }, null); } catch { }
        }

        // ------------------------------------------------------------------ identity

        private IdentityData GetOrCreateIdentity()
        {
            // TSLib derives an identity's security level from a numeric key offset (proof of work).
            // The offset must be persisted with the private key, otherwise a reloaded identity
            // drops back to level 0 and servers with a minimum identity level reject the login.
            try
            {
                if (System.IO.File.Exists(ConfigStore.IdentityPath))
                {
                    var lines = System.IO.File.ReadAllLines(ConfigStore.IdentityPath);
                    var key = lines.Length > 0 ? lines[0].Trim() : string.Empty;
                    ulong offset = 0;
                    ulong lastChecked = 0;
                    if (key.Length > 0 && lines.Length >= 2 && ulong.TryParse(lines[1].Trim(), out offset))
                    {
                        if (lines.Length >= 3) ulong.TryParse(lines[2].Trim(), out lastChecked);
                        var loaded = TsCrypt.LoadIdentity(key, offset, lastChecked);
                        if (loaded.Ok)
                        {
                            loaded.Value.ValidKeyOffset = offset;
                            loaded.Value.LastCheckedKeyOffset = Math.Max(lastChecked, offset);
                            return loaded.Value;
                        }
                        AppLog.Warn("本机身份文件无法读取，将生成新身份：" + loaded.Error);
                    }
                    else if (key.Length > 0)
                    {
                        AppLog.Warn("本机身份文件为旧格式（缺少安全等级信息），将生成新身份。");
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("本机身份读取失败，将生成新身份：" + ex.Message);
            }

            AppLog.Info("正在生成新的本机身份…");
            var identity = TsCrypt.GenerateNewIdentity();
            try
            {
                System.IO.File.WriteAllLines(ConfigStore.IdentityPath, new[]
                {
                    identity.PrivateKeyString,
                    identity.ValidKeyOffset.ToString(),
                    identity.LastCheckedKeyOffset.ToString()
                });
            }
            catch (Exception ex)
            {
                AppLog.Warn("本机身份保存失败（不影响本次连接）：" + ex.Message);
            }
            return identity;
        }

        // ------------------------------------------------------------------ connect / disconnect

        public async Task<ConnectResult> ConnectAsync(string rawHost, int port, string password, string nickname)
        {
            int myConnectId;
            CancellationTokenSource cts;
            TaskCompletionSource<string> abort;
            lock (gate)
            {
                if (state != ConnectionState.Disconnected)
                    return new ConnectResult { Ok = false, Message = "当前已处于连接或正在连接状态。" };
                state = ConnectionState.Connecting;
                lastSnapshotSignature = null;
                myConnectId = ++connectGeneration;
                activeConnectId = myConnectId;
                cts = new CancellationTokenSource();
                connectCts = cts;
                abort = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                connectAbort = abort;
            }
            speakers.Clear();
            Post(() => StateChanged?.Invoke(ConnectionState.Connecting, "正在连接…"));
            Post(() => ConnectProgress?.Invoke("resolve"));
            AppLog.Ok("开始连接服务器…");

            DedicatedTaskScheduler schedLocal = null;
            TsFullClient fc = null;
            try
            {
                var displayHost = ServerAddressResolver.CleanHost(rawHost);
                if (displayHost.Length == 0)
                    throw new ArgumentException("请输入服务器地址");

                var address = await ServerAddressResolver.ResolveAsync(rawHost, port, m => AppLog.Info(m)).ConfigureAwait(false);
                if (cts.IsCancellationRequested) throw new OperationCanceledException("已取消连接");
                resolvedAddress = address;

                Post(() => ConnectProgress?.Invoke("identity"));
                AppLog.Info("正在准备本机身份…");
                var identity = await Task.Run(() => GetOrCreateIdentity()).ConfigureAwait(false);
                if (cts.IsCancellationRequested) throw new OperationCanceledException("已取消连接");

                schedLocal = new DedicatedTaskScheduler(Id.Null);
                fc = new TsFullClient(schedLocal);
                audioGate.Wait();
                try
                {
                    if (cts.IsCancellationRequested) throw new OperationCanceledException("已取消连接");
                    audio.Attach(fc);
                }
                finally
                {
                    audioGate.Release();
                }
                WireClient(fc, schedLocal, address);

                lock (gate)
                {
                    if (activeConnectId != myConnectId || cts.IsCancellationRequested)
                        throw new OperationCanceledException("已取消连接");
                    scheduler = schedLocal;
                    client = fc;
                }

                var userName = string.IsNullOrWhiteSpace(nickname) ? "雀儿棒用户" : nickname.Trim();
                var conData = new ConnectionDataFull(
                    address,
                    identity,
                    username: userName,
                    serverPassword: string.IsNullOrEmpty(password) ? null : password);

                Post(() => ConnectProgress?.Invoke("auth"));
                AppLog.Info("正在连接 " + address + "（昵称：" + userName + "）…");
                var connectTask = schedLocal.InvokeAsync(() => fc.Connect(conData));
                var timeoutTask = Task.Delay(15000, cts.Token);
                var winner = await Task.WhenAny(connectTask, abort.Task, timeoutTask).ConfigureAwait(false);
                if (cts.IsCancellationRequested)
                {
                    ObserveFault(connectTask);
                    throw new OperationCanceledException("已取消连接");
                }
                if (abort.Task.IsCompleted)
                {
                    ObserveFault(connectTask);
                    throw new System.IO.IOException("服务器中断了连接：" + abort.Task.Result);
                }
                if (winner == timeoutTask)
                {
                    ObserveFault(connectTask);
                    throw new TimeoutException("连接超时（15 秒），请检查地址、端口或服务器是否在线");
                }
                var res = await connectTask.ConfigureAwait(false);
                if (cts.IsCancellationRequested) throw new OperationCanceledException("已取消连接");

                if (!res.Ok || !fc.Connected)
                {
                    var raw = res.Ok ? "Connection closed" : res.Error.ErrorFormat();
                    var friendly = FriendlyError(raw);
                    bool owned;
                    int failEpoch = 0;
                    lock (gate)
                    {
                        owned = activeConnectId == myConnectId;
                        if (owned)
                        {
                            scheduler = null;
                            client = null;
                            connectAbort = null;
                            connectCts = null;
                            activeConnectId = 0;
                            state = ConnectionState.Disconnected;
                            failEpoch = Interlocked.Increment(ref audioEpoch);
                        }
                    }
                    if (owned) AppLog.Error("连接失败：" + raw);
                    else AppLog.Info("连接已取消");
                    await CleanupFailedAsync(schedLocal, fc, failEpoch).ConfigureAwait(false);
                    if (!owned) return new ConnectResult { Ok = false, Message = "已取消连接" };
                    Post(() => StateChanged?.Invoke(ConnectionState.Disconnected, friendly));
                    return new ConnectResult { Ok = false, Message = friendly };
                }

                bool connectedOwned;
                lock (gate)
                {
                    connectedOwned = activeConnectId == myConnectId;
                    if (connectedOwned)
                    {
                        state = ConnectionState.Connected;
                        activeConnectId = 0;
                        connectAbort = null;
                        connectCts = null;
                    }
                }
                if (!connectedOwned)
                {
                    AppLog.Info("连接已取消");
                    await CleanupFailedAsync(schedLocal, fc, 0).ConfigureAwait(false);
                    return new ConnectResult { Ok = false, Message = "已取消连接" };
                }

                AppLog.Ok("已连接到 " + address);
                Post(() => StateChanged?.Invoke(ConnectionState.Connected, "已连接"));
                QueueSnapshot();
                return new ConnectResult { Ok = true, Message = "已连接" };
            }
            catch (Exception ex)
            {
                bool owned;
                int failEpoch = 0;
                lock (gate)
                {
                    owned = activeConnectId == myConnectId;
                    if (owned)
                    {
                        scheduler = null;
                        client = null;
                        connectAbort = null;
                        connectCts = null;
                        activeConnectId = 0;
                        state = ConnectionState.Disconnected;
                        failEpoch = Interlocked.Increment(ref audioEpoch);
                    }
                }
                bool cancelled = ex is OperationCanceledException || cts.IsCancellationRequested;
                if (cancelled) AppLog.Info("连接已取消");
                else AppLog.Error("连接过程发生异常：" + ex.Message + (string.IsNullOrEmpty(ex.StackTrace) ? "" : "（" + ex.GetType().Name + "）"));
                if (schedLocal != null || fc != null)
                    await CleanupFailedAsync(schedLocal, fc, failEpoch).ConfigureAwait(false);
                if (!owned) return new ConnectResult { Ok = false, Message = "已取消连接" };
                var msg = cancelled ? "已取消连接" : "连接失败：" + ex.Message;
                Post(() => StateChanged?.Invoke(ConnectionState.Disconnected, msg));
                return new ConnectResult { Ok = false, Message = msg };
            }
        }

        private static void ObserveFault(Task task)
        {
            if (task == null) return;
            task.ContinueWith(t => { var ignored = t.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }

        private async Task CleanupFailedAsync(DedicatedTaskScheduler sched, TsFullClient fc, int audioStopEpoch)
        {
            if (audioStopEpoch > 0) StopAudioIfEpoch(audioStopEpoch);
            try
            {
                if (sched != null && fc != null && fc.Connected)
                    await sched.InvokeAsync(async () => { await fc.Disconnect(); return 0; }).ConfigureAwait(false);
            }
            catch { }
            // Stop the socket/packet handler explicitly; disposing only the scheduler leaves the
            // connection object alive and made quick reconnects hit "too many clones".
            try { fc?.Dispose(); } catch { }
            try { sched?.Dispose(); } catch { }
        }

        private void WireClient(TsFullClient fc, DedicatedTaskScheduler sched, string address)
        {
            fc.OnDisconnected += (s, e) => HandleClientDisconnected(fc, e);
            fc.OnErrorEvent += (s, e) =>
            {
                try { AppLog.Error("服务器返回错误：" + e.ErrorFormat()); } catch { }
            };

            fc.OnEachClientEnterView += (s, e) => QueueSnapshot();
            fc.OnEachClientLeftView += (s, e) => QueueSnapshot();
            fc.OnEachClientMoved += (s, e) => QueueSnapshot();
            fc.OnEachClientUpdated += (s, e) => QueueSnapshot();
            fc.OnEachClientConnectionInfo += (s, e) => QueueSnapshot();
            fc.OnEachChannelCreated += (s, e) => QueueSnapshot();
            fc.OnEachChannelDeleted += (s, e) => QueueSnapshot();
            fc.OnEachChannelEdited += (s, e) => QueueSnapshot();
            fc.OnEachChannelMoved += (s, e) => QueueSnapshot();
            fc.OnEachChannelSubscribed += (s, e) => QueueSnapshot();
            fc.OnEachChannelUnsubscribed += (s, e) => QueueSnapshot();
            fc.OnEachChannelListFinished += (s, e) => QueueSnapshot();
            fc.OnEachServerUpdated += (s, e) => QueueSnapshot();
            fc.OnEachTextMessage += (s, e) => HandleTextMessage(fc, e);
        }

        // ------------------------------------------------------------------ public chat

        private void HandleTextMessage(TsFullClient fc, TextMessage msg)
        {
            bool current;
            lock (gate) current = ReferenceEquals(fc, client) && state == ConnectionState.Connected;
            if (!current || msg == null) return;

            // Private messages are intentionally out of scope for this lightweight client.
            if (msg.Target == TextMessageTargetMode.Private) return;

            var text = msg.Message ?? string.Empty;
            if (text.Length == 0) return;

            int selfId = -1;
            try { selfId = fc.ClientId.Value; } catch { }

            var chat = new ChatMessage
            {
                Time = DateTime.Now.ToString("HH:mm"),
                Sender = msg.InvokerName ?? string.Empty,
                Text = text,
                IsSelf = selfId >= 0 && msg.InvokerId.Value == selfId,
                IsServerBroadcast = msg.Target == TextMessageTargetMode.Server,
            };
            Post(() => ChatReceived?.Invoke(chat));
        }

        /// <summary>Sends a public text message to the current channel. Returns null on success or an error text.</summary>
        public async Task<string> SendChannelMessageAsync(string message)
        {
            DedicatedTaskScheduler s;
            TsFullClient c;
            lock (gate) { s = scheduler; c = client; }
            if (s == null || c == null || !c.Connected)
                return "未连接服务器";

            try
            {
                var res = await s.InvokeAsync(() => c.SendChannelMessage(message)).ConfigureAwait(false);
                if (res.Ok) return null;
                var err = res.Error.ErrorFormat();
                AppLog.Error("公屏消息发送失败：" + err);
                return err;
            }
            catch (Exception ex)
            {
                AppLog.Error("公屏消息发送异常：" + ex.Message);
                return ex.Message;
            }
        }

        private void HandleClientDisconnected(TsFullClient sender, DisconnectEventArgs e)
        {
            bool current;
            lock (gate) current = ReferenceEquals(sender, client);
            if (!current) return;

            var reason = DescribeDisconnect(e);
            bool wasConnecting;
            lock (gate) wasConnecting = state == ConnectionState.Connecting;

            if (wasConnecting)
            {
                // Signal the pending ConnectAsync so it cleans up and reports the failure to the UI.
                AppLog.Warn("连接中断：" + reason);
                TaskCompletionSource<string> abort;
                lock (gate) abort = connectAbort;
                if (abort != null) abort.TrySetResult(reason);
                return;
            }

            DedicatedTaskScheduler oldScheduler;
            TsFullClient oldClient;
            int stopEpoch;
            lock (gate)
            {
                if (state == ConnectionState.Disconnected) return;
                state = ConnectionState.Disconnected;
                stopEpoch = Interlocked.Increment(ref audioEpoch);
                activeConnectId = 0;
                oldScheduler = scheduler;
                oldClient = client;
                scheduler = null;
                client = null;
                connectAbort = null;
                connectCts = null;
            }

            // Release audio/TSLib resources off the network thread; otherwise every unexpected drop
            // would leak the old scheduler thread and the dead client. The epoch-guarded stop makes
            // sure cleanup for the old session cannot stop audio that a newer connection already began.
            Task.Run(() =>
            {
                StopAudioIfEpoch(stopEpoch);
                // Disposing the client stops its packet handler and closes the socket.
                try { oldClient?.Dispose(); } catch { }
                try { oldScheduler?.Dispose(); } catch { }
            });

            bool canReconnect =
                e.ExitReason == Reason.Timeout ||
                e.ExitReason == Reason.SocketError ||
                e.ExitReason == Reason.ServerStopped ||
                e.ExitReason == Reason.ServerShutdown ||
                e.ExitReason == Reason.ServerOrChannelEdited;

            AppLog.Warn("与服务器的连接已断开：" + reason);
            Post(() =>
            {
                StateChanged?.Invoke(ConnectionState.Disconnected, "连接已断开：" + reason);
                DisconnectedUnexpectedly?.Invoke(reason, canReconnect);
            });
        }

        private static string DescribeDisconnect(DisconnectEventArgs e)
        {
            string reason;
            switch (e.ExitReason)
            {
                case Reason.LeftServer: reason = "主动离开服务器"; break;
                case Reason.KickedFromServer: reason = "被服务器踢出"; break;
                case Reason.KickedFromChannel: reason = "被踢出频道"; break;
                case Reason.Banned: reason = "已被服务器封禁"; break;
                case Reason.Timeout: reason = "连接超时"; break;
                case Reason.ServerStopped: reason = "服务器已关闭"; break;
                case Reason.ServerShutdown: reason = "服务器正在关闭"; break;
                case Reason.SocketError: reason = "网络连接异常"; break;
                case Reason.ServerOrChannelEdited: reason = "服务器或频道被修改"; break;
                default: reason = e.ExitReason.ToString(); break;
            }
            if (e.Error != null)
            {
                try { reason += "（" + e.Error.ErrorFormat() + "）"; } catch { }
            }
            return reason;
        }

        private static string FriendlyError(string raw)
        {
            var r = raw ?? string.Empty;
            if (r.IndexOf("banned", StringComparison.OrdinalIgnoreCase) >= 0 || r.IndexOf("blacklist", StringComparison.OrdinalIgnoreCase) >= 0)
                return "服务器拒绝了连接：当前 IP 可能已被服务器封禁，请联系服务器管理员。";
            if (r.IndexOf("full", StringComparison.OrdinalIgnoreCase) >= 0)
                return "服务器拒绝了连接：服务器人数已满，请稍后重试。";
            if (r.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0)
                return "服务器密码不正确。";
            if (r.IndexOf("resolve", StringComparison.OrdinalIgnoreCase) >= 0 || r.IndexOf("address", StringComparison.OrdinalIgnoreCase) >= 0
                || r.IndexOf("no such host", StringComparison.OrdinalIgnoreCase) >= 0 || r.IndexOf("unknown host", StringComparison.OrdinalIgnoreCase) >= 0
                || r.IndexOf("name or service", StringComparison.OrdinalIgnoreCase) >= 0)
                return "无法解析服务器地址。请检查地址与端口是否正确，或尝试填写 SRV 指向的服务器地址。";
            if (r.IndexOf("refused", StringComparison.OrdinalIgnoreCase) >= 0 || r.IndexOf("rejected", StringComparison.OrdinalIgnoreCase) >= 0
                || r.IndexOf("denied", StringComparison.OrdinalIgnoreCase) >= 0)
                return "服务器拒绝了连接。请检查端口是否正确、服务器是否允许外部连接，或稍后重试。";
            if (r.IndexOf("unreachable", StringComparison.OrdinalIgnoreCase) >= 0 || r.IndexOf("route", StringComparison.OrdinalIgnoreCase) >= 0)
                return "网络不可达。请检查本机网络连接、代理或防火墙设置。";
            if (r.IndexOf("port", StringComparison.OrdinalIgnoreCase) >= 0)
                return "端口无效或被服务器拒绝。TeamSpeak 默认语音端口为 9987，请检查端口设置。";
            if (r.IndexOf("closed", StringComparison.OrdinalIgnoreCase) >= 0 || r.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0 || r.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0)
                return "连接超时或被服务器关闭。请检查服务器地址、端口、服务器是否在线，以及本机防火墙是否允许 UDP。";
            return "连接失败：" + r;
        }

        /// <summary>Starts local audio I/O after connecting. Failure is logged but does not drop the session.</summary>
        private void StopAudioIfEpoch(int expectedEpoch)
        {
            if (expectedEpoch <= 0) return;
            audioGate.Wait();
            try
            {
                if (Volatile.Read(ref audioEpoch) == expectedEpoch)
                {
                    try { audio.Stop(); } catch { }
                }
            }
            finally
            {
                audioGate.Release();
            }
        }

        /// <summary>Starts (or restarts) local audio I/O. Only the newest request wins; failure is logged but does not drop the session.</summary>
        public void StartAudio(string inputDeviceId, string outputDeviceId)
        {
            // The epoch is bumped before waiting on audioGate: a slower, older request that acquires
            // the gate late will see the mismatch and skip, while the newest request always wins.
            int epoch = Interlocked.Increment(ref audioEpoch);
            audioGate.Wait();
            try
            {
                if (epoch != Volatile.Read(ref audioEpoch) || State != ConnectionState.Connected) return;
                audio.Start(inputDeviceId, outputDeviceId);
            }
            catch (Exception ex)
            {
                AppLog.Warn("启动音频设备失败：" + ex.Message);
                try { audio.Stop(); } catch { }
            }
            finally
            {
                audioGate.Release();
            }
        }

        public void StopAudio()
        {
            Interlocked.Increment(ref audioEpoch);
            audioGate.Wait();
            try { try { audio.Stop(); } catch { } }
            finally { audioGate.Release(); }
        }

        public async Task DisconnectAsync()
        {
            DedicatedTaskScheduler s = null;
            TsFullClient c = null;
            bool wasConnecting = false;
            TaskCompletionSource<string> abort = null;
            CancellationTokenSource cts = null;
            int stopEpoch;

            lock (gate)
            {
                if (state == ConnectionState.Disconnected && scheduler == null && client == null && activeConnectId == 0)
                    return;
                wasConnecting = state == ConnectionState.Connecting || activeConnectId != 0;
                state = ConnectionState.Disconnected;
                stopEpoch = Interlocked.Increment(ref audioEpoch);
                if (wasConnecting)
                {
                    // The pending ConnectAsync owns its local scheduler/client and will clean them
                    // up when the abort/cancellation reaches it. Do not dispose them here concurrently.
                    activeConnectId = 0;
                    abort = connectAbort;
                    cts = connectCts;
                    connectAbort = null;
                    connectCts = null;
                    scheduler = null;
                    client = null;
                }
                else
                {
                    s = scheduler;
                    c = client;
                    scheduler = null;
                    client = null;
                    connectAbort = null;
                    connectCts = null;
                }
            }

            if (cts != null) { try { cts.Cancel(); } catch { } }
            if (abort != null) abort.TrySetResult("用户已断开");

            await Task.Run(() => StopAudioIfEpoch(stopEpoch)).ConfigureAwait(false);

            if (!wasConnecting)
            {
                try
                {
                    if (s != null && c != null && c.Connected)
                    {
                        AppLog.Info("正在断开连接…");
                        await s.InvokeAsync(async () =>
                        {
                            try { await c.Disconnect(); } catch { }
                            return 0;
                        }).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Warn("断开连接时出现异常：" + ex.Message);
                }
                try { c?.Dispose(); } catch { }
                try { s?.Dispose(); } catch { }
            }

            AppLog.Info("已断开与服务器的连接");
            Post(() => StateChanged?.Invoke(ConnectionState.Disconnected, "已断开"));
        }

        // ------------------------------------------------------------------ channel switch

        /// <summary>Moves to a channel. Returns null on success, otherwise a server error text.</summary>
        public async Task<string> JoinChannelWithErrorAsync(int channelId, string password)
        {
            DedicatedTaskScheduler s;
            TsFullClient c;
            lock (gate) { s = scheduler; c = client; }
            if (s == null || c == null || !c.Connected)
                return "未连接服务器";

            try
            {
                var res = await s.InvokeAsync(() => c.ClientMove(c.ClientId, new ChannelId((ulong)channelId),
                    string.IsNullOrEmpty(password) ? null : password)).ConfigureAwait(false);
                if (!res.Ok)
                {
                    var err = res.Error.ErrorFormat();
                    AppLog.Error("切换频道失败：" + err);
                    return string.IsNullOrEmpty(err) ? "服务器拒绝了进入频道的请求" : err;
                }
                AppLog.Info("正在切换到频道…");
                QueueSnapshot();
                return null;
            }
            catch (Exception ex)
            {
                AppLog.Error("切换频道异常：" + ex.Message);
                return ex.Message;
            }
        }

        public async Task<bool> JoinChannelAsync(int channelId, string password)
        {
            return await JoinChannelWithErrorAsync(channelId, password).ConfigureAwait(false) == null;
        }

        // ------------------------------------------------------------------ snapshot

        private void QueueSnapshot()
        {
            // Coalesce server event bursts: one worker waits for a short quiet window and then
            // runs single-flight; events arriving during the request schedule exactly one follow-up.
            Interlocked.Exchange(ref refreshPending, 1);
            StartSnapshotWorker();
        }

        private void StartSnapshotWorker()
        {
            if (Interlocked.CompareExchange(ref refreshRunning, 1, 0) != 0) return;
            Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        await Task.Delay(120).ConfigureAwait(false);
                        Interlocked.Exchange(ref refreshPending, 0);
                        await RequestSnapshotAsync().ConfigureAwait(false);
                        if (Volatile.Read(ref refreshPending) == 0) break;
                    }
                }
                catch
                {
                    // Next server event will retry the snapshot.
                }
                finally
                {
                    Volatile.Write(ref refreshRunning, 0);
                    if (Volatile.Read(ref refreshPending) == 1) StartSnapshotWorker();
                }
            });
        }

        private async Task RequestSnapshotAsync()
        {
            DedicatedTaskScheduler s;
            TsFullClient c;
            lock (gate) { s = scheduler; c = client; }
            if (s == null || c == null) return;
            if (State != ConnectionState.Connected) return;

            try
            {
                ServerSnapshot snapshot = null;
                await s.Invoke(() =>
                {
                    snapshot = BuildSnapshot(c);
                    return 0;
                }).ConfigureAwait(false);

                if (snapshot == null) return;
                if (string.Equals(snapshot.Signature, lastSnapshotSignature, StringComparison.Ordinal)) return;
                lastSnapshotSignature = snapshot.Signature;
                Post(() => { if (State == ConnectionState.Connected) SnapshotChanged?.Invoke(snapshot); });
            }
            catch
            {
                // Client may have disconnected while building the snapshot; next event will refresh.
            }
        }

        private static string ComputeSignature(ServerSnapshot s)
        {
            var sb = new StringBuilder(512);
            sb.Append(s.ServerName).Append('\u001f').Append(s.Address).Append('\u001f')
              .Append(s.CurrentChannelId).Append('\u001f').Append(s.MaxClients).Append('\u001f').Append(s.OwnClientId);
            for (int i = 0; i < s.Channels.Count; i++)
            {
                var ch = s.Channels[i];
                sb.Append('\u001e').Append(ch.Id).Append('\u001f').Append(ch.Name).Append('\u001f').Append(ch.Depth)
                  .Append('\u001f').Append(ch.Occupancy).Append('\u001f').Append(ch.HasPassword ? '1' : '0')
                  .Append('\u001f').Append(ch.IsCurrent ? '1' : '0').Append('\u001f').Append(ch.IsSubscribed ? '1' : '0')
                  .Append('\u001f').Append(ch.Topic);
            }
            for (int i = 0; i < s.Users.Count; i++)
            {
                var u = s.Users[i];
                sb.Append('\u001d').Append(u.Id).Append('\u001f').Append(u.Name).Append('\u001f').Append(u.ChannelId)
                  .Append('\u001f').Append(u.ChannelName).Append('\u001f').Append(u.IsSelf ? '1' : '0')
                  .Append('\u001f').Append(u.InputMuted ? '1' : '0').Append('\u001f').Append(u.OutputMuted ? '1' : '0')
                  .Append('\u001f').Append(u.Away ? '1' : '0').Append('\u001f').Append(u.AwayMessage)
                  .Append('\u001f').Append(u.Recording ? '1' : '0').Append('\u001f').Append(u.PrioritySpeaker ? '1' : '0')
                  .Append('\u001f').Append(u.Commander ? '1' : '0').Append('\u001f').Append(u.Version)
                  .Append('\u001f').Append(u.Platform).Append('\u001f').Append(u.Description)
                  .Append('\u001f').Append(u.ClientType).Append('\u001f').Append(u.Groups)
                  .Append('\u001f').Append(u.Country).Append('\u001f').Append(u.Uid)
                  .Append('\u001f').Append(u.StatusSummary);
            }
            return sb.ToString();
        }

        private ServerSnapshot BuildSnapshot(TsFullClient c)
        {
            var book = c.Book;
            var snapshot = new ServerSnapshot
            {
                ServerName = string.IsNullOrWhiteSpace(book.Server.Name) ? "TeamSpeak 服务器" : book.Server.Name,
                ServerVersion = book.Server.Version ?? string.Empty,
                Address = resolvedAddress,
                MaxClients = book.Server.MaxClients,
                OwnClientId = book.OwnClient.Value
            };

            // Group names for display in the user details panel.
            var groupNames = new Dictionary<ulong, string>();
            foreach (var kv in book.Groups)
            {
                try { groupNames[kv.Key.Value] = kv.Value.Name; } catch { }
            }

            var clients = book.Clients.Values.ToList();
            var occupancy = new Dictionary<ulong, int>();
            var channelNames = new Dictionary<ulong, string>();
            foreach (var ch in book.Channels.Values)
            {
                occupancy[ch.Id.Value] = 0;
                channelNames[ch.Id.Value] = ch.Name ?? "未命名频道";
            }

            int selfChannelId = 0;
            var self = book.Self();
            if (self != null) selfChannelId = (int)self.Channel.Value;
            snapshot.CurrentChannelId = selfChannelId;

            foreach (var cl in clients)
            {
                ulong cid = cl.Channel.Value;
                if (occupancy.ContainsKey(cid)) occupancy[cid]++;
                string chName;
                if (!channelNames.TryGetValue(cid, out chName)) chName = "未知频道";

                string version = string.Empty, platform = string.Empty;
                try
                {
                    if (cl.OptionalData != null)
                    {
                        version = cl.OptionalData.Version ?? string.Empty;
                        platform = cl.OptionalData.Platform ?? string.Empty;
                    }
                }
                catch { }

                string groups = string.Empty;
                try
                {
                    if (cl.ServerGroups != null && cl.ServerGroups.Count > 0)
                    {
                        var names = new List<string>();
                        foreach (var gid in cl.ServerGroups)
                        {
                            string gn;
                            if (groupNames.TryGetValue(gid.Value, out gn)) names.Add(gn);
                        }
                        groups = string.Join(" · ", names.Take(6));
                    }
                }
                catch { }

                var statusParts = new List<string>();
                if (cl.InputMuted) statusParts.Add("麦克风静音");
                if (cl.OutputMuted) statusParts.Add("扬声器静音");
                if (cl.AwayMessage != null) statusParts.Add("离开");
                if (cl.IsRecording) statusParts.Add("录音中");
                if (cl.IsPrioritySpeaker) statusParts.Add("优先发言");
                if (cl.IsChannelCommander) statusParts.Add("频道指挥");
                if (statusParts.Count == 0) statusParts.Add("在线");

                snapshot.Users.Add(new UserInfo
                {
                    Id = cl.Id.Value,
                    Name = string.IsNullOrWhiteSpace(cl.Name) ? "未知用户" : cl.Name,
                    ChannelId = (int)cid,
                    ChannelName = chName,
                    IsSelf = cl.Id.Value == book.OwnClient.Value,
                    InputMuted = cl.InputMuted,
                    OutputMuted = cl.OutputMuted,
                    Away = cl.AwayMessage != null,
                    AwayMessage = cl.AwayMessage ?? string.Empty,
                    Recording = cl.IsRecording,
                    PrioritySpeaker = cl.IsPrioritySpeaker,
                    Commander = cl.IsChannelCommander,
                    Version = version,
                    Platform = platform,
                    Description = cl.Description ?? string.Empty,
                    ClientType = cl.ClientType == ClientType.Full ? "语音客户端" : "ServerQuery",
                    Groups = groups,
                    Country = cl.CountryCode ?? string.Empty,
                    Uid = cl.Uid.HasValue ? (cl.Uid.Value.Value ?? string.Empty) : string.Empty,
                    StatusSummary = string.Join(" · ", statusParts)
                });
            }

            snapshot.Users = snapshot.Users.OrderBy(u => u.IsSelf ? 0 : 1).ThenBy(u => u.ChannelName, StringComparer.CurrentCultureIgnoreCase).ThenBy(u => u.Name, StringComparer.Ordinal).ThenBy(u => u.Id).ToList();

            // Build channel tree following TS3 parent/order links, with a safe fallback to id order.
            var channels = book.Channels.Values.ToList();
            var byParent = new Dictionary<ulong, List<Channel>>();
            foreach (var ch in channels)
            {
                ulong pid = ch.Parent.Value;
                List<Channel> list;
                if (!byParent.TryGetValue(pid, out list))
                {
                    list = new List<Channel>();
                    byParent[pid] = list;
                }
                list.Add(ch);
            }

            var visited = new HashSet<ulong>();
            Action<ulong, int> emit = null;
            emit = (parentId, depth) =>
            {
                List<Channel> group;
                if (!byParent.TryGetValue(parentId, out group)) return;

                var referenced = new HashSet<ulong>();
                foreach (var ch in group)
                {
                    ulong ord = ch.Order.Value;
                    if (ord != 0) referenced.Add(ord);
                }

                var ordered = new List<Channel>();
                foreach (var head in group.Where(x => !referenced.Contains(x.Id.Value)).OrderBy(x => x.Id.Value))
                {
                    var cur = head;
                    while (cur != null && visited.Add(cur.Id.Value))
                    {
                        ordered.Add(cur);
                        ulong nextId = cur.Order.Value;
                        cur = nextId == 0 ? null : group.FirstOrDefault(x => x.Id.Value == nextId && !visited.Contains(x.Id.Value));
                    }
                }
                foreach (var rest in group.Where(x => !visited.Contains(x.Id.Value)).OrderBy(x => x.Id.Value))
                {
                    visited.Add(rest.Id.Value);
                    ordered.Add(rest);
                }

                foreach (var ch in ordered)
                {
                    int occ;
                    occupancy.TryGetValue(ch.Id.Value, out occ);
                    snapshot.Channels.Add(new ChannelNode
                    {
                        Id = (int)ch.Id.Value,
                        Name = ch.Name ?? "未命名频道",
                        Depth = depth,
                        Occupancy = occ,
                        HasPassword = ch.HasPassword == true,
                        IsCurrent = (int)ch.Id.Value == selfChannelId,
                        IsSubscribed = ch.Subscribed,
                        Topic = ch.Topic ?? string.Empty
                    });
                    emit(ch.Id.Value, depth + 1);
                }
            };
            emit(0, 0);

            // Any orphaned channels (should not happen) are still listed.
            foreach (var ch in channels.Where(x => !visited.Contains(x.Id.Value)))
            {
                int occ;
                occupancy.TryGetValue(ch.Id.Value, out occ);
                snapshot.Channels.Add(new ChannelNode
                {
                    Id = (int)ch.Id.Value,
                    Name = ch.Name ?? "未命名频道",
                    Depth = 0,
                    Occupancy = occ,
                    HasPassword = ch.HasPassword == true,
                    IsCurrent = (int)ch.Id.Value == selfChannelId,
                    IsSubscribed = ch.Subscribed,
                    Topic = ch.Topic ?? string.Empty
                });
            }

            // Group members under their channels so the channel panel can present one unified tree.
            // The same UserInfo instances are also kept in snapshot.Users so speaking updates apply to both.
            var usersByChannel = new Dictionary<int, List<UserInfo>>();
            foreach (var user in snapshot.Users)
            {
                List<UserInfo> list;
                if (!usersByChannel.TryGetValue(user.ChannelId, out list))
                {
                    list = new List<UserInfo>();
                    usersByChannel[user.ChannelId] = list;
                }
                list.Add(user);
            }
            foreach (var node in snapshot.Channels)
            {
                List<UserInfo> members;
                node.Users = usersByChannel.TryGetValue(node.Id, out members) ? members : new List<UserInfo>();
            }

            snapshot.Signature = ComputeSignature(snapshot);
            return snapshot;
        }

        // ------------------------------------------------------------------ user speaking

        /// <summary>Ping / jitter / packet loss / speech bandwidth of the current connection. Safe from the UI thread.</summary>
        public ConnectionStats GetConnectionStats()
        {
            TsFullClient c;
            lock (gate) c = client;
            if (c == null) return default;
            try { return c.GetConnectionStats(); }
            catch { return default; }
        }

        /// <summary>Returns true while the given client has sent voice packets within the last moment.</summary>
        public bool IsSpeaking(int clientId, int windowMs = 450)
        {
            long last;
            if (!speakers.TryGetValue(clientId, out last)) return false;
            return unchecked(Environment.TickCount - last) < windowMs;
        }

        public void Dispose()
        {
            try { deviceWatcher?.Dispose(); } catch { }
            DedicatedTaskScheduler s;
            TsFullClient c;
            TaskCompletionSource<string> abort;
            CancellationTokenSource cts;
            lock (gate)
            {
                s = scheduler;
                c = client;
                scheduler = null;
                client = null;
                abort = connectAbort;
                cts = connectCts;
                connectAbort = null;
                connectCts = null;
                activeConnectId = 0;
                state = ConnectionState.Disconnected;
            }
            if (cts != null) { try { cts.Cancel(); } catch { } }
            if (abort != null) abort.TrySetResult("应用退出");
            audioGate.Wait();
            try { try { audio.Dispose(); } catch { } }
            finally { audioGate.Release(); }
            // Best-effort graceful leave so the server drops this client immediately instead of
            // keeping a ghost session (which blocks quick reconnects with "too many clones").
            try
            {
                if (s != null && c != null && c.Connected)
                {
                    var leave = s.InvokeAsync(async () => { try { await c.Disconnect(); } catch { } return 0; });
                    leave.Wait(500);
                }
            }
            catch { }
            try { c?.Dispose(); } catch { }
            try { s?.Dispose(); } catch { }
        }
    }
}

