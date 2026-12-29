using System;

namespace NinjaTraderRiskControl.Core
{
    public sealed class TradingSessionStatus
    {
        public bool IsEnforced { get; set; }
        public bool IsWithinTradingSession { get; set; }
        public int SecondsUntilSessionOpen { get; set; }
        public DateTime SessionStartUtc { get; set; }
        public DateTime SessionEndUtc { get; set; }
        public string StartLondonLabel { get; set; }
        public string EndEasternLabel { get; set; }
        public string StartBeijingLabel { get; set; }
        public string EndBeijingLabel { get; set; }
        public bool IsLondonDaylightSaving { get; set; }
        public string BlockReason { get; set; }
    }

    /// <summary>
    /// Evaluates whether the current UTC timestamp falls inside the allowed European/US trading session.
    /// Anchors session start to London time (GMT Standard Time, default 07:00) and session close to
    /// US Eastern time (Eastern Standard Time, default 17:00) so DST transitions and US/EU DST offset
    /// weeks are handled automatically.
    /// </summary>
    public static class TradingSessionPolicy
    {
        private static readonly TimeZoneInfo LondonTimeZone = ResolveTimeZone("GMT Standard Time", TimeSpan.Zero);
        private static readonly TimeZoneInfo EasternTimeZone = ResolveTimeZone("Eastern Standard Time", TimeSpan.FromHours(-5));
        private static readonly TimeZoneInfo BeijingTimeZone = ResolveTimeZone("China Standard Time", TimeSpan.FromHours(8));

        public static TradingSessionStatus Evaluate(DateTime utcNow, RiskConfig config)
        {
            DateTime normalizedUtc = NormalizeUtc(utcNow);
            RiskConfig effectiveConfig = config ?? RiskConfig.CreateDefault();

            TimeSpan startLondon;
            if (!RiskConfig.TryParseTimeOfDay(effectiveConfig.SessionStartLondonTime, out startLondon))
                startLondon = new TimeSpan(7, 0, 0);

            TimeSpan endEastern;
            if (!RiskConfig.TryParseTimeOfDay(effectiveConfig.SessionEndEasternTime, out endEastern))
                endEastern = new TimeSpan(17, 0, 0);

            DateTime easternNow = TimeZoneInfo.ConvertTimeFromUtc(normalizedUtc, EasternTimeZone);
            DateTime sessionDate = (easternNow.TimeOfDay < endEastern)
                ? easternNow.Date
                : easternNow.Date.AddDays(1);

            DateTime sessionStartLondonLocal = sessionDate.Add(startLondon);
            DateTime sessionEndEasternLocal = sessionDate.Add(endEastern);

            DateTime sessionStartUtc = SafeConvertToUtc(sessionStartLondonLocal, LondonTimeZone);
            DateTime sessionEndUtc = SafeConvertToUtc(sessionEndEasternLocal, EasternTimeZone);

            DateTime startBeijing = TimeZoneInfo.ConvertTimeFromUtc(sessionStartUtc, BeijingTimeZone);
            DateTime endBeijing = TimeZoneInfo.ConvertTimeFromUtc(sessionEndUtc, BeijingTimeZone);
            bool isLondonDst = LondonTimeZone.IsDaylightSavingTime(sessionStartUtc);

            string startLondonLabel = string.Format("{0:D2}:{1:D2}", startLondon.Hours, startLondon.Minutes);
            string endEasternLabel = string.Format("{0:D2}:{1:D2}", endEastern.Hours, endEastern.Minutes);
            string startBeijingLabel = startBeijing.ToString("HH:mm");
            string endBeijingLabel = endBeijing.ToString("HH:mm");

            if (!effectiveConfig.EnforceTradingSession)
            {
                return new TradingSessionStatus
                {
                    IsEnforced = false,
                    IsWithinTradingSession = true,
                    SecondsUntilSessionOpen = 0,
                    SessionStartUtc = sessionStartUtc,
                    SessionEndUtc = sessionEndUtc,
                    StartLondonLabel = startLondonLabel,
                    EndEasternLabel = endEasternLabel,
                    StartBeijingLabel = startBeijingLabel,
                    EndBeijingLabel = endBeijingLabel,
                    IsLondonDaylightSaving = isLondonDst,
                    BlockReason = string.Empty
                };
            }

            bool isOpen = normalizedUtc >= sessionStartUtc && normalizedUtc < sessionEndUtc;
            int secondsUntilOpen = 0;
            string blockReason = string.Empty;

            if (!isOpen)
            {
                double diffSeconds = (sessionStartUtc - normalizedUtc).TotalSeconds;
                secondsUntilOpen = diffSeconds > 0 ? (int)Math.Ceiling(diffSeconds) : 0;
                blockReason = string.Format(
                    "未到欧盘交易时段（伦敦 {0} / 北京 {1} 开放，剩余 {2}）",
                    startLondonLabel,
                    startBeijingLabel,
                    RiskConfig.FormatDuration(secondsUntilOpen));
            }

            return new TradingSessionStatus
            {
                IsEnforced = true,
                IsWithinTradingSession = isOpen,
                SecondsUntilSessionOpen = secondsUntilOpen,
                SessionStartUtc = sessionStartUtc,
                SessionEndUtc = sessionEndUtc,
                StartLondonLabel = startLondonLabel,
                EndEasternLabel = endEasternLabel,
                StartBeijingLabel = startBeijingLabel,
                EndBeijingLabel = endBeijingLabel,
                IsLondonDaylightSaving = isLondonDst,
                BlockReason = blockReason
            };
        }

