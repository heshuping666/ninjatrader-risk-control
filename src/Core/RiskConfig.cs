using System;
using System.IO;
using System.Web.Script.Serialization;

namespace NinjaTraderRiskControl.Core
{
    /// <summary>
    /// Configuration model for the NinjaTrader risk control plugin.
    /// Enforces a global post-trade cooldown (default 30 minutes) and European-session
    /// trading window (default London 07:00 to Eastern 17:00) across all non-simulation accounts.
    /// Persisted as JSON under UserDataDir\RiskControl\config.json.
    /// </summary>
    public sealed class RiskConfig
    {
        public const int DefaultCooldownSeconds = 30 * 60;
        public const bool DefaultEnforceTradingSession = true;
        public const string DefaultSessionStartLondonTime = "07:00";
        public const string DefaultSessionEndEasternTime = "17:00";
        public const int DefaultMaxContracts = 1;
        public const double DefaultMaxDailyLossUsd = 200.0;

        public int CooldownSeconds { get; set; }
        public bool EnforceTradingSession { get; set; }
        public string SessionStartLondonTime { get; set; }
        public string SessionEndEasternTime { get; set; }
        public int MaxContracts { get; set; }
        public double MaxDailyLossUsd { get; set; }

        public RiskConfig()
        {
            CooldownSeconds = DefaultCooldownSeconds;
            EnforceTradingSession = DefaultEnforceTradingSession;
            SessionStartLondonTime = DefaultSessionStartLondonTime;
            SessionEndEasternTime = DefaultSessionEndEasternTime;
            MaxContracts = DefaultMaxContracts;
            MaxDailyLossUsd = DefaultMaxDailyLossUsd;
        }

        public static RiskConfig CreateDefault()
        {
            return new RiskConfig
            {
                CooldownSeconds = DefaultCooldownSeconds,
                EnforceTradingSession = DefaultEnforceTradingSession,
                SessionStartLondonTime = DefaultSessionStartLondonTime,
                SessionEndEasternTime = DefaultSessionEndEasternTime,
                MaxContracts = DefaultMaxContracts,
                MaxDailyLossUsd = DefaultMaxDailyLossUsd
            };
        }

        public RiskConfig Clone()
        {
            return new RiskConfig
            {
                CooldownSeconds = CooldownSeconds,
                EnforceTradingSession = EnforceTradingSession,
                SessionStartLondonTime = SessionStartLondonTime,
                SessionEndEasternTime = SessionEndEasternTime,
                MaxContracts = MaxContracts,
                MaxDailyLossUsd = MaxDailyLossUsd
            };
        }

        public static RiskConfig LoadOrCreate(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return CreateDefault();

            try
            {
                if (!File.Exists(filePath))
                {
                    RiskConfig defaults = CreateDefault();
                    defaults.Save(filePath);
                    return defaults;
                }

                string json = File.ReadAllText(filePath);
                if (string.IsNullOrWhiteSpace(json))
                    return CreateDefault();

                JavaScriptSerializer serializer = new JavaScriptSerializer();
                RiskConfigDto dto = serializer.Deserialize<RiskConfigDto>(json);
                if (dto == null)
                    return CreateDefault();

                RiskConfig config = new RiskConfig();
                config.CooldownSeconds = (dto.CooldownSeconds.HasValue && dto.CooldownSeconds.Value > 0)
                    ? dto.CooldownSeconds.Value
                    : DefaultCooldownSeconds;
                config.EnforceTradingSession = dto.EnforceTradingSession.HasValue
                    ? dto.EnforceTradingSession.Value
                    : DefaultEnforceTradingSession;
                config.SessionStartLondonTime = NormalizeTimeOfDayString(dto.SessionStartLondonTime, DefaultSessionStartLondonTime);
                config.SessionEndEasternTime = NormalizeTimeOfDayString(dto.SessionEndEasternTime, DefaultSessionEndEasternTime);
                config.MaxContracts = (dto.MaxContracts.HasValue && dto.MaxContracts.Value > 0)
                    ? dto.MaxContracts.Value
                    : DefaultMaxContracts;
                config.MaxDailyLossUsd = (dto.MaxDailyLossUsd.HasValue &&
                    !double.IsNaN(dto.MaxDailyLossUsd.Value) &&
                    !double.IsInfinity(dto.MaxDailyLossUsd.Value) &&
                    dto.MaxDailyLossUsd.Value >= 0.0)
                    ? dto.MaxDailyLossUsd.Value
                    : DefaultMaxDailyLossUsd;

                return config;
            }
            catch
            {
                return CreateDefault();
            }
        }

