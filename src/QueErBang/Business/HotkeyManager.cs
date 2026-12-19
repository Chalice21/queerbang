using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace QueErBang.Business
{
    /// <summary>
    /// Global push-to-talk key listener using a low-level keyboard hook (WH_KEYBOARD_LL).
    /// Unlike RegisterHotKey it provides both key-down and key-up, which is required for hold-to-talk.
    /// </summary>
    public sealed class HotkeyManager : IDisposable
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;
        private const int VK_SHIFT = 0x10;
        private const int VK_CONTROL = 0x11;
        private const int VK_MENU = 0x12;

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        private IntPtr hookHandle = IntPtr.Zero;
        private LowLevelKeyboardProc hookProc; // keep delegate alive while hooked

        private int targetVk;
        private bool needCtrl, needAlt, needShift;
        private volatile bool suppressed;   // true while capturing a new hotkey in settings
        private volatile bool swallow;      // swallow the PTT key while connected
        private volatile bool held;
        private readonly object sync = new object();
        // Safety net for missed key-up events (lock screen, UAC secure desktop, hook timeout).
        // Runs only while a key is held, so idle cost is zero.
        private Timer releaseWatch;

        /// <summary>Raised when the configured PTT key is pressed (true) or released (false).</summary>
        public event Action<bool> PttChanged;

        public bool IsHooked => hookHandle != IntPtr.Zero;

        public void Configure(int virtualKey, bool ctrl, bool alt, bool shift)
        {
            lock (sync)
            {
                ResetHeld();
                targetVk = virtualKey;
                needCtrl = ctrl;
                needAlt = alt;
                needShift = shift;
            }
        }

        /// <summary>While true the hook ignores PTT keys (used when recording a new hotkey).</summary>
        public void SetSuppressed(bool value)
        {
            suppressed = value;
            if (value) ResetHeld();
        }

        /// <summary>Swallow the PTT key system-wide while connected so it does not trigger other apps.</summary>
        public void SetSwallow(bool value)
        {
            swallow = value;
            if (!value) ResetHeld();
        }

        private void ResetHeld()
        {
            StopReleaseWatch();
            if (held)
            {
                held = false;
                try { PttChanged?.Invoke(false); } catch { }
            }
        }

        private void ArmHeld()
        {
            held = true;
            if (releaseWatch == null)
            {
                lock (sync)
                {
                    if (releaseWatch == null)
                        releaseWatch = new Timer(OnReleaseWatch, null, Timeout.Infinite, Timeout.Infinite);
                }
            }
            try { releaseWatch?.Change(100, 100); } catch { }
        }

        private void StopReleaseWatch()
        {
            try { releaseWatch?.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
        }

        private void OnReleaseWatch(object state)
        {
            try
            {
                if (!held) { StopReleaseWatch(); return; }
                int vk = targetVk;
                if (vk <= 0) { ResetHeld(); return; }
                if (!IsKeyDown(vk))
                {
                    // Key-up was lost (for example the workstation locked while PTT was held).
                    StopReleaseWatch();
                    if (held)
                    {
                        held = false;
                        var handler = PttChanged;
                        if (handler != null) handler(false);
                    }
                }
            }
            catch
            {
                // Timer callbacks must never throw.
            }
        }

        public bool Start()
        {
            lock (sync)
            {
                if (hookHandle != IntPtr.Zero) return true;
                hookProc = HookCallback;
                hookHandle = SetWindowsHookEx(WH_KEYBOARD_LL, hookProc, GetModuleHandle(null), 0);
                if (hookHandle == IntPtr.Zero)
                {
                    AppLog.Warn("全局热键监听初始化失败（错误码 " + Marshal.GetLastWin32Error() + "），按键说话仍可使用界面按钮。");
                    return false;
                }
                return true;
            }
        }

        public void Stop()
        {
            lock (sync)
            {
                ResetHeld();
                if (hookHandle != IntPtr.Zero)
                {
                    try { UnhookWindowsHookEx(hookHandle); } catch { }
                    hookHandle = IntPtr.Zero;
                }
                hookProc = null;
            }
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0 && !suppressed)
                {
                    int vk = Marshal.ReadInt32(lParam); // KBDLLHOOKSTRUCT.vkCode is the first field
                    int msg = wParam.ToInt32();
                    bool isDown = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                    bool isUp = msg == WM_KEYUP || msg == WM_SYSKEYUP;

                    if (vk == targetVk && (isDown || isUp))
                    {
                        if (isDown)
                        {
                            bool modifiersMatch =
                                (IsKeyDown(VK_CONTROL) == needCtrl) &&
                                (IsKeyDown(VK_MENU) == needAlt) &&
                                (IsKeyDown(VK_SHIFT) == needShift);
                            if (modifiersMatch)
                            {
                                if (!held)
                                {
                                    held = true;
                                    ArmHeld();
                                    var handler = PttChanged;
                                    if (handler != null) handler(true);
                                }
                                if (swallow) return (IntPtr)1;
                            }
                        }
                        else
                        {
                            if (held)
                            {
                                held = false;
                                StopReleaseWatch();
                                var handler = PttChanged;
                                if (handler != null) handler(false);
                            }
                            if (swallow) return (IntPtr)1;
                        }
                    }
                }
            }
            catch
            {
                // Hook callbacks must never throw; fall through to the next hook.
            }
            return CallNextHookEx(hookHandle, nCode, wParam, lParam);
        }

        private static bool IsKeyDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

        public void Dispose()
        {
            Stop();
            lock (sync)
            {
                try { releaseWatch?.Dispose(); } catch { }
                releaseWatch = null;
            }
        }
    }
}