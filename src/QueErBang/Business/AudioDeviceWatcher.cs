using System;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace QueErBang.Business
{
    /// <summary>
    /// Watches Windows audio endpoint changes (device plugged/unplugged, enabled/disabled,
    /// default device switched) through the native IMMNotificationClient callback and
    /// coalesces bursts of callbacks into a single debounced event.
    /// </summary>
    public sealed class AudioDeviceWatcher : IMMNotificationClient, IDisposable
    {
        private readonly MMDeviceEnumerator enumerator;
        private readonly Timer debounce;
        private int disposed;
        private bool registered;

        /// <summary>Raised on a thread-pool thread after audio endpoints changed (debounced).</summary>
        public event Action DevicesChanged;

        public AudioDeviceWatcher()
        {
            debounce = new Timer(OnDebounceElapsed, null, Timeout.Infinite, Timeout.Infinite);
            try
            {
                enumerator = new MMDeviceEnumerator();
                int hr = enumerator.RegisterEndpointNotificationCallback(this);
                registered = hr == 0;
                if (!registered)
                    AppLog.Warn("无法监听音频设备变化（HRESULT 0x" + hr.ToString("X8") + "）");
            }
            catch (Exception ex)
            {
                AppLog.Warn("初始化音频设备监听失败：" + ex.Message);
            }
        }

        private void Schedule()
        {
            if (Volatile.Read(ref disposed) != 0) return;
            try { debounce.Change(500, Timeout.Infinite); } catch { }
        }

        private void OnDebounceElapsed(object state)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            try { DevicesChanged?.Invoke(); } catch { }
        }

        public void OnDeviceStateChanged(string deviceId, DeviceState newState) => Schedule();
        public void OnDeviceAdded(string pwstrDeviceId) => Schedule();
        public void OnDeviceRemoved(string deviceId) => Schedule();
        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId) => Schedule();

        // Property changes (volume, friendly name, ...) are frequent and do not require restarting audio.
        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            try { if (registered) enumerator.UnregisterEndpointNotificationCallback(this); } catch { }
            try { enumerator?.Dispose(); } catch { }
            try { debounce.Dispose(); } catch { }
        }
    }
}