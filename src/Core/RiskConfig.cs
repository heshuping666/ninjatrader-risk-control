using System;
using System.IO;
using System.Web.Script.Serialization;

namespace NinjaTraderRiskControl.Core
{
    /// <summary>
    /// Configuration model for the NinjaTrader risk control plugin.
    /// Enforces a global post-trade cooldown (default 30 minutes) across all accounts.
    /// Persisted as JSON under UserDataDir\RiskControl\config.json.
    /// </summary>
    public sealed class RiskConfig
    {
        public const int DefaultCooldownSeconds = 30 * 60;

        public int CooldownSeconds { get; set; }

        public RiskConfig()
        {
            CooldownSeconds = DefaultCooldownSeconds;
        }

        public static RiskConfig CreateDefault()
        {
            return new RiskConfig
            {
                CooldownSeconds = DefaultCooldownSeconds
            };
        }

        public RiskConfig Clone()
        {
            return new RiskConfig
            {
                CooldownSeconds = CooldownSeconds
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
                CooldownSeconds = CooldownSeconds > 0 ? CooldownSeconds : DefaultCooldownSeconds
            };

            JavaScriptSerializer serializer = new JavaScriptSerializer();
            string json = serializer.Serialize(dto);
            File.WriteAllText(filePath, FormatJson(json));
        }

        public static string FormatDuration(int totalSeconds)
        {
            if (totalSeconds <= 0)
                return "0 秒";

            int minutes = totalSeconds / 60;
            int seconds = totalSeconds % 60;
            if (minutes > 0 && seconds > 0)
                return string.Format("{0} 分 {1:D2} 秒", minutes, seconds);
            if (minutes > 0)
                return string.Format("{0} 分钟", minutes);
            return string.Format("{0} 秒", seconds);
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
        }
    }
}
