using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace NinjaTraderLaunchGuard.Core
{
    public sealed class GuardConfig
    {
        public const string DefaultInstallDir = @"C:\ProgramData\NinjaTraderLaunchGuard";
        public const string DefaultConfigFileName = "guard_config.json";
        public const string DefaultServiceName = "NinjaTraderLaunchGuard";

        public bool Enabled { get; set; }
        public string BlockStartBeijingTime { get; set; }
        public string UnlockBeijingTime { get; set; }
        public int CheckIntervalMs { get; set; }
        public int NtpRefreshMinutes { get; set; }
        public int NtpTimeoutMs { get; set; }
        public bool EnableIfeoBlock { get; set; }
        public bool EnableProcessKill { get; set; }
        public List<string> TargetExecutables { get; set; }
        public List<string> NtpServers { get; set; }

        public GuardConfig()
        {
            Enabled = true;
            BlockStartBeijingTime = "06:00";
            UnlockBeijingTime = "14:30";
            CheckIntervalMs = 3000;
            NtpRefreshMinutes = 10;
            NtpTimeoutMs = 2000;
            EnableIfeoBlock = true;
            EnableProcessKill = true;
            TargetExecutables = new List<string> { "NinjaTrader.exe" };
            NtpServers = new List<string>
            {
                "ntp.aliyun.com",
                "ntp.tencent.com",
                "cn.pool.ntp.org",
                "ntp1.aliyun.com",
                "time.cloudflare.com",
                "time.windows.com"
            };
        }

        public static GuardConfig CreateDefault()
        {
            return new GuardConfig();
        }

        public static string GetDefaultConfigPath()
        {
            return Path.Combine(DefaultInstallDir, DefaultConfigFileName);
        }

        public void Normalize()
        {
            TimeSpan parsed;
            if (!TryParseTimeOfDay(BlockStartBeijingTime, out parsed))
                BlockStartBeijingTime = "06:00";
            else
                BlockStartBeijingTime = FormatTimeOfDay(parsed);

            if (!TryParseTimeOfDay(UnlockBeijingTime, out parsed))
                UnlockBeijingTime = "14:30";
            else
                UnlockBeijingTime = FormatTimeOfDay(parsed);

            if (CheckIntervalMs < 1000)
                CheckIntervalMs = 1000;
            if (CheckIntervalMs > 60000)
                CheckIntervalMs = 60000;

            if (NtpRefreshMinutes < 1)
                NtpRefreshMinutes = 1;
            if (NtpRefreshMinutes > 180)
                NtpRefreshMinutes = 180;

            if (NtpTimeoutMs < 500)
                NtpTimeoutMs = 500;
            if (NtpTimeoutMs > 10000)
                NtpTimeoutMs = 10000;

            if (TargetExecutables == null || TargetExecutables.Count == 0)
            {
                TargetExecutables = new List<string> { "NinjaTrader.exe" };
            }
            else
            {
                List<string> cleaned = new List<string>();
                for (int i = 0; i < TargetExecutables.Count; i++)
                {
                    string item = (TargetExecutables[i] ?? string.Empty).Trim();
                    if (item.Length == 0)
                        continue;
                    if (!item.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        item = item + ".exe";
                    bool exists = false;
                    for (int j = 0; j < cleaned.Count; j++)
                    {
                        if (string.Equals(cleaned[j], item, StringComparison.OrdinalIgnoreCase))
                        {
                            exists = true;
                            break;
                        }
                    }
                    if (!exists)
                        cleaned.Add(item);
                }
                TargetExecutables = cleaned.Count > 0 ? cleaned : new List<string> { "NinjaTrader.exe" };
            }

            if (NtpServers == null || NtpServers.Count == 0)
            {
                NtpServers = new List<string>
                {
                    "ntp.aliyun.com",
                    "ntp.tencent.com",
                    "cn.pool.ntp.org",
                    "time.windows.com"
                };
            }
        }

        public static GuardConfig LoadOrCreate(string path, bool createIfMissing)
        {
            GuardConfig fallback = CreateDefault();
            if (string.IsNullOrEmpty(path))
                return fallback;

            try
            {
                if (!File.Exists(path))
                {
                    if (createIfMissing)
                        Save(path, fallback);
                    return fallback;
                }

                string json = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                    return fallback;

                JavaScriptSerializer serializer = new JavaScriptSerializer();
                GuardConfig loaded = serializer.Deserialize<GuardConfig>(json);
                if (loaded == null)
                    return fallback;

                loaded.Normalize();
                return loaded;
            }
            catch
            {
                return fallback;
            }
        }

        public static void Save(string path, GuardConfig config)
        {
            if (string.IsNullOrEmpty(path))
                return;

            GuardConfig effective = config ?? CreateDefault();
            effective.Normalize();

            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            string json = SerializePretty(effective);
            File.WriteAllText(path, json, new UTF8Encoding(false));
        }

        public static bool TryParseTimeOfDay(string text, out TimeSpan result)
        {
            result = TimeSpan.Zero;
            if (string.IsNullOrWhiteSpace(text))
                return false;

            string trimmed = text.Trim();
            string[] formats = new[] { @"hh\:mm", @"h\:mm", @"hh\:mm\:ss", @"h\:mm\:ss" };
            TimeSpan parsed;
            if (!TimeSpan.TryParseExact(trimmed, formats, CultureInfo.InvariantCulture, out parsed))
                return false;

            if (parsed < TimeSpan.Zero || parsed >= TimeSpan.FromHours(24))
                return false;

            result = new TimeSpan(parsed.Hours, parsed.Minutes, parsed.Seconds);
            return true;
        }

        public static string FormatTimeOfDay(TimeSpan value)
        {
            return value.Seconds > 0
                ? string.Format("{0:D2}:{1:D2}:{2:D2}", value.Hours, value.Minutes, value.Seconds)
                : string.Format("{0:D2}:{1:D2}", value.Hours, value.Minutes);
        }

        public static string FormatDurationChinese(int totalSeconds)
        {
            if (totalSeconds <= 0)
                return "0 秒";

            int hours = totalSeconds / 3600;
            int minutes = (totalSeconds % 3600) / 60;
            int seconds = totalSeconds % 60;

            if (hours > 0)
                return string.Format("{0} 小时 {1:D2} 分 {2:D2} 秒", hours, minutes, seconds);
            if (minutes > 0)
                return string.Format("{0} 分 {1:D2} 秒", minutes, seconds);
            return string.Format("{0} 秒", seconds);
        }

        private static string SerializePretty(GuardConfig cfg)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendFormat("  \"Enabled\": {0},\r\n", cfg.Enabled ? "true" : "false");
            sb.AppendFormat("  \"BlockStartBeijingTime\": \"{0}\",\r\n", EscapeJson(cfg.BlockStartBeijingTime));
            sb.AppendFormat("  \"UnlockBeijingTime\": \"{0}\",\r\n", EscapeJson(cfg.UnlockBeijingTime));
            sb.AppendFormat("  \"CheckIntervalMs\": {0},\r\n", cfg.CheckIntervalMs);
            sb.AppendFormat("  \"NtpRefreshMinutes\": {0},\r\n", cfg.NtpRefreshMinutes);
            sb.AppendFormat("  \"NtpTimeoutMs\": {0},\r\n", cfg.NtpTimeoutMs);
            sb.AppendFormat("  \"EnableIfeoBlock\": {0},\r\n", cfg.EnableIfeoBlock ? "true" : "false");
            sb.AppendFormat("  \"EnableProcessKill\": {0},\r\n", cfg.EnableProcessKill ? "true" : "false");

            sb.Append("  \"TargetExecutables\": [");
            for (int i = 0; i < cfg.TargetExecutables.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.AppendFormat("\"{0}\"", EscapeJson(cfg.TargetExecutables[i]));
            }
            sb.AppendLine("],");

            sb.Append("  \"NtpServers\": [");
            for (int i = 0; i < cfg.NtpServers.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.AppendFormat("\"{0}\"", EscapeJson(cfg.NtpServers[i]));
            }
            sb.AppendLine("]");
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static string EscapeJson(string value)
        {
            if (string.IsNullOrEmpty(value))
                return string.Empty;
            return value.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }
    }
}