        public void Save(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return;

            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            RiskConfigDto dto = new RiskConfigDto
            {
                CooldownSeconds = CooldownSeconds > 0 ? CooldownSeconds : DefaultCooldownSeconds,
                EnforceTradingSession = EnforceTradingSession,
                SessionStartLondonTime = NormalizeTimeOfDayString(SessionStartLondonTime, DefaultSessionStartLondonTime),
                SessionEndEasternTime = NormalizeTimeOfDayString(SessionEndEasternTime, DefaultSessionEndEasternTime),
                MaxContracts = MaxContracts > 0 ? MaxContracts : DefaultMaxContracts,
                MaxDailyLossUsd = (!double.IsNaN(MaxDailyLossUsd) && !double.IsInfinity(MaxDailyLossUsd) && MaxDailyLossUsd >= 0.0)
                    ? MaxDailyLossUsd
                    : DefaultMaxDailyLossUsd
            };

            JavaScriptSerializer serializer = new JavaScriptSerializer();
            string json = serializer.Serialize(dto);
            File.WriteAllText(filePath, FormatJson(json));
        }

        public static string FormatDuration(int totalSeconds)
        {
            if (totalSeconds <= 0)
                return "0 秒";

            int hours = totalSeconds / 3600;
            int minutes = (totalSeconds % 3600) / 60;
            int seconds = totalSeconds % 60;
            if (hours > 0)
            {
                if (minutes > 0 && seconds > 0)
                    return string.Format("{0} 小时 {1:D2} 分 {2:D2} 秒", hours, minutes, seconds);
                if (minutes > 0)
                    return string.Format("{0} 小时 {1:D2} 分", hours, minutes);
                if (seconds > 0)
                    return string.Format("{0} 小时 00 分 {1:D2} 秒", hours, seconds);
                return string.Format("{0} 小时", hours);
            }
            if (minutes > 0 && seconds > 0)
                return string.Format("{0} 分 {1:D2} 秒", minutes, seconds);
            if (minutes > 0)
                return string.Format("{0} 分钟", minutes);
            return string.Format("{0} 秒", seconds);
        }

        public static bool TryParseTimeOfDay(string value, out TimeSpan result)
        {
            result = TimeSpan.Zero;
            if (string.IsNullOrWhiteSpace(value))
                return false;

            string trimmed = value.Trim();
            string[] parts = trimmed.Split(':');
            if (parts.Length < 2 || parts.Length > 3)
                return false;

            int hour;
            int minute;
            int second = 0;
            if (!int.TryParse(parts[0], out hour) || !int.TryParse(parts[1], out minute))
                return false;
            if (parts.Length == 3 && !int.TryParse(parts[2], out second))
                return false;

            if (hour < 0 || hour > 23 || minute < 0 || minute > 59 || second < 0 || second > 59)
                return false;

            result = new TimeSpan(hour, minute, second);
            return true;
        }

        private static string NormalizeTimeOfDayString(string value, string fallback)
        {
            TimeSpan parsed;
            if (TryParseTimeOfDay(value, out parsed))
                return string.Format("{0:D2}:{1:D2}", parsed.Hours, parsed.Minutes);
            return fallback;
        }

        private static string FormatJson(string rawJson)
        {
            if (string.IsNullOrEmpty(rawJson))
                return rawJson;

            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            int indent = 0;
            bool inQuotes = false;

            for (int i = 0; i < rawJson.Length; i++)
            {
                char ch = rawJson[i];
                if (ch == '"')
                {
                    int backslashCount = 0;
                    for (int j = i - 1; j >= 0 && rawJson[j] == '\\'; j--)
                        backslashCount++;
                    if (backslashCount % 2 == 0)
                        inQuotes = !inQuotes;
                    sb.Append(ch);
                }
                else if (!inQuotes)
                {
                    if (ch == '{' || ch == '[')
                    {
                        sb.Append(ch);
                        sb.AppendLine();
                        indent++;
                        sb.Append(new string(' ', indent * 2));
                    }
                    else if (ch == '}' || ch == ']')
                    {
                        sb.AppendLine();
                        indent = Math.Max(0, indent - 1);
                        sb.Append(new string(' ', indent * 2));
                        sb.Append(ch);
                    }
                    else if (ch == ',')
                    {
                        sb.Append(ch);
                        sb.AppendLine();
                        sb.Append(new string(' ', indent * 2));
                    }
                    else if (ch == ':')
                    {
                        sb.Append(": ");
                    }
                    else if (!char.IsWhiteSpace(ch))
                    {
                        sb.Append(ch);
                    }
                }
                else
                {
                    sb.Append(ch);
                }
            }

            return sb.ToString();
        }

        private sealed class RiskConfigDto
        {
            public int? CooldownSeconds { get; set; }
            public bool? EnforceTradingSession { get; set; }
            public string SessionStartLondonTime { get; set; }
            public string SessionEndEasternTime { get; set; }
            public int? MaxContracts { get; set; }
            public double? MaxDailyLossUsd { get; set; }
        }
    }
}
