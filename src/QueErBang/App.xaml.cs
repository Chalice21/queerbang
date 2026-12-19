using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using QueErBang.Business;

namespace QueErBang
{
    public partial class App : Application
    {
        private const string SingleInstanceMutexName = @"Local\QueErBang.SingleInstance.v1";
        private Mutex instanceMutex;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            if (!AcquireSingleInstance())
            {
                ActivateExistingInstance();
                Shutdown(0);
                return;
            }

            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

            try
            {
                var window = new MainWindow();
                MainWindow = window;
                window.Show();
            }
            catch (Exception ex)
            {
                WriteCrashLog("启动失败", ex);
                MessageBox.Show("雀儿棒启动失败：" + ex.Message + "\n\n详细信息已写入日志文件。", "雀儿棒",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
            }
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            // Keep the voice session alive: log the problem and allow the UI to continue.
            WriteCrashLog("界面线程异常", e.Exception);
            try { AppLog.Error("界面异常：" + e.Exception.Message); } catch { }
            e.Handled = true;
        }

        private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            WriteCrashLog("后台线程异常", e.ExceptionObject as Exception);
        }

        private void OnUnobservedTaskException(object sender, UnobservedTaskExceptionEventArgs e)
        {
            WriteCrashLog("未观察的任务异常", e.Exception);
            try { AppLog.Warn("后台任务异常：" + e.Exception.GetBaseException().Message); } catch { }
            e.SetObserved();
        }

        private bool AcquireSingleInstance()
        {
            try
            {
                bool createdNew;
                instanceMutex = new Mutex(true, SingleInstanceMutexName, out createdNew);
                if (createdNew) return true;
                instanceMutex.Dispose();
                instanceMutex = null;
                return false;
            }
            catch (Exception ex)
            {
                // If the mutex cannot be created, prefer starting rather than silently refusing to run.
                try { AppLog.Warn("单实例检查失败，继续启动：" + ex.Message); } catch { }
                return true;
            }
        }

        private static void ActivateExistingInstance()
        {
            // The first instance may still be creating its window; retry briefly.
            for (int i = 0; i < 15; i++)
            {
                IntPtr hwnd = FindWindow(null, "雀儿棒");
                if (hwnd != IntPtr.Zero)
                {
                    try
                    {
                        ShowWindow(hwnd, SW_RESTORE);
                        SetForegroundWindow(hwnd);
                        FlashWindow(hwnd, true);
                    }
                    catch { }
                    return;
                }
                Thread.Sleep(100);
            }
        }

        private const int SW_RESTORE = 9;
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool FlashWindow(IntPtr hWnd, bool bInvert);

        protected override void OnExit(ExitEventArgs e)
        {
            try { instanceMutex?.ReleaseMutex(); } catch { }
            try { instanceMutex?.Dispose(); } catch { }
            instanceMutex = null;
            base.OnExit(e);
        }

        private static void WriteCrashLog(string title, Exception ex)
        {
            try
            {
                const long maxCrashBytes = 1024 * 1024;
                var path = Path.Combine(ConfigStore.DataDirectory, "crash.log");
                try
                {
                    var info = new FileInfo(path);
                    if (info.Exists && info.Length > maxCrashBytes)
                    {
                        var old = path + ".1";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(path, old);
                    }
                }
                catch { try { File.Delete(path); } catch { } }
                var text = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + title + Environment.NewLine +
                           (ex != null ? ex.ToString() : "(no exception object)") + Environment.NewLine + Environment.NewLine;
                File.AppendAllText(path, text);
            }
            catch
            {
                // Never throw from the crash logger.
            }
        }
    }
}