        public static string GetTradingDayKey(DateTime utcNow, RiskConfig config)
        {
            DateTime normalizedUtc = NormalizeUtc(utcNow);
            RiskConfig effectiveConfig = config ?? RiskConfig.CreateDefault();

            TimeSpan endEastern;
            if (!RiskConfig.TryParseTimeOfDay(effectiveConfig.SessionEndEasternTime, out endEastern))
                endEastern = new TimeSpan(17, 0, 0);

            DateTime easternNow = TimeZoneInfo.ConvertTimeFromUtc(normalizedUtc, EasternTimeZone);
            DateTime sessionDate = (easternNow.TimeOfDay < endEastern)
                ? easternNow.Date
                : easternNow.Date.AddDays(1);

            return sessionDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        }

        public static string FormatSessionWindowSummary(DateTime utcNow, RiskConfig config)
        {
            TradingSessionStatus status = Evaluate(utcNow, config);
            string dstLabel = status.IsLondonDaylightSaving ? "夏令时" : "冬令时";
            return string.Format(
                "伦敦 {0}（{1}北京 {2}）至 美东 {3}（次日北京 {4}）",
                status.StartLondonLabel,
                dstLabel,
                status.StartBeijingLabel,
                status.EndEasternLabel,
                status.EndBeijingLabel);
        }

        private static DateTime NormalizeUtc(DateTime value)
        {
            if (value.Kind == DateTimeKind.Utc)
                return value;
            if (value.Kind == DateTimeKind.Local)
                return value.ToUniversalTime();
            return DateTime.SpecifyKind(value, DateTimeKind.Utc);
        }

        private static DateTime SafeConvertToUtc(DateTime unspecifiedLocal, TimeZoneInfo tz)
        {
            DateTime local = DateTime.SpecifyKind(unspecifiedLocal, DateTimeKind.Unspecified);
            if (tz.IsInvalidTime(local))
                local = local.AddHours(1);
            return TimeZoneInfo.ConvertTimeToUtc(local, tz);
        }

        private static TimeZoneInfo ResolveTimeZone(string id, TimeSpan fallbackOffset)
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch
            {
                return TimeZoneInfo.CreateCustomTimeZone(id, fallbackOffset, id, id);
            }
        }
    }
}
