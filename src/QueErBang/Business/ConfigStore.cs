using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;

namespace QueErBang.Business
{
    /// <summary>Loads and saves user configuration in %AppData%\QueErBang\config.json.</summary>
    public static class ConfigStore
    {
        private static readonly object Sync = new object();
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static string DataDirectory
        {
            get
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "QueErBang");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string ConfigPath => Path.Combine(DataDirectory, "config.json");
        public static string IdentityPath => Path.Combine(DataDirectory, "identity.txt");
        private static string BackupPath => Path.Combine(DataDirectory, "config.broken.json");

        public static AppConfig Load()
        {
            lock (Sync)
            {
                try
                {
                    if (!File.Exists(ConfigPath))
                        return new AppConfig();

                    var json = File.ReadAllText(ConfigPath, Encoding.UTF8);
                    var config = JsonConvert.DeserializeObject<AppConfig>(json) ?? new AppConfig();
                    if (config.Settings == null) config.Settings = new AppSettings();
                    if (config.Servers == null) config.Servers = new System.Collections.Generic.List<ServerProfile>();

                    foreach (var profile in config.Servers)
                    {
                        if (profile.Id == Guid.Empty) profile.Id = Guid.NewGuid();
                        if (profile.Port <= 0 || profile.Port > 65535) profile.Port = 9987;
                        profile.Password = Unprotect(profile.PasswordCipher);
                    }
                    ClampSettings(config.Settings);
                    return config;
                }
                catch (Exception ex)
                {
                    AppLog.Warn("配置文件读取失败，已使用默认配置：" + ex.Message);
                    try
                    {
                        if (File.Exists(ConfigPath))
                            File.Copy(ConfigPath, BackupPath, true);
                    }
                    catch
                    {
                        // Ignore backup failure.
                    }
                    return new AppConfig();
                }
            }
        }

        public static void Save(AppConfig config)
        {
            if (config == null) return;
            lock (Sync)
            {
                try
                {
                    if (config.Settings == null) config.Settings = new AppSettings();
                    if (config.Servers == null) config.Servers = new System.Collections.Generic.List<ServerProfile>();
                    ClampSettings(config.Settings);

                    foreach (var profile in config.Servers)
                        profile.PasswordCipher = Protect(profile.Password);

                    var json = JsonConvert.SerializeObject(config, Formatting.Indented);
                    var tmp = ConfigPath + ".tmp";
                    File.WriteAllText(tmp, json, Utf8NoBom);
                    if (File.Exists(ConfigPath))
                    {
                        try
                        {
                            File.Replace(tmp, ConfigPath, null);
                        }
                        catch
                        {
                            File.Copy(tmp, ConfigPath, true);
                            File.Delete(tmp);
                        }
                    }
                    else
                    {
                        File.Move(tmp, ConfigPath);
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Warn("配置保存失败：" + ex.Message);
                }
            }
        }

        private static void ClampSettings(AppSettings s)
        {
            s.MicGainPercent = Math.Max(0, Math.Min(200, s.MicGainPercent));
            s.OutputVolumePercent = Math.Max(0, Math.Min(100, s.OutputVolumePercent));
            s.VadThresholdDb = Math.Max(-60, Math.Min(-10, s.VadThresholdDb));
            s.VadHoldMs = Math.Max(100, Math.Min(1500, s.VadHoldMs));
            if (s.PttVirtualKey <= 0 || s.PttVirtualKey > 0xFE) s.PttVirtualKey = 0x77;
            if (string.IsNullOrWhiteSpace(s.PttDisplay)) s.PttDisplay = "F8";
            if (string.IsNullOrWhiteSpace(s.DefaultNickname)) s.DefaultNickname = "雀儿棒用户";
            if (s.InputDeviceId == null) s.InputDeviceId = string.Empty;
            if (s.OutputDeviceId == null) s.OutputDeviceId = string.Empty;
            if (double.IsNaN(s.WindowWidth) || double.IsInfinity(s.WindowWidth) || s.WindowWidth < 1000) s.WindowWidth = 1200;
            if (double.IsNaN(s.WindowHeight) || double.IsInfinity(s.WindowHeight) || s.WindowHeight < 560) s.WindowHeight = 760;
            if (s.WindowLeft.HasValue && (double.IsNaN(s.WindowLeft.Value) || double.IsInfinity(s.WindowLeft.Value))) s.WindowLeft = null;
            if (s.WindowTop.HasValue && (double.IsNaN(s.WindowTop.Value) || double.IsInfinity(s.WindowTop.Value))) s.WindowTop = null;
        }

        private static string Protect(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return string.Empty;
            try
            {
                var bytes = Encoding.UTF8.GetBytes(plain);
                var cipher = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
                return Convert.ToBase64String(cipher);
            }
            catch (Exception ex)
            {
                AppLog.Warn("密码加密保存失败：" + ex.Message);
                return string.Empty;
            }
        }

        private static string Unprotect(string cipher)
        {
            if (string.IsNullOrEmpty(cipher)) return string.Empty;
            try
            {
                var bytes = Convert.FromBase64String(cipher);
                var plain = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plain);
            }
            catch
            {
                // Different Windows user or corrupted config: forget the saved password silently.
                return string.Empty;
            }
        }
    }
}