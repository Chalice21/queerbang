using System;
using System.IO;

namespace QueErBang.Business
{
    /// <summary>Application-wide log bus. UI subscribes to <see cref="EntryAdded"/>; business code only writes.</summary>
    public static class AppLog
    {
        private static readonly object FileGate = new object();
        private const long MaxLogBytes = 1024 * 1024;

        public sealed class LogEntry
        {
            public DateTime Time { get; }
            public string Level { get; }
            public string Message { get; }

            public LogEntry(DateTime time, string level, string message)
            {
                Time = time;
                Level = level;
                Message = message;
            }
        }

        /// <summary>Raised on an arbitrary thread. UI must marshal to the dispatcher.</summary>
        public static event Action<LogEntry> EntryAdded;

        public static void Info(string message) => Write("信息", message);
        public static void Ok(string message) => Write("连接", message);
        public static void Warn(string message) => Write("提示", message);
        public static void Error(string message) => Write("错误", message);

        private static void Write(string level, string message)
        {
            var entry = new LogEntry(DateTime.Now, level, message ?? string.Empty);

            try
            {
                EntryAdded?.Invoke(entry);
            }
            catch
            {
                // Logging must never take the client down.
            }

            // Persistent copy for troubleshooting connection problems after the app is closed.
            try
            {
                lock (FileGate)
                {
                    Directory.CreateDirectory(ConfigStore.DataDirectory);
                    var path = Path.Combine(ConfigStore.DataDirectory, "app.log");
                    var info = new FileInfo(path);
                    if (info.Exists && info.Length > MaxLogBytes)
                    {
                        // Rotate instead of deleting so the previous crash/session log is still available.
                        var old = path + ".1";
                        try
                        {
                            if (File.Exists(old)) File.Delete(old);
                            File.Move(path, old);
                        }
                        catch
                        {
                            try { File.Delete(path); } catch { }
                        }
                    }
                    File.AppendAllText(path,
                        "[" + entry.Time.ToString("yyyy-MM-dd HH:mm:ss") + "] [" + entry.Level + "] " + entry.Message + Environment.NewLine);
                }
            }
            catch
            {
                // Disk logging is best-effort only.
            }
        }
    }
